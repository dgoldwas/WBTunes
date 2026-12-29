using System.Windows;
using System.Windows.Controls;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>The commands the menu bar shares with the right-click menus. Both versions of a command carry the same Tag, which names the one rule
/// here for when it is available, and run the same handler, so they can't drift apart.</summary>
public partial class MainWindow
{
    /// <param name="Blocked">Why the command can't be used now, shown on the grayed-out item; null when it can.</param>
    /// <param name="Tip">What the command does, for names that don't say enough.</param>
    /// <param name="Shortcut">For a key that runs the command only in some views.</param>
    sealed record MenuRule(Func<string?> Blocked, string? Tip = null, Func<string>? Shortcut = null);
    Dictionary<string, MenuRule>? menuRules, browserMenuRules;

    const string SharedReadOnly = "Shared libraries are read-only. Drag songs to a local playlist or library to copy them.";

    bool SongListShowing => !NowPlayingOpen && !AlbumGalleryShowing && TracksView.Visibility == Visibility.Visible;
    /// <summary>The playlist selected in the sidebar. With the sidebar hidden only the open playlist counts, whose name is above the song list.</summary>
    Playlist? SelectedPlaylist => (PlaylistsTree.SelectedItem as TreeViewItem)?.Tag is Playlist p && !NowPlayingOpen && (!settings.SidebarCollapsed || p.Id == playlistId) ? p : null;
    Playlist? OpenRegularPlaylist => RemoteView ? null : playlists.FirstOrDefault(p => p.Id == playlistId) is { IsSmart: false, IsFolder: false } p ? p : null;

    /// <summary>The songs a command acts on: those selected in the view that is showing, never ones left selected in a hidden view.</summary>
    /// <param name="fromList">Reads the song list's selection.</param>
    /// <param name="openAlbum">Whether an open album stands for all its songs while none of them is selected.</param>
    /// <param name="mustShow">Whether some of the selected albums must be on the page showing.</param>
    /// <param name="sender">The menu item: in the column browser's menu it acts on the songs of what is chosen there instead.</param>
    async Task<IReadOnlyList<Track>> CommandSongsAsync(object sender, Func<IEnumerable<Track>> fromList, bool openAlbum = false, bool mustShow = false)
    {
        if (FromBrowser(sender)) return await BrowserSongsAsync();
        if (!HasCommandSongs(openAlbum, mustShow)) return [];
        if (!AlbumGalleryShowing) return fromList().ToArray();
        try { return await visualLibrary!.FocusedTracksAsync() ?? []; }
        catch (OperationCanceledException) { return []; }
        catch (Exception ex) { Report(ex); return []; }
    }
    bool HasCommandSongs(bool openAlbum = false, bool mustShow = false)
    {
        if (SongListShowing) return TracksGrid.SelectedItems.Count > 0;
        if (NowPlayingOpen || !AlbumGalleryShowing) return false;
        return visualLibrary!.HasSelection && (!mustShow || visualLibrary.SelectionShowing) || openAlbum && visualLibrary.AlbumOpen;
    }

    /// <param name="browser">For the column browser's menu, which acts on what is chosen in the browser whatever is selected below it.</param>
    Dictionary<string, MenuRule> CreateMenuRules(bool browser = false)
    {
        bool Has(bool openAlbum = false, bool mustShow = false) => browser ? BrowserHasSongs : HasCommandSongs(openAlbum, mustShow);
        Func<string?> Songs(string reason, string? shared = SharedReadOnly, bool openAlbum = false) => () =>
            RemoteView && shared != null ? shared : Has(openAlbum) ? null : browser ? "There are no songs here." : reason;
        string? Occurrences() => RemoteView ? SharedReadOnly : OpenRegularPlaylist == null ? "Open a regular playlist first. Smart playlists choose their own songs."
            : browser ? BrowserRemovalBlocked : !SongListShowing ? "Show the playlist's song list first." : TracksGrid.SelectedItems.Count == 0 ? "Select songs in the playlist first." : null;
        return new()
        {
            ["Convert"] = new(Songs("Select the songs to convert first.", "Songs in a shared library can't be converted. Copy them into your library first."),
                "Make copies of the selected songs in another audio format. The original files stay in place."),
            ["Organize"] = new(Songs("Select the songs to organize first."), "Put the selected songs' files into album folders. You see a preview first."),
            ["Reveal"] = new(Songs("Select a song first.", openAlbum: true)),
            ["CopyPath"] = new(Songs("Select the songs whose paths to copy first.", "Songs in a shared library have no path on this computer.", openAlbum: true), "Copy the full path of each selected song's file"),
            ["Cut"] = new(Occurrences),
            ["Copy"] = new(Songs("Select the songs to copy first.", "To copy shared songs, drag them to your desktop, a folder, your library, or a playlist.", openAlbum: true)),
            ["Paste"] = new(() => OpenRegularPlaylist == null ? "Open a regular playlist to paste songs into." : !CanPasteTracks ? "Copy or cut songs first." : null),
            // On the sidebar's own menu, for the playlist right-clicked.
            ["PasteHere"] = new(() => SelectedPlaylist is not { IsSmart: false, IsFolder: false } ? "Songs can only be pasted into a regular playlist." : !CanPasteTracks ? "Copy or cut songs first." : null),
            ["EditArtwork"] = new(Songs("Select the songs or album first.", openAlbum: true)),
            ["BrowserOptions"] = new(() => ViewActions.Visibility == Visibility.Visible && !NowPlayingOpen ? null : "Show the songs or albums first."),
            ["Columns"] = new(ListOnly), ["AutoSizeColumns"] = new(ListOnly),
            ["Play"] = new(Songs("Select what to play first.", shared: null, openAlbum: true), Shortcut: () => SongListShowing && !browser ? "Enter" : ""),
            ["Shuffle"] = new(Songs("Select what to shuffle first.", SharedNoShuffle, openAlbum: true)),
            ["EditDetails"] = new(Songs("Select the songs or album first.", openAlbum: true)),
            ["PlayNext"] = new(Songs("Select what to play next first.", openAlbum: true)),
            ["AddToQueue"] = new(Songs("Select what to add to the queue first.", openAlbum: true)),
            ["Stop"] = new(() => current == null && sharedPlaybackClient == null ? "Nothing is playing." : null),
            ["AddToPlaylist"] = new(Songs("Select the songs to add first.", openAlbum: true)),
            ["PlayCount"] = new(Songs("Select the songs first.")),
            ["ShowInSongs"] = new(() => AlbumGalleryShowing && !NowPlayingOpen && visualLibrary!.SingleAlbum != null ? null : "Select or open one album in the album view first."),
            ["ArtistAlbums"] = new(() => AlbumGalleryShowing && !NowPlayingOpen && visualLibrary!.ArtistAlbum != null ? null : "Select one artist's album in the album view first."),
            // Delete removes songs from the library only in the library itself; in a playlist it takes them out of that playlist.
            ["RemoveFromLibrary"] = new(() => RemoteView ? SharedReadOnly : browser ? BrowserRemovalBlocked : HasCommandSongs(mustShow: true) ? null : HasCommandSongs() ? "The selected albums are on another page. Go to one of them first." : "Select what to remove first.",
                Shortcut: () => SongListShowing && playlistId == null && !browser ? "Del" : ""),
            ["EditSmart"] = new(() => SelectedPlaylist?.IsSmart == true ? null : "Select a smart playlist in the sidebar first."),
            ["RenamePlaylist"] = new(() => settings.SidebarCollapsed ? "Show the sidebar first. The name is changed there." : SelectedPlaylist == null ? "Select a playlist or folder in the sidebar first." : null),
            ["DeletePlaylist"] = new(() => SelectedPlaylist == null ? "Select a playlist or folder in the sidebar first." : null),
            // In the column browser the key works in the album column.
            ["RemoveOccurrences"] = new(Occurrences, Shortcut: () => !browser || browserMenuField == "Album" ? "Del" : ""), ["MoveOccurrence"] = new(Occurrences),
            ["Disconnect"] = new(() => RemoteView ? null : "Open a shared library in the sidebar first."),
        };
        string? ListOnly() => SongListShowing ? null : "Show the song list first.";
    }

    bool CanPasteTracks
    {
        get
        {
            try { return trackClipboard is { } clip && Clipboard.ContainsData(TrackClipboardFormat) && Equals(Clipboard.GetData(TrackClipboardFormat), clip.Token); }
            // Another program has the clipboard open for a moment; Paste itself says so if it still does.
            catch (System.Runtime.InteropServices.ExternalException) { return trackClipboard != null; }
        }
    }

    /// <summary>Grays out what can't be used now, with the reason, as a menu bar menu or a right-click menu opens.</summary>
    void CommandMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ItemsControl menu || sender is MenuItem && !ReferenceEquals(e.OriginalSource, sender)) return;
        if (ReferenceEquals(menu, BrowserMenu)) ChooseBrowserMenuSource();
        var rules = ReferenceEquals(menu, BrowserMenu) ? browserMenuRules ??= CreateMenuRules(browser: true) : menuRules ??= CreateMenuRules();
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is not string name) continue;
            var rule = rules[name];
            var reason = rule.Blocked();
            item.IsEnabled = reason == null;
            item.ToolTip = reason ?? rule.Tip;
            ToolTipService.SetShowOnDisabled(item, true);
            if (rule.Shortcut != null) item.InputGestureText = rule.Shortcut();
        }
        // The song list and the album view name these two differently in their right-click menus, so the menu bar does as well.
        AddToPlaylistMenu.Visibility = AlbumGalleryShowing ? Visibility.Collapsed : Visibility.Visible;
        AddAlbumToPlaylistMenu.Visibility = AlbumGalleryShowing ? Visibility.Visible : Visibility.Collapsed;
        RevealMenu.Header = AlbumGalleryShowing ? "Show in Explorer" : "Show audio file in Explorer";
        // Plain text, so an underscore in a name isn't taken as an access key.
        ArtistAlbumsMenu.Header = new TextBlock { Text = AlbumGalleryShowing && visualLibrary!.ArtistAlbum is { } album ? $"Show albums by {album.Artist}" : "Show albums by artist" };
    }

    async void PlayNext_Click(object sender, RoutedEventArgs e) => await EnqueueSelectionAsync(sender, next: true);
    async void AddToQueue_Click(object sender, RoutedEventArgs e) => await EnqueueSelectionAsync(sender, next: false);
    async Task EnqueueSelectionAsync(object sender, bool next)
    {
        if (RemoteView) { Status.Text = SharedReadOnly; return; }
        try { await EnqueueAsync(await CommandSongIdsAsync(sender, SelectedTracksInDisplayOrder), next); }
        catch (Exception ex) { Report(ex); }
    }
    void AddAlbumToPlaylist_Opened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        VisualAlbumsWindow.FillPlaylistTargets((MenuItem)sender, PlaylistTargets, (name, target) =>
        {
            var item = new MenuItem { Header = new TextBlock { Text = name } };
            item.Click += async (_, _) => await AddSongsToPlaylistAsync(await CommandSongIdsAsync(sender, Selection), target);
            return item;
        });
    }
    async void ShowInSongs_Click(object sender, RoutedEventArgs e)
    {
        if (AlbumGalleryShowing && visualLibrary!.SingleAlbum is { } album) await ((IAlbumActions)this).ShowAlbumInSongsAsync(album.Album, album.Artist, album.Compilation);
    }
    async void ArtistAlbums_Click(object sender, RoutedEventArgs e)
    {
        if (AlbumGalleryShowing && visualLibrary!.ArtistAlbum is { } album) await visualLibrary.ShowArtistAlbumsAsync(album);
    }
    void DisconnectShared_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) sharingSession.Forget(remoteTicket!.LibraryId);
    }
}
