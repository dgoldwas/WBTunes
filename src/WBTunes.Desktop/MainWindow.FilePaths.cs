using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;

namespace WBTunes.Desktop;

public partial class MainWindow
{
    /// <summary>Lets an album in the column browser be opened in Explorer. Right-clicking leaves the filter as it is.</summary>
    void AddAlbumFacetMenu(ListBox list)
    {
        string? album = null;
        var show = new MenuItem { Header = "Show in Explorer" };
        show.Click += async (_, _) =>
        {
            if (album == null) return;
            try { RevealTracks(await FacetAlbumTracksAsync(album)); }
            catch (Exception ex) { Report(ex); }
        };
        list.ContextMenu = new ContextMenu { Items = { show } };
        // The list would otherwise select the album, and filter the library by it, before the menu opens.
        list.PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
        list.ContextMenuOpening += (_, e) =>
        {
            album = !RemoteView && FindParent<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: FacetChoice { IsAll: false } choice } ? choice.Value : null;
            if (album == null) e.Handled = true;
        };
    }

    /// <summary>The songs behind an album in the column browser, whether or not it is the one chosen: only the columns to its left narrow it.</summary>
    async Task<IReadOnlyList<Track>> FacetAlbumTracksAsync(string album)
    {
        var query = Query(paged: false);
        ClearFiltersFrom(query, facetOrder, facetOrder.IndexOf("Album"), UseAlbumArtists.IsChecked == true);
        query.Albums = new() { album };
        return await Task.Run(() => store.QueryTracks(query).ToList());
    }

    async void CopyPaths_Click(object sender, RoutedEventArgs e) => CopyPaths(await CommandSongsAsync(SelectedTracksInDisplayOrder, openAlbum: true));

    void CopyPaths(IReadOnlyList<Track> tracks)
    {
        if (RemoteView) { Status.Text = "Songs in a shared library have no path on this computer."; return; }
        var text = PathText(tracks);
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); Status.Text = tracks.Count == 1 ? "Copied the file's path." : $"Copied {tracks.Count:N0} paths."; }
        catch (System.Runtime.InteropServices.ExternalException) { ShowNotice("The clipboard is in use. Try again.", warning: true); }
    }

    /// <summary>One path to a line, in quotes like Explorer's own Copy as path.</summary>
    internal static string PathText(IEnumerable<Track> tracks) =>
        string.Join(Environment.NewLine, tracks.Where(track => !string.IsNullOrWhiteSpace(track.Location)).Select(track => $"\"{track.Location}\""));
}
