using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;

namespace WBTunes.Desktop;

public partial class MainWindow
{
    async void CopyPaths_Click(object sender, RoutedEventArgs e) => await CopyPathsAsync(await CommandSongsAsync(sender, SelectedTracksInDisplayOrder, openAlbum: true));

    async void CopyPaths(IReadOnlyList<Track> tracks) => await CopyPathsAsync(tracks);
    async Task CopyPathsAsync(IReadOnlyList<Track> tracks)
    {
        if (RemoteView) { Status.Text = "Songs in a shared library have no path on this computer."; return; }
        var text = tracks.Count > PageSize ? await Task.Run(() => PathText(tracks)) : PathText(tracks);
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); Status.Text = tracks.Count == 1 ? "Copied the file's path." : $"Copied {tracks.Count:N0} paths."; }
        catch (System.Runtime.InteropServices.ExternalException) { ShowNotice("The clipboard is in use. Try again.", warning: true); }
    }

    /// <summary>One path to a line, in quotes like Explorer's own Copy as path.</summary>
    internal static string PathText(IEnumerable<Track> tracks) =>
        string.Join(Environment.NewLine, tracks.Where(track => !string.IsNullOrWhiteSpace(track.Location)).Select(track => $"\"{track.Location}\""));
}
