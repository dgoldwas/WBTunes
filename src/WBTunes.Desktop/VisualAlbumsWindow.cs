using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

// The gallery holds a snapshot of the filters active when it was opened.
internal sealed partial class VisualAlbumsWindow : UserControl
{
    /// <summary>Carries out the context menus' commands; without it the menus offer only playing.</summary>
    public IAlbumActions? Actions { get; set; }
    // The album page's song list while it is showing, for Get Info from the keyboard.
    ListBox? shownTrackList;
    IReadOnlyList<Track> shownTracks = Array.Empty<Track>();
    /// <summary>What an album list for the query depends on, so the list is read again only once that changes; null when it can't be told and each page reads it.</summary>
    public Func<TrackQuery, string?>? ListVersion { get; set; }
    // The albums of the last few lists shown, so paging and switching between Albums and Recently Added don't group the library again.
    readonly List<(string Key, LibraryStore.VisualAlbumGroups Groups)> albumGroups = new();
    readonly List<(string Key, IReadOnlyList<LibraryStore.VisualAlbum> Albums)> albumLists = new();
    CancellationTokenSource? albumRequest;
    /// <summary>What the window shows of its place in the list, for the page controls in the main window's footer.</summary>
    public string PageLabel { get; private set; } = "";
    public bool CanPreviousPage => canPrevious;
    public bool CanNextPage => canNext;
    public event Action? PagingChanged;
    void SetPaging(string label, bool hasPrevious, bool hasNext)
    {
        PageLabel = label; canPrevious = hasPrevious; canNext = hasNext; PagingChanged?.Invoke();
    }
    public async void PreviousPage() { if (!canPrevious) return; offset = Math.Max(0, offset - PageSize); SaveNavigation(); await ShowAlbumsAsync(paging: true); }
    public async void NextPage() { if (!canNext) return; offset += PageSize; SaveNavigation(); await ShowAlbumsAsync(paging: true); }
    readonly LibraryStore store;
    TrackQuery baseQuery;
    bool groupCompilations;
    readonly Func<TrackQuery, QueueEntry, bool, Task> play;
    readonly ScrollViewer scroll;
    SpectrumView? spectrum;
    bool spectrumMode;
    public bool ShowingSpectrum => spectrumMode && !playlistMode && !recentlyAddedMode && !artistMode;

    public void EnableSpectrum(SpectrumCache cache, Func<bool> playing)
    {
        spectrum = new SpectrumView(cache, ConfigureAlbum, async album =>
        {
            var tracks = await AlbumTracksAsync(album);
            if (tracks.Count > 0) await play(CardQuery(album), new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), false);
        }, playing) { Visibility = Visibility.Collapsed };
        spectrum.Reload += async () => await ShowAlbumsAsync();
        ((Grid)Content).Children.Add(spectrum);
    }

    public void SelectSpectrum(bool enabled)
    {
        spectrumMode = enabled;
        if (enabled)
        {
            artistMode = false;
            selectedArtist = null;
            if (recentlyAddedMode) SetRecentlyAdded(false);
        }
    }

    public void PauseSpectrum()
    {
        if (ShowingSpectrum) albumRequest?.Cancel();
        spectrum?.Stop();
    }

    void ShowWall(bool show)
    {
        spectrum?.Stop();
        if (spectrum != null) spectrum.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        scroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        sortBox.Visibility = ShowingSpectrum ? Visibility.Collapsed : Visibility.Visible;
    }

    readonly StackPanel root = new();
    readonly WrapPanel cards = new();
    readonly Button albumBack = new()
    {
        Content = "← Back", Visibility = Visibility.Collapsed, Height = 32,
        Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 12, 0)
    };
    double galleryScrollOffset;
    readonly TextBlock heading = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock status = new() { Margin = new Thickness(0, 8, 0, 12), FontSize = 12 };
    /// <summary>The gallery's heading and its Sort and Show choices, which the main window shows in its own header.</summary>
    public FrameworkElement HeaderBar { get; }
    readonly StackPanel playlistRows = new();
    bool canPrevious, canNext;
    readonly ComboBox sortBox = new() { Margin = new Thickness(12, 0, 0, 0), Height = 32, Tag = "Sort" };
    readonly ComboBox rangeBox = new() { Margin = new Thickness(4, 0, 0, 0), Height = 32, Tag = "Show" };
    readonly FrameworkElement rangeLabel = new Border();
    readonly StackPanel sections = new();
    string recentlyAddedRange;
    readonly Action<string> saveRecentlyAddedRange;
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
    readonly Dictionary<Image, string> visibleArtwork = new();
    const int PageSize = 60;
    static readonly Geometry CoverClip = CreateCoverClip(184);
    static Geometry CreateCoverClip(double size) { var clip = new RectangleGeometry(new Rect(0, 0, size, size), 8, 8); clip.Freeze(); return clip; }

    public VisualAlbumsWindow(LibraryStore store, TrackQuery query, bool groupCompilations, Func<TrackQuery, QueueEntry, bool, Task> play, string sortBy, Action<string> saveSort, string? selectedArtist, bool artistMode, int pageOffset, Action<string?, bool, int> saveNavigation)
        : this(store, query, groupCompilations, play, sortBy, false, saveSort, _ => { }, selectedArtist, artistMode, pageOffset, saveNavigation) { }

    public VisualAlbumsWindow(LibraryStore store, TrackQuery query, bool groupCompilations, Func<TrackQuery, QueueEntry, bool, Task> play, string sortBy, bool recentlyAdded, Action<string> saveSort, Action<bool> saveRecentlyAdded, string? selectedArtist, bool artistMode, int pageOffset, Action<string?, bool, int> saveNavigation, string? recentlyAddedRange = null, Action<string>? saveRecentlyAddedRange = null)
    {
        this.recentlyAddedRange = RecentlyAdded.Normalize(recentlyAddedRange); this.saveRecentlyAddedRange = saveRecentlyAddedRange ?? (_ => { });
        this.store = store; baseQuery = query; this.groupCompilations = groupCompilations; this.play = play; this.saveSort = saveSort; this.saveRecentlyAdded = saveRecentlyAdded; this.saveNavigation = saveNavigation;
        this.selectedArtist = null; this.artistMode = false; offset = Math.Max(0, pageOffset / PageSize * PageSize);
        standardAlbumSortBy = new[] { "Artist", "Album", "Tracks", "Year" }.Contains(sortBy) ? sortBy : "Artist";
        recentlyAddedMode = recentlyAdded; albumSortBy = recentlyAdded ? "RecentlyAdded" : standardAlbumSortBy;
        System.Windows.Automation.AutomationProperties.SetName(sortBox, "Sort albums");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        var layout = new Grid { Margin = new Thickness(16, 4, 8, 0) };
        var outer = new DockPanel(); layout.Children.Add(outer); Content = layout;
        sortBox.SetResourceReference(StyleProperty, "QuietComboBox"); rangeBox.SetResourceReference(StyleProperty, "QuietComboBox");
        var viewButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var headerBar = new DockPanel { LastChildFill = true };
        System.Windows.Automation.AutomationProperties.SetName(albumBack, "Back");
        albumBack.Click += async (_, _) => await ShowAlbumsAsync();
        DockPanel.SetDock(albumBack, Dock.Left);
        headerBar.Children.Add(albumBack);
        InitializeSelection(viewButtons);
        DockPanel.SetDock(viewButtons, Dock.Right); headerBar.Children.Add(viewButtons); headerBar.Children.Add(heading);
        HeaderBar = headerBar;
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
        viewButtons.Children.Add(sortBox);
        System.Windows.Automation.AutomationProperties.SetName(rangeBox, "How far back Recently Added reaches");
        foreach (var (value, label) in RecentlyAdded.Ranges)
            rangeBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        rangeBox.SelectedItem = rangeBox.Items.OfType<ComboBoxItem>().First(x => Equals(x.Tag, this.recentlyAddedRange));
        rangeBox.SelectionChanged += (_, _) =>
        {
            if (rangeBox.SelectedItem is not ComboBoxItem selected || selected.Tag is not string value || value == this.recentlyAddedRange) return;
            this.recentlyAddedRange = value; this.saveRecentlyAddedRange(value); offset = 0; SaveNavigation();
            _ = ShowAlbumsAsync();
        };
        viewButtons.Children.Add(rangeBox);
        status.SetResourceReference(ForegroundProperty, "TextMuted");
        scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root, Padding = new Thickness(0, 0, 8, 12) }; outer.Children.Add(scroll);
        Loaded += async (_, _) => await ShowAlbumsAsync();
    }
    public void UpdateQuery(TrackQuery query, bool compilations, string currentHeading)
    {
        // A refresh after an edit or a removal reloads the same view, and keeps its page rather than going back to the first.
        var same = compilations == groupCompilations && currentHeading == playlistHeading && query.PlaylistId.HasValue == playlistMode
            && System.Text.Json.JsonSerializer.Serialize(query) == System.Text.Json.JsonSerializer.Serialize(baseQuery);
        var keptOffset = offset;
        baseQuery = query;
        groupCompilations = compilations;
        playlistMode = query.PlaylistId.HasValue;
        playlistHeading = currentHeading;
        offset = same ? keptOffset : 0;
        SaveNavigation();
        _ = ShowAlbumsAsync();
    }
    public void InvalidateArtwork(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (!string.IsNullOrWhiteSpace(path)) artworkCache.Remove(path);
        if (!playlistMode && IsVisible) _ = ShowAlbumsAsync();
    }
    public void SetRecentlyAdded(bool value)
    {
        if (playlistMode) return;
        if (value) spectrumMode = false;
        recentlyAddedMode = value;
        if (value) { selectedArtist = null; artistMode = false; }
        var sort = value ? "RecentlyAdded" : standardAlbumSortBy;
        var item = sortBox.Items.OfType<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, sort));
        if (item != null && sortBox.SelectedItem != item) sortBox.SelectedItem = item;
        else { albumSortBy = sort; saveRecentlyAdded(value); offset = 0; SaveNavigation(); _ = ShowAlbumsAsync(); }
    }
    internal void ReleaseCaches()
    {
        ResetAlbumSelection();
        albumRequest?.Cancel();
        spectrum?.Stop();
        generation++;
        albumLists.Clear(); albumGroups.Clear(); artworkCache.Clear();
        visibleArtwork.Clear(); root.Children.Clear(); cards.Children.Clear(); sections.Children.Clear(); playlistRows.Children.Clear();
        shownTrackList = null; shownTracks = Array.Empty<Track>();
    }
    public void Shutdown() { spectrum?.Stop(); lifetime.Cancel(); albumRequest?.Dispose(); lifetime.Dispose(); }
    void SaveNavigation() => saveNavigation(selectedArtist, artistMode, offset);
    async Task ShowAlbumsAsync(bool paging = false)
    {
        if (!paging) ResetAlbumSelection();
        pageButtons.Clear();
        selectAlbums.Visibility = playlistMode || artistMode ? Visibility.Collapsed : Visibility.Visible;
        var returning = albumBack.Visibility == Visibility.Visible;
        albumBack.Visibility = Visibility.Collapsed;
        albumRequest?.Cancel();
        albumRequest?.Dispose();
        albumRequest = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = albumRequest.Token; var request = ++generation;
        ShowWall(false);
        heading.Text = ShowingSpectrum ? "Spectrum" : playlistMode ? playlistHeading : artistMode ? "Your artists" : selectedArtist ?? (recentlyAddedMode ? "Recently Added" : "Your albums");
        visibleArtwork.Clear(); root.Children.Clear(); cards.Children.Clear(); sections.Children.Clear(); playlistRows.Children.Clear();
        shownTrackList = null; shownTracks = Array.Empty<Track>();
        var grouped = recentlyAddedMode && !artistMode && !playlistMode;
        rangeLabel.Visibility = rangeBox.Visibility = grouped ? Visibility.Visible : Visibility.Collapsed;
        if (!playlistMode && selectedArtist != null && !artistMode)
        {
            var backToArtists = new Button { Content = "← All artists", Margin = new Thickness(0, 4, 8, 8), HorizontalAlignment = HorizontalAlignment.Left }; backToArtists.SetResourceReference(StyleProperty, "GhostButton");
            backToArtists.Click += async (_, _) => { selectedArtist = null; artistMode = true; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
            root.Children.Add(backToArtists);
        }
        root.Children.Add(status); root.Children.Add(playlistMode ? playlistRows : grouped ? sections : cards);
        status.Text = playlistMode ? "Loading playlist…" : "Loading albums…"; SetPaging("", false, false);
        try
        {
            var browseQuery = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(baseQuery))!;
            if (playlistMode)
            {
                browseQuery.Offset = offset; browseQuery.Limit = PageSize + 1; browseQuery.SortBy = "PlaylistOrder"; browseQuery.Desc = false; browseQuery.Sorts.Clear();
                var tracks = await Task.Run(() => store.QueryTracks(browseQuery, token), token);
                if (token.IsCancellationRequested || request != generation) return;
                status.Text = tracks.Count == 0 ? "No tracks match this playlist and its current filters." : "";
                SetPaging(tracks.Count == 0 ? "" : $"{offset + 1:N0}–{offset + Math.Min(PageSize, tracks.Count):N0}", offset > 0, tracks.Count > PageSize);
                if (tracks.Count == 0) return;
                var playAll = new Button { Content = "Play", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 12) }; playAll.SetResourceReference(StyleProperty, "PrimaryButton");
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
                var shuffleAll = new Button { Content = "Shuffle", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
                shuffleAll.Click += async (_, _) => await play(browseQuery, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), true);
                var actions = new StackPanel { Orientation = Orientation.Horizontal }; actions.Children.Add(playAll); actions.Children.Add(shuffleAll); playlistRows.Children.Add(actions);
                for (var i = 0; i < Math.Min(PageSize, tracks.Count); i++)
                {
                    var track = tracks[i];
                    var position = offset + i + 1;
                    var button = new Button { Content = new TextBlock { Text = $"{position:N0}.  {track.Title}   ·   {track.Artist}" }, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 3), ToolTip = $"Playlist occurrence {position:N0}" };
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
                status.Text = visible.Length == 0 ? "No artists match these filters." : "";
                SetPaging(visible.Length == 0 ? "" : $"{offset + 1:N0}–{offset + Math.Min(PageSize, visible.Length):N0} artists", offset > 0, visible.Length > PageSize);
                foreach (var artist in visible.Take(PageSize))
                {
                    var artistButton = new Button { Content = new TextBlock { Text = artist, TextTrimming = TextTrimming.CharacterEllipsis }, Width = 180, Height = 80, Margin = new Thickness(0, 0, 12, 12), ToolTip = artist };
                    System.Windows.Automation.AutomationProperties.SetName(artistButton, "Browse albums by " + artist);
                    artistButton.Click += async (_, _) => { artistMode = false; selectedArtist = artist; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
                    cards.Children.Add(artistButton);
                }
                return;
            }
            var today = DateTime.Today;
            var addedSince = grouped ? RecentlyAdded.AddedSince(recentlyAddedRange, today) : null;
            var groupAlbums = groupCompilations && selectedArtist == null;
            var version = ListVersion?.Invoke(browseQuery);
            var groupKey = version == null ? null : string.Join("\n", version, System.Text.Json.JsonSerializer.Serialize(browseQuery), groupAlbums);
            var sort = albumSortBy;
            var key = groupKey == null ? null : string.Join("\n", groupKey, sort, addedSince);
            var kept = key == null ? -1 : albumLists.FindIndex(list => list.Key == key);
            IReadOnlyList<LibraryStore.VisualAlbum> all;
            if (kept >= 0) { all = albumLists[kept].Albums; albumLists.RemoveAt(kept); }
            else
            {
                var cached = albumGroups.FindIndex(entry => entry.Key == groupKey);
                var groups = cached >= 0 ? albumGroups[cached].Groups :
                    await Task.Run(() => store.GroupVisualAlbums(browseQuery, groupAlbums, token), token);
                if (token.IsCancellationRequested || request != generation) return;
                if (groupKey != null)
                {
                    if (cached >= 0) albumGroups.RemoveAt(cached);
                    albumGroups.Insert(0, (groupKey, groups));
                    if (albumGroups.Count > 2) albumGroups.RemoveAt(2);
                }
                all = await Task.Run(() => groups.Order(sort, addedSince, cancellationToken: token), token);
                if (token.IsCancellationRequested || request != generation) return;
            }
            if (key != null) { albumLists.Insert(0, (key, all)); if (albumLists.Count > 4) albumLists.RemoveAt(4); }
            if (ShowingSpectrum && spectrum != null)
            {
                ShowWall(true);
                SetPaging($"{all.Count:N0} albums", false, false);
                await spectrum.ShowAsync(all, token);
                return;
            }
            galleryOrder = all;
            if (offset > 0 && offset >= all.Count) { offset = Math.Max(0, (all.Count - 1) / PageSize * PageSize); SaveNavigation(); }
            var albums = all.Skip(offset).Take(PageSize + 1).ToList(); var albumTotal = all.Count;
            status.Text = albums.Count == 0 ? (addedSince != null ? "No albums were added in this period." : "No albums match these filters.") : "";
            SetPaging(albums.Count == 0 ? "" : $"{offset + 1:N0}–{offset + Math.Min(PageSize, albums.Count):N0} of {albumTotal:N0} albums", offset > 0, albums.Count > PageSize);
            Panel target = cards;
            string? currentSection = null;
            foreach (var album in albums.Take(PageSize))
            {
                if (grouped)
                {
                    var section = RecentlyAdded.Section(album.DateAdded, today);
                    if (section != currentSection)
                    {
                        currentSection = section;
                        var header = new TextBlock { Text = section, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, sections.Children.Count == 0 ? 4 : 18, 0, 8) };
                        header.SetResourceReference(ForegroundProperty, "TextPrimary");
                        System.Windows.Automation.AutomationProperties.SetHeadingLevel(header, System.Windows.Automation.AutomationHeadingLevel.Level2);
                        sections.Children.Add(header);
                        target = new WrapPanel(); sections.Children.Add(target);
                    }
                }
                var cover = new Image { Width = 184, Height = 184, Stretch = Stretch.UniformToFill };
                var placeholder = new TextBlock { Text = "♫", FontSize = 52, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                placeholder.SetResourceReference(ForegroundProperty, "TextMuted");
                var coverContent = new Grid(); coverContent.Children.Add(placeholder); coverContent.Children.Add(cover); cover.Tag = placeholder;
                var panel = new StackPanel();
                // One static rounded clip per cover; nothing on the card redraws until it is hovered.
                var frame = new Border { Width = 184, Height = 184, Child = coverContent, CornerRadius = new CornerRadius(8), Clip = CoverClip };
                frame.SetResourceReference(BackgroundProperty, "TrackBackground");
                panel.Children.Add(frame);
                var title = new TextBlock { Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album, Width = 184, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 9, 0, 0) };
                title.SetResourceReference(ForegroundProperty, "TextPrimary"); panel.Children.Add(title);
                var artistName = new TextBlock { Text = string.IsNullOrWhiteSpace(album.Artist) ? "Unknown artist" : album.Artist, Width = 184, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
                artistName.SetResourceReference(ForegroundProperty, "TextSecondary"); panel.Children.Add(artistName);
                var tip = $"{album.TrackCount:N0} tracks";
                if (recentlyAddedMode && DateTimeOffset.TryParse(album.DateAdded, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var added))
                    tip += " · Added " + added.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
                var button = new Button { Content = panel, Width = 200, Padding = new Thickness(8), Margin = new Thickness(0, 0, 8, 10), ToolTip = tip };
                button.SetResourceReference(StyleProperty, "DiscoverCard");
                System.Windows.Automation.AutomationProperties.SetName(button, $"{album.Album}, {album.Artist}, {album.TrackCount} tracks");
                ConfigureAlbum(button, album);
                pageButtons.Add(button);
                target.Children.Add(button);
                _ = LoadArtworkAsync(album.ArtworkPath, cover, request, token);
            }
            if (returning) scroll.ScrollToVerticalOffset(galleryScrollOffset);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = "Could not load albums: " + ex.Message; }
    }
    void ConfigureAlbum(Button button, LibraryStore.VisualAlbum album)
    {
        button.Click += async (_, _) =>
        {
            if (!SelectAlbum(album, Keyboard.Modifiers)) await ShowAlbumAsync(album);
        };
        button.Tag = album;
        ConfigureSelectionMenu(button, album);
        button.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control || Actions == null) return;
            e.Handled = true; Actions.Copy(await AlbumTracksAsync(album));
        };
        AttachDrag(button, () => DragAlbums(button, album));
    }
    async Task LoadArtworkAsync(string path, Image target, int request, CancellationToken token)
    {
        try
        {
            visibleArtwork[target] = path;
            var pixels = ArtworkPixels(target);
            if (artworkCache.TryGetValue(path, out var cached) && cached.DecodePixelWidth >= pixels) { target.Source = cached; if (target.Tag is TextBlock cachedPlaceholder) cachedPlaceholder.Visibility = Visibility.Collapsed; return; }
            await artworkGate.WaitAsync(token);
            BitmapImage? bitmap;
            try { bitmap = await Task.Run(() => {
                token.ThrowIfCancellationRequested(); var bytes = AudioTagWriter.ReadArtwork(path); if (bytes == null) return null;
                return AlbumArtLoader.DecodeImage(bytes, pixels);
            }, token); } finally { artworkGate.Release(); }
            if (!token.IsCancellationRequested && request == generation && bitmap != null && pixels == ArtworkPixels(target))
            {
                if (artworkCache.Count >= 240) artworkCache.Clear();
                artworkCache[path] = bitmap;
                target.Source = bitmap; if (target.Tag is TextBlock placeholder) placeholder.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception) { /* Missing or unreadable artwork keeps its placeholder. */ }
    }
    static int ArtworkPixels(Image target) => ArtworkPixelWidth(target.Width, VisualTreeHelper.GetDpi(target).DpiScaleX);
    internal static int ArtworkPixelWidth(double width, double scale) => Math.Clamp((int)Math.Ceiling(Math.Max(160, width) * scale / 64) * 64, 192, 768);
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!IsLoaded || lifetime.IsCancellationRequested) return;
        foreach (var entry in visibleArtwork.ToArray()) _ = LoadArtworkAsync(entry.Value, entry.Key, generation, lifetime.Token);
    }
    /// <summary>The songs of one album in playing order, within whatever <paramref name="baseQuery"/> already narrows to.</summary>
    internal static TrackQuery AlbumQuery(TrackQuery baseQuery, string album, string owner, bool compilation, string? selectedArtist, bool groupCompilations)
    {
        var query = System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(System.Text.Json.JsonSerializer.Serialize(baseQuery))!;
        if (selectedArtist != null) { query.AlbumArtist = null; query.AlbumArtists = new() { selectedArtist }; }
        query.Album = album;
        if (groupCompilations && selectedArtist == null && compilation) query.CompilationStates = new() { 1 };
        else { query.AlbumArtist = null; query.AlbumArtists = new() { owner }; if (groupCompilations && selectedArtist == null) query.CompilationStates = new() { 0 }; }
        query.Offset = 0; query.Limit = 1000000; query.SortBy = "DiscNumber"; query.Desc = false; query.Sorts = new() { new("DiscNumber"), new("TrackNumber"), new("Title") };
        return query;
    }
    /// <summary>Starts <paramref name="begin"/> once the pressed mouse has travelled far enough to be a drag rather than a click.</summary>
    internal static void AttachDrag(UIElement source, Action begin)
    {
        Point? start = null;
        source.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(source);
        source.PreviewMouseLeftButtonUp += (_, _) => start = null;
        source.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(source);
            if (Math.Abs(now.X - from.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - from.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null; begin();
        };
    }
    /// <summary>Drags an album's songs to a playlist or a folder in Explorer, the same payload a drag from the song list carries.</summary>
    internal static void BeginAlbumDrag(LibraryStore store, FrameworkElement source, TrackQuery albumQuery, string heading, string detail)
    {
        var tracks = store.QueryTracks(albumQuery);
        if (tracks.Count > 0) BeginTrackDrag(source, tracks, tracks.Count == 1 ? "1 track" : $"{tracks.Count:N0} tracks", $"{heading} · {detail}");
    }
    internal static void BeginTrackDrag(FrameworkElement source, IReadOnlyList<Track> tracks, string heading, string detail)
    {
        if (Window.GetWindow(source) is not { } owner) return;
        var data = new DataObject(); data.SetData("WBTunesTracks", tracks.Select(track => track.Id).ToArray());
        using var preview = new TrackDragPreview(owner, heading, detail);
        DragDrop.DoDragDrop(source, TrackFileDrag.Create(data, () => tracks.Select(track => track.Location)), DragDropEffects.Copy);
    }
    /// <summary>Lets the selected songs of an album be dragged to a playlist or a folder in Explorer. Pressing one of several selected songs waits for the release, so the drag keeps the whole selection.</summary>
    static void TrackListDrag(ListBox list)
    {
        ListBoxItem? pressed = null; Point start = default; bool deferred = false;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = null; deferred = false;
            if (ItemAt(e.OriginalSource) is not { IsSelected: true } item) return;
            pressed = item; start = e.GetPosition(list);
            deferred = list.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1;
            if (deferred) { e.Handled = true; list.Focus(); }
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (deferred && pressed != null && ReferenceEquals(pressed, ItemAt(e.OriginalSource))) { list.SelectedItems.Clear(); pressed.IsSelected = true; }
            pressed = null; deferred = false;
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(list);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressed = null; deferred = false;
            var tracks = list.Items.OfType<ListBoxItem>().Where(item => item.IsSelected).Select(item => (Track)item.Tag).ToArray();
            if (tracks.Length == 0) return;
            BeginTrackDrag(list, tracks, tracks.Length == 1 ? "1 track" : $"{tracks.Length:N0} tracks", tracks[0].Title + (tracks.Length > 1 ? "  + more" : ""));
        };
        static ListBoxItem? ItemAt(object? source)
        {
            for (var node = source as DependencyObject; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
                if (node is ListBoxItem item) return item;
            return null;
        }
    }
    static string AlbumName(LibraryStore.VisualAlbum album) => string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album;
    TrackQuery CardQuery(LibraryStore.VisualAlbum album) => AlbumQuery(baseQuery, album.Album, album.Artist, album.Compilation, selectedArtist, groupCompilations);
    /// <summary>The album's songs within the gallery's filters: the same ones Play and a drag take.</summary>
    Task<IReadOnlyList<Track>> AlbumTracksAsync(LibraryStore.VisualAlbum album)
    {
        var query = CardQuery(album); var token = lifetime.Token;
        return Task.Run(() => store.QueryTracks(query, token), token);
    }
    /// <summary>Whether albums, or songs on the album page, are selected. A card that only has the focus doesn't count.</summary>
    public bool HasSelection => selectedAlbums.Count > 0 || !selecting && shownTrackList is { SelectedItems.Count: > 0 };
    /// <summary>The songs Get Info edits from the keyboard: the album page's selected songs (all of them when none is selected), or the focused album card.</summary>
    public async Task<IReadOnlyList<Track>?> FocusedTracksAsync()
    {
        if (selectedAlbums.Count > 0) return await SelectedAlbumTracksAsync();
        if (selecting) return null;
        if (shownTrackList != null)
            return shownTrackList.SelectedItems.Count > 0 ? shownTrackList.Items.OfType<ListBoxItem>().Where(item => item.IsSelected).Select(item => (Track)item.Tag).ToArray() : shownTracks;
        // Opening the main menu takes keyboard focus but leaves logical focus on the card.
        var focused = Keyboard.FocusedElement is MenuItem && Window.GetWindow(this) is { } owner
            ? FocusManager.GetFocusedElement(owner) : Keyboard.FocusedElement;
        if (focused is Button { Tag: LibraryStore.VisualAlbum album } button && IsAncestorOf(button)) return await AlbumTracksAsync(album);
        return null;
    }
    /// <summary>The menu of an album card, and of the cover on the album's own page.</summary>
    ContextMenu AlbumMenu(LibraryStore.VisualAlbum album, bool onAlbumPage = false)
    {
        var menu = new ContextMenu();
        FillMenu(menu, () => AlbumTracksAsync(album), async (tracks, shuffle) => { if (tracks.Count > 0) await play(CardQuery(album), new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), shuffle); }, AlbumName(album), album, onAlbumPage);
        return menu;
    }
    /// <summary>Fills a context menu whose commands act on the songs <paramref name="tracks"/> reads once one is chosen. With an <paramref name="album"/> it also offers Shuffle and ways to find the album elsewhere.</summary>
    void FillMenu(ContextMenu menu, Func<Task<IReadOnlyList<Track>>> tracks, Func<IReadOnlyList<Track>, bool, Task> playTracks, string? albumName, LibraryStore.VisualAlbum? album, bool onAlbumPage = false, bool multipleAlbums = false)
    {
        // Headers are plain text, so an underscore in a name isn't taken as an access key.
        static object Plain(string text) => new TextBlock { Text = text };
        MenuItem Command(string header, Func<IReadOnlyList<Track>, Task> act, string? gesture = null, bool needsActions = true)
        {
            var item = new MenuItem { Header = Plain(header), InputGestureText = gesture ?? "" };
            item.Click += async (_, _) =>
            {
                try { var songs = await tracks(); if (songs.Count > 0) await act(songs); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            if (needsActions) menu.Opened += (_, _) => item.IsEnabled = Actions != null;
            return item;
        }
        menu.Items.Add(Command("Play", songs => playTracks(songs, false), needsActions: multipleAlbums));
        if (album != null || multipleAlbums) menu.Items.Add(Command("Shuffle", songs => playTracks(songs, true), needsActions: multipleAlbums));
        menu.Items.Add(Command("Play next", songs => Actions!.EnqueueAsync(songs, next: true)));
        menu.Items.Add(Command("Add to queue", songs => Actions!.EnqueueAsync(songs, next: false)));
        menu.Items.Add(new Separator());
        // The playlists are listed as the submenu opens, so ones made since the menu was built are there.
        var addTo = new MenuItem { Header = "Add to playlist" };
        addTo.Items.Add(new MenuItem { Header = "Loading…", IsEnabled = false });
        addTo.SubmenuOpened += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, addTo)) return;
            addTo.Items.Clear();
            addTo.Items.Add(Command("New playlist…", songs => Actions!.AddToPlaylistAsync(songs, null)));
            var targets = Actions?.PlaylistTargets ?? Array.Empty<Playlist>();
            if (targets.Count > 0) addTo.Items.Add(new Separator());
            foreach (var target in targets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
                addTo.Items.Add(Command(target.Name, songs => Actions!.AddToPlaylistAsync(songs, target)));
        };
        menu.Opened += (_, _) => addTo.IsEnabled = Actions != null;
        menu.Items.Add(addTo);
        menu.Items.Add(Command("Copy", songs => { Actions!.Copy(songs); return Task.CompletedTask; }, "Ctrl+C"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Command("Get info…", songs => Actions!.GetInfoAsync(songs, artwork: false), "Ctrl+I"));
        menu.Items.Add(Command("Edit artwork…", songs => Actions!.GetInfoAsync(songs, artwork: true)));
        menu.Items.Add(Command("Find Missing Artwork…", songs => Actions!.FindMissingArtworkAsync(songs)));
        menu.Items.Add(Command("Find and replace…", songs => Actions!.FindReplaceAsync(songs), "Ctrl+H"));
        if (album != null)
        {
            var inSongs = new MenuItem { Header = "Show in Songs" };
            inSongs.Click += async (_, _) => { if (Actions != null) await Actions.ShowAlbumInSongsAsync(album.Album, album.Artist, album.Compilation); };
            menu.Opened += (_, _) => inSongs.IsEnabled = Actions != null;
            menu.Items.Add(inSongs);
            // A grouped compilation belongs to no one artist, and an artist's page needs no link to itself.
            if (!onAlbumPage && selectedArtist == null && !string.IsNullOrWhiteSpace(album.Artist) && !(album.Compilation && groupCompilations))
            {
                var byArtist = new MenuItem { Header = Plain($"Show albums by {album.Artist}") };
                byArtist.Click += async (_, _) => { spectrumMode = false; artistMode = false; selectedArtist = album.Artist; offset = 0; SaveNavigation(); await ShowAlbumsAsync(); };
                menu.Items.Add(byArtist);
            }
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Command("Show in Explorer", songs => { Actions!.Reveal(songs); return Task.CompletedTask; }));
        // For songs; an album is a folder, which Show in Explorer opens.
        if (album == null && !multipleAlbums) menu.Items.Add(Command("Copy as Path", songs => { Actions!.CopyPaths(songs); return Task.CompletedTask; }));
        menu.Items.Add(Command("Clean Up Album Folders…", songs => Actions!.CleanUpFoldersAsync(songs)));
        menu.Items.Add(Command("Share…", songs => Actions!.ShareAsync(songs)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Command("Remove from library…", songs => Actions!.RemoveAsync(songs, albumName)));
    }
    static ListBoxItem AlbumTrackItem(Track track, bool showDisc)
    {
        var row = new DockPanel();
        TextBlock Label(string text, double size, string color)
        {
            var label = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(ForegroundProperty, color);
            return label;
        }
        var disc = showDisc && track.DiscNumber > 0 ? $"Disc {track.DiscNumber}" : "";
        if (showDisc)
        {
            var discLabel = Label(disc, 12, "AccentInk");
            discLabel.FontWeight = FontWeights.SemiBold;
            discLabel.Width = 52;
            row.Children.Add(discLabel);
        }
        var number = Label(track.TrackNumber > 0 ? track.TrackNumber.ToString() : "–", 13, "TextSecondary");
        number.TextAlignment = TextAlignment.Right;
        number.Width = 30;
        number.Margin = new Thickness(0, 0, 14, 0);
        row.Children.Add(number);
        var duration = Label(track.DurationMs > 0 ? track.Duration : "", 12, "TextMuted");
        duration.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(duration, Dock.Right);
        row.Children.Add(duration);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Label(track.Title, 14, "TextPrimary");
        title.FontWeight = FontWeights.SemiBold;
        details.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(track.Artist)) details.Children.Add(Label(track.Artist, 12, "TextSecondary"));
        row.Children.Add(details);
        var line = new Border { Child = row, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 7, 6, 7) };
        line.SetResourceReference(Border.BorderBrushProperty, "Divider");
        var description = string.Join(" · ", new[] { disc, number.Text, track.Title, track.Artist, duration.Text }.Where(s => s.Length > 0));
        var item = new ListBoxItem { Tag = track, Content = line, Padding = new Thickness(0), ToolTip = description };
        System.Windows.Automation.AutomationProperties.SetName(item, description);
        return item;
    }

    async Task ShowAlbumAsync(LibraryStore.VisualAlbum album)
    {
        if (ShowingSpectrum) spectrum?.RememberAlbum(album);
        ResetAlbumSelection();
        selectAlbums.Visibility = Visibility.Collapsed;
        galleryScrollOffset = scroll.VerticalOffset;
        albumRequest?.Cancel();
        ShowWall(false);
        scroll.ScrollToTop();
        sortBox.Visibility = rangeBox.Visibility = Visibility.Collapsed;
        albumBack.ToolTip = ShowingSpectrum ? "Back to Spectrum" : selectedArtist != null ? $"Back to {selectedArtist}" :
            recentlyAddedMode ? "Back to Recently Added" : "Back to Albums";
        albumBack.Visibility = Visibility.Visible;
        var token = lifetime.Token; var request = ++generation;
        heading.Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album;
        visibleArtwork.Clear(); root.Children.Clear(); SetPaging("", false, false);
        shownTrackList = null; shownTracks = Array.Empty<Track>();
        var albumHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 16) };
        var albumCover = new Image { Width = 160, Height = 160, Stretch = Stretch.UniformToFill };
        var albumPlaceholder = new TextBlock { Text = "♫", FontSize = 48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        albumPlaceholder.SetResourceReference(ForegroundProperty, "TextMuted");
        var albumCoverContent = new Grid(); albumCoverContent.Children.Add(albumPlaceholder); albumCoverContent.Children.Add(albumCover); albumCover.Tag = albumPlaceholder;
        var coverFrame = new Border { Width = 160, Height = 160, Child = albumCoverContent, CornerRadius = new CornerRadius(8), Clip = CreateCoverClip(160) };
        coverFrame.SetResourceReference(BackgroundProperty, "TrackBackground"); albumHeader.Children.Add(coverFrame);
        coverFrame.ContextMenu = AlbumMenu(album, onAlbumPage: true);
        var albumInfo = new StackPanel { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var albumTitle = new TextBlock { Text = string.IsNullOrWhiteSpace(album.Album) ? "Unknown album" : album.Album, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        albumTitle.SetResourceReference(ForegroundProperty, "TextPrimary"); albumInfo.Children.Add(albumTitle);
        var albumMetadata = new TextBlock { Text = $"{(string.IsNullOrWhiteSpace(album.Artist) ? "Unknown artist" : album.Artist)} · {album.TrackCount:N0} tracks", FontSize = 15, Margin = new Thickness(0, 8, 0, 0) };
        albumMetadata.SetResourceReference(ForegroundProperty, "TextMuted"); albumInfo.Children.Add(albumMetadata);
        albumHeader.Children.Add(albumInfo); root.Children.Add(albumHeader);
        _ = LoadArtworkAsync(album.ArtworkPath, albumCover, request, token);
        var message = new TextBlock { Text = "Loading tracks…" }; message.SetResourceReference(ForegroundProperty, "TextMuted"); root.Children.Add(message);
        try
        {
            var query = AlbumQuery(baseQuery, album.Album, album.Artist, album.Compilation, selectedArtist, groupCompilations);
            var tracks = await Task.Run(() => store.QueryTracks(query, token), token);
            if (token.IsCancellationRequested || request != generation) return;
            root.Children.Remove(message);
            if (tracks.Count == 0) { var empty = new TextBlock { Text = "No matching tracks." }; empty.SetResourceReference(ForegroundProperty, "TextMuted"); root.Children.Add(empty); return; }
            var playAll = new Button { Content = "Play", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 12) }; playAll.SetResourceReference(StyleProperty, "PrimaryButton");
            playAll.Click += async (_, _) => await play(query, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), false);
            var shuffleAlbum = new Button { Content = "Shuffle", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
            shuffleAlbum.Click += async (_, _) => await play(query, new QueueEntry(tracks[0].Id, tracks[0].PlaylistPosition), true);
            var albumActions = new StackPanel { Orientation = Orientation.Horizontal };
            albumActions.Children.Add(playAll); albumActions.Children.Add(shuffleAlbum); root.Children.Add(albumActions);
            var trackList = new ListBox { SelectionMode = SelectionMode.Extended, ToolTip = "Select tracks to copy, or drag to a playlist or a folder; double-click to play" };
            trackList.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(AlbumTrackPanel)));
            // The outer page owns scrolling. The ListBox's internal viewer otherwise consumes the wheel.
            trackList.PreviewMouseWheel += (_, e) =>
            {
                if (e.Delta == 0) return;
                e.Handled = true;
                scroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
            };
            bool showDisc = tracks.Any(t => t.DiscNumber > 1 || t.DiscCount > 1);
            foreach (var track in tracks) trackList.Items.Add(AlbumTrackItem(track, showDisc));
            IReadOnlyList<Track> Selected() => trackList.Items.OfType<ListBoxItem>().Where(item => item.IsSelected).Select(item => (Track)item.Tag).ToArray();
            shownTrackList = trackList; shownTracks = tracks;
            var menu = new ContextMenu();
            FillMenu(menu, () => Task.FromResult(Selected()), async (selected, _) => { if (selected.Count > 0) await play(query, new QueueEntry(selected[0].Id, selected[0].PlaylistPosition), false); }, null, null);
            trackList.ContextMenu = menu;
            // Right-clicking a song that isn't selected acts on that song alone, as in the song list.
            trackList.PreviewMouseRightButtonDown += (_, e) =>
            {
                for (var node = e.OriginalSource as DependencyObject; node != null && !ReferenceEquals(node, trackList); node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
                    if (node is ListBoxItem { IsSelected: false } item) { trackList.SelectedItems.Clear(); item.IsSelected = true; break; }
            };
            trackList.ContextMenuOpening += (_, e) => { if (trackList.SelectedItems.Count == 0) e.Handled = true; };
            trackList.PreviewKeyDown += (_, e) => { if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && Actions != null) { e.Handled = true; Actions.Copy(Selected()); } };
            trackList.MouseDoubleClick += async (_, e) => { if (trackList.SelectedItem is ListBoxItem { Tag: Track track }) { e.Handled = true; await play(query, new QueueEntry(track.Id, track.PlaylistPosition), false); } };
            TrackListDrag(trackList);
            root.Children.Add(trackList);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) message.Text = "Could not load tracks: " + ex.Message; }
    }
}
