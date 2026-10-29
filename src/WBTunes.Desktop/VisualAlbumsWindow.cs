using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

// The gallery holds a snapshot of the filters active when it was opened.
internal sealed class VisualAlbumsWindow : UserControl
{
    readonly LibraryStore store;
    TrackQuery baseQuery;
    bool groupCompilations;
    readonly Func<TrackQuery, QueueEntry, bool, Task> play;
    readonly StackPanel root = new();
    readonly WrapPanel cards = new();
    readonly TextBlock heading = new() { FontSize = 32, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 16) };
    readonly TextBlock status = new() { Margin = new Thickness(0, 8, 0, 12), FontSize = 12 };
    readonly StackPanel playlistRows = new();
    readonly Button albumsButton = new() { Content = "Albums", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
    readonly Button artistsButton = new() { Content = "Artists", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
    readonly Button playlistButton = new() { Content = "Playlist", Padding = new Thickness(12, 6, 12, 6) };
    readonly Button nowPlayingToggle = new() { Content = "Now Playing", Margin = new Thickness(14, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
    readonly Button previous = new() { Content = "← Previous", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
    readonly Button next = new() { Content = "Next →", Padding = new Thickness(12, 6, 12, 6) };
    readonly ColumnDefinition nowPlayingColumn = new() { Width = new GridLength(0), MinWidth = 0, MaxWidth = 0 };
    readonly GridSplitter nowPlayingSplitter = new() { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Visibility = Visibility.Collapsed };
    readonly Border nowPlayingPanel = new() { Visibility = Visibility.Collapsed, BorderThickness = new Thickness(1, 0, 0, 0) };
    readonly Image nowPlayingArtwork = new() { Width = 210, Height = 210, Stretch = Stretch.UniformToFill };
    readonly TextBlock nowPlayingPlaceholder = new() { Text = "♫", FontSize = 64, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock nowPlayingTitle = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0) };
    readonly TextBlock nowPlayingArtist = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    readonly ComboBox sortBox = new() { Width = 150, Margin = new Thickness(14, 0, 0, 0) };
    readonly Action<string> saveSort;
    readonly Action<bool> saveRecentlyAdded;
    readonly Action<string?, bool, int> saveNavigation;
    readonly CancellationTokenSource lifetime = new();
    int offset, generation;
    bool artistMode;
    bool playlistMode;
    bool recentlyAddedMode;
    string? selectedArtist;
    string playlistHeading = "Playlist";
    string albumSortBy;
    string standardAlbumSortBy;
    readonly SemaphoreSlim artworkGate = new(4);
    readonly Dictionary<string, BitmapImage> artworkCache = new(StringComparer.OrdinalIgnoreCase);
    const int PageSize = 60;

    public VisualAlbumsWindow(LibraryStore store, TrackQuery query, bool groupCompilations, Func<TrackQuery, QueueEntry, bool, Task> play, string sortBy, Action<string> saveSort, string? selectedArtist, bool artistMode, int pageOffset, Action<string?, bool, int> saveNavigation)
        : this(store, query, groupCompilations, play, sortBy, false, saveSort, _ => { }, selectedArtist, artistMode, pageOffset, saveNavigation) { }

    public VisualAlbumsWindow(LibraryStore store, TrackQuery query, bool groupCompilations, Func<TrackQuery, QueueEntry, bool, Task> play, string sortBy, bool recentlyAdded, Action<string> saveSort, Action<bool> saveRecentlyAdded, string? selectedArtist, bool artistMode, int pageOffset, Action<string?, bool, int> saveNavigation)
    {
        this.store = store; baseQuery = query; this.groupCompilations = groupCompilations; this.play = play; this.saveSort = saveSort; this.saveRecentlyAdded = saveRecentlyAdded; this.saveNavigation = saveNavigation;
        this.selectedArtist = selectedArtist; this.artistMode = artistMode; offset = Math.Max(0, pageOffset / PageSize * PageSize);
        standardAlbumSortBy = new[] { "Artist", "Album", "Tracks", "Year" }.Contains(sortBy) ? sortBy : "Artist";
        recentlyAddedMode = recentlyAdded; albumSortBy = recentlyAdded ? "RecentlyAdded" : standardAlbumSortBy;
        System.Windows.Automation.AutomationProperties.SetName(sortBox, "Sort albums");
        SetResourceReference(BackgroundProperty, "ToneFFFFFF"); SetResourceReference(ForegroundProperty, "Tone222222");
        var layout = new Grid { Margin = new Thickness(26, 24, 24, 20) };
        layout.ColumnDefinitions.Add(new ColumnDefinition()); layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); layout.ColumnDefinitions.Add(nowPlayingColumn);
        var outer = new DockPanel(); Grid.SetColumn(outer, 0); layout.Children.Add(outer);
        Grid.SetColumn(nowPlayingSplitter, 1); nowPlayingSplitter.SetResourceReference(BackgroundProperty, "ToneE3E3E3"); layout.Children.Add(nowPlayingSplitter);
        var nowPanelContent = new StackPanel { Margin = new Thickness(22) };
        var nowHeading = new TextBlock { Text = "NOW PLAYING", FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12) };
        nowHeading.SetResourceReference(ForegroundProperty, "Tone777777"); nowPanelContent.Children.Add(nowHeading);
        nowPlayingPlaceholder.SetResourceReference(ForegroundProperty, "Tone777777");
        var artGrid = new Grid { Width = 210, Height = 210 }; artGrid.Children.Add(nowPlayingPlaceholder); artGrid.Children.Add(nowPlayingArtwork);
        var artFrame = new Border { Width = 210, Height = 210, Child = artGrid, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center };
        artFrame.SetResourceReference(BackgroundProperty, "ToneE3E3E3"); nowPanelContent.Children.Add(artFrame);
        nowPlayingTitle.SetResourceReference(ForegroundProperty, "Tone222222"); nowPlayingArtist.SetResourceReference(ForegroundProperty, "Tone777777");
        System.Windows.Automation.AutomationProperties.SetName(nowPlayingPanel, "Now Playing panel");
        System.Windows.Automation.AutomationProperties.SetName(nowPlayingToggle, "Toggle Now Playing panel");
        System.Windows.Automation.AutomationProperties.SetName(nowPlayingTitle, "Now Playing track title");
        System.Windows.Automation.AutomationProperties.SetName(nowPlayingArtist, "Now Playing track artist and album");
        nowPanelContent.Children.Add(nowPlayingTitle); nowPanelContent.Children.Add(nowPlayingArtist);
        nowPlayingPanel.SetResourceReference(BorderBrushProperty, "ToneE3E3E3"); nowPlayingPanel.BorderThickness = new Thickness(1, 0, 0, 0); nowPlayingPanel.Child = nowPanelContent;
        Grid.SetColumn(nowPlayingPanel, 2); layout.Children.Add(nowPlayingPanel); Content = layout;
        nowPlayingToggle.Click += (_, _) =>
        {
            var show = nowPlayingPanel.Visibility != Visibility.Visible;
            nowPlayingPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            nowPlayingSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            nowPlayingColumn.MinWidth = show ? 225 : 0; nowPlayingColumn.MaxWidth = show ? 420 : 0;
            nowPlayingColumn.Width = show ? new GridLength(280) : new GridLength(0);
        };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); outer.Children.Add(top);
        top.Children.Add(heading);
        var viewButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(playlistButton, "Browse playlist occurrences");
        albumsButton.Click += async (_, _) => { playlistMode = false; artistMode = false; selectedArtist = null; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
        artistsButton.Click += async (_, _) => { playlistMode = false; artistMode = true; selectedArtist = null; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
        playlistButton.Click += async (_, _) => { playlistMode = true; await ShowAlbumsAsync(); };
        viewButtons.Children.Add(albumsButton); viewButtons.Children.Add(artistsButton); viewButtons.Children.Add(playlistButton); viewButtons.Children.Add(nowPlayingToggle); top.Children.Add(viewButtons);
        foreach (var (value, label) in new[] { ("Artist", "Artist"), ("Album", "Album"), ("Tracks", "Most tracks"), ("Year", "Newest year"), ("RecentlyAdded", "Recently added") })
            sortBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        sortBox.SelectedItem = sortBox.Items.OfType<ComboBoxItem>().First(x => Equals(x.Tag, albumSortBy));
        sortBox.SelectionChanged += (_, _) =>
        {
            if (sortBox.SelectedItem is not ComboBoxItem selected || selected.Tag is not string value || value == albumSortBy) return;
            albumSortBy = value; recentlyAddedMode = value == "RecentlyAdded"; this.saveRecentlyAdded(recentlyAddedMode);
            if (recentlyAddedMode) offset = 0;
            else { standardAlbumSortBy = value; this.saveSort(value); }
            if (!artistMode) _ = ShowAlbumsAsync();
        };
        viewButtons.Children.Add(new TextBlock { Text = "Sort", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        viewButtons.Children.Add(sortBox);
        var helper = new TextBlock { Text = "Browse albums and artists in your current library view", Margin = new Thickness(0, 0, 0, 14) };
        helper.SetResourceReference(ForegroundProperty, "Tone777777"); top.Children.Add(helper);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root }; outer.Children.Add(scroll);
        Loaded += async (_, _) => await ShowAlbumsAsync();
        previous.Click += async (_, _) => { offset = Math.Max(0, offset - PageSize); SaveNavigation(); await ShowAlbumsAsync(); };
        next.Click += async (_, _) => { offset += PageSize; SaveNavigation(); await ShowAlbumsAsync(); };
    }
    public void UpdateQuery(TrackQuery query, bool compilations, string currentHeading)
    {
        baseQuery = query;
        groupCompilations = compilations;
        playlistMode = query.PlaylistId.HasValue;
        playlistHeading = currentHeading;
        playlistButton.Visibility = playlistMode ? Visibility.Visible : Visibility.Collapsed;
        offset = 0;
        SaveNavigation();
        _ = ShowAlbumsAsync();
    }
    public void InvalidateArtwork(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (!string.IsNullOrWhiteSpace(path)) artworkCache.Remove(path);
        if (!playlistMode) _ = ShowAlbumsAsync();
    }
    public void SetRecentlyAdded(bool value)
    {
        if (playlistMode) return;
        recentlyAddedMode = value;
        if (value) { selectedArtist = null; artistMode = false; }
        var sort = value ? "RecentlyAdded" : standardAlbumSortBy;
        var item = sortBox.Items.OfType<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, sort));
        if (item != null && sortBox.SelectedItem != item) sortBox.SelectedItem = item;
        else { albumSortBy = sort; saveRecentlyAdded(value); offset = 0; SaveNavigation(); _ = ShowAlbumsAsync(); }
    }
    public void UpdateNowPlaying(string title, string artist, byte[]? artwork)
    {
        nowPlayingTitle.Text = title; nowPlayingArtist.Text = artist; nowPlayingArtwork.Source = null;
        nowPlayingPlaceholder.Visibility = artwork == null ? Visibility.Visible : Visibility.Collapsed;
        if (artwork == null) return;
        try
        {
            using var stream = new MemoryStream(artwork); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 420; image.StreamSource = stream; image.EndInit(); image.Freeze(); nowPlayingArtwork.Source = image;
        }
        catch { nowPlayingPlaceholder.Visibility = Visibility.Visible; }
    }
    public void Shutdown() { lifetime.Cancel(); lifetime.Dispose(); }
    void SaveNavigation() => saveNavigation(selectedArtist, artistMode, offset);
    async Task ShowAlbumsAsync()
    {
        var token = lifetime.Token; var request = ++generation;
        heading.Text = playlistMode ? playlistHeading : artistMode ? "Your artists" : selectedArtist ?? (recentlyAddedMode ? "Recently Added" : "Your albums");
        root.Children.Clear(); cards.Children.Clear(); playlistRows.Children.Clear();
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        if (playlistMode) root.Children.Add(navigation);
        if (!playlistMode && selectedArtist != null && !artistMode)
        {
            var backToArtists = new Button { Content = "← All artists", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            backToArtists.Click += async (_, _) => { selectedArtist = null; artistMode = true; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
            root.Children.Add(backToArtists);
        }
        if (previous.Parent is Panel oldNavigation) { oldNavigation.Children.Remove(previous); oldNavigation.Children.Remove(next); }
        navigation.Children.Add(previous); navigation.Children.Add(next); if (!playlistMode) root.Children.Add(navigation); root.Children.Add(status); root.Children.Add(playlistMode ? playlistRows : cards);
        status.Text = playlistMode ? "Loading playlist…" : "Loading albums…"; previous.IsEnabled = next.IsEnabled = false;
        try
        {
            var browseQuery = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(baseQuery))!;
            if (playlistMode)
            {
                browseQuery.Offset = offset; browseQuery.Limit = PageSize + 1; browseQuery.SortBy = "PlaylistOrder"; browseQuery.Desc = false; browseQuery.Sorts.Clear();
                var tracks = await Task.Run(() => store.QueryTracks(browseQuery, token), token);
                if (token.IsCancellationRequested || request != generation) return;
                previous.IsEnabled = offset > 0; next.IsEnabled = tracks.Count > PageSize;
                status.Text = tracks.Count == 0 ? "No tracks match this playlist and its current filters." : $"Playlist occurrences {offset + 1:N0}–{offset + Math.Min(PageSize, tracks.Count):N0}";
                if (tracks.Count == 0) return;
                var playAll = new Button { Content = "▶ Play playlist", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 0, 12) };
                playAll.Click += async (_, _) =>
                {
                    var first = tracks[0];
                    if (offset != 0)
                    {
                        var firstQuery = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(browseQuery))!;
                        firstQuery.Offset = 0; firstQuery.Limit = 1;
                        first = (await Task.Run(() => store.QueryTracks(firstQuery, token), token)).FirstOrDefault();
                        if (first == null) return;
                    }
                    await play(browseQuery, new QueueEntry(first.Id, first.PlaylistPosition), false);
                };
                var shuffleAll = new Button { Content = "⤨ Shuffle playlist", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 0, 12) };
                shuffleAll.Click += async (_, _) => await play(browseQuery, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), true);
                var actions = new StackPanel { Orientation = Orientation.Horizontal }; actions.Children.Add(playAll); actions.Children.Add(shuffleAll); playlistRows.Children.Add(actions);
                for (var i = 0; i < Math.Min(PageSize, tracks.Count); i++)
                {
                    var track = tracks[i];
                    var position = offset + i + 1;
                    var button = new Button { Content = $"{position:N0}.  {track.Title}   ·   {track.Artist}", HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 3), ToolTip = $"Playlist occurrence {position:N0}" };
                    System.Windows.Automation.AutomationProperties.SetName(button, $"Playlist position {position}, {track.Title}, {track.Artist}");
                    button.Click += async (_, _) => await play(browseQuery, new QueueEntry(track.Id, track.PlaylistPosition), false);
                    playlistRows.Children.Add(button);
                }
                return;
            }
            if (selectedArtist != null) { browseQuery.AlbumArtist = null; browseQuery.AlbumArtists = new() { selectedArtist }; }
            if (artistMode)
            {
                var artists = await Task.Run(() => store.QueryVisualArtists(browseQuery, offset, PageSize + 1, token), token);
                if (token.IsCancellationRequested || request != generation) return;
                var visible = artists.ToArray();
                previous.IsEnabled = offset > 0; next.IsEnabled = visible.Length > PageSize;
                status.Text = visible.Length == 0 ? "No artists match these filters." : $"Artists {offset + 1:N0}–{offset + Math.Min(PageSize, visible.Length):N0}";
                foreach (var artist in visible.Take(PageSize))
                {
                    var artistButton = new Button { Content = artist, Width = 180, Height = 80, Margin = new Thickness(0, 0, 12, 12), ToolTip = artist };
                    System.Windows.Automation.AutomationProperties.SetName(artistButton, "Browse albums by " + artist);
                    artistButton.Click += async (_, _) => { artistMode = false; selectedArtist = artist; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
                    cards.Children.Add(artistButton);
                }
                return;
            }
            var albums = await Task.Run(() => store.QueryVisualAlbums(browseQuery, offset, PageSize + 1, groupCompilations && selectedArtist == null, token, albumSortBy), token);
            if (token.IsCancellationRequested || request != generation) return;
            previous.IsEnabled = offset > 0; next.IsEnabled = albums.Count > PageSize;
            status.Text = albums.Count == 0 ? "No albums match these filters." : $"Albums {offset + 1:N0}–{offset + Math.Min(PageSize, albums.Count):N0}";
            foreach (var album in albums.Take(PageSize))
            {
                var cover = new Image { Width = 184, Height = 184, Stretch = Stretch.UniformToFill };
                var placeholder = new TextBlock { Text = "♫", FontSize = 52, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                placeholder.SetResourceReference(ForegroundProperty, "Tone777777");
                var coverContent = new Grid(); coverContent.Children.Add(placeholder); coverContent.Children.Add(cover); cover.Tag = placeholder;
                var panel = new StackPanel();
                var frame = new Border { Width = 184, Height = 184, Child = coverContent, ClipToBounds = true, CornerRadius = new CornerRadius(4) };
                frame.SetResourceReference(BackgroundProperty, "ToneE3E3E3");
                panel.Children.Add(frame);
                var title = new TextBlock { Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album, Width = 184, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 12, 0, 0) };
                title.SetResourceReference(ForegroundProperty, "Tone222222"); panel.Children.Add(title);
                var artistName = new TextBlock { Text = string.IsNullOrWhiteSpace(album.Artist) ? "Unknown artist" : album.Artist, Width = 184, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 0) };
                artistName.SetResourceReference(ForegroundProperty, "Tone777777"); panel.Children.Add(artistName);
                if (recentlyAddedMode && DateTimeOffset.TryParse(album.DateAdded, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var added))
                {
                    var addedDate = new TextBlock { Text = "Added " + added.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture), Width = 184, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) };
                    addedDate.SetResourceReference(ForegroundProperty, "Tone777777"); panel.Children.Add(addedDate);
                }
                var button = new Button { Content = panel, Width = 212, Padding = new Thickness(14), Margin = new Thickness(0, 0, 12, 14), BorderThickness = new Thickness(0), ToolTip = $"{album.TrackCount:N0} tracks" };
                button.SetResourceReference(BackgroundProperty, "ToneF5F5F5");
                System.Windows.Automation.AutomationProperties.SetName(button, $"{album.Album}, {album.Artist}, {album.TrackCount} tracks");
                button.Click += async (_, _) => await ShowAlbumAsync(album);
                cards.Children.Add(button);
                _ = LoadArtworkAsync(album.ArtworkPath, cover, request, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = "Could not load albums: " + ex.Message; }
    }
    async Task LoadArtworkAsync(string path, Image target, int request, CancellationToken token)
    {
        try
        {
            if (artworkCache.TryGetValue(path, out var cached)) { target.Source = cached; if (target.Tag is TextBlock cachedPlaceholder) cachedPlaceholder.Visibility = Visibility.Collapsed; return; }
            await artworkGate.WaitAsync(token);
            BitmapImage? bitmap;
            try { bitmap = await Task.Run(() => {
                token.ThrowIfCancellationRequested(); var bytes = AudioTagWriter.ReadArtwork(path); if (bytes == null) return null;
                using var stream = new MemoryStream(bytes); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 288; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
            }, token); } finally { artworkGate.Release(); }
            if (!token.IsCancellationRequested && request == generation && bitmap != null)
            {
                if (artworkCache.Count >= 240) artworkCache.Clear();
                artworkCache[path] = bitmap;
                target.Source = bitmap; if (target.Tag is TextBlock placeholder) placeholder.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception) { /* Missing or unreadable artwork keeps its placeholder. */ }
    }
    async Task ShowAlbumAsync(LibraryStore.VisualAlbum album)
    {
        var token = lifetime.Token; var request = ++generation;
        heading.Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album;
        root.Children.Clear();
        var back = new Button { Content = selectedArtist == null ? "← All albums" : "← " + selectedArtist, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 6, 12, 6) };
        back.Click += async (_, _) => await ShowAlbumsAsync(); root.Children.Add(back);
        var albumHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 16) };
        var albumCover = new Image { Width = 160, Height = 160, Stretch = Stretch.UniformToFill };
        var albumPlaceholder = new TextBlock { Text = "♫", FontSize = 48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        albumPlaceholder.SetResourceReference(ForegroundProperty, "Tone777777");
        var albumCoverContent = new Grid(); albumCoverContent.Children.Add(albumPlaceholder); albumCoverContent.Children.Add(albumCover); albumCover.Tag = albumPlaceholder;
        var coverFrame = new Border { Width = 160, Height = 160, Child = albumCoverContent, ClipToBounds = true };
        coverFrame.SetResourceReference(BackgroundProperty, "ToneE3E3E3"); albumHeader.Children.Add(coverFrame);
        var albumInfo = new StackPanel { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var albumTitle = new TextBlock { Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        albumTitle.SetResourceReference(ForegroundProperty, "Tone222222"); albumInfo.Children.Add(albumTitle);
        var albumMetadata = new TextBlock { Text = $"{(string.IsNullOrWhiteSpace(album.Artist) ? "Unknown artist" : album.Artist)} · {album.TrackCount:N0} tracks", FontSize = 15, Margin = new Thickness(0, 8, 0, 0) };
        albumMetadata.SetResourceReference(ForegroundProperty, "Tone777777"); albumInfo.Children.Add(albumMetadata);
        albumHeader.Children.Add(albumInfo); root.Children.Add(albumHeader);
        _ = LoadArtworkAsync(album.ArtworkPath, albumCover, request, token);
        var message = new TextBlock { Text = "Loading tracks…" }; message.SetResourceReference(ForegroundProperty, "Tone777777"); root.Children.Add(message);
        try
        {
            var query = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(baseQuery))!;
            if (selectedArtist != null) { query.AlbumArtist = null; query.AlbumArtists = new() { selectedArtist }; }
            query.Album = album.Album;
            if (groupCompilations && selectedArtist == null && album.Compilation) query.CompilationStates = new() { 1 };
            else { query.AlbumArtist = null; query.AlbumArtists = new() { album.Artist }; if (groupCompilations && selectedArtist == null) query.CompilationStates = new() { 0 }; }
            query.Offset = 0; query.Limit = 1000000; query.SortBy = "DiscNumber"; query.Desc = false; query.Sorts = new() { new("DiscNumber"), new("TrackNumber"), new("Title") };
            var tracks = await Task.Run(() => store.QueryTracks(query, token), token);
            if (token.IsCancellationRequested || request != generation) return;
            root.Children.Remove(message);
            if (tracks.Count == 0) { var empty = new TextBlock { Text = "No matching tracks." }; empty.SetResourceReference(ForegroundProperty, "Tone777777"); root.Children.Add(empty); return; }
            var playAll = new Button { Content = "▶ Play album", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 0, 12) };
            playAll.SetResourceReference(BackgroundProperty, "Accent");
            playAll.Foreground = new SolidColorBrush(Color.FromRgb(18, 18, 18));
            playAll.Click += async (_, _) => await play(query, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), false);
            var shuffleAlbum = new Button { Content = "⤨ Shuffle album", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 0, 12) };
            shuffleAlbum.Click += async (_, _) => await play(query, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), true);
            var albumActions = new StackPanel { Orientation = Orientation.Horizontal };
            albumActions.Children.Add(playAll); albumActions.Children.Add(shuffleAlbum); root.Children.Add(albumActions);
            foreach (var track in tracks)
            {
                var button = new Button { Content = $"{(track.TrackNumber > 0 ? track.TrackNumber.ToString() : "–")}    {track.Title}   ·   {track.Artist}", HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 2) };
                button.Click += async (_, _) => await play(query, new QueueEntry(track.Id, track.PlaylistPosition), false); root.Children.Add(button);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) message.Text = "Could not load tracks: " + ex.Message; }
    }
}
