using System.Diagnostics;
using System.IO;
using System.Windows;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>Share: zips the songs' audio into the shared files folder and copies a public link that Tailscale Funnel carries to this computer while WBTunes runs.</summary>
public partial class MainWindow
{
    public static string SharedFilesFolder => Path.Combine(App.DataDirectory, "Shared");
    ShareServer? shareServer;
    SharesWindow? sharesWindow;

    void ActiveShares_Click(object sender, RoutedEventArgs e)
    {
        var problem = StartShareServer();
        if (shareServer == null) { ShowNotice(problem ?? "Shared files can't be listed: the shared files folder couldn't be opened.", warning: true); return; }
        if (sharesWindow is { IsLoaded: true }) { sharesWindow.Activate(); return; }
        sharesWindow = new SharesWindow(this, shareServer);
        sharesWindow.Closed += (_, _) => sharesWindow = null;
        sharesWindow.Show();
    }

    /// <summary>Starts serving earlier shares' links. Returns why the list of shares couldn't be read, or null; any other problem is reported only when something is shared.</summary>
    string? StartShareServer()
    {
        try { Directory.CreateDirectory(SharedFilesFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        try { shareServer ??= new ShareServer(SharedFilesFolder); }
        catch (IOException ex) { return ex.Message; }
        try { shareServer.Start(); } catch (InvalidOperationException) { }
        return null;
    }

    async void Share_Click(object sender, RoutedEventArgs e)
    {
        // Like Get Info, the album gallery shares its focused album or the album page's selected songs.
        if (AlbumPaging && VisualLibraryHost.Visibility == Visibility.Visible)
        {
            if (await visualLibrary!.FocusedTracksAsync() is { Count: > 0 } tracks) await ShareTracksAsync(tracks);
            else Status.Text = "Select the songs or album to share first.";
            return;
        }
        await ShareTracksAsync(Selection());
    }

    async Task ShareTracksAsync(IReadOnlyList<Track> tracks)
    {
        if (RemoteView) { Status.Text = "Songs in a shared library aren't on this computer. Copy them into your library to share them."; return; }
        if (tracks.Count == 0) { Status.Text = "Select the songs or album to share first."; return; }
        var present = tracks.Where(t => !string.IsNullOrWhiteSpace(t.Location) && File.Exists(t.Location)).ToList();
        if (present.Count == 0) { ShowNotice(tracks.Count == 1 ? "The audio file could not be found." : "None of these audio files could be found.", warning: true); return; }
        // Funnel is checked before the zip is made, so a problem shows up before a long wait.
        string host;
        try
        {
            Directory.CreateDirectory(SharedFilesFolder);
            shareServer ??= new ShareServer(SharedFilesFolder); shareServer.Start();
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            wait.CancelAfter(TimeSpan.FromMinutes(10));
            host = await TailscaleFunnel.EnsureAsync(url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }), text => Status.Text = text, wait.Token);
        }
        catch (OperationCanceledException) { if (!closing) ShowNotice("Tailscale Funnel wasn't turned on in time, so nothing was shared. Share again once it's allowed.", warning: true); return; }
        catch (Exception ex) { Report(ex); return; }

        var name = ShareZip.Name(present, DateTime.Now);
        string? link = null; string? zipPath = null;
        await RunJob("Making the share zip…", async () =>
        {
            zipPath = Path.Combine(SharedFilesFolder, name + ".zip");
            for (var n = 2; File.Exists(zipPath); n++) zipPath = Path.Combine(SharedFilesFolder, $"{name} ({n}).zip");
            var entries = ShareZip.Entries(present, Path.GetFileNameWithoutExtension(zipPath));
            var total = present.Sum(t => Math.Max(0, new FileInfo(t.Location).Length));
            var label = $"Zipping {Path.GetFileName(zipPath)}";
            var progress = new Progress<long>(done => SetJobProgress("Share", label, done, total, isBytes: true));
            // A half-written zip never has a link; it gets its name and link once it is whole.
            var partial = zipPath + ".partial";
            var token = JobToken;
            try
            {
                await Task.Run(() => ShareZip.Write(partial, entries, progress, token), token);
                File.Move(partial, zipPath);
            }
            catch { try { File.Delete(partial); } catch (IOException) { } throw; }
            link = shareServer.Add(zipPath, host);
        });
        if (link == null || zipPath == null) return;
        try { Clipboard.SetText(link); } catch (System.Runtime.InteropServices.ExternalException) { }
        var missing = present.Count < tracks.Count ? $"\n{tracks.Count - present.Count:N0} of the {tracks.Count:N0} audio files could not be found and were left out." : "";
        ShowNotice($"{Path.GetFileName(zipPath)} is shared. Its link is on the clipboard, and works while this computer is on and WBTunes is open:\n{link}\nTo add a password or stop sharing, choose Sharing → Active Shares.{missing}", warning: missing.Length > 0, sticky: true);
    }
}
