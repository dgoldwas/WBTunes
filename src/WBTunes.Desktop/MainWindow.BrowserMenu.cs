using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>The column browser's right-click menu. Its commands run the same handlers as in the song list and the menu bar, on every song the
/// list below shows for what is chosen in the browser: with the other columns, the search and the open playlist applied, and on all its pages.</summary>
public partial class MainWindow
{
    ContextMenu? browserMenu;
    /// <summary>One menu for every column.</summary>
    ContextMenu BrowserMenu => browserMenu ??= (ContextMenu)FindResource("BrowserMenu");
    // The column the menu was opened on, and what was chosen in it then. Empty means "All".
    string? browserMenuField; List<string> browserMenuChoice = new();

    bool FromBrowser(object sender) => sender is MenuItem { Parent: ContextMenu menu } && ReferenceEquals(menu, BrowserMenu);
    bool BrowserHasSongs => browserMenuChoice.Count > 0 || total > 0;
    /// <summary>"All" is one click away from any entry, so nothing is removed through it.</summary>
    string? BrowserRemovalBlocked => browserMenuChoice.Count > 0 ? null : "“All” stands for every song in the list. Choose what to remove first.";

    void Facet_RightClick(object sender, MouseButtonEventArgs e)
    {
        // The list selects an entry that is right-clicked outside the selection by itself, except with Ctrl or Shift held.
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0 && sender is ListBox list
            && FindParent<ListBoxItem>(e.OriginalSource as DependencyObject) is { IsSelected: false, DataContext: FacetChoice choice }) list.SelectedItem = choice;
    }
    void ChooseBrowserMenuSource()
    {
        (browserMenuField, var list) = facetLists.FirstOrDefault(pair => ReferenceEquals(pair.Value, BrowserMenu.PlacementTarget));
        browserMenuChoice = list == null ? new() : SelectedValues(list);
        var remove = BrowserMenu.Items.OfType<MenuItem>().Single(item => item.Tag is "RemoveOccurrences");
        remove.Visibility = OpenRegularPlaylist == null ? Visibility.Collapsed : Visibility.Visible;
    }
    /// <summary>Waits until the list below has caught up with the browser. Choosing something can drop choices in the columns further right, which
    /// changes which songs there are. False when the choice itself has gone, so that a command never falls back to "All".</summary>
    async Task<bool> BrowserSettledAsync()
    {
        for (Task? seen = null; !ReferenceEquals(seen, latestRefresh);) { seen = latestRefresh; await seen; }
        if (browserMenuField != null && facetLists.TryGetValue(browserMenuField, out var list) && SelectedValues(list).ToHashSet().SetEquals(browserMenuChoice)) return true;
        Status.Text = "The column browser has changed. Choose again.";
        return false;
    }
    /// <summary>Reads what the browser shows without holding up the window; the default of <typeparamref name="T"/> when there is nothing to act on.</summary>
    async Task<T?> ReadBrowserAsync<T>(Func<TrackQuery, T> read)
    {
        try
        {
            if (RemoteView || !await BrowserSettledAsync()) return default;
            var query = Query(paged: false);
            if (!busy && total > PageSize) Status.Text = $"Reading {total:N0} songs…";
            var result = await Task.Run(() => read(query));
            if (!busy) Status.Text = "Ready";
            return result;
        }
        catch (Exception ex) { Report(ex); return default; }
    }
    async Task<IReadOnlyList<Track>> BrowserSongsAsync() => await ReadBrowserAsync(query => store.QueryTracks(query).ToList()) ?? [];
    /// <summary>For commands that only need to know which songs, which is much quicker to read for a large part of the library.</summary>
    async Task<IReadOnlyList<long>> CommandSongIdsAsync(object sender, Func<IEnumerable<Track>> fromList) => FromBrowser(sender)
        ? await ReadBrowserAsync(query => store.QueryQueue(query).Select(entry => entry.TrackId).ToArray()) ?? []
        : (await CommandSongsAsync(sender, fromList, openAlbum: true)).Select(track => track.Id).ToArray();

    async Task PlayBrowserSongsAsync()
    {
        try
        {
            if (!await BrowserSettledAsync()) return;
            if (RemoteView)
            {
                if (offset > 0) { offset = 0; await RefreshAsync(); }
                await PlaySharedAsync(page.FirstOrDefault());
                return;
            }
            sharedPlaybackClient = null; sharedPlaybackId = 0;
            var request = ++playRequest; var query = Query(paged: false);
            var matching = await Task.Run(() => store.QueryQueue(query));
            if (request == playRequest && !closing && matching.Count > 0) await StartQueueAsync(matching, matching[0], shuffle: false);
        }
        catch (Exception ex) { Report(ex); }
    }
    async Task RevealBrowserSongsAsync()
    {
        var found = await ReadBrowserAsync(query =>
        {
            // Nearly always one of the first songs is there, so the rest are only read when none is.
            query.Limit = PageSize; var tracks = store.QueryTracks(query).ToList();
            if (FirstOnDisk(tracks) is { } early) return new[] { early };
            if (tracks.Count < PageSize) return tracks.ToArray();
            query.Limit = int.MaxValue; tracks = store.QueryTracks(query).ToList();
            return FirstOnDisk(tracks) is { } late ? new[] { late } : tracks.Take(PageSize).ToArray();
        });
        if (found != null) RevealTracks(found);
        static Track? FirstOnDisk(List<Track> tracks)
        {
            // With a drive unplugged every file is gone, so a folder that isn't there is asked for only once.
            var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            return tracks.FirstOrDefault(track =>
            {
                if (string.IsNullOrWhiteSpace(track.Location) || Path.GetDirectoryName(track.Location) is not { Length: > 0 } folder) return false;
                if (!folders.TryGetValue(folder, out var there)) folders[folder] = there = Directory.Exists(folder);
                return there && File.Exists(track.Location);
            });
        }
    }
    bool removingBrowserSongs;
    async Task RemoveBrowserSongsFromPlaylistAsync()
    {
        if (removingBrowserSongs) return;
        removingBrowserSongs = true;
        try
        {
            if (!await BrowserSettledAsync() || browserMenuChoice.Count == 0 || OpenRegularPlaylist is not { Id: var id }) return;
            var query = Query(paged: false);
            var count = await Task.Run(() =>
            {
                var positions = store.QueryQueue(query).Where(entry => entry.PlaylistPosition.HasValue).Select(entry => entry.PlaylistPosition!.Value).ToArray();
                if (positions.Length > 0) store.RemovePlaylistPositions(id, positions);
                return positions.Length;
            });
            await RefreshAsync();
            Status.Text = $"Removed {count:N0} tracks from the playlist.";
        }
        catch (Exception ex) { ShowNotice($"Could not remove the songs from the playlist. {ex.Message}", warning: true); }
        finally { removingBrowserSongs = false; }
    }
}
