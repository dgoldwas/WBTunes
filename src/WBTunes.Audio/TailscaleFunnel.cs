using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WBTunes.Audio;

/// <summary>Points Tailscale Funnel at <see cref="ShareServer"/>, so its links work from anywhere at https://<computer>.<tailnet>.ts.net/wbtunes/….</summary>
public static class TailscaleFunnel
{
    static string Target => $"http://127.0.0.1:{ShareServer.Port}";

    public static string? Executable()
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale")))
        {
            try { var candidate = Path.Combine(folder.Trim('"'), "tailscale.exe"); if (File.Exists(candidate)) return candidate; }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>Makes sure Funnel serves WBTunes and returns the computer's public host name. The first time, Tailscale may ask (through <paramref name="openUrl"/>) for Funnel to be allowed on the tailnet.
    /// <paramref name="openUrl"/> and <paramref name="status"/> run on the caller's thread, so a window can use them directly.</summary>
    public static async Task<string> EnsureAsync(Action<string> openUrl, Action<string> status, CancellationToken cancellationToken)
    {
        // Tailscale's output arrives on thread-pool threads.
        var context = SynchronizationContext.Current;
        void OnCaller(Action act) { if (context == null) act(); else context.Post(_ => act(), null); }
        var exe = Executable() ?? throw new InvalidOperationException("Sharing uses Tailscale Funnel, but Tailscale isn't installed on this computer.");
        using var state = JsonDocument.Parse((await RunAsync(exe, new[] { "status", "--json" }, null, cancellationToken)).Output);
        var backend = state.RootElement.TryGetProperty("BackendState", out var b) ? b.GetString() : null;
        if (backend != "Running") throw new InvalidOperationException($"Tailscale isn't connected ({backend ?? "unknown state"}). Sign in to Tailscale and turn it on, then share again.");
        var host = state.RootElement.GetProperty("Self").GetProperty("DNSName").GetString()?.TrimEnd('.');
        if (string.IsNullOrEmpty(host)) throw new InvalidOperationException("Tailscale didn't report this computer's name. Turn on MagicDNS for your tailnet, then share again.");
        if (await ConfiguredAsync(exe, host, cancellationToken)) return host;

        status("Turning on Tailscale Funnel for WBTunes…");
        // When Funnel or HTTPS certificates aren't allowed on the tailnet yet, Tailscale prints a link to allow them and waits until that is done.
        var opened = new HashSet<string>(StringComparer.Ordinal);
        var result = await RunAsync(exe, new[] { "funnel", "--bg", "--yes", "--set-path=" + ShareServer.MountPath, Target }, line =>
        {
            if (Regex.Match(line, @"https://login\.tailscale\.com/\S+") is not { Success: true } link) return;
            lock (opened) if (!opened.Add(link.Value)) return;
            OnCaller(() => { status("Allow Tailscale Funnel in your browser, then come back here."); openUrl(link.Value); });
        }, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException("Tailscale couldn't turn on Funnel: " + result.Output.Trim());
        if (!await ConfiguredAsync(exe, host, cancellationToken)) throw new InvalidOperationException("Tailscale Funnel still isn't serving WBTunes. Check `tailscale funnel status`, then share again.");
        return host;
    }

    /// <summary>Whether port 443 of <paramref name="host"/> proxies <see cref="ShareServer.MountPath"/> to WBTunes and is open to the internet.</summary>
    static async Task<bool> ConfiguredAsync(string exe, string host, CancellationToken cancellationToken)
    {
        var output = (await RunAsync(exe, new[] { "funnel", "status", "--json" }, null, cancellationToken)).Output;
        return IsConfigured(output, host, Target);
    }
    public static bool IsConfigured(string statusJson, string host, string target)
    {
        try
        {
            using var config = JsonDocument.Parse(statusJson);
            var key = host + ":443"; var root = config.RootElement;
            if (!root.TryGetProperty("AllowFunnel", out var allow) || !allow.TryGetProperty(key, out var open) || open.ValueKind != JsonValueKind.True) return false;
            if (!root.TryGetProperty("Web", out var web) || !web.TryGetProperty(key, out var site) || !site.TryGetProperty("Handlers", out var handlers)) return false;
            return handlers.EnumerateObject().Any(handler => handler.Name.TrimEnd('/') == ShareServer.MountPath
                && handler.Value.TryGetProperty("Proxy", out var proxy) && string.Equals(proxy.GetString()?.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    static async Task<(int ExitCode, string Output)> RunAsync(string exe, IEnumerable<string> arguments, Action<string>? onLine, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = info };
        var output = new StringBuilder();
        void Line(string? line) { if (line == null) return; lock (output) output.AppendLine(line); onLine?.Invoke(line); }
        process.OutputDataReceived += (_, e) => Line(e.Data); process.ErrorDataReceived += (_, e) => Line(e.Data);
        process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw; }
        process.WaitForExit();
        lock (output) return (process.ExitCode, output.ToString());
    }
}
