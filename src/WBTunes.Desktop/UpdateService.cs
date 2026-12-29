using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace WBTunes.Desktop;

/// <summary>A newer WBTunes release on GitHub and the installer asset that delivers it.</summary>
public sealed record AvailableUpdate(string Version, string Title, string ReleaseUrl, string AssetName, string AssetApiUrl, long Size, string? Sha256);

/// <summary>Finds newer releases of WBTunes on GitHub and installs them.</summary>
public static class UpdateService
{
    public const string Repository = "dgoldwas/WBTunes";
    static HttpClient http = CreateClient(new HttpClientHandler());

    /// <summary>Lets the checks answer for GitHub, so they never reach the internet.</summary>
    internal static void AnswerWith(HttpMessageHandler handler) => http = CreateClient(handler);

    static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WBTunes-Updater", "1.0"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    /// <summary>The running build's YYYY.MM.DD.# version.</summary>
    public static string CurrentVersion => System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(UpdateService).Assembly)?.InformationalVersion ?? "0.0.0.0";

    /// <summary>Where the downloaded installer and the helper that runs it are kept.</summary>
    public static string WorkDirectory => Path.Combine(Path.GetTempPath(), "WBTunes-Update");
    /// <summary>The installer helper writes the outcome here so the next launch can report a failed update.</summary>
    public static string ResultPath => Path.Combine(WorkDirectory, "last-result.txt");

    /// <summary>Returns the latest release when it is newer than <paramref name="currentVersion"/> and ships a Setup.exe.</summary>
    public static AvailableUpdate? ParseLatestRelease(string json, string currentVersion)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var version = tag.TrimStart('v', 'V');
        if (!IsNewer(version, currentVersion)) return null;
        if (!root.TryGetProperty("assets", out var assets)) return null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase)) continue;
            string? sha = null;
            if (asset.TryGetProperty("digest", out var digest) && digest.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = d["sha256:".Length..].ToLowerInvariant();
            return new AvailableUpdate(version,
                root.TryGetProperty("name", out var title) ? title.GetString() ?? tag : tag,
                root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : "",
                name, asset.GetProperty("url").GetString() ?? "",
                asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0, sha);
        }
        return null;
    }

    /// <summary>Compares YYYY.MM.DD.# versions numerically, so .10 is newer than .9. Releases up to 2026.12.28.01 padded the last number; .01 equals .1.</summary>
    public static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && (!Version.TryParse(current, out var b) || a > b);

    /// <summary>Asks GitHub for the latest release, including the installed version.</summary>
    public static async Task<AvailableUpdate?> CheckLatestAsync(CancellationToken cancellation)
    {
        using var response = await SendAsync($"https://api.github.com/repos/{Repository}/releases/latest", "application/vnd.github+json",
            HttpCompletionOption.ResponseContentRead, cancellation);
        response.EnsureSuccessStatusCode();
        return ParseLatestRelease(await response.Content.ReadAsStringAsync(cancellation), "0.0.0.0");
    }

    /// <summary>Downloads the installer, checks it against GitHub's SHA-256 and returns its path.</summary>
    public static async Task<string> DownloadAsync(AvailableUpdate update, IProgress<double>? progress, CancellationToken cancellation)
    {
        Directory.CreateDirectory(WorkDirectory);
        var target = Path.Combine(WorkDirectory, Path.GetFileName(update.AssetName));
        var partial = target + ".partial";
        // The asset API URL redirects to the file itself; HttpClient drops the token on that redirect.
        using var response = await SendAsync(update.AssetApiUrl, "application/octet-stream", HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength ?? update.Size;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellation))
            await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920]; long read = 0; int count;
                while ((count = await source.ReadAsync(buffer, cancellation)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    hash.AppendData(buffer, 0, count);
                    read += count;
                    if (length > 0) progress?.Report(Math.Min(1, (double)read / length));
                }
            }
            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (update.Sha256 != null && actual != update.Sha256)
            {
                File.Delete(partial);
                throw new InvalidDataException($"The downloaded installer is damaged (SHA-256 {actual}, expected {update.Sha256}).");
            }
        }
        File.Move(partial, target, overwrite: true);
        return target;
    }

    /// <summary>Deletes what a canceled download left behind.</summary>
    public static void DiscardPartialDownload(AvailableUpdate update)
    {
        try { File.Delete(Path.Combine(WorkDirectory, Path.GetFileName(update.AssetName) + ".partial")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // The next download overwrites it.
    }

    /// <summary>
    /// Starts a hidden helper that waits for this WBTunes process to exit, runs the installer silently through UAC,
    /// then opens WBTunes again (the new copy, or this one if the install didn't finish). The caller must close WBTunes.
    /// </summary>
    public static void LaunchInstallerAfterExit(string setupPath, string version)
    {
        Directory.CreateDirectory(WorkDirectory);
        var script = Path.Combine(WorkDirectory, "install-update.ps1");
        File.WriteAllText(script, HelperScript);
        try { File.Delete(ResultPath); } catch (IOException) { }
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WarmButter", "WBTunes", "WBTunes.exe");
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = WorkDirectory };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script,
            "-ProcessId", Environment.ProcessId.ToString(), "-Setup", setupPath, "-Version", version,
            "-Installed", installed, "-Current", Environment.ProcessPath ?? installed, "-Result", ResultPath })
            start.ArgumentList.Add(arg);
        Process.Start(start);
    }

    /// <summary>Reads and clears the outcome the helper left from the last update, if any.</summary>
    public static string? TakeLastResult()
    {
        try
        {
            if (!File.Exists(ResultPath)) return null;
            var text = File.ReadAllText(ResultPath).Trim();
            File.Delete(ResultPath);
            return text;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    const string HelperScript = """
        param([int]$ProcessId, [string]$Setup, [string]$Version, [string]$Installed, [string]$Current, [string]$Result)
        # WBTunes saves its final library export while closing, so wait for it to exit completely.
        try { Wait-Process -Id $ProcessId -Timeout 600 -ErrorAction Stop } catch { }
        $outcome = "failed: setup did not run"
        try {
            $process = Start-Process -FilePath $Setup -ArgumentList '/SILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CLOSEAPPLICATIONS' -Verb RunAs -Wait -PassThru -ErrorAction Stop
            if ($process.ExitCode -ne 0) { throw "Setup exited with code $($process.ExitCode)" }
            $actual = (Get-Item -LiteralPath $Installed -ErrorAction Stop).VersionInfo.ProductVersion
            if ($actual -ne $Version) { throw "Expected WBTunes $Version at $Installed but found $actual" }
            $outcome = "installed $Version"
        } catch { $outcome = "failed: $($_.Exception.Message)" }
        Set-Content -LiteralPath $Result -Value $outcome -Encoding utf8
        $app = if ($outcome -like 'installed*' -and (Test-Path -LiteralPath $Installed)) { $Installed } else { $Current }
        # Started from this unelevated helper, WBTunes runs as the user rather than as administrator.
        if (Test-Path -LiteralPath $app) { Start-Process -FilePath $app -WorkingDirectory (Split-Path -Parent $app) }
        if ($outcome -like 'installed*') { Remove-Item -LiteralPath $Setup -ErrorAction SilentlyContinue }
        """;

    /// <summary>
    /// The repository is public, so GitHub shows its releases to anyone. A token, when there is one (WBTUNES_GITHUB_TOKEN,
    /// GH_TOKEN, GITHUB_TOKEN or the GitHub CLI's sign-in), only raises GitHub's hourly limit, so one GitHub turns down
    /// (expired, or revoked) is dropped and the request made again without it.
    /// </summary>
    static async Task<HttpResponseMessage> SendAsync(string url, string accept, HttpCompletionOption completion, CancellationToken cancellation)
    {
        var token = await GetTokenAsync(cancellation);
        var response = await http.SendAsync(Request(url, accept, token), completion, cancellation);
        if (string.IsNullOrWhiteSpace(token) || response.StatusCode != System.Net.HttpStatusCode.Unauthorized) return response;
        response.Dispose();
        return await http.SendAsync(Request(url, accept, null), completion, cancellation);
    }

    static HttpRequestMessage Request(string url, string accept, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        if (!string.IsNullOrWhiteSpace(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    static string? cachedToken; static bool tokenLookedUp;
    static async Task<string?> GetTokenAsync(CancellationToken cancellation)
    {
        foreach (var name in new[] { "WBTUNES_GITHUB_TOKEN", "GH_TOKEN", "GITHUB_TOKEN" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) return value.Trim();
        if (tokenLookedUp) return cachedToken;
        try
        {
            var start = new ProcessStartInfo("gh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("auth"); start.ArgumentList.Add("token"); start.ArgumentList.Add("--hostname"); start.ArgumentList.Add("github.com");
            using var process = Process.Start(start);
            if (process != null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode == 0) cachedToken = (await output).Trim();
            }
        }
        // A canceled check says nothing about the sign-in, so the next one looks again.
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException) { }
        tokenLookedUp = true;
        return cachedToken;
    }
}
