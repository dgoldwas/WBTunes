using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DataGridColumnHeader = System.Windows.Controls.Primitives.DataGridColumnHeader;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;
public partial class MainWindow : Window
{
    void UpdateTitleBarTheme() => ThemePalette.ApplyTitleBar(this);
    // Until the saved columns are back in the song list, saving the settings would replace them with the default ones.
    bool columnsRestored;
    SavedWindowPlacement? LoadPlacement(string name) => name switch
    {
        WindowPlacement.Main => settings.WindowPlacement, WindowPlacement.SongInfo => settings.SongInfoPlacement, _ => settings.WindowPlacements.GetValueOrDefault(name)
    };
    void SavePlacement(string name, SavedWindowPlacement placement)
    {
        if (name == WindowPlacement.Main) settings.WindowPlacement = placement;
        else if (name == WindowPlacement.SongInfo) settings.SongInfoPlacement = placement;
        else settings.WindowPlacements[name] = placement;
        if (columnsRestored) SaveSettings();
    }
    sealed record FacetChoice(string Label, string? Value, bool IsAll = false);
    // Segoe Fluent Icons / Segoe MDL2 Assets code points shared by the sidebar and player controls.
    static string Glyph(int codePoint) => char.ConvertFromUtf32(codePoint);
    static readonly string LibraryGlyph = Glyph(0xE8F1), SharedLibraryGlyph = Glyph(0xE968), FolderGlyph = Glyph(0xE8B7), PlaylistGlyph = Glyph(0xE8FD), SmartPlaylistGlyph = Glyph(0xE713);
    static readonly string PlayGlyph = Glyph(0xE768), PauseGlyph = Glyph(0xE769), VolumeGlyph = Glyph(0xE767), MutedGlyph = Glyph(0xE74F), ShowPaneGlyph = Glyph(0xE8A0), HidePaneGlyph = Glyph(0xE89F);
    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static FrameworkElement SidebarLabel(string glyph, string text)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14, Width = 25, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left); panel.Children.Add(icon); panel.Children.Add(label);
        return panel;
    }
    void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }
    void UpdateSearchPlaceholder()
    {
        var field = SearchField.SelectedItem as ComboBoxItem;
        var scope = playlistId.HasValue ? "this playlist" : settings.VisualLibraryView && !RemoteView ? "albums" : mediaView == MediaCategories.Audiobook ? "audiobooks" : mediaView == MediaCategories.VoiceMemo ? "voice memos" : "songs";
        SearchPlaceholder.Text = field == null || (string?)field.Tag == "All" ? $"Search {scope}" : $"Search {field.Content.ToString()!.ToLowerInvariant()}";
        SearchField.ToolTip = $"Searching: {field?.Content ?? "All fields"}";
    }
    readonly LibraryStore store;
    readonly SpectrumCache spectrumCache;
    readonly AudioPlayer player = new();
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer playerTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly DispatcherTimer xmlTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer jobTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer shareTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    bool checkingShares;
    readonly Stopwatch jobElapsed = new();
    readonly Stopwatch phaseElapsed = new();
    long jobCompleted, jobTotal;
    bool jobProgressBytes;
    int jobSerial;
    string jobPhase = "";
    LibraryChangeMonitor? xmlMonitor;
    Task? xmlTask;
    /// <summary>The export generation (<see cref="LibraryChangeMonitor.ExportGeneration"/>) the published XML holds. Play counts don't change it,
    /// so playing songs doesn't rewrite the XML; RadioStudio reads current play counts when it syncs, and that sync exports.</summary>
    long xmlVersion = -1;
    bool xmlStampChecked;
    DateTime xmlSnapshotStartedUtc;
    DateTime xmlFileWriteUtc;
    long xmlFileLength = -1;
    DateTime xmlRetryAfter = DateTime.MinValue;
    DateTime xmlRelativeCheckAfter = DateTime.MinValue;
    // Changes publish after the library has been quiet for a while, so a burst of edits produces one export rather than many.
    static readonly TimeSpan XmlQuietPeriod = TimeSpan.FromSeconds(15);
    long xmlPendingVersion = -1;
    DateTime xmlPendingSince;
    int xmlBusyFailures;
    bool allowClose;
    string xmlError = "";
    string XmlLibraryPath => Path.Combine(App.DataDirectory, "WBTunes Library.xml");
    readonly SemaphoreSlim refreshGate = new(1, 1);
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? refreshCancellation;
    readonly Dictionary<string, IReadOnlyList<string>> facetCache = new();
    readonly Dictionary<string, bool> compilationFacetCache = new();
    string facetCacheVersion = "";
    bool tracksNeedRefresh, facetsNeedRefresh, restoringSavedFacets;
    CancellationTokenSource? jobCancellation;
    string jobMediaRoot = ""; bool jobManageImports;
    CancellationToken JobToken => jobCancellation?.Token ?? lifetime.Token;
    readonly List<SortTerm> sortTerms = new();
    static long nextImportId;
    readonly Dictionary<string, ListBox> facetLists = new(StringComparer.Ordinal);
    /// <summary>The browser columns left to right, which is the order they filter in.</summary>
    readonly List<string> facetOrder = new();
    Dictionary<string, List<string>> pendingFacetSelections = new(StringComparer.Ordinal);
    static readonly (string Field, string Label)[] FacetOptions = { ("Genre", "Genre"), ("Artist", "Artist"), ("AlbumArtist", "Album artist"), ("Album", "Album"), ("Composer", "Composer"), ("Grouping", "Grouping"), ("Year", "Year"), ("TrackNumber", "Track number"), ("DiscNumber", "Disc number"), ("Rating", "Rating"), ("PlayCount", "Play count"), ("SkipCount", "Skip count"), ("Compilation", "Compilation"), ("Enabled", "Enabled"), ("Kind", "Media kind"), ("DateAdded", "Date added"), ("LastPlayed", "Last played") };
    Settings settings = new();
    VisualAlbumsWindow? visualLibrary;
    byte[]? playerArtwork;
    readonly HomeSharingSession sharingSession = new();
    ShareTicket? remoteTicket; HomeShareClient? remoteClient;
    readonly Dictionary<long, SharedTrack> remoteRows = new();
    readonly Dictionary<string, ShareTicket> mountedShares = new(StringComparer.Ordinal);
    bool RemoteView => remoteClient != null && remoteTicket != null;
    string? sharedPlaybackPath;
    long sharedPlaybackId; HomeShareClient? sharedPlaybackClient; TrackQuery? sharedPlaybackQuery;
    IReadOnlyList<SharedTrack> sharedPlaybackPage = Array.Empty<SharedTrack>(); int sharedPlaybackIndex, sharedPlaybackOffset;
    internal sealed record RemoteDrag(ShareTicket Ticket, SharedTrack[] Tracks)
    {
        public DataObject CreateData(CancellationToken token, IProgress<string> warning) =>
            SharedFileDrag.Create(new DataObject("WBTunesRemoteTracks", this), new HomeShareClient(Ticket), _ => Task.FromResult(Tracks), token, warning);
    }

    List<Track> page = new(); IReadOnlyList<QueueEntry> queue = Array.Empty<QueueEntry>(); IReadOnlyList<Playlist> playlists = Array.Empty<Playlist>();
    readonly Dictionary<long, (long TrackId, long? Position, long Request)> playbackTracks = new(); readonly HashSet<long> failedQueueTracks = new(); long playRequest;
    /// <summary>The library section shown when no playlist is selected: music, audiobooks or voice memos.</summary>
    string mediaView = MediaCategories.Music; long mediaSectionsVersion = -1;
    Track? current; long? playlistId; string sortBy = "Title"; bool desc, changing, busy, closing; int offset, queueIndex = -1, refreshVersion; long total;
    string viewSummary = "Your library starts here";
    string trackPageText = "";
    HashSet<long>? reselectPlaylistPositions;
    AlbumArtLoader albumArt = null!; long? markedPlayingTrack;
    /// <summary>A toast for results and problems worth reading. Warnings, and notices marked sticky, stay until dismissed;
    /// the rest go away by themselves once there has been time to read them, but not while the pointer is over them.</summary>
    void ShowNotice(string message, bool warning = false, bool sticky = false)
    {
        noticeTimer.Stop();
        Notice.Text = message;
        NoticeIcon.Text = warning ? "" : "";
        NoticeIcon.SetResourceReference(TextBlock.ForegroundProperty, warning ? "DangerText" : "TextSecondary");
        NoticeBox.Visibility = Visibility.Visible;
        // The same news shouldn't show twice.
        if (StatusToast.Visibility == Visibility.Visible && StatusText.Text == message) StatusToast.Visibility = Visibility.Collapsed;
        if (warning || sticky) return;
        noticeTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(6 + message.Length / 15.0, 8, 30));
        noticeTimer.Start();
    }
    readonly DispatcherTimer noticeTimer = new();
    void NoticeTimer_Tick(object? sender, EventArgs e)
    {
        // Someone reading it with the pointer on it gets a few more seconds once they move away.
        if (NoticeBox.IsMouseOver) { noticeTimer.Interval = TimeSpan.FromSeconds(4); return; }
        noticeTimer.Stop();
        NoticeBox.Visibility = Visibility.Collapsed;
    }
    void DismissNotice_Click(object sender, RoutedEventArgs e) { noticeTimer.Stop(); NoticeBox.Visibility = Visibility.Collapsed; }
    void DismissSettingsWarning_Click(object sender, RoutedEventArgs e) => SettingsWarningBox.Visibility = Visibility.Collapsed;
    /// <summary>Short news that needs no answer, such as "Added 4 tracks to Bond": a toast that goes away by itself.
    /// While a job runs its own toast shows progress, so these wait; "Ready" just clears the toast.</summary>
    sealed class StatusLine(MainWindow owner)
    {
        string text = "Ready";
        public string Text { get => text; set { text = value ?? ""; owner.ShowStatus(text); } }
    }
    readonly StatusLine Status;
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    void ShowStatus(string text)
    {
        if (StatusToast == null) return;
        statusTimer.Stop();
        if (text.Length == 0 || text == "Ready" || busy || closing || NoticeBox.Visibility == Visibility.Visible && Notice.Text == text) { StatusToast.Visibility = Visibility.Collapsed; return; }
        StatusText.Text = text; StatusToast.Visibility = Visibility.Visible;
        statusTimer.Start();
    }
    void DismissStatus_Click(object sender, RoutedEventArgs e) { statusTimer.Stop(); StatusToast.Visibility = Visibility.Collapsed; }
    const int PageSize = 500;
    const string CompilationFacetValue = "\u0001WBTunesCompilations";
    string SettingsPath => Path.Combine(App.DataDirectory, "settings.json");
    public MainWindow()
    {
        store = new LibraryStore(Path.Combine(App.DataDirectory, "library.db"));
        spectrumCache = new SpectrumCache(store.DatabasePath);
        settings = Settings.Load(SettingsPath);
        if (settings.VisualLayoutVersion < 1)
        {
            settings.VisualLibraryView = true;
            settings.VisualLayoutVersion = 1;
        }
        if (string.IsNullOrWhiteSpace(settings.MediaRoot)) settings.MediaRoot = Path.Combine(App.DataDirectory, "Media");
        Status = new StatusLine(this);
        ThemePalette.Apply(settings.DarkMode, settings.Tint, settings.TintSelection);
        InitializeComponent();
        statusTimer.Tick += (_, _) => { statusTimer.Stop(); StatusToast.Visibility = Visibility.Collapsed; };
        noticeTimer.Tick += NoticeTimer_Tick;
        settings.WindowPlacements ??= new(StringComparer.Ordinal);
        WindowPlacement.Load = LoadPlacement; WindowPlacement.Save = SavePlacement;
        // Settings saved before window placement was remembered only have a size.
        if (settings.WindowWidth >= MinWidth && settings.WindowWidth <= SystemParameters.VirtualScreenWidth) Width = settings.WindowWidth;
        if (settings.WindowHeight >= MinHeight && settings.WindowHeight <= SystemParameters.VirtualScreenHeight) Height = settings.WindowHeight;
        PlaylistsTree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(PlaylistFolder_Toggled));
        PlaylistsTree.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler(PlaylistFolder_Toggled));
        InitializeGlassChrome();
        foreach (var column in TracksGrid.Columns)
        {
            column.IsReadOnly = !InlineEditFields.Contains(column.SortMemberPath);
            if (!column.IsReadOnly && column is DataGridTextColumn text) text.EditingElementStyle = (Style)FindResource("InlineTrackEditor");
        }
        SourceInitialized += (_, _) => { UpdateTitleBarTheme(); EnableGlassBackdrop(); };
        WindowPlacement.Remember(this, WindowPlacement.Main);
        albumArt = new AlbumArtLoader(Dispatcher, () => VisualTreeHelper.GetDpi(TracksGrid).DpiScaleX, lifetime.Token);
        AlbumArtworkMenu.IsChecked = settings.AlbumArtworkInSongList;
        DarkModeMenu.IsChecked = settings.DarkMode;
        SidebarColumn.Width = new GridLength(Math.Clamp(settings.SidebarWidth, 180, 420));
        SetSidebarCollapsed(settings.SidebarCollapsed, save: false);
        JumpMenu.Visibility = JumpMenuSeparator.Visibility = settings.FloatingSearch ? Visibility.Visible : Visibility.Collapsed;
        SearchShortcutHint.Tag = settings.FloatingSearch ? "On" : "Off";
        LibraryRootButton.Content = SidebarLabel(LibraryGlyph, string.IsNullOrWhiteSpace(settings.LibraryName) ? Settings.DefaultLibraryName : settings.LibraryName);
        ViewTitle.Text = settings.LibraryName; MarkCurrentLibrary();
        // The informational version keeps the YYYY.MM.DD.# form; Assembly.Version would drop the zero in 2026.11.03.1.
        VersionLabel.Text = $"WBTunes {System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(MainWindow).Assembly)?.InformationalVersion}";
        VolumeBar.Value = settings.Volume; UpdateMute();
        player.OutputDeviceNumber = settings.OutputDeviceNumber;
        UseAlbumArtists.IsChecked = settings.UseAlbumArtists;
        GroupCompilations.IsChecked = settings.GroupCompilations;
        RestoreViewSort();
        UpdateSortControls();
        if (SearchField.Items.Count > 0) SearchField.SelectedIndex = Math.Clamp(Array.FindIndex(SearchField.Items.Cast<ComboBoxItem>().ToArray(), item => (string?)item.Tag == settings.SearchField), 0, SearchField.Items.Count - 1);
        UpdateSearchPlaceholder();
        RebuildFacets();
        idleCacheTimer.Tick += (_, _) => ReleaseIdleCaches();
        VisualLibraryHost.IsVisibleChanged += (_, _) =>
        {
            if (visualLibrary != null && VisualLibraryHost.Visibility != Visibility.Visible) { visualLibrary.PauseSpectrum(); ScheduleCacheRelease(); }
        };
        searchTimer.Tick += async (_, _) => { searchTimer.Stop(); offset = 0; SaveViewSettings(); await RefreshAsync(); };
        playerTimer.Tick += (_, _) => UpdatePlayingMarkers();
        playerTimer.Tick += (_, _) => { NoteBookPosition(); if (!isSeeking && !SeekBar.IsMouseCaptureWithin) { SeekBar.Maximum = Math.Max(1, player.Duration.TotalSeconds); SeekBar.Value = player.Position.TotalSeconds; } var position = player.Position; var duration = player.Duration; ElapsedText.Text = FormatTime(position); RemainingText.Text = "−" + FormatTime(duration > position ? duration - position : TimeSpan.Zero); PauseButton.Content = player.WantsPlayback ? PauseGlyph : PlayGlyph; if (NowPlayingOpen) nowPlayingStage!.UpdatePlayback(position, duration, player.WantsPlayback); };
        playerTimer.Start();
        jobTimer.Tick += (_, _) => UpdateJobTiming();
        try { xmlMonitor = new LibraryChangeMonitor(store.DatabasePath); xmlTimer.Tick += (_, _) => CheckXmlExport(); xmlTimer.Start(); Dispatcher.BeginInvoke(CheckXmlExport); }
        catch (Exception ex) { xmlError = $"Library XML monitoring failed: {ex.Message}"; Status.Text = xmlError; }
        player.PlaybackCompleted += (_, completion) => Dispatcher.BeginInvoke(async () =>
        {
            if (closing) return;
            try
            {
                var counted = playbackTracks.Remove(completion.PlaybackId, out var playbackTrack) && completion.ShouldCountPlay;
                if (playbackTrack.TrackId != 0 && settings.AudiobookPositions.Remove(playbackTrack.TrackId)) { bookPositionTrack = 0; SaveSettings(); }
                if (counted) { await Task.Run(() => store.RecordPlay(playbackTrack.TrackId)); await RefreshAsync(); }
                if (completion.PlaybackId == sharedPlaybackId && sharedPlaybackClient != null) { await AdvanceSharedAsync(1, true); return; }
                if (player.CurrentPlaybackId == completion.PlaybackId) await AdvanceAsync(1, true);
            }
            catch (Exception e) { Report(e); }
        });
        player.PlaybackFailedDetailed += (_, e) => Dispatcher.BeginInvoke(async () =>
        {
            if (closing) return;
            if (playbackTracks.Remove(e.PlaybackId, out var playbackTrack) && playbackTrack.Request == playRequest && queueIndex >= 0 && queueIndex < queue.Count && queue[queueIndex].TrackId == playbackTrack.TrackId && queue[queueIndex].PlaylistPosition == playbackTrack.Position)
            {
                failedQueueTracks.Add(playbackTrack.TrackId);
                Status.Text = $"Playback failed for {Path.GetFileName(e.SourcePath)}; skipping to the next track. {e.Exception.Message}";
                if (failedQueueTracks.Count < queue.Select(item => item.TrackId).Distinct().Count()) await AdvanceAsync(1);
                else { NowTitle.Text = "Queue finished"; NowArtist.Text = ""; SetPlayerArtwork(null); CloseNowPlaying(); await RefreshAsync(); }
            }
            else { Status.Text = $"Playback failed: {e.Exception.Message}"; ShowNotice($"Playback error: {e.Exception.Message}", warning: true); }
        });
    }
    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        settings.WarnIfUnreadable(text => { SettingsWarning.Text = text; SettingsWarningBox.Visibility = Visibility.Visible; });
        sharingSession.RememberedChanged += SharingPeersChanged;
        shareTimer.Tick += async (_, _) => await CheckSharedLibrariesAsync();
        try
        {
            sharingSession.LibraryName = settings.LibraryName;
            sharingSession.Initialize(store);
        }
        catch (Exception ex) { ShowNotice($"Home Sharing could not start: {ex.Message}", warning: true); }
        shareTimer.Start();
        _ = CheckSharedLibrariesAsync();
        if (StartShareServer() is { } shareProblem) ShowNotice(shareProblem, warning: true);
        ApplyDlnaSettings();
        StartUpdateChecks();
        var centeredText = new Style(typeof(TextBlock));
        centeredText.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        centeredText.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        // Titles read brighter than the details beside them.
        var titleText = new Style(typeof(TextBlock), centeredText);
        titleText.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextPrimary")));
        var orderText = new Style(typeof(TextBlock), centeredText);
        orderText.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextMuted")));
        foreach (var column in TracksGrid.Columns.OfType<DataGridTextColumn>()) column.ElementStyle = column.SortMemberPath switch { "Title" => titleText, "PlaylistOrder" => orderText, _ => centeredText };
        UpdateSidebarArtworkSize();
        if (settings.Columns.Count == 0) SetSongColumns(compact: true);
        foreach (var layout in settings.Columns.OrderBy(c => c.Index))
        {
            var column = TracksGrid.Columns.FirstOrDefault(c => c != ArtworkGutterColumn && c.SortMemberPath == layout.Field);
            if (column == null)
                continue;
            if (layout.Width >= 30 && layout.Width <= 2000)
                column.Width = new DataGridLength(layout.Width);
            if (layout.Index >= 0 && layout.Index < TracksGrid.Columns.Count)
                column.DisplayIndex = layout.Index;
            column.Visibility = layout.Visible ? Visibility.Visible : Visibility.Collapsed;
        }
        ArtworkGutterColumn.DisplayIndex = 0;
        if (SongColumns.All(c => c.Visibility == Visibility.Collapsed))
            (SongColumns.FirstOrDefault(c => c.SortMemberPath == "Title") ?? SongColumns.First()).Visibility = Visibility.Visible;
        columnsRestored = true;
        playlistId = settings.LastPlaylistId;
        await ReloadPlaylistsAsync();
        if (playlistId.HasValue && playlists.All(p => p.Id != playlistId || p.IsFolder)) playlistId = null;
        if (playlistId.HasValue)
        {
            ViewTitle.Text = playlists.First(p => p.Id == playlistId).Name;
            // A playlist only ever shows as a song list.
            settings.VisualLibraryView = settings.LastViewDiscover = false;
        }
        RestoreViewSort();
        if (settings.VisualLibraryView) TracksView.Visibility = Visibility.Collapsed;
        if (!(settings.VisualLibraryView ? settings.ColumnBrowserVisibleAlbums : settings.ColumnBrowserVisibleSongs))
            FacetScroller.Visibility = Visibility.Collapsed;
        restoringSavedFacets = settings.BrowserSelections?.Values.Any(values => values.Count > 0) == true;
        try { await RefreshAsync(); }
        finally { restoringSavedFacets = false; }
        changing = true;
        SearchBox.Text = settings.SearchText ?? "";
        // With no search, selection or grouping to restore, the list just loaded is already the one to show.
        var restored = SearchBox.Text.Length > 0; var groupBefore = GroupBy.SelectedItem;
        foreach (var (field, values) in settings.BrowserSelections ?? new())
            if (facetLists.TryGetValue(field, out var list)) { restored |= values.Count > 0; list.SelectedItems.Clear(); foreach (var choice in list.Items.OfType<FacetChoice>().Where(choice => choice.Value != null && values.Contains(choice.Value))) list.SelectedItems.Add(choice); if (list.SelectedItems.Count == 0 && list.Items.Count > 0) list.SelectedIndex = 0; }
        if (!string.IsNullOrWhiteSpace(settings.GroupBy)) GroupBy.SelectedItem = GroupBy.Items.Cast<ComboBoxItem>().FirstOrDefault(item => ((string?)item.Tag ?? item.Content?.ToString()) == settings.GroupBy) ?? GroupBy.SelectedItem;
        searchTimer.Stop(); changing = false;
        if (restored || !ReferenceEquals(groupBefore, GroupBy.SelectedItem)) await RefreshAsync();
        // Discover may have been opened while the library was loading; leave it open.
        if (!DiscoverOpen)
        {
            var restoreDiscover = settings.LastViewDiscover;
            if (settings.VisualLibraryView) VisualAlbums_Click(this, new RoutedEventArgs());
            else SetLibraryView(false, save: false);
            if (restoreDiscover) ShowDiscover();
        }
    }
    TrackQuery Query(bool paged = true)
    {
        List<string> Pick(string field, string alt = "") => facetLists.TryGetValue(field, out var list) ? SelectedValues(list) : alt != "" && facetLists.TryGetValue(alt, out list) ? SelectedValues(list) : new();
        static List<int> Numbers(List<string> values) => values.Select(value => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1).Where(number => number >= 0).ToList();
        static List<int> Years(List<string> values) => values.Select(value => value == "Unknown" ? 0 : int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1).Where(number => number >= 0).ToList();
        static List<long> LongNumbers(List<string> values) => values.Select(value => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : -1).Where(number => number >= 0).ToList();
        static List<int> YesNo(List<string> values) => values.Select(value => value == "Yes" ? 1 : value == "No" ? 0 : -1).Where(number => number >= 0).ToList();
        var artistSelections = Pick("Artist");
        var compilationArtistGroup = artistSelections.Remove(CompilationFacetValue) && GroupCompilations.IsChecked == true;
        var albumArtistSelections = Pick("AlbumArtist");
        var useAlbumArtist = UseAlbumArtists.IsChecked == true;
        var query = new TrackQuery
        {
            Search = SearchBox.Text.Trim(), SearchField = SearchField.SelectedItem is ComboBoxItem item ? (string)item.Tag : "All", PlaylistId = playlistId,
            // Playlists show everything they hold; shared libraries choose their own contents.
            MediaCategory = playlistId.HasValue || RemoteView ? null : mediaView,
            Artists = useAlbumArtist ? new() : artistSelections,
            AlbumArtists = useAlbumArtist ? (artistSelections.Count > 0 ? artistSelections : albumArtistSelections) : albumArtistSelections,
            CompilationArtistGroup = compilationArtistGroup, CompilationArtistGroupOnAlbumArtist = useAlbumArtist, Genres = Pick("Genre"), Albums = Pick("Album"), Composers = Pick("Composer"), Groupings = Pick("Grouping"),
            Years = Years(Pick("Year")), TrackNumbers = Numbers(Pick("TrackNumber")), DiscNumbers = Numbers(Pick("DiscNumber")), Ratings = Numbers(Pick("Rating")),
            PlayCounts = LongNumbers(Pick("PlayCount")), SkipCounts = LongNumbers(Pick("SkipCount")), CompilationStates = YesNo(Pick("Compilation")), EnabledStates = YesNo(Pick("Enabled")),
            Kinds = Pick("Kind"), DateAddedDays = Pick("DateAdded"), LastPlayedDays = Pick("LastPlayed"), SortBy = sortBy, Sorts = sortTerms.ToList(), Desc = desc,
            Offset = paged ? offset : 0, Limit = paged ? PageSize : int.MaxValue
        };
        if (albumScope is not { } scope) return query;
        var scoped = VisualAlbumsWindow.AlbumQuery(query, scope.Album, scope.Owner, scope.Compilation, null, GroupCompilations.IsChecked == true);
        scoped.Offset = query.Offset; scoped.Limit = query.Limit;
        if (!scope.InAlbumOrder) { scoped.SortBy = query.SortBy; scoped.Sorts = query.Sorts; scoped.Desc = query.Desc; }
        return scoped;
    }    static List<string> SelectedValues(ListBox list) => list.SelectedItems.OfType<FacetChoice>().Where(choice => !choice.IsAll && choice.Value != null).Select(choice => choice.Value!).ToList();
    static int FacetCount(IReadOnlyList<string> values) => values.Count(value => !string.IsNullOrWhiteSpace(value));
    static string FilterName(string field, bool albumArtists) => field == "Artist" && albumArtists ? "AlbumArtist" : field;
    static void ClearFilter(TrackQuery fq, string filterName)
    {
        typeof(TrackQuery).GetProperty(filterName)?.SetValue(fq, null);
        var listName = filterName switch { "Artist" => "Artists", "AlbumArtist" => "AlbumArtists", "Album" => "Albums", "Genre" => "Genres", "Composer" => "Composers", "Grouping" => "Groupings", "Year" => "Years", "TrackNumber" => "TrackNumbers", "DiscNumber" => "DiscNumbers", "Rating" => "Ratings", "PlayCount" => "PlayCounts", "SkipCount" => "SkipCounts", "Compilation" => "CompilationStates", "Enabled" => "EnabledStates", "Kind" => "Kinds", "DateAdded" => "DateAddedDays", "LastPlayed" => "LastPlayedDays", _ => "" };
        if (listName != "") { object emptyList = filterName switch { "Year" or "TrackNumber" or "DiscNumber" or "Rating" or "Compilation" or "Enabled" => new List<int>(), "PlayCount" or "SkipCount" => new List<long>(), _ => new List<string>() }; typeof(TrackQuery).GetProperty(listName)!.SetValue(fq, emptyList); }
    }
    /// <summary>Drops what is chosen in the browser column at <paramref name="index"/> and those to its right, leaving the query that column's own list comes from.</summary>
    static void ClearFiltersFrom(TrackQuery fq, IReadOnlyList<string> fields, int index, bool albumArtists)
    {
        for (var later = index; later < fields.Count; later++)
        {
            ClearFilter(fq, FilterName(fields[later], albumArtists));
            if (fields[later] == "Artist") fq.CompilationArtistGroup = false;
        }
    }
    /// <summary>The library, section or playlist whose songs are in the list.</summary>
    string? shownTracksKey;
    Task RefreshAsync() => latestRefresh = RefreshViewAsync();
    Task latestRefresh = Task.CompletedTask;
    async Task RefreshViewAsync()
    {
        if (!IsLoaded || closing)
            return;
        if (RemoteView && DiscoverOpen) LeaveDiscover();
        if (RemoteView && settings.VisualLibraryView)
        {
            SetLibraryView(false);
            Status.Text = "Album and artist browsing is available for the local library. The shared library is shown in Songs view.";
        }
        // Replacing the rows would throw away what is being typed, so wait until the edit ends.
        if (inlineEditing) { inlineEditsPending = true; return; }
        refreshCancellation?.Cancel();
        var refreshSource = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        refreshCancellation = refreshSource;
        var token = refreshSource.Token;
        var version = ++refreshVersion;
        var databaseVersion = xmlMonitor?.Version ?? -1;
        var restorePendingSelections = false;
        var q = Query();
        if (visualLibrary != null && VisualLibraryHost.Visibility == Visibility.Visible && !RemoteView)
            visualLibrary.UpdateQuery(Query(false), GroupCompilations.IsChecked == true, ViewTitle.Text);
        var loadTracks = TracksView.Visibility == Visibility.Visible;
        var loadFacets = FacetScroller.Visibility == Visibility.Visible || restoringSavedFacets || pendingFacetSelections.Count > 0;
        tracksNeedRefresh |= !loadTracks;
        facetsNeedRefresh |= !loadFacets;
        var useAlbumArtists = UseAlbumArtists.IsChecked == true;
        var groupCompilations = GroupCompilations.IsChecked == true;
        var groupField = SelectedGroupField();
        var facetFields = loadFacets ? facetOrder.ToArray() : Array.Empty<string>();
        if (!busy)
            Status.Text = "Loading library view…";
        await refreshGate.WaitAsync();
        try
        {
            if (version != refreshVersion)
                return;
            var selectedClient = remoteClient;
            // Play counts do not change the browser lists unless a visible list, the search or a smart playlist depends on plays,
            // so the cache follows catalog edits only and survives playback.
            var playDependent = facetFields.Any(field => field is "PlayCount" or "SkipCount" or "LastPlayed")
                || !string.IsNullOrWhiteSpace(q.Search) && q.SearchField is "All" or "Play count" or "Skip count" or "Last played"
                || playlists.Any(p => p.Id == q.PlaylistId && p.IsSmart);
            var data = await Task.Run(async () =>
            {
                if (selectedClient == null && databaseVersion >= 0 && loadFacets)
                {
                    var cacheVersion = playDependent ? $"data:{databaseVersion}" : $"catalog:{store.GetCatalogVersion()}";
                    if (cacheVersion != facetCacheVersion)
                    {
                        facetCache.Clear();
                        compilationFacetCache.Clear();
                        facetCacheVersion = cacheVersion;
                    }
                }
                var remotePage = selectedClient == null ? default : await selectedClient.BrowseAsync(q, token);
                // Local queries use separate connections and run side by side; WAL lets them read together.
                var summaryTask = selectedClient == null ? Task.Run(() => store.GetSummary(q, token), token) : Task.FromResult(remotePage.Summary);
                var tracksTask = !loadTracks ? Task.FromResult(new List<Track>()) : selectedClient == null
                    ? Task.Run(() => store.QueryTracks(q, token).ToList(), token) : Task.FromResult(remotePage.Tracks.Select(x => x.Metadata).ToList());
                var sharedTracks = selectedClient == null ? Array.Empty<SharedTrack>() : remotePage.Tracks.ToArray();
                var groupColumn = groupField == "Artist" && useAlbumArtists ? "AlbumArtist" : groupField;
                var groupsTask = !loadTracks || groupColumn == "None" ? Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>())
                    : selectedClient == null ? Task.Run(() => store.GetGroupCounts(groupColumn, q, token), token) : selectedClient.GetGroupsAsync(groupColumn, q, token);
                var facets = new Dictionary<string, IReadOnlyList<string>>();
                var facetTasks = new List<(string Field, string CacheKey, Task<IReadOnlyList<string>> Values)>();
                var compilationTask = Task.FromResult(false);
                string? newCompilationKey = null;
                for (var index = 0; index < facetFields.Length; index++)
                {
                    var f = facetFields[index];
                    var fq = CopyQuery(q);
                    var filterName = FilterName(f, useAlbumArtists);
                    // Columns filter left to right, as in iTunes: a column narrows only by the columns to its left,
                    // so picking something further right never changes (or drops a choice in) the columns before it.
                    ClearFiltersFrom(fq, facetFields, index, useAlbumArtists);
                    token.ThrowIfCancellationRequested();
                    // Sorting and pagination do not affect facet membership.
                    fq.Offset = 0; fq.Limit = 1; fq.SortBy = "Title"; fq.Desc = false; fq.Sorts.Clear();
                    if (f == "Artist" && groupCompilations)
                    {
                        fq.Artist = null; fq.Artists.Clear(); fq.CompilationArtistGroup = false;
                        if (useAlbumArtists) { fq.AlbumArtist = null; fq.AlbumArtists.Clear(); }
                        var compilationStates = fq.CompilationStates.ToList();
                        fq.CompilationStates = compilationStates.Count > 0 ? compilationStates.ToList() : new List<int> { 0 };
                        var compilationQuery = CopyQuery(fq);
                        compilationQuery.CompilationStates = compilationStates.Count > 0 ? compilationStates.ToList() : new List<int> { 1 };
                        if (selectedClient != null)
                            compilationTask = Task.FromResult((await selectedClient.BrowseAsync(compilationQuery, token)).Summary.Tracks > 0);
                        else
                        {
                            var compilationKey = JsonSerializer.Serialize(compilationQuery);
                            if (databaseVersion >= 0 && compilationFacetCache.TryGetValue(compilationKey, out var available))
                                compilationTask = Task.FromResult(available);
                            else
                            {
                                compilationTask = Task.Run(() => store.HasMatchingTracks(compilationQuery, token), token);
                                if (databaseVersion >= 0) newCompilationKey = compilationKey;
                            }
                        }
                    }
                    var cacheKey = filterName + JsonSerializer.Serialize(fq);
                    if (selectedClient == null && databaseVersion >= 0 && facetCache.TryGetValue(cacheKey, out var cached)) facets[f] = cached;
                    else if (selectedClient == null) facetTasks.Add((f, cacheKey, Task.Run(() => store.GetFacets(filterName, fq, token), token)));
                    else facets[f] = await selectedClient.GetFacetsAsync(filterName, fq, token);
                }
                await Task.WhenAll(facetTasks.Select(task => (Task)task.Values).Append(summaryTask).Append(tracksTask).Append(groupsTask).Append(compilationTask));
                if (newCompilationKey != null)
                {
                    if (compilationFacetCache.Count >= 128) compilationFacetCache.Clear();
                    compilationFacetCache[newCompilationKey] = compilationTask.Result;
                }
                foreach (var (field, cacheKey, values) in facetTasks)
                {
                    facets[field] = values.Result;
                    if (databaseVersion >= 0) { if (facetCache.Count >= 128) facetCache.Clear(); facetCache[cacheKey] = values.Result; }
                }
                return (summary: summaryTask.Result, tracks: tracksTask.Result, facets, groups: groupsTask.Result, groupColumn, compilationBucketAvailable: compilationTask.Result, sharedTracks);
            });
            if (version != refreshVersion || closing)
                return;
            token.ThrowIfCancellationRequested();
            total = data.summary.Tracks;
            var applyFacets = loadFacets && (FacetScroller.Visibility == Visibility.Visible || restoringSavedFacets || pendingFacetSelections.Count > 0);
            facetsNeedRefresh = !applyFacets;
            changing = true;
            try
            {
                foreach (var field in applyFacets ? facetFields : Array.Empty<string>())
                {
                    var list = facetLists[field];
                    var old = SelectedValues(list);
                    if (old.Count == 0 && pendingFacetSelections.TryGetValue(field, out var pending)) old = pending;
                    var values = data.facets.GetValueOrDefault(field) ?? Array.Empty<string>();
                    // The same list as last time (kept while the library hasn't changed, as after each song played) is already showing:
                    // rebuilding its thousands of rows would cost time on the UI thread and scroll the list back to the top.
                    var shown = (values, field == "Artist" && data.compilationBucketAvailable);
                    if (list.Tag is (IReadOnlyList<string> shownValues, bool shownCompilations) && ReferenceEquals(shownValues, values) && shownCompilations == shown.Item2 && !pendingFacetSelections.ContainsKey(field))
                    {
                        if (list.SelectedItems.Count == 0) list.SelectedIndex = 0;
                        continue;
                    }
                    list.Tag = shown;
                    var choices = new[] { new FacetChoice($"All ({FacetCount(values) + (field == "Artist" && data.compilationBucketAvailable ? 1 : 0):N0})", null, true) }
                        .Concat(values.Select(value => new FacetChoice(string.IsNullOrWhiteSpace(value) ? "(Blank)" : value, value)))
                        .Concat(field == "Artist" && data.compilationBucketAvailable ? new[] { new FacetChoice("Compilations", CompilationFacetValue) } : Array.Empty<FacetChoice>()).ToArray();
                    list.ItemsSource = choices;
                    list.SelectedItems.Clear();
                    var found = old.Select(value => choices.FirstOrDefault(choice => !choice.IsAll && choice.Value == value)).Where(choice => choice != null).Cast<FacetChoice>().ToArray();
                    if (found.Length == 0) list.SelectedIndex = 0; else { foreach (var choice in found) list.SelectedItems.Add(choice); restorePendingSelections |= pendingFacetSelections.ContainsKey(field); }
                    // A choice further right that the columns to its left no longer offer is dropped, so the songs are read again without it.
                    restorePendingSelections |= found.Length < old.Count;
                }
                if (applyFacets) pendingFacetSelections.Clear();
            }
            finally { changing = false; }
            // Changing the selection would end an edit that started while this refresh was running, so leave the list alone until it ends.
            if (inlineEditing) { inlineEditsPending = true; return; }
            tracksNeedRefresh = !loadTracks || TracksView.Visibility != Visibility.Visible;
            if (!tracksNeedRefresh)
            {
                page = data.tracks;
                remoteRows.Clear(); foreach (var shared in data.sharedTracks) remoteRows[shared.Id] = shared;
                var selectedKeys = TracksGrid.SelectedItems.Cast<TrackRow>().Select(row => (row.Track.Id, row.Track.PlaylistPosition)).ToHashSet();
                var rows = page.Select(t => new TrackRow(t, data.groupColumn, data.groups)).ToList();
                if (selectedClient == null) AssignAlbumBlocks(rows);
                // A reorder renumbers the playlist, so the moved tracks are found again by their new positions.
                var movedPositions = reselectPlaylistPositions; reselectPlaylistPositions = null;
                // Every matching song stays selected after an edit or on another page, as long as the search and filters are the same.
                var keepAll = allResultsSelected && selectedClient == null && movedPositions == null && rows.Count > 0 && JsonSerializer.Serialize(Query(false)) == allResultsQueryKey;
                keepAllResultsSelected = keepAll;
                try
                {
                    TracksGrid.SelectedItems.Clear();
                    TracksGrid.ItemsSource = rows;
                    UpdateSortControls();
                    if (keepAll) TracksGrid.SelectAll();
                    else
                    {
                        allResultsSelected = false;
                        foreach (var row in rows)
                            if (movedPositions != null ? row.Track.PlaylistPosition is long moved && movedPositions.Contains(moved) : selectedKeys.Contains((row.Track.Id, row.Track.PlaylistPosition))) TracksGrid.SelectedItems.Add(row);
                    }
                }
                finally { keepAllResultsSelected = false; }
                ApplyGrouping();
                // Another playlist or library starts at its top, not wherever the last one was scrolled to.
                if (shownTracksKey != SortViewKey)
                {
                    shownTracksKey = SortViewKey;
                    FindDescendant<ScrollViewer>(TracksGrid)?.ScrollToTop();
                }
                UpdatePlayingMarkers(force: true);
                if (AlbumBlocksActive) _ = LoadAlbumTotalsAsync(q, rows, version);
                trackPageText = total == 0 ? "" : $"{offset + 1:N0}–{offset + page.Count:N0} of {total:N0}";
            }
            viewSummary = $"{total:N0} {(total == 1 ? "song" : "songs")} · {FormatBytes(data.summary.FileSizeBytes)} · {FormatLibraryDuration(data.summary.DurationMs)}";
            viewTotals = data.summary;
            UpdateSelectAllResults();
            UpdateSummary();
            UpdatePageFooter();
            var p = playlists.FirstOrDefault(p => p.Id == playlistId);
            // A playlist says what it is and what it holds under its name; a shared library says it can't be changed.
            var subtitle = RemoteView ? "Read-only · Drag to your desktop, a folder, your library, or a playlist to copy."
                : p == null ? "" : $"{(p.IsSmart ? "Smart playlist" : "Playlist")} · {total:N0} {(total == 1 ? "song" : "songs")} · {FormatLibraryDuration(data.summary.DurationMs)}";
            ViewSubtitle.Text = subtitle; ViewSubtitle.Visibility = subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateFilterChips();
            RefreshSelectionButton.Visibility = !RemoteView && p?.HasRandomLimit == true ? Visibility.Visible : Visibility.Collapsed;
            RemoveOccurrencesMenuItem.Visibility = MoveOccurrenceUpMenuItem.Visibility = MoveOccurrenceDownMenuItem.Visibility = !RemoteView && p is { IsFolder: false, IsSmart: false } ? Visibility.Visible : Visibility.Collapsed;
            if (p?.IsSmart == true && string.IsNullOrEmpty(p.SmartQueryJson)) ViewSubtitle.ToolTip = "Imported smart playlist: showing its last exported membership. Original iTunes rules are preserved; automatic evaluation of those rules is not yet supported.";
            else ViewSubtitle.ToolTip = p is { IsSmart: false, IsFolder: false } ? "Sort by # (playlist order), then drag songs to rearrange this playlist." : null;
            // Only a library with no songs at all needs this: a search, filter or empty section showing nothing doesn't.
            if (total == 0 && p == null && !RemoteView && searchEmptyLibraryHint && store.CountTracks() == 0) { searchEmptyLibraryHint = false; ShowNotice("Import your iTunes XML or add audio files from the File menu to begin. Your existing audio files stay in place."); }
            if (!busy)
                Status.Text = string.IsNullOrEmpty(xmlError) ? "Ready" : xmlError;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (token.IsCancellationRequested && e.SqliteErrorCode == 9) { }
        catch (Exception e) { Report(e); }
        finally { refreshGate.Release(); if (ReferenceEquals(refreshCancellation, refreshSource)) refreshCancellation = null; refreshSource.Dispose(); }
        // After the list is showing, so the check never delays it.
        if (!RemoteView) _ = UpdateMediaSectionsAsync();
        if (restorePendingSelections) await RefreshAsync();
    }
    static TrackQuery CopyQuery(TrackQuery q) => JsonSerializer.Deserialize<TrackQuery>(JsonSerializer.Serialize(q))!;
    /// <summary>What a list read for <paramref name="query"/> depends on: catalog edits, or any change at all when it filters on plays
    /// (a playlist's rules may). Null when that can't be told, so the list isn't kept.</summary>
    string? LibraryVersionFor(TrackQuery query)
    {
        var playDependent = query.PlayCounts.Count > 0 || query.SkipCounts.Count > 0 || query.LastPlayedDays.Count > 0 || query.MinimumPlayCount.HasValue || query.MaximumPlayCount.HasValue
            || !string.IsNullOrWhiteSpace(query.Search) && query.SearchField is "All" or "Play count" or "Skip count" or "Last played"
            || query.PlaylistId.HasValue || query.RuleGroup != null;
        if (!playDependent) return $"catalog:{store.GetCatalogVersion()}";
        return xmlMonitor == null ? null : $"data:{xmlMonitor.Version}";
    }
    string SortViewKey => RemoteView ? "shared:" + remoteTicket!.LibraryId : playlistId.HasValue ? "playlist:" + playlistId.Value.ToString(CultureInfo.InvariantCulture) : mediaView != MediaCategories.Music ? "section:" + mediaView : "library";
    void RememberViewSort()
    {
        settings.ViewSorts ??= new();
        settings.ViewSorts[SortViewKey] = sortTerms.Count > 0 ? sortTerms.ToList() : new List<SortTerm> { new(sortBy, desc) };
    }
    void RestoreViewSort()
    {
        settings.ViewSorts ??= new();
        sortTerms.Clear();
        if (settings.ViewSorts.TryGetValue(SortViewKey, out var saved) && saved is { Count: > 0 }) sortTerms.AddRange(saved);
        // Voice memos are named by when they were recorded, so the newest come first until another order is chosen.
        else if (!playlistId.HasValue && !RemoteView && mediaView == MediaCategories.VoiceMemo) sortTerms.Add(new SortTerm("DateAdded", true));
        else if (!playlistId.HasValue && settings.SortTerms is { Count: > 0 } && settings.SortTerms.All(term => term.Field != "PlaylistOrder")) sortTerms.AddRange(settings.SortTerms);
        else sortTerms.Add(new SortTerm(playlists.Any(p => p.Id == playlistId && p.IsSmart) ? "PlaylistOrder" : "Album"));
        sortBy = sortTerms[0].Field; desc = sortTerms[0].Desc;
    }
    int artworkRequest;
    async void Tracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Picking fewer than the whole page ends the choice of every matching song.
        if (allResultsSelected && !keepAllResultsSelected && TracksGrid.SelectedItems.Count < TracksGrid.Items.Count) allResultsSelected = false;
        UpdateSelectAllResults();
        UpdateSummary(); QueueRowShapes(); var request = ++artworkRequest; var track = TracksGrid.SelectedItem is TrackRow { Track: var first } ? first : null;
        SelectedArtwork.Source = null; SelectedArtworkPanel.Visibility = Visibility.Collapsed;
        if (track == null) return;
        try
        {
            // Decoded off the UI thread at the panel's size; a full-size cover took long enough to decode that moving through the list stuttered.
            var pixels = VisualAlbumsWindow.ArtworkPixelWidth(400, VisualTreeHelper.GetDpi(this).DpiScaleX);
            var bitmap = await Task.Run(() => AudioTagWriter.ReadArtwork(track.Location) is { } bytes && request == artworkRequest ? AlbumArtLoader.DecodeImage(bytes, pixels) : null);
            if (request == artworkRequest && bitmap != null) { SelectedArtwork.Source = bitmap; SelectedArtworkPanel.Visibility = Visibility.Visible; }
        }
        catch { if (request == artworkRequest) SelectedArtwork.Source = null; }
    }
    bool searchEmptyLibraryHint = true;
    /// <summary>The footer says what the view holds; while more than one song is selected it sums up the selection instead.</summary>
    void UpdateSummary()
    {
        if (allResultsSelected && viewTotals is { } totals && TracksView.Visibility == Visibility.Visible)
        {
            SummaryStrong.Text = $"All {totals.Tracks:N0} selected";
            Summary.Text = $"   {FormatLibraryDuration(totals.DurationMs)} · {FormatBytes(totals.FileSizeBytes)}";
            return;
        }
        var selected = TracksView.Visibility == Visibility.Visible && TracksGrid.SelectedItems.Count > 1 ? PageSelection() : (IReadOnlyCollection<Track>)Array.Empty<Track>();
        if (selected.Count <= 1) { SummaryStrong.Text = ""; Summary.Text = viewSummary; return; }
        var count = selected.Count;
        long bytes = 0, duration = 0;
        foreach (var track in selected) { bytes += Math.Max(0, track.FileSizeBytes); duration += Math.Max(0, track.DurationMs); }
        SummaryStrong.Text = $"{count:N0} selected";
        Summary.Text = $"   {FormatLibraryDuration(duration)} · {FormatBytes(bytes)}";
    }
    /// <summary>One chip per filter in force (the search and each column browser field), each with a button that clears just that filter.</summary>
    void UpdateFilterChips()
    {
        FilterChips.Children.Clear();
        var search = SearchBox.Text.Trim();
        if (search.Length > 0)
        {
            var field = SearchField.SelectedItem is ComboBoxItem { Tag: string tag } item && tag != "All" ? item.Content?.ToString() ?? "Search" : "Search";
            AddChip($"{field}: {search}", "Clear search", () => { SearchBox.Text = ""; });
        }
        foreach (var (field, list) in facetLists)
        {
            var chosen = list.SelectedItems.OfType<FacetChoice>().Where(choice => !choice.IsAll).ToArray();
            if (chosen.Length == 0) continue;
            var label = field == "Artist" && UseAlbumArtists.IsChecked == true ? "Album artist" : FacetOptions.First(option => option.Field == field).Label;
            var text = $"{label}: {chosen[0].Label}" + (chosen.Length > 1 ? $" +{chosen.Length - 1:N0}" : "");
            var target = list;
            AddChip(text, $"Clear {label.ToLowerInvariant()} filter", () => { target.SelectedItems.Clear(); if (target.Items.Count > 0) target.SelectedIndex = 0; });
        }
    }
    void AddChip(string text, string clearName, Action clear)
    {
        var chip = new Border { Style = (Style)FindResource("FilterChip"), ToolTip = text };
        var row = new DockPanel();
        var close = new Button { Style = (Style)FindResource("ChipCloseButton"), Margin = new Thickness(6, 0, 0, 0), ToolTip = clearName };
        System.Windows.Automation.AutomationProperties.SetName(close, clearName);
        close.Click += (_, _) => clear();
        DockPanel.SetDock(close, Dock.Right); row.Children.Add(close);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis });
        chip.Child = row;
        FilterChips.Children.Add(chip);
    }
    string SelectedGroupField() => (GroupBy.SelectedItem as ComboBoxItem) is { } item ? (string?)item.Tag ?? item.Content?.ToString() ?? "None" : "None";
    async Task ReloadPlaylistsAsync()
    {
        playlists = await Task.Run(() => store.GetPlaylists());
        changing = true;
        try
        {
            PlaylistsTree.Items.Clear();
            var nodes = playlists.ToDictionary(p => p.Id, p => new TreeViewItem
            {
                Header = SidebarLabel(p.IsFolder ? FolderGlyph : p.IsSmart ? SmartPlaylistGlyph : PlaylistGlyph, p.Name),
                Tag = p,
                // Folders open as they were left.
                IsExpanded = !(p.IsFolder && settings.CollapsedPlaylistFolders?.Contains(p.Id) == true),
                ToolTip = p.Name + "\n" + (p.IsSmart
                    ? string.IsNullOrEmpty(p.SmartQueryJson)
                        ? "Imported iTunes smart playlist — shows its saved membership; original rules are preserved but not evaluated."
                        : "WBTunes smart playlist — updates from its saved filters."
                    : p.IsFolder ? "Playlist folder" : "Playlist"),
                AllowDrop = true
            });
            foreach (var p in playlists)
            {
                var n = nodes[p.Id];
                var parents = playlists.Where(x => x.IsFolder && x.PersistentId == p.ParentPersistentId && x.Id != p.Id).ToArray();
                var parent = parents.FirstOrDefault(x => x.LibraryId == p.LibraryId) ?? (parents.Length == 1 ? parents[0] : null);
                var visited = new HashSet<long> { p.Id };
                var check = parent;
                while (check != null)
                {
                    if (!visited.Add(check.Id))
                    {
                        parent = null;
                        break;
                    }
                    check = playlists.FirstOrDefault(x => x.IsFolder && x.LibraryId == check.LibraryId && x.PersistentId == check.ParentPersistentId);
                }
                if (parent != null)
                    nodes[parent.Id].Items.Add(n);
                else
                    PlaylistsTree.Items.Add(n);
                if (p.Id == playlistId)
                    n.IsSelected = true;
            }
        }
        finally { changing = false; }
        MarkOpenPlaylist();
    }
    /// <summary>Remembers which playlist folders are collapsed, so the sidebar reopens as it was left.</summary>
    void PlaylistFolder_Toggled(object sender, RoutedEventArgs e)
    {
        if (!changing) MarkOpenPlaylist();
        if (changing || e.OriginalSource is not TreeViewItem { Tag: Playlist { IsFolder: true } folder } node) return;
        settings.CollapsedPlaylistFolders ??= new();
        var changed = node.IsExpanded ? settings.CollapsedPlaylistFolders.Remove(folder.Id) : !settings.CollapsedPlaylistFolders.Contains(folder.Id);
        if (!node.IsExpanded && changed) settings.CollapsedPlaylistFolders.Add(folder.Id);
        if (changed) SaveSettings();
    }
    async void AllAudio_Click(object sender, RoutedEventArgs e)
    {
        ++navigationRequest;
        LeaveDiscover();
        await ShowAllAudioAsync(MediaCategories.Music);
        MarkCurrentSection();
    }
    /// <summary>Shows the local library: its music, or with <paramref name="category"/> another section such as Audiobooks.</summary>
    async Task ShowAllAudioAsync(string? category = null)
    {
        RememberViewSort();
        if (category != null) mediaView = category;
        playlistId = null; remoteTicket = null; remoteClient = null; remoteRows.Clear(); MarkCurrentLibrary();
        changing = true; if (PlaylistsTree.SelectedItem is TreeViewItem selectedNode) selectedNode.IsSelected = false; changing = false;
        // Coming from a playlist or a shared library, unless a section was just clicked and is already highlighted.
        if (LibraryNavigation.SelectedItem == null) MarkCurrentSection();
        ViewTitle.Text = mediaView switch { MediaCategories.Audiobook => "Audiobooks", MediaCategories.VoiceMemo => "Voice Memos", _ => settings.LibraryName };
        offset = 0;
        RestoreViewSort(); UpdateSortControls();
        ResetFilters();
        await RefreshAsync();
    }
    async void Playlist_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (changing)
            return;
        if ((e.NewValue as TreeViewItem)?.Tag is Playlist p)
        {
            if (p.IsFolder)
                return;
            ++navigationRequest;
            // Playlists always show as a song list, whichever library view was open.
            if (DiscoverOpen || settings.VisualLibraryView) SetLibraryView(false, save: false);
            RememberViewSort();
            playlistId = p.Id; remoteTicket = null; remoteClient = null; remoteRows.Clear(); MarkCurrentLibrary(); MarkCurrentSection();
            ViewTitle.Text = p.Name;
            offset = 0;
            RestoreViewSort();
            UpdateSortControls();
            ResetFilters();
            await RefreshAsync();
        }
    }
    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        if (albumScope != null && SearchBox.Text != albumScope.Album) { albumScope = null; UpdateSortControls(); }
        // Searching from Discover shows the matching songs.
        if (SearchBox.Text.Length > 0 && SearchBox.IsKeyboardFocusWithin) LeaveDiscover();
        refreshCancellation?.Cancel();
        searchTimer.Stop();
        searchTimer.Start();
    }
    async void SearchField_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        settings.SearchField = SearchField.SelectedItem is ComboBoxItem item ? (string)item.Tag : "All";
        UpdateSearchPlaceholder();
        if (albumScope != null && settings.SearchField != "Album") { albumScope = null; UpdateSortControls(); }
        SaveViewSettings(); offset = 0; await RefreshAsync();
    }
    async void Facet_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (changing || !IsLoaded)
            return;
        if (sender is ListBox list)
        {
            changing = true;
            try { var selectedAll = list.SelectedItems.OfType<FacetChoice>().FirstOrDefault(choice => choice.IsAll); if (selectedAll != null && list.SelectedItems.Count > 1) { list.SelectedItems.Clear(); list.SelectedIndex = 0; } else if (selectedAll != null && list.SelectedItems.Count > 1) list.SelectedItems.Remove(selectedAll); }
            finally { changing = false; }
        }
        SaveViewSettings();
        offset = 0;
        await RefreshAsync();
    }
    void ResetFilters()
    {
        changing = true;
        foreach (var l in facetLists.Values) { l.SelectedItems.Clear(); l.SelectedIndex = 0; }
        SearchBox.Text = "";
        settings.SearchText = ""; settings.BrowserSelections ??= new(); settings.BrowserSelections.Clear();
        albumScope = null; UpdateSortControls();
        searchTimer.Stop();
        changing = false;
        SaveViewSettings();
    }
    async void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        ResetFilters();
        offset = 0;
        await RefreshAsync();
    }
    async void Tracks_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var field = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(field))
            return;
        var previous = sortTerms.FirstOrDefault(t => t.Field == field);
        desc = previous != null ? !previous.Desc : sortBy == field && !desc;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            sortTerms.Clear();
        else
            sortTerms.RemoveAll(t => t.Field == field);
        sortTerms.Add(new SortTerm(field, desc));
        sortBy = sortTerms[0].Field;
        desc = sortTerms[0].Desc;
        if (albumScope != null) albumScope = albumScope with { InAlbumOrder = false };
        UpdateSortControls();
        RememberViewSort(); SaveSettings();
        offset = 0;
        await RefreshAsync();
    }
    void UpdateSortControls()
    {
        if (TracksGrid == null) return;
        foreach (var column in TracksGrid.Columns)
        {
            if (column.SortMemberPath == "PlaylistOrder")
            {
                var orderedPlaylist = playlists.Any(p => p.Id == playlistId && !p.IsFolder);
                if (orderedPlaylist && column.Visibility != Visibility.Visible) { column.Visibility = Visibility.Visible; column.DisplayIndex = 0; }
                else if (!orderedPlaylist) column.Visibility = Visibility.Collapsed;
            }
            var term = sortTerms.FirstOrDefault(t => t.Field == column.SortMemberPath);
            if (term == null && sortTerms.Count == 0 && sortBy == column.SortMemberPath) term = new SortTerm(sortBy, desc);
            if (albumScope is { InAlbumOrder: true }) term = null;
            column.SortDirection = term == null ? null : term.Desc ? ListSortDirection.Descending : ListSortDirection.Ascending;
        }
    }
    async void AlbumArtists_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        changing = true;
        foreach (var list in facetLists.Values) { list.SelectedItems.Clear(); list.SelectedIndex = 0; }
        RebuildFacets();
        changing = false;
        settings.UseAlbumArtists = UseAlbumArtists.IsChecked == true;
        SaveViewSettings();
        dlnaServer?.SetCatalogOptions(DlnaCatalogOptions);
        offset = 0;
        await RefreshAsync();
    }
    async void GroupCompilations_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        settings.GroupCompilations = GroupCompilations.IsChecked == true;
        SaveViewSettings();
        dlnaServer?.SetCatalogOptions(DlnaCatalogOptions);
        offset = 0;
        await RefreshAsync();
    }
    void ChooseFacets_Click(object sender, RoutedEventArgs e)
    {
        var selected = Dialogs.MultiSelect(this, "Column Browser fields", "Choose the fields shown as filters.", FacetOptions.Select(f => (f.Field, f.Label)), settings.VisibleFacetFields);
        if (selected == null) return;
        SaveViewSettings();
        pendingFacetSelections = settings.BrowserSelections.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal);
        settings.VisibleFacetFields = selected.ToList(); RebuildFacets(); SaveSettings(); offset = 0; _ = RefreshAsync();
    }
    void RebuildFacets()
    {
        if (FacetGrid == null) return;
        settings.VisibleFacetFields ??= new() { "Genre", "Artist", "Album", "Composer", "Grouping" };
        facetLists.Clear(); facetOrder.Clear(); FacetGrid.Children.Clear(); FacetGrid.ColumnDefinitions.Clear();
        var fields = settings.VisibleFacetFields.Where(f => FacetOptions.Any(x => x.Field == f)).Distinct().ToList();
        if (fields.Count == 0) fields.Add("Genre");
        settings.VisibleFacetFields = fields.ToList();
        if (UseAlbumArtists.IsChecked == true && fields.Contains("Artist") && fields.Contains("AlbumArtist")) fields.Remove("AlbumArtist");
        settings.FacetWidths ??= new(StringComparer.Ordinal);
        FacetGrid.Width = Math.Max(fields.Count * 175 + Math.Max(0, fields.Count - 1) * 5, FacetScroller.ActualWidth);
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var label = FacetOptions.First(x => x.Field == field).Label;
            var savedWidth = settings.FacetWidths.GetValueOrDefault(field);
            FacetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(savedWidth > 0 ? savedWidth : 1, GridUnitType.Star), MinWidth = 170 });
            var list = new ListBox { SelectionMode = SelectionMode.Extended, DisplayMemberPath = nameof(FacetChoice.Label), ItemContainerStyle = FacetItemStyle };
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            list.SelectionChanged += Facet_Changed;
            if (field == "Album") list.PreviewKeyDown += AlbumFacet_KeyDown;
            list.ContextMenu = BrowserMenu; list.PreviewMouseRightButtonDown += Facet_RightClick;
            list.PreviewMouseLeftButtonDown += Facet_Pressed; list.PreviewMouseLeftButtonUp += Facet_Released; list.PreviewMouseMove += Facet_Move;
            var group = new GroupBox { Header = field == "Artist" && UseAlbumArtists.IsChecked == true ? "Album artist" : label, Content = list };
            Grid.SetColumn(group, i * 2); FacetGrid.Children.Add(group); facetLists[field] = list; facetOrder.Add(field);
            if (i < fields.Count - 1)
            {
                // A hairline between columns that is also the handle for resizing them.
                FacetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9), MinWidth = 9, MaxWidth = 9 });
                var splitter = new GridSplitter { Width = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ShowsPreview = false, Focusable = false, Cursor = System.Windows.Input.Cursors.SizeWE, ToolTip = "Drag to resize browser columns", Template = FacetDividerTemplate };
                Grid.SetColumn(splitter, i * 2 + 1); FacetGrid.Children.Add(splitter);
                splitter.DragCompleted += (_, _) =>
                {
                    for (var j = 0; j < fields.Count; j++) settings.FacetWidths[fields[j]] = FacetGrid.ColumnDefinitions[j * 2].ActualWidth;
                    SaveSettings();
                };
            }
        }
        LayoutFacets();
    }
    /// <summary>A value in the column browser: 24px tall, bold while chosen.</summary>
    static Style? facetItemStyle;
    static Style FacetItemStyle => facetItemStyle ??= CreateFacetItemStyle();
    static Style CreateFacetItemStyle()
    {
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.FindResource(typeof(ListBoxItem)));
        style.Setters.Add(new Setter(MinHeightProperty, 24d));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(FontWeightProperty, FontWeights.SemiBold));
        style.Triggers.Add(selected);
        style.Seal();
        return style;
    }
    static ControlTemplate? facetDividerTemplate;
    static ControlTemplate FacetDividerTemplate => facetDividerTemplate ??= CreateFacetDividerTemplate();
    static ControlTemplate CreateFacetDividerTemplate()
    {
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetValue(WidthProperty, 1d); line.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); line.SetValue(MarginProperty, new Thickness(0, 2, 0, 6));
        line.SetResourceReference(Border.BackgroundProperty, "Divider");
        root.AppendChild(line);
        var template = new ControlTemplate(typeof(GridSplitter)) { VisualTree = root };
        template.Seal();
        return template;
    }
    void FacetScroller_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutFacets();
    void LayoutFacets()
    {
        if (FacetGrid == null || FacetScroller == null || FacetGrid.ColumnDefinitions.Count == 0) return;
        var minimum = facetLists.Count * 170d + Math.Max(0, facetLists.Count - 1) * 5;
        // ViewportWidth still holds the old size while SizeChanged runs; the scroller has no padding or vertical bar, so its own width is the room.
        var available = FacetScroller.ActualWidth;
        FacetGrid.Width = Math.Max(minimum, available);
    }
    void ColumnsMenu_Opened(object sender, RoutedEventArgs e)
    {
        PopulateColumnMenu(sender as ItemsControl);
    }
    void AutoSizeColumns_Click(object sender, RoutedEventArgs e)
    {
        foreach (var column in SongColumns) column.Width = DataGridLength.Auto;
        Dispatcher.BeginInvoke(SaveSettings, DispatcherPriority.Loaded);
    }
    void ColumnHeader_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGridColumnHeader header) return;
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            // The artwork column keeps the cover's width.
            var sizable = header.Column != null && header.Column != ArtworkGutterColumn;
            var sizeColumn = new MenuItem { Header = "Auto Size Column", IsEnabled = sizable, Style = (Style)FindResource("ColumnChecklistItem") };
            sizeColumn.Click += (_, _) => { if (header.Column != null) { header.Column.Width = DataGridLength.Auto; Dispatcher.BeginInvoke(SaveSettings, DispatcherPriority.Loaded); } };
            var sizeAll = new MenuItem { Header = "Auto Size All Columns", Style = (Style)FindResource("ColumnChecklistItem") };
            sizeAll.Click += AutoSizeColumns_Click;
            var setWidth = new MenuItem { Header = "Set Column Width…", IsEnabled = sizable, Style = (Style)FindResource("ColumnChecklistItem") };
            setWidth.Click += (_, _) =>
            {
                if (header.Column == null) return;
                var value = Dialogs.Text(this, "Column width", "Width in pixels (30–2000)", Math.Round(header.Column.ActualWidth).ToString(CultureInfo.InvariantCulture));
                if (value == null) return;
                if (!double.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var width) || width < 30 || width > 2000) { MessageBox.Show(this, "Enter a width from 30 to 2000 pixels."); return; }
                header.Column.Width = new DataGridLength(width); Dispatcher.BeginInvoke(SaveSettings, DispatcherPriority.Loaded);
            };
            menu.Items.Add(sizeColumn); menu.Items.Add(sizeAll); menu.Items.Add(setWidth); menu.Items.Add(new Separator());
            PopulateColumnMenu(menu, clear: false);
        };
        header.ContextMenu = menu;
    }
    void SetSongColumns(bool compact)
    {
        foreach (var column in SongColumns)
        {
            if (column.SortMemberPath == "PlaylistOrder") continue;
            var visible = column.SortMemberPath switch
            {
                "Title" or "Artist" or "Album" or "TrackNumber" or "DurationMs" or "Genre" or "Year" or "PlayCount" or "Rating" => true,
                "DiscNumber" or "FileSizeBytes" or "Composer" or "Grouping" or "AlbumArtist" or "DateAdded" or "LastPlayed" or "Location" => !compact,
                _ => false
            };
            column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void PopulateColumnMenu(ItemsControl? parent, bool clear = true)
    {
        if (parent == null) return;
        if (clear) parent.Items.Clear();
        foreach (var compact in new[] { true, false })
        {
            var preset = new MenuItem
            {
                Header = compact ? "Compact columns" : "Detailed columns",
                ToolTip = compact ? "Show nine common song fields" : "Also show disc, file size, composer, grouping, album artist, dates and location",
                Style = (Style)FindResource("ColumnChecklistItem")
            };
            preset.Click += (_, _) => { SetSongColumns(compact); SaveSettings(); };
            parent.Items.Add(preset);
        }
        parent.Items.Add(new Separator());
        var orderedPlaylist = playlists.Any(p => p.Id == playlistId && !p.IsFolder);
        foreach (var column in SongColumns.Where(c => c.SortMemberPath != "PlaylistOrder" || orderedPlaylist).OrderBy(c => Convert.ToString(c.Header), StringComparer.CurrentCultureIgnoreCase).ToArray())
        {
            var item = new MenuItem { Header = column.Header, IsCheckable = true, IsChecked = column.Visibility == Visibility.Visible, Tag = column, StaysOpenOnClick = true, Style = (Style)FindResource("ColumnChecklistItem") };
            item.Click += (_, _) => { var col = (DataGridColumn)item.Tag; if (item.IsChecked || SongColumns.Count(c => c.Visibility == Visibility.Visible) > 1) { col.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed; SaveSettings(); } else item.IsChecked = true; };
            parent.Items.Add(item);
        }
    }
    void GroupBy_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        if (!changing) { settings.GroupBy = SelectedGroupField(); SaveSettings(); offset = 0; _ = RefreshAsync(); }
        ApplyGrouping();
    }
    void ApplyGrouping()
    {
        if (TracksGrid.ItemsSource == null)
            return;
        var blocks = AlbumBlocksActive;
        ArtworkGutterColumn.Visibility = blocks ? Visibility.Visible : Visibility.Collapsed;
        // Hover and selection fills start after the covers' column, so a cover sits on the plain card.
        RowShape.SetInset(TracksGrid, blocks ? new Thickness(ArtworkGutterColumn.Width.Value, 0, 0, 0) : new Thickness(0));
        if (blocks && ArtworkGutterColumn.DisplayIndex != 0) ArtworkGutterColumn.DisplayIndex = 0;
        var v = CollectionViewSource.GetDefaultView(TracksGrid.ItemsSource);
        v.GroupDescriptions.Clear();
        var field = SelectedGroupField();
        if (blocks)
            v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TrackRow.Block)));
        else if (field != null && field != "None")
            v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TrackRow.GroupLabel)));
    }
    /// <summary>Every column but the blank one the album covers sit in.</summary>
    IEnumerable<DataGridColumn> SongColumns => TracksGrid.Columns.Where(column => column != ArtworkGutterColumn);
    /// <summary>A list sorted by album, or one album opened from search, shows each album under its own heading with its cover.
    /// Choosing a Group by field shows that grouping instead, and shared libraries keep the plain list.</summary>
    bool AlbumBlocksActive => settings.AlbumArtworkInSongList && !RemoteView && SelectedGroupField() == "None"
        && (sortBy is "Album" or "AlbumArtist" || albumScope is { InAlbumOrder: true });
    /// <summary>Gives the songs of each album on the page one shared block, which the list groups them by.</summary>
    void AssignAlbumBlocks(IReadOnlyList<TrackRow> rows)
    {
        var compilations = GroupCompilations.IsChecked == true;
        foreach (var album in rows.GroupBy(row => AlbumBlock.Identify(row.Track, compilations).Key, StringComparer.Ordinal))
        {
            var first = album.First().Track;
            var (key, owner, compilation) = AlbumBlock.Identify(first, compilations);
            var block = new AlbumBlock(key, first.Album, owner, compilation, AlbumBlock.ArtistFor(first, compilation), album.Max(row => row.Track.Year), album.Count(), album.Sum(row => Math.Max(0, row.Track.DurationMs)), first.Location, albumArt, album.Count());
            foreach (var row in album) row.Block = block;
        }
    }
    /// <summary>The page holds 500 songs, so an album at its start or end may be cut short; the headings show the whole album's totals.</summary>
    async Task LoadAlbumTotalsAsync(TrackQuery query, IReadOnlyList<TrackRow> rows, int version)
    {
        var blocks = rows.Select(row => row.Block).OfType<AlbumBlock>().Distinct().ToArray();
        var compilations = GroupCompilations.IsChecked == true;
        var token = lifetime.Token;
        try
        {
            var totals = await Task.Run(() => store.GetAlbumBlockStats(query, compilations, blocks.Select(block => block.Album).ToArray(), token), token);
            if (version != refreshVersion || closing) return;
            var byKey = new Dictionary<string, LibraryStore.AlbumBlockStats>(StringComparer.Ordinal);
            foreach (var album in totals) byKey.TryAdd(AlbumBlock.KeyOf(album.Album, album.Owner, album.Compilation), album);
            foreach (var block in blocks)
                if (byKey.TryGetValue(block.Key, out var album)) block.SetTotals(album.Year, album.Tracks, album.DurationMs);
        }
        catch (OperationCanceledException) { }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* The headings keep the totals of the songs on this page. */ }
    }
    /// <summary>Marks the playing song in bold and its album's heading with a speaker; checked on the player's timer, so every way of changing songs is covered.</summary>
    void UpdatePlayingMarkers(bool force = false)
    {
        var playing = RemoteView || sharedPlaybackClient != null ? null : current?.Id;
        if (!force && playing == markedPlayingTrack) return;
        markedPlayingTrack = playing;
        if (TracksGrid.ItemsSource is not IReadOnlyList<TrackRow> rows) return;
        var playingBlocks = new HashSet<AlbumBlock>();
        foreach (var row in rows)
        {
            row.IsPlaying = playing.HasValue && row.Track.Id == playing.Value;
            if (row.IsPlaying && row.Block != null) playingBlocks.Add(row.Block);
        }
        foreach (var block in rows.Select(row => row.Block).OfType<AlbumBlock>().Distinct()) block.IsPlaying = playingBlocks.Contains(block);
    }
    static AlbumBlock? BlockOf(object sender) => (sender as FrameworkElement)?.DataContext is CollectionViewGroup { Name: AlbumBlock block } ? block : null;
    async void AlbumBlockPlay_Click(object sender, RoutedEventArgs e) => await PlayAlbumBlockAsync(BlockOf(sender), shuffle: false);
    async void AlbumBlockShuffle_Click(object sender, RoutedEventArgs e) => await PlayAlbumBlockAsync(BlockOf(sender), shuffle: true);
    /// <summary>Plays the album's songs that the list shows, in disc and track order, within the current playlist, filters and search.</summary>
    async Task PlayAlbumBlockAsync(AlbumBlock? block, bool shuffle)
    {
        if (block == null) return;
        try
        {
            var query = VisualAlbumsWindow.AlbumQuery(Query(false), block.Album, block.Owner, block.Compilation, null, GroupCompilations.IsChecked == true);
            var first = (await Task.Run(() => store.QueryQueue(query))).FirstOrDefault();
            if (first != null) await PlayQueryAsync(query, first, shuffle);
        }
        catch (Exception ex) { Report(ex); }
    }
    /// <summary>Clicking a cover selects the album's songs, ready to edit, add to a playlist or drag.</summary>
    void AlbumCover_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CollectionViewGroup album) return;
        TracksGrid.SelectedItems.Clear();
        foreach (var row in album.Items) TracksGrid.SelectedItems.Add(row);
        TracksGrid.Focus();
        e.Handled = true;
    }
    void AlbumArtworkMenu_Click(object sender, RoutedEventArgs e)
    {
        settings.AlbumArtworkInSongList = AlbumArtworkMenu.IsChecked;
        SaveSettings();
        _ = RefreshAsync();
    }
    // The covers sit over the first column, so other columns can't be dragged in front of it.
    void Tracks_ColumnReordered(object? sender, DataGridColumnEventArgs e)
    {
        if (ArtworkGutterColumn.DisplayIndex != 0) ArtworkGutterColumn.DisplayIndex = 0;
    }
    bool AlbumPaging => settings.VisualLibraryView && visualLibrary != null && !RemoteView;
    /// <summary>The footer pages through albums while the album gallery is showing, and through songs otherwise.</summary>
    void UpdatePageFooter()
    {
        if (AlbumPaging)
        {
            PageText.Text = visualLibrary!.PageLabel;
            PreviousPageButton.IsEnabled = visualLibrary.CanPreviousPage; NextPageButton.IsEnabled = visualLibrary.CanNextPage;
        }
        else { PageText.Text = trackPageText; PreviousPageButton.IsEnabled = NextPageButton.IsEnabled = true; }
    }
    async void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        if (AlbumPaging) { visualLibrary!.PreviousPage(); return; }
        offset = Math.Max(0, offset - PageSize);
        await RefreshAsync();
    }
    async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (AlbumPaging) { visualLibrary!.NextPage(); return; }
        if (offset + PageSize < total)
        {
            offset += PageSize;
            await RefreshAsync();
        }
    }
    /// <summary>The selected rows on this page only.</summary>
    List<Track> PageSelection() => TracksGrid.SelectedItems.Cast<TrackRow>().Select(r => r.Track).ToList();
    /// <summary>The songs an action works on: the selected rows, or every song the view matches once the footer's "Select all" link was used.</summary>
    List<Track> Selection()
    {
        if (!allResultsSelected) return PageSelection();
        var query = Query(false);
        var queryKey = JsonSerializer.Serialize(query);
        // The search or filters changed since, so the choice no longer applies.
        if (queryKey != allResultsQueryKey) { allResultsSelected = false; UpdateSelectAllResults(); return PageSelection(); }
        var version = LibraryVersionFor(query);
        if (version != null && allResultsCache is { } cache && cache.Key == queryKey + "|" + version) return cache.Tracks;
        var previousCursor = Mouse.OverrideCursor; Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var tracks = store.QueryTracks(query).ToList();
            allResultsCache = version == null ? null : (queryKey + "|" + version, tracks);
            return tracks;
        }
        finally { Mouse.OverrideCursor = previousCursor; }
    }
    // Every song the view matches, chosen from the footer once a whole page is selected. The page shows 500 at a time.
    bool allResultsSelected, keepAllResultsSelected; string? allResultsQueryKey; (string Key, List<Track> Tracks)? allResultsCache; LibrarySummary? viewTotals;
    bool CanSelectAllResults => !RemoteView && TracksView.Visibility == Visibility.Visible && total > TracksGrid.Items.Count && TracksGrid.Items.Count > 0 && TracksGrid.SelectedItems.Count == TracksGrid.Items.Count;
    /// <summary>Offers every matching song while the whole page is selected, or going back to just the page once they are.</summary>
    void UpdateSelectAllResults()
    {
        if (allResultsSelected && (RemoteView || TracksGrid.Items.Count == 0)) allResultsSelected = false;
        if (allResultsSelected) SelectAllResultsText.Text = "Select only this page";
        else if (CanSelectAllResults) SelectAllResultsText.Text = $"Select all {total:N0} songs";
        SelectAllResultsPanel.Visibility = allResultsSelected || CanSelectAllResults ? Visibility.Visible : Visibility.Collapsed;
        SelectAllResultsLink.ToolTip = allResultsSelected ? "Keep only the songs on this page selected" : "Select every song in this list, not only the 500 on this page, to edit, convert or add them all at once";
    }
    async void SelectAllResults_Click(object sender, RoutedEventArgs e)
    {
        if (allResultsSelected)
        {
            allResultsSelected = false; UpdateSelectAllResults(); UpdateSummary();
            return;
        }
        if (!CanSelectAllResults) return;
        var query = Query(false);
        var queryKey = JsonSerializer.Serialize(query);
        try
        {
            SelectAllResultsLink.IsEnabled = false; Status.Text = $"Selecting {total:N0} songs…";
            var version = LibraryVersionFor(query);
            var tracks = await Task.Run(() => store.QueryTracks(query).ToList());
            if (JsonSerializer.Serialize(Query(false)) != queryKey || !CanSelectAllResults) return;
            allResultsCache = version == null ? null : (queryKey + "|" + version, tracks);
            allResultsQueryKey = queryKey; allResultsSelected = true;
            if (!busy) Status.Text = "Ready";
        }
        catch (Exception ex) { Report(ex); }
        finally { SelectAllResultsLink.IsEnabled = true; UpdateSelectAllResults(); UpdateSummary(); }
    }
    async Task RunJob(string label, Func<Task> action)
    {
        if (busy)
        {
            Status.Text = "Wait for the current library operation to finish.";
            return;
        }
        busy = true; jobSerial++; jobMediaRoot = settings.MediaRoot; jobManageImports = settings.ManageImports;
        jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        jobElapsed.Restart(); phaseElapsed.Restart(); jobCompleted = 0; jobTotal = 0; jobPhase = "";
        JobProgressPanel.Visibility = Visibility.Visible; CancelJob.IsEnabled = true;
        SetJobProgress("Preparing", label, 0, 0); jobTimer.Start();
        Status.Text = label;
        try
        {
            await action();
            Status.Text = string.IsNullOrEmpty(xmlError) ? "Ready" : xmlError;
        }
        catch (OperationCanceledException) { Status.Text = "Canceled"; }
        catch (Exception e) { Report(e); }
        finally { busy = false; jobSerial++; jobTimer.Stop(); jobElapsed.Stop(); phaseElapsed.Stop(); jobCancellation.Dispose(); jobCancellation = null; JobProgressPanel.Visibility = Visibility.Collapsed; if (!closing) { await ReloadPlaylistsAsync(); await RefreshAsync(); } }
    }
    void SetJobProgress(string phase, string label, long completed, long total, bool isBytes = false)
    {
        if (!busy || jobCancellation?.IsCancellationRequested == true) return;
        if (jobPhase != phase) { jobPhase = phase; phaseElapsed.Restart(); }
        jobCompleted = Math.Max(0, completed); jobTotal = Math.Max(0, total); jobProgressBytes = isBytes;
        JobProgressTitle.Text = label;
        JobProgressBar.IsIndeterminate = jobTotal <= 0;
        if (jobTotal > 0) JobProgressBar.Value = Math.Clamp(100.0 * jobCompleted / jobTotal, 0, 100);
        UpdateJobTiming();
    }
    void UpdateJobTiming()
    {
        if (!busy) return;
        var elapsed = FormatJobTime(jobElapsed.Elapsed);
        var remaining = "Calculating…";
        if (jobTotal > 0 && jobCompleted > 0 && phaseElapsed.Elapsed.TotalSeconds >= 1)
        {
            var seconds = phaseElapsed.Elapsed.TotalSeconds * Math.Max(0, jobTotal - jobCompleted) / jobCompleted;
            remaining = seconds < TimeSpan.MaxValue.TotalSeconds ? "~" + FormatJobTime(TimeSpan.FromSeconds(seconds)) : "Calculating…";
        }
        var count = jobTotal <= 0 ? "" : jobProgressBytes ? $" · {FormatBytes(Math.Min(jobCompleted, jobTotal))} / {FormatBytes(jobTotal)} read" : $" · {Math.Min(jobCompleted, jobTotal):N0} / {jobTotal:N0} files";
        JobProgressTiming.Text = $"Elapsed {elapsed} · Remaining {remaining}{count}";
    }
    static string FormatJobTime(TimeSpan value) => value.TotalHours >= 1 ? $"{(long)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{(long)value.TotalMinutes}:{value.Seconds:00}";
    void CancelJob_Click(object sender, RoutedEventArgs e)
    {
        jobCancellation?.Cancel(); CancelJob.IsEnabled = false;
        JobProgressTitle.Text = "Canceling…";
        Status.Text = "Canceling… completed files are retained.";
    }
    void Report(Exception e)
    {
        Status.Text = e.Message;
        var details = e.Data["ImportLogPath"] is string logPath ? $"{e.Message}\n\nImport log: {logPath}" : e.Message;
        ShowNotice(details, warning: true);
    }
    void HomeSharing_Click(object sender, RoutedEventArgs e)
    {
        sharingSession.LibraryName = settings.LibraryName;
        var window = new HomeSharingWindow(this, store, settings.MediaRoot, sharingSession);
        window.Connected += MountSharedLibrary;
        window.Closed += async (_, _) => { if (window.Imported && !closing) { await ReloadPlaylistsAsync(); await RefreshAsync(); } };
        window.Show();
    }
    void MountSharedLibrary(ShareTicket ticket)
    {
        mountedShares[ticket.LibraryId] = ticket;
        RenderSharedLibraries();
    }
    async void SharingPeersChanged()
    {
        var ids = sharingSession.Remembered.Select(x => x.LibraryId).ToHashSet(StringComparer.Ordinal);
        foreach (var id in mountedShares.Keys.Where(x => !ids.Contains(x)).ToArray()) mountedShares.Remove(id);
        RenderSharedLibraries();
        if (remoteTicket != null && !ids.Contains(remoteTicket.LibraryId)) await ShowAllAudioAsync();
        _ = CheckSharedLibrariesAsync();
    }
    void RenderSharedLibraries()
    {
        SharedLibrariesPanel.Children.Clear();
        foreach (var entry in mountedShares.Values.ToArray()) MountSharedLibraryButton(entry);
        MarkCurrentLibrary();
    }
    /// <summary>Gives the library being browsed, local or shared, the selected look in the sidebar.</summary>
    void MarkCurrentLibrary()
    {
        QueueOpenViewText();
        SidebarItem.SetIsCurrent(LibraryRootButton, remoteTicket == null);
        foreach (var button in SharedLibrariesPanel.Children.OfType<Button>()) SidebarItem.SetIsCurrent(button, button.Tag is ShareTicket ticket && ticket.LibraryId == remoteTicket?.LibraryId);
        MarkOpenPlaylist();
    }
    /// <summary>Gives the open playlist the selected look, or the collapsed folder that hides it. The tree's own selection can't do this: it moves to any folder that is clicked, which opens nothing.</summary>
    void MarkOpenPlaylist()
    {
        bool Mark(TreeViewItem node, bool hidden)
        {
            var open = node.Tag is Playlist p && p.Id == playlistId;
            var inside = false;
            foreach (var child in node.Items.OfType<TreeViewItem>()) inside |= Mark(child, hidden || !node.IsExpanded);
            SidebarItem.SetIsCurrent(node, !hidden && (open || inside && !node.IsExpanded));
            return open || inside;
        }
        foreach (var node in PlaylistsTree.Items.OfType<TreeViewItem>()) Mark(node, hidden: false);
    }
    void MountSharedLibraryButton(ShareTicket entry)
    {
        var button = new Button { Content = SidebarLabel(SharedLibraryGlyph, string.IsNullOrWhiteSpace(entry.LibraryName) ? $"Shared library ({entry.Address})" : entry.LibraryName), Style = (Style)FindResource("SidebarButton"), ToolTip = "Browse shared library (read-only)", Tag = entry };
        button.Click += async (_, _) => { ++navigationRequest; LeaveDiscover(); RememberViewSort(); remoteTicket = entry; remoteClient = new HomeShareClient(entry); playlistId = null; MarkCurrentLibrary(); MarkCurrentSection(); changing = true; if (PlaylistsTree.SelectedItem is TreeViewItem node) node.IsSelected = false; changing = false; ViewTitle.Text = string.IsNullOrWhiteSpace(entry.LibraryName) ? $"Shared library — {entry.Address}" : entry.LibraryName; TracksGrid.UnselectAll(); offset = 0; RestoreViewSort(); ResetFilters(); await RefreshAsync(); };
        var menu = new ContextMenu(); var disconnect = new MenuItem { Header = "Disconnect and forget" }; disconnect.Click += (_, _) => sharingSession.Forget(entry.LibraryId); menu.Items.Add(disconnect); button.ContextMenu = menu;
        SharedLibrariesPanel.Children.Add(button);
    }
    async Task CheckSharedLibrariesAsync()
    {
        if (checkingShares || closing) return;
        checkingShares = true;
        try
        {
            foreach (var peer in sharingSession.Remembered.ToArray())
            {
                bool online;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try { await new HomeShareClient(peer).PingAsync(timeout.Token); online = true; }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException) { online = false; }
                if (closing) return;
                if (!sharingSession.Remembered.Any(x => x.LibraryId == peer.LibraryId)) continue;
                if (online) mountedShares[peer.LibraryId] = peer;
                else
                {
                    mountedShares.Remove(peer.LibraryId);
                    if (remoteTicket?.LibraryId == peer.LibraryId) { await ShowAllAudioAsync(); Status.Text = "Shared computer is offline; it will reconnect automatically."; }
                }
                RenderSharedLibraries();
            }
        }
        finally { checkingShares = false; }
    }
    async void ImportXml_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Import external iTunes or WBTunes XML library", Filter = "Library XML|*.xml", InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "iTunes") };
        if (d.ShowDialog(this) != true)
            return;
        // Let any auto-export finish before the import opens its long write transaction.
        if (xmlTask is { IsCompleted: false }) await xmlTask;
        await RunJob("Importing library…", async () => { await Task.Run(() => store.Backup(Path.Combine(App.DataDirectory, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}.db"))); var operation = jobSerial; var progress = new Progress<ImportProgress>(p => { if (operation != jobSerial || jobCancellation?.IsCancellationRequested == true) return; Status.Text = p.Message; SetJobProgress("Import XML", p.Message, p.TotalBytes > 0 ? Math.Min(p.BytesRead, p.TotalBytes * 99 / 100) : 0, p.TotalBytes, isBytes: true); }); var result = await Task.Run(() => store.ImportXml(d.FileName, progress, JobToken)); ShowNotice($"Library import complete: {result.Tracks:N0} audio entries, {result.Playlists:N0} playlist/folder entries, {result.Skipped:N0} excluded or previously removed. Audio files were not moved. Log: {result.LogPath}"); });
    }
    async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Add audio files", Filter = "Audio|*.mp3;*.mp2;*.m4a;*.m4b;*.m4p;*.aac;*.flac;*.wav;*.aif;*.aiff;*.wma;*.ogg;*.opus;*.ape;*.wv;*.mpc;*.mka;*.ac3|All files|*.*", Multiselect = true };
        if (d.ShowDialog(this) != true)
            return;
        await RunJob("Reading audio metadata…", () => AddAudioAsync(d.FileNames));
    }
    async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Import audio folder", InitialDirectory = settings.MediaRoot };
        if (dialog.ShowDialog(this) != true) return;
        await RunJob("Scanning audio folder…", () => ImportFolderAsync(dialog.FolderName));
    }
    async Task ImportFolderAsync(string root)
    {
        var extensions = new HashSet<string>(new[] { ".mp3", ".mp2", ".m4a", ".m4b", ".m4p", ".aac", ".flac", ".wav", ".aif", ".aiff", ".wma", ".ogg", ".opus", ".ape", ".wv", ".mpc", ".mka", ".ac3" }, StringComparer.OrdinalIgnoreCase);
        var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var added = 0; var duplicates = 0; var failureCount = 0; var scanned = 0; var processed = 0; var failures = new List<string>();
        try
        {
            SetJobProgress("Scan", "Scanning audio folders…", 0, 0);
            var token = JobToken;
            var operation = jobSerial;
            IProgress<int> scanProgress = new Progress<int>(n => { if (operation == jobSerial && busy && jobPhase == "Scan") JobProgressTitle.Text = $"Scanning audio folders… {n:N0} files found"; });
            var files = await Task.Run(() =>
            {
                var found = new List<string>();
                foreach (var path in Directory.EnumerateFiles(root, "*", enumeration))
                {
                    token.ThrowIfCancellationRequested();
                    if (!extensions.Contains(Path.GetExtension(path))) continue;
                    found.Add(path); if (found.Count % 250 == 0) scanProgress.Report(found.Count);
                }
                return found;
            }, token);
            scanned = files.Count;
            SetJobProgress("Import audio", $"Importing {scanned:N0} audio files…", 0, scanned);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var offset = 0; offset < files.Count; offset += 250)
            {
                JobToken.ThrowIfCancellationRequested();
                var batch = files.Skip(offset).Take(250).ToArray();
                var existing = await Task.Run(() => store.ExistingLocations(batch));
                var pendingTracks = new List<Track>(batch.Length);
                foreach (var file in batch)
                {
                    try
                    {
                        JobToken.ThrowIfCancellationRequested();
                        var fullPath = Path.GetFullPath(file);
                        if (!seen.Add(fullPath) || existing.Contains(fullPath)) { duplicates++; continue; }
                        pendingTracks.Add(await PrepareAudioTrackAsync(file));
                    }
                    catch (OperationCanceledException) { if (pendingTracks.Count > 0) { await Task.Run(() => CommitImportedTracks(pendingTracks)); added += pendingTracks.Count; pendingTracks.Clear(); } throw; }
                    catch (Exception ex) { failureCount++; if (failures.Count < 10) failures.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
                    finally { processed++; SetJobProgress("Import audio", $"Importing: {Path.GetFileName(file)}", processed, scanned); }
                }
                if (pendingTracks.Count > 0) { await Task.Run(() => CommitImportedTracks(pendingTracks)); added += pendingTracks.Count; }
            }
        }
        catch (OperationCanceledException) { ShowNotice($"Folder import canceled; completed work was retained. {added:N0} added, {duplicates:N0} duplicates skipped, {failureCount:N0} failed.", failureCount > 0); throw; }
        var detail = failureCount == 0 ? "" : "\n\nFirst errors:\n" + string.Join("\n", failures);
        ShowNotice($"Folder import finished: {scanned:N0} scanned, {added:N0} added, {duplicates:N0} already in the library, {failureCount:N0} failed.{detail}", failureCount > 0);
    }
    async Task AddAudioAsync(IEnumerable<string> files, Track? template = null)
    {
        var pendingTracks = new List<Track>(100);
        var inputFiles = files.ToArray(); var processed = 0;
        if (template == null) SetJobProgress("Add audio", $"Adding {inputFiles.Length:N0} audio files…", 0, inputFiles.Length);
        async Task CommitPendingAsync()
        {
            if (pendingTracks.Count == 0) return;
            await Task.Run(() => CommitImportedTracks(pendingTracks));
            pendingTracks.Clear();
        }
        foreach (var file in inputFiles)
        {
            Track track;
            try { JobToken.ThrowIfCancellationRequested(); track = await PrepareAudioTrackAsync(file, template); }
            catch { await CommitPendingAsync(); throw; }
            pendingTracks.Add(track);
            if (pendingTracks.Count >= 100) await CommitPendingAsync();
            processed++; if (template == null) SetJobProgress("Add audio", $"Adding: {Path.GetFileName(file)}", processed, inputFiles.Length);
        }
        await CommitPendingAsync();
    }
    void CommitImportedTracks(IReadOnlyList<Track> tracks)
    {
        store.UpsertLocalTracks(tracks);
        if (!jobManageImports) return;
        foreach (var track in tracks)
            if (ManagedImportMove.Complete(store, jobMediaRoot, track.SourceLocation, track.Location) is { } problem) Dispatcher.BeginInvoke(() => ShowNotice(problem, warning: true));
    }
    async Task<Track> PrepareAudioTrackAsync(string file, Track? template = null)
    {
        JobToken.ThrowIfCancellationRequested(); Status.Text = $"Adding {Path.GetFileName(file)}";
        var token = JobToken; var mediaRoot = jobMediaRoot; var manageImports = jobManageImports;
        return await Task.Run(async () =>
        {
        var m = await AudioMetadata.ReadAsync(file, token).ConfigureAwait(false);
        var t = new Track { Title = string.IsNullOrWhiteSpace(m.Title) ? Path.GetFileNameWithoutExtension(file) : m.Title, Artist = m.Artist, AlbumArtist = m.AlbumArtist, Album = m.Album, Genre = m.Genre, Composer = m.Composer, Grouping = m.Grouping, TrackNumber = m.TrackNumber, DiscNumber = m.DiscNumber, Year = m.Year, DurationMs = m.DurationMs, BitRateKbps = m.BitRateKbps, SampleRate = m.SampleRate, Kind = m.DescribeKind(file), Location = Path.GetFullPath(file), SourceLocation = Path.GetFullPath(file), DateAdded = DateTime.UtcNow };
        if (template != null)
        {
            t.Title = template.Title; t.Artist = template.Artist; t.AlbumArtist = template.AlbumArtist; t.Album = template.Album; t.Genre = template.Genre; t.Composer = template.Composer; t.Grouping = template.Grouping;
            t.TrackNumber = template.TrackNumber; t.DiscNumber = template.DiscNumber; t.Year = template.Year; t.Rating = template.Rating; t.SortTitle = template.SortTitle; t.SortArtist = template.SortArtist;
            t.SortAlbum = template.SortAlbum; t.SortAlbumArtist = template.SortAlbumArtist; t.SortComposer = template.SortComposer; t.Compilation = template.Compilation; t.Comments = template.Comments;
        }
        if (manageImports && !string.IsNullOrWhiteSpace(mediaRoot))
        {
            t.Id = Interlocked.Decrement(ref nextImportId); var org = new FileOrganizer(); var plan = org.Preview(new[] { ToOrganize(t) }, mediaRoot);
            var paths = await org.ApplyAsync(plan, Path.Combine(App.DataDirectory, "journals"), token).ConfigureAwait(false); t.Location = paths[t.Id];
        }
        return t;
        }, token);
    }
    async void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Text(this, "New playlist", "Playlist name");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var parent = SelectedFolder();
        await Task.Run(() => store.CreatePlaylist(name, parent));
        await ReloadPlaylistsAsync();
    }
    string? SelectedFolder() => ((PlaylistsTree.SelectedItem as TreeViewItem)?.Tag as Playlist) is { IsFolder: true } p ? p.PersistentId : null;
    async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Text(this, "New playlist folder", "Folder name");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var parent = SelectedFolder();
        await Task.Run(() => store.CreateFolder(name, parent));
        await ReloadPlaylistsAsync();
    }
    async void NewSmart_Click(object sender, RoutedEventArgs e)
    {
        var q = new TrackQuery();
        var editor = new SmartPlaylistEditor(this, "New smart playlist", "New smart playlist", q, playlists, field => store.GetFacets(field));
        if (editor.ShowDialog() != true) return;
        var newName = editor.PlaylistName; var newQuery = editor.Query;
        await Task.Run(() => store.CreateSmartPlaylist(newName, newQuery));
        await ReloadPlaylistsAsync();
    }
    string[]? ShowSmartCriteria(string title, string name, TrackQuery rule, string note)
    {
        static string IntValue(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
        static string LongValue(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
        static string Seconds(long? value) => value.HasValue ? (value.Value / 1000d).ToString("0.###", CultureInfo.InvariantCulture) : "";
        static string Megabytes(long? value) => value.HasValue ? (value.Value / (1024d * 1024d)).ToString("0.###", CultureInfo.InvariantCulture) : "";
        return Dialogs.Form(this, title, new[]
        {
            ("Name", name), ("Minimum rating (0–100, blank = any)", IntValue(rule.MinimumRating)), ("Maximum rating (0–100, blank = any)", IntValue(rule.MaximumRating)),
            ("Minimum year (blank = any)", IntValue(rule.MinimumYear)), ("Maximum year (blank = any)", IntValue(rule.MaximumYear)),
            ("Minimum play count (blank = any)", LongValue(rule.MinimumPlayCount)), ("Maximum play count (blank = any)", LongValue(rule.MaximumPlayCount)),
            ("Minimum duration in seconds (blank = any)", Seconds(rule.MinimumDurationMs)), ("Maximum duration in seconds (blank = any)", Seconds(rule.MaximumDurationMs)),
            ("Minimum file size in MB (blank = any)", Megabytes(rule.MinimumFileSizeBytes)), ("Maximum file size in MB (blank = any)", Megabytes(rule.MaximumFileSizeBytes)),
            ("Title equals (blank = any)", rule.RuleTitle ?? ""), ("Artist equals (blank = any)", rule.RuleArtist ?? ""),
            ("Album artist equals (blank = any)", rule.RuleAlbumArtist ?? ""), ("Album equals (blank = any)", rule.RuleAlbum ?? ""),
            ("Genre equals (blank = any)", rule.RuleGenre ?? ""), ("Composer equals (blank = any)", rule.RuleComposer ?? ""),
            ("Grouping equals (blank = any)", rule.RuleGrouping ?? "")
        }, note);
    }
    bool TryApplySmartCriteria(string[] values, TrackQuery rule, out string name)
    {
        name = values[0].Trim();
        static int? OptionalInt(string value) => string.IsNullOrWhiteSpace(value) ? null : int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : int.MinValue;
        static long? OptionalLong(string value) => string.IsNullOrWhiteSpace(value) ? null : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : long.MinValue;
        static double? OptionalDouble(string value) => string.IsNullOrWhiteSpace(value) ? null : double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.NaN;
        var minRating = OptionalInt(values[1]); var maxRating = OptionalInt(values[2]);
        var minYear = OptionalInt(values[3]); var maxYear = OptionalInt(values[4]);
        var minPlays = OptionalLong(values[5]); var maxPlays = OptionalLong(values[6]);
        var minSeconds = OptionalDouble(values[7]); var maxSeconds = OptionalDouble(values[8]);
        var minMb = OptionalDouble(values[9]); var maxMb = OptionalDouble(values[10]);
        if (string.IsNullOrWhiteSpace(name) || new[] { minRating, maxRating }.Any(x => x is int v && (v < 0 || v > 100)) ||
            new[] { minYear, maxYear }.Any(x => x is int v && v < 0) || new[] { minPlays, maxPlays }.Any(x => x is long v && v < 0) ||
            new[] { minSeconds, maxSeconds, minMb, maxMb }.Any(x => x.HasValue && (!double.IsFinite(x.Value) || x.Value < 0)) ||
            new[] { minRating, maxRating, minYear, maxYear }.Any(x => x == int.MinValue) || new[] { minPlays, maxPlays }.Any(x => x == long.MinValue) ||
            new[] { minSeconds, maxSeconds, minMb, maxMb }.Any(x => x.HasValue && double.IsNaN(x.Value)) ||
            minRating.HasValue && maxRating.HasValue && minRating > maxRating || minYear.HasValue && maxYear.HasValue && minYear > maxYear ||
            minPlays.HasValue && maxPlays.HasValue && minPlays > maxPlays || minSeconds.HasValue && maxSeconds.HasValue && minSeconds > maxSeconds || minMb.HasValue && maxMb.HasValue && minMb > maxMb ||
            new[] { minSeconds, maxSeconds }.Any(x => x.HasValue && x.Value >= long.MaxValue / 1000d) || new[] { minMb, maxMb }.Any(x => x.HasValue && x.Value >= long.MaxValue / (1024d * 1024d)))
        {
            MessageBox.Show(this, "Enter valid nonnegative limits, ratings from 0 to 100, and minimum values no greater than maximum values.");
            return false;
        }
        rule.MinimumRating = minRating; rule.MaximumRating = maxRating; rule.MinimumYear = minYear; rule.MaximumYear = maxYear;
        rule.MinimumPlayCount = minPlays; rule.MaximumPlayCount = maxPlays;
        rule.MinimumDurationMs = minSeconds.HasValue ? checked((long)Math.Round(minSeconds.Value * 1000, MidpointRounding.AwayFromZero)) : null;
        rule.MaximumDurationMs = maxSeconds.HasValue ? checked((long)Math.Round(maxSeconds.Value * 1000, MidpointRounding.AwayFromZero)) : null;
        rule.MinimumFileSizeBytes = minMb.HasValue ? checked((long)Math.Round(minMb.Value * 1024 * 1024, MidpointRounding.AwayFromZero)) : null;
        rule.MaximumFileSizeBytes = maxMb.HasValue ? checked((long)Math.Round(maxMb.Value * 1024 * 1024, MidpointRounding.AwayFromZero)) : null;
        rule.RuleTitle = EmptyToNull(values[11]); rule.RuleArtist = EmptyToNull(values[12]); rule.RuleAlbumArtist = EmptyToNull(values[13]);
        rule.RuleAlbum = EmptyToNull(values[14]); rule.RuleGenre = EmptyToNull(values[15]); rule.RuleComposer = EmptyToNull(values[16]); rule.RuleGrouping = EmptyToNull(values[17]);
        return true;
    }
    static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    async void RefreshSelection_Click(object sender, RoutedEventArgs e)
    {
        if (playlistId is not { } id) return;
        try { await Task.Run(() => store.RefreshSmartSelection(id)); offset = 0; await ReloadPlaylistsAsync(); await RefreshAsync(); }
        catch (Exception ex) { Report(ex); }
    }
    async void EditSmart_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPlaylist is not { IsSmart: true } playlist) return;
        TrackQuery rule;
        if (string.IsNullOrWhiteSpace(playlist.SmartQueryJson))
        {
            using var metadata = JsonDocument.Parse(playlist.RawMetadata);
            var root = metadata.RootElement;
            var builtIn = root.TryGetProperty("Distinguished Kind", out _);
            var info = root.TryGetProperty("Smart Info", out var i) ? i.GetString() ?? "" : "";
            var criteria = root.TryGetProperty("Smart Criteria", out var c) ? c.GetString() ?? "" : "";
            var decodedRules = ITunesSmartRules.TryDecode(info, criteria, out var decoded, out var reason, playlist.LibraryId) && decoded != null;
            // Built-in lists and folders keep the songs they had in iTunes: other rules rely on the built-in lists' saved membership, and folders show their playlists' songs.
            if (builtIn || playlist.IsFolder)
            {
                var kept = builtIn ? $"“{playlist.Name}” is a built-in iTunes playlist. WBTunes keeps the songs it had in iTunes" : $"“{playlist.Name}” is a folder. It shows the songs in the playlists it contains";
                if (!decodedRules) { ShowNotice($"{kept}, and its iTunes rules can't be shown: {reason}"); return; }
                new SmartPlaylistEditor(this, "Smart playlist rules", playlist.Name, decoded!, playlists, field => store.GetFacets(field), $"{kept}, so these iTunes rules are shown for reference and can't be changed.").ShowDialog();
                return;
            }
            if (!decodedRules)
            {
                ShowNotice($"This iTunes playlist still uses saved membership because its rules cannot be converted: {reason}");
                return;
            }
            rule = decoded!;
        }
        else rule = JsonSerializer.Deserialize<TrackQuery>(playlist.SmartQueryJson) ?? new();
        var editor = new SmartPlaylistEditor(this, "Edit smart playlist", playlist.Name, rule, playlists, field => store.GetFacets(field));
        if (editor.ShowDialog() != true) return;
        bool ReferencesAvailable(SmartRuleGroup group) => group.Rules.Where(r => r.Field == "Playlist").All(r =>
            playlists.Any(p => p.Id != playlist.Id && p.LibraryId == r.SourceLibraryId && p.PersistentId == r.Value && (!p.IsSmart || !string.IsNullOrWhiteSpace(p.SmartQueryJson)))) && group.Groups.All(ReferencesAvailable);
        if (editor.Query.RuleGroup != null && !ReferencesAvailable(editor.Query.RuleGroup))
        {
            ShowNotice("A referenced playlist is missing or is still an iTunes snapshot. Its rules must be supported before this playlist can be saved as a live smart playlist.");
            return;
        }
        var editedName = editor.PlaylistName; var editedQuery = editor.Query;
        await Task.Run(() => store.UpdateSmartPlaylist(playlist.Id, editedName, editedQuery));
        await ReloadPlaylistsAsync();
        await RefreshAsync();
    }
    const string TrackClipboardFormat = "WBTunes.TrackSelection.v1";
    sealed record TrackClipboard(string Token, long[] TrackIds, long? SourcePlaylist, long[] Positions);
    TrackClipboard? trackClipboard;
    bool pastingTracks;
    void CopyTracks(IEnumerable<Track> tracks, bool cut)
    {
        if (RemoteView) { Status.Text = "To copy shared songs, drag them to your desktop, a folder, your library, or a playlist."; return; }
        var selected = tracks.ToArray();
        if (selected.Length == 0) return;
        if (cut && (playlistId is not long id || playlists.FirstOrDefault(p => p.Id == id) is not { IsSmart: false, IsFolder: false } || selected.Any(t => !t.PlaylistPosition.HasValue)))
        { Status.Text = "Cut is available in regular playlists."; return; }
        var clip = new TrackClipboard(Guid.NewGuid().ToString("N"), selected.Select(t => t.Id).ToArray(), cut ? playlistId : null, cut ? selected.Select(t => t.PlaylistPosition!.Value).ToArray() : Array.Empty<long>());
        try { Clipboard.SetData(TrackClipboardFormat, clip.Token); trackClipboard = clip; Status.Text = $"{(cut ? "Cut" : "Copied")} {selected.Length:N0} tracks. Paste into a regular playlist."; }
        catch (System.Runtime.InteropServices.ExternalException) { ShowNotice("The clipboard is in use. Try again.", warning: true); }
    }
    IEnumerable<Track> SelectedTracksInDisplayOrder() => allResultsSelected ? Selection() : TracksGrid.Items.OfType<TrackRow>().Where(row => TracksGrid.SelectedItems.Contains(row)).Select(row => row.Track);
    async void CopyTracks_Click(object sender, RoutedEventArgs e) => CopyTracks(await CommandSongsAsync(sender, SelectedTracksInDisplayOrder, openAlbum: true), false);
    void CutTracks_Click(object sender, RoutedEventArgs e) { if (SongListShowing) CopyTracks(SelectedTracksInDisplayOrder(), true); }
    async void PasteTracks_Click(object sender, RoutedEventArgs e)
    {
        if (pastingTracks) return;
        var target = sender is MenuItem { Parent: ContextMenu menu } && (PlaylistsTree.IsKeyboardFocusWithin || ReferenceEquals(menu.PlacementTarget, PlaylistsTree))
            ? (PlaylistsTree.SelectedItem as TreeViewItem)?.Tag as Playlist : playlists.FirstOrDefault(p => p.Id == playlistId);
        if (RemoteView || target is not { IsSmart: false, IsFolder: false }) { Status.Text = "Choose a regular playlist to paste tracks."; return; }
        try
        {
            var clip = trackClipboard;
            if (clip == null || !Clipboard.ContainsData(TrackClipboardFormat) || !Equals(Clipboard.GetData(TrackClipboardFormat), clip.Token)) { Status.Text = "Copy or cut tracks before pasting."; return; }
            pastingTracks = true;
            var result = await Task.Run(() => clip.SourcePlaylist.HasValue ? store.MoveNewTracksToPlaylist(target.Id, clip.TrackIds, clip.SourcePlaylist.Value, clip.Positions) : store.AddNewTracksToPlaylist(target.Id, clip.TrackIds));
            if (clip.SourcePlaylist.HasValue && ReferenceEquals(trackClipboard, clip)) trackClipboard = null;
            await ReloadPlaylistsAsync(); await RefreshAsync();
            PlaylistCopyNotice(result.Added, result.Skipped, target.Name);
        }
        catch (Exception ex) { ShowNotice($"Could not paste tracks. {ex.Message}", warning: true); }
        finally { pastingTracks = false; }
    }
    void PlaylistClipboard_KeyDown(object sender, KeyEventArgs e)
    {
        // While a name is being edited, Ctrl+V pastes text into it.
        if (renamingNode != null || e.OriginalSource is TextBox) return;
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; PasteTracks_Click(sender, e); }
        else if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None && PlaylistsTree.SelectedItem is TreeViewItem node) { e.Handled = true; BeginPlaylistRename(node); }
    }
    async void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        var selection = await CommandSongsAsync(sender, Selection, openAlbum: true);
        if (selection.Count == 0)
            return;
        var choices = PlaylistTargets;
        var choice = Dialogs.Choose(this, "Add to playlist", "Choose a playlist", choices.Select(p => $"{p.Name}  [#{p.Id}]"));
        if (choice == null)
            return;
        await AddTracksToPlaylistAsync(selection, choices.First(p => $"{p.Name}  [#{p.Id}]" == choice));
    }
    /// <summary>The playlists songs can be added to: regular ones, not folders or smart playlists.</summary>
    IReadOnlyList<Playlist> PlaylistTargets => playlists.Where(p => !p.IsFolder && !p.IsSmart).ToArray();
    /// <summary>Adds <paramref name="tracks"/> to <paramref name="target"/>, or to a new playlist named by the user when it is null.</summary>
    Task AddTracksToPlaylistAsync(IReadOnlyList<Track> tracks, Playlist? target) => AddSongsToPlaylistAsync(tracks.Select(t => t.Id).ToArray(), target);
    async Task AddSongsToPlaylistAsync(IReadOnlyList<long> songs, Playlist? target)
    {
        if (RemoteView || songs.Count == 0) return;
        try
        {
            long id; string name;
            if (target == null)
            {
                var entered = Dialogs.Text(this, "New playlist", "Playlist name");
                if (string.IsNullOrWhiteSpace(entered)) return;
                name = entered.Trim();
                id = await Task.Run(() => store.CreatePlaylist(name, SelectedFolder()));
            }
            else { id = target.Id; name = target.Name; }
            var result = await Task.Run(() => store.AddNewTracksToPlaylist(id, songs));
            await ReloadPlaylistsAsync();
            PlaylistCopyNotice(result.Added, result.Skipped, name);
        }
        catch (Exception ex) { ShowNotice($"Could not add to the playlist. {ex.Message}", warning: true); }
    }
    void PlaylistsTree_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<TreeViewItem>(e.OriginalSource as DependencyObject) is { } item) item.IsSelected = true;
    }
    void Tracks_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) is { } row && !row.IsSelected)
        {
            TracksGrid.SelectedItems.Clear();
            row.IsSelected = true;
        }
    }
    void ReducePlayCount_Click(object sender, RoutedEventArgs e) => AdjustPlayCountsAsync(sender, increase: false);
    void IncreasePlayCount_Click(object sender, RoutedEventArgs e) => AdjustPlayCountsAsync(sender, increase: true);
    async void AdjustPlayCountsAsync(object sender, bool increase)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only."; return; }
        var ids = (await CommandSongsAsync(sender, Selection)).Select(t => t.Id).Distinct().ToArray();
        if (ids.Length == 0) return;
        var title = increase ? "Increase play count" : "Reduce play count";
        var prompt = increase
            ? $"Add this many plays to each of {ids.Length:N0} selected tracks."
            : $"Subtract this many plays from each of {ids.Length:N0} selected tracks. Counts cannot go below zero.";
        string input = "1";
        while (true)
        {
            var value = Dialogs.Text(this, title, prompt, input);
            if (value == null) return;
            if (long.TryParse(value, NumberStyles.None, CultureInfo.CurrentCulture, out var amount) && amount > 0)
            {
                await RunJob(increase ? "Increasing play counts…" : "Reducing play counts…", () => Task.Run(() =>
                {
                    if (increase) store.IncreasePlayCounts(ids, amount); else store.ReducePlayCounts(ids, amount);
                }));
                return;
            }
            MessageBox.Show(this, "Enter a positive whole number.", title, MessageBoxButton.OK, MessageBoxImage.Information);
            input = value;
        }
    }
    async void RemoveFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        await RemoveTracksAsync(await CommandSongsAsync(sender, Selection, mustShow: true), AlbumGalleryShowing && !FromBrowser(sender) ? visualLibrary!.SelectedAlbumName : null);
    }
    /// <summary>Asks, then removes <paramref name="tracks"/> from the library and every playlist, and their audio files if the user chooses.</summary>
    /// <param name="album">The album the songs make up, named in the question; null for a selection.</param>
    async Task RemoveTracksAsync(IReadOnlyList<Track> tracks, string? album)
    {
        if (RemoteView) return;
        var selected = tracks.GroupBy(t => t.Id).Select(g => g.First()).ToArray();
        if (selected.Length == 0) return;
        var count = selected.Length == 1 ? "1" : $"{selected.Length:N0}";
        var what = album == null ? $"{count} selected {(selected.Length == 1 ? "track" : "tracks")}" : $"{(selected.Length == 1 ? "the 1 track" : $"the {count} tracks")} of “{album}”";
        var choice = Dialogs.RemoveFromLibrary(this, $"Remove {what} from the library and all playlists?");
        if (choice == null) return;
        var deleteFiles = choice.Value;
        if (deleteFiles && MessageBox.Show(this, $"Remove {selected.Length:N0} tracks from the library AND delete their current audio files?\n\nFiles will be sent to the Recycle Bin when supported. Network files and files that cannot use the Recycle Bin may be permanently deleted. Historical source paths are never deleted.\n\nThis affects the actual audio files. Continue?", "Delete audio files", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var ids = selected.Select(t => t.Id).ToArray();
        if (current != null && ids.Contains(current.Id)) Stop_Click(this, new RoutedEventArgs());
        var failures = new List<string>(); var removedFiles = 0;
        if (deleteFiles)
        {
            foreach (var missing in selected.Where(t => string.IsNullOrWhiteSpace(t.Location))) failures.Add($"No audio location for: {missing.Title}");
            foreach (var group in selected.Where(t => !string.IsNullOrWhiteSpace(t.Location)).GroupBy(t => t.Location, StringComparer.OrdinalIgnoreCase))
            {
                var path = group.Key;
                try
                {
                    if (group.Any(t => store.GetTrack(t.Id) is not Track currentTrack || !string.Equals(currentTrack.Location, path, StringComparison.OrdinalIgnoreCase))) { failures.Add($"File kept because its library location changed: {path}"); continue; }
                    if (store.HasOtherTrackAtLocation(path, ids)) { failures.Add($"File kept because another library track uses it: {path}"); continue; }
                    if (!File.Exists(path)) { failures.Add($"File not found: {path}"); continue; }
                    if (new Uri(Path.GetFullPath(path)).IsUnc || new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveType == DriveType.Network)
                    { File.Delete(path); removedFiles++; EmptyManagedFolders.RemoveForDeletedFile(settings.MediaRoot, path); continue; }
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    removedFiles++; EmptyManagedFolders.RemoveForDeletedFile(settings.MediaRoot, path);
                }
                catch (Exception ex) { failures.Add($"File kept or could not be recycled: {path}: {ex.Message}"); }
            }
        }
        try
        {
            await Task.Run(() => store.RemoveTracks(ids));
            await ReloadPlaylistsAsync(); await RefreshAsync();
            var detail = failures.Count == 0 ? "" : "\n\nFiles not deleted:\n" + string.Join("\n", failures.Take(10)) + (failures.Count > 10 ? $"\n…and {failures.Count - 10:N0} more." : "");
            ShowNotice($"Removed {ids.Length:N0} tracks from the library." + (deleteFiles ? $" {removedFiles:N0} audio files deleted (local files were sent to the Recycle Bin where supported)." : " Audio files were kept.") + detail, failures.Count > 0);
        }
        catch (Exception ex) { ShowNotice($"The library update failed. {removedFiles:N0} files may already be in the Recycle Bin. {ex.Message}", warning: true); }
    }
    async void RemoveFromPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        if (FromBrowser(sender)) { await RemoveBrowserSongsFromPlaylistAsync(); return; }
        if (!SongListShowing || playlistId == null || playlists.FirstOrDefault(p => p.Id == playlistId)?.IsSmart == true)
            return;
        var positions = Selection().Where(t => t.PlaylistPosition.HasValue).Select(t => t.PlaylistPosition!.Value).ToArray();
        await Task.Run(() => store.RemovePlaylistPositions(playlistId.Value, positions));
        await RefreshAsync();
    }
    async void AlbumFacet_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || sender is not ListBox list || SelectedValues(list).Count == 0) return;
        e.Handled = true;
        if (RemoteView || playlistId is not long id || playlists.FirstOrDefault(p => p.Id == id) is not { IsFolder: false, IsSmart: false })
        {
            Status.Text = "Select a regular playlist to remove albums from it.";
            return;
        }
        browserMenuField = "Album"; browserMenuChoice = SelectedValues(list);
        await RemoveBrowserSongsFromPlaylistAsync();
    }
    async Task MovePlaylistAsync(int delta)
    {
        if (!SongListShowing || playlistId == null || playlists.FirstOrDefault(p => p.Id == playlistId)?.IsSmart == true)
            return;
        var t = PageSelection().FirstOrDefault();
        if (t?.PlaylistPosition is not long position)
            return;
        var list = playlistId.Value;
        var moved = await Task.Run(() => store.MovePlaylistItem(list, position, delta));
        reselectPlaylistPositions = new() { moved };
        sortBy = "PlaylistOrder";
        sortTerms.Clear(); sortTerms.Add(new SortTerm("PlaylistOrder")); desc = false; UpdateSortControls();
        RememberViewSort(); SaveSettings();
        await RefreshAsync();
    }
    async void MovePlaylistUp_Click(object sender, RoutedEventArgs e) => await MovePlaylistAsync(-1);
    async void MovePlaylistDown_Click(object sender, RoutedEventArgs e) => await MovePlaylistAsync(1);
    void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (PlaylistsTree.SelectedItem is not TreeViewItem node || SelectedPlaylist == null || settings.SidebarCollapsed) return;
        node.BringIntoView();
        BeginPlaylistRename(node);
    }
    /// <summary>Only smart playlists have rules to edit, and rename and delete need a playlist to act on.</summary>
    void PlaylistMenu_Opened(object sender, RoutedEventArgs e)
    {
        EditSmartMenuItem.Visibility = SelectedPlaylist?.IsSmart == true ? Visibility.Visible : Visibility.Collapsed;
        CommandMenu_Opened(sender, e);
    }
    TreeViewItem? renamingNode;
    /// <summary>Renames a playlist or folder in place: its name becomes a text box. Enter or clicking away saves; Escape puts the name back.</summary>
    void BeginPlaylistRename(TreeViewItem node)
    {
        if (renamingNode != null || node.Tag is not Playlist p || node.Header is not DockPanel header || header.Children.OfType<TextBlock>().LastOrDefault() is not { } label) return;
        renamingNode = node;
        var box = new TextBox { Text = p.Name, MinHeight = 24, Height = 24, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(-6, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(box, "Playlist name");
        label.Visibility = Visibility.Collapsed; header.Children.Add(box);
        var done = false;
        async void Finish(bool save)
        {
            if (done) return;
            done = true;
            var name = box.Text.Trim();
            header.Children.Remove(box); label.Visibility = Visibility.Visible; renamingNode = null;
            if (!save || name.Length == 0 || name == p.Name) { PlaylistsTree.Focus(); return; }
            try
            {
                await Task.Run(() => store.RenamePlaylist(p.Id, name));
                label.Text = name;
                if (playlistId == p.Id) ViewTitle.Text = name;
                await ReloadPlaylistsAsync();
            }
            catch (Exception ex) { Report(ex); }
        }
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Finish(true); }
            else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }
            // Up and Down would move the playlist selection out from under the name being typed.
            else if (e.Key is Key.Up or Key.Down) e.Handled = true;
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }
    async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPlaylist is not { } p)
            return;
        if (MessageBox.Show(this, $"Remove {p.Name} from WBTunes? Tracks and audio files are retained.", "Delete playlist or folder", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
            return;
        await Task.Run(() => store.DeletePlaylist(p.Id));
        await ReloadPlaylistsAsync();
        // The open playlist is gone, so go back to the library.
        if (playlistId.HasValue && playlists.All(x => x.Id != playlistId)) await ShowAllAudioAsync();
        else await RefreshAsync();
    }
    Point trackDragStart; DataGridRow? trackDragRow; bool deferredTrackClick;
    static readonly HashSet<string> InlineEditFields = new(StringComparer.Ordinal) { "Title", "Artist", "Composer" };
    bool inlineEditing, inlineEditAllowed, inlineEditsPending; DataGridCell? inlineEditCandidate; DispatcherTimer? inlineEditTimer;
    Task inlineSaves = Task.CompletedTask; readonly List<Track> inlineEditsToOrganize = new();
    (long TrackId, long? Position, DataGridColumn Column)? inlineEditNext;
    void CancelPendingInlineEdit() { inlineEditTimer?.Stop(); inlineEditTimer = null; inlineEditCandidate = null; }
    // A second click on the only selected song edits the cell, after waiting long enough to be sure it isn't a double-click that plays it.
    void ScheduleInlineEdit(TrackRow row, DataGridColumn column)
    {
        inlineEditTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) }; inlineEditTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop(); if (!ReferenceEquals(inlineEditTimer, timer)) return; inlineEditTimer = null;
            if (TracksGrid.SelectedItems.Count == 1 && ReferenceEquals(TracksGrid.SelectedItem, row)) BeginInlineEdit(row, column);
        };
        timer.Start();
    }
    void BeginInlineEdit(TrackRow row, DataGridColumn column)
    {
        TracksGrid.SelectedItem = row; TracksGrid.ScrollIntoView(row, column); TracksGrid.UpdateLayout();
        TracksGrid.CurrentCell = new DataGridCellInfo(row, column); TracksGrid.Focus();
        inlineEditAllowed = true;
        try { TracksGrid.BeginEdit(); } finally { inlineEditAllowed = false; }
    }
    void Tracks_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        // Only a slow click or F2 starts editing: typing and single clicks keep their usual meaning in the song list.
        if (!inlineEditAllowed || RemoteView || busy) { e.Cancel = true; return; }
        CancelPendingInlineEdit(); inlineEditing = true;
    }
    void Tracks_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (!inlineEditing) return;
        string? previous = null; var row = e.Row.Item as TrackRow; var field = e.Column.SortMemberPath; var property = typeof(Track).GetProperty(field)!;
        if (e.EditAction == DataGridEditAction.Commit && row != null && e.EditingElement is TextBox box)
        {
            var value = box.Text.Trim(); var old = (string?)property.GetValue(row.Track) ?? "";
            if (field == "Title" && value.Length == 0) Status.Text = "A song needs a title.";
            else if (value != old) { previous = old; property.SetValue(row.Track, value); inlineSaves = SaveInlineEditAsync(inlineSaves, row.Track, field, old); inlineEditsPending = true; }
        }
        // The grid is still finishing this edit, so the save and any waiting refresh run once it has.
        Dispatcher.BeginInvoke(async () =>
        {
            TracksGrid.CommitEdit(DataGridEditingUnit.Row, true);
            inlineEditing = false;
            var moving = e.EditAction == DataGridEditAction.Commit ? inlineEditNext : null; inlineEditNext = null;
            if (moving is { } next && TracksGrid.Items.OfType<TrackRow>().FirstOrDefault(item => item.Track.Id == next.TrackId && item.Track.PlaylistPosition == next.Position) is { } nextRow)
                BeginInlineEdit(nextRow, next.Column);
            if (!inlineEditing) await FinishInlineEditingAsync();
        });
    }
    // Rows stay in place while songs are being edited, so moving on is immediate. The list reloads once the last edit has ended and saved.
    async Task FinishInlineEditingAsync()
    {
        await inlineSaves;
        if (inlineEditing || !inlineEditsPending) return;
        inlineEditsPending = false;
        var organize = inlineEditsToOrganize.ToArray(); inlineEditsToOrganize.Clear();
        if (organize.Length > 0 && !string.IsNullOrWhiteSpace(settings.MediaRoot)) await AutoOrganizeEditedTracksAsync(organize);
        else await RefreshAsync();
        if (TracksGrid.SelectedItem is { } selected && !inlineEditing) TracksGrid.ScrollIntoView(selected);
    }
    // Enter saves and moves on to the same field of the next song. The next song is found by identity, because saving reloads the rows.
    void CommitInlineEditAndMoveDown()
    {
        if (TracksGrid.CurrentItem is TrackRow row && TracksGrid.CurrentColumn is { } column && TracksGrid.Items.IndexOf(row) is var index and >= 0 && index + 1 < TracksGrid.Items.Count && TracksGrid.Items[index + 1] is TrackRow next)
            inlineEditNext = (next.Track.Id, next.Track.PlaylistPosition, column);
        TracksGrid.CommitEdit(DataGridEditingUnit.Cell, true);
    }
    void BeginInlineEditFromKeyboard()
    {
        if (RemoteView || TracksGrid.SelectedItem is not TrackRow row) return;
        var column = TracksGrid.CurrentColumn is { IsReadOnly: false } current ? current : TracksGrid.Columns.First(c => c.SortMemberPath == "Title");
        BeginInlineEdit(row, column);
    }
    // Saves run one at a time, in the order they were made, so a song's file never has two writers.
    async Task SaveInlineEditAsync(Task earlier, Track track, string field, string previous)
    {
        await earlier;
        var changed = new HashSet<string>(StringComparer.Ordinal) { field }; var mediaRoot = settings.MediaRoot; var journals = Path.Combine(App.DataDirectory, "journals");
        try
        {
            var renameProblem = await Task.Run(() =>
            {
                string? problem = null;
                ChangeTrackFile(track, () =>
                {
                    AudioTagWriter.WriteMetadata(track.Location, ToAudioTagMetadata(track), changed); store.SaveTrack(track);
                    problem = field == "Title" ? ManagedFileRename.Apply(store, mediaRoot, track, previous, journals) : null;
                });
                return problem;
            });
            if (renameProblem != null) ShowNotice(renameProblem, warning: true);
            if (field == "Artist") inlineEditsToOrganize.Add(track);
        }
        catch (Exception ex) { typeof(Track).GetProperty(field)!.SetValue(track, previous); ShowNotice($"The change to “{previous}” wasn't saved: {ex.Message}", warning: true); }
    }
    Point playlistDragStart; TreeViewItem? playlistDragNode;
    void Tracks_Pressed(object sender, MouseButtonEventArgs e)
    {
        CancelPendingInlineEdit();
        trackDragRow = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (trackDragRow?.IsSelected == true && TracksGrid.SelectedItems.Count == 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1 &&
            FindParent<DataGridCell>(e.OriginalSource as DependencyObject) is { IsEditing: false, Column.IsReadOnly: false } cell) inlineEditCandidate = cell;
        trackDragStart = e.GetPosition(TracksGrid);
        deferredTrackClick = trackDragRow?.IsSelected == true && TracksGrid.SelectedItems.Count > 1 &&
            Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1;
        if (deferredTrackClick) e.Handled = true;
    }
    void Tracks_Released(object sender, MouseButtonEventArgs e)
    {
        if (inlineEditCandidate is { } candidate && ReferenceEquals(candidate, FindParent<DataGridCell>(e.OriginalSource as DependencyObject)) && candidate.DataContext is TrackRow candidateRow) ScheduleInlineEdit(candidateRow, candidate.Column);
        inlineEditCandidate = null;
        if (deferredTrackClick && trackDragRow?.Item is TrackRow row &&
            ReferenceEquals(trackDragRow, FindParent<DataGridRow>(e.OriginalSource as DependencyObject)))
        {
            TracksGrid.SelectedItems.Clear(); TracksGrid.SelectedItems.Add(row);
            TracksGrid.CurrentItem = row; trackDragRow.Focus(); e.Handled = true;
        }
        deferredTrackClick = false; trackDragRow = null;
    }
    void Tracks_MouseMove(object sender, MouseEventArgs e)
    {
        if (inlineEditing || e.LeftButton != MouseButtonState.Pressed || trackDragRow == null || !trackDragRow.IsSelected) return;
        var point = e.GetPosition(TracksGrid);
        if (Math.Abs(point.X - trackDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - trackDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var selected = Selection(); trackDragRow = null; deferredTrackClick = false; CancelPendingInlineEdit();
        if (selected.Count == 0) return;
        DataObject data;
        if (RemoteView)
        {
            var items = selected.Where(t => remoteRows.ContainsKey(t.Id)).Select(t => remoteRows[t.Id]).ToArray();
            if (items.Length == 0) return;
            data = new RemoteDrag(remoteTicket!, items).CreateData(lifetime.Token, SharedDragWarnings());
        }
        else
        {
            var payload = new DataObject("WBTunesTracks", selected.Select(t => t.Id).ToArray());
            if (playlistId.HasValue && selected.All(t => t.PlaylistPosition.HasValue))
                payload.SetData("WBTunesPlaylistOccurrences", new PlaylistDrag(playlistId.Value, selected.Select(t => t.PlaylistPosition!.Value).Distinct().ToArray()));
            data = TrackFileDrag.Create(payload, () => selected.Select(t => t.Location));
        }
        using var preview = new TrackDragPreview(this, selected);
        RowShape.SetDragging(TracksGrid, true);
        // Never offer a move, not even for reordering a playlist: Explorer would take the files out of the library.
        TracksGrid.GiveFeedback += ReorderFeedback;
        try { DragDrop.DoDragDrop(TracksGrid, data, DragDropEffects.Copy); }
        finally { TracksGrid.GiveFeedback -= ReorderFeedback; RowShape.SetDragging(TracksGrid, false); ClearDropMarker(); deferredTrackClick = false; trackDragRow = null; }
    }
    /// <summary>Shows a plain pointer over a place songs will be reordered to, instead of the plus sign of a copy.</summary>
    void ReorderFeedback(object sender, GiveFeedbackEventArgs e)
    {
        if (dropMarker is not { Insertion: true }) return;
        e.UseDefaultCursors = false; Mouse.SetCursor(Cursors.Arrow); e.Handled = true;
    }
    sealed record PlaylistDrag(long PlaylistId, long[] Positions);
    IProgress<string> SharedDragWarnings() => new Progress<string>(message => ShowNotice(message, warning: true));
    internal sealed record BrowserDrag(TrackQuery Query, ShareTicket? Ticket, HomeShareClient? Client);
    Point facetDragStart; ListBoxItem? facetDragItem; bool deferredFacetClick; FacetChoice? facetPressedUnselected;
    void Facet_Pressed(object sender, MouseButtonEventArgs e)
    {
        facetDragItem = null; deferredFacetClick = false; facetPressedUnselected = null;
        if (sender is not ListBox list || FindParent<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: FacetChoice { IsAll: false } choice } item) return;
        facetDragItem = item; facetDragStart = e.GetPosition(list);
        // Pressing an unselected value selects it as usual, and dragging it drags it at once, as in iTunes, rather than first having to click it.
        // Shift- and Ctrl-click still extend the selection, and dragging after one of those drags the whole selection.
        if (!item.IsSelected) { facetPressedUnselected = Keyboard.Modifiers == ModifierKeys.None ? choice : null; return; }
        deferredFacetClick = list.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1;
        if (deferredFacetClick) e.Handled = true;
    }
    void Facet_Released(object sender, MouseButtonEventArgs e)
    {
        if (deferredFacetClick && sender is ListBox list && facetDragItem != null && ReferenceEquals(facetDragItem, FindParent<ListBoxItem>(e.OriginalSource as DependencyObject)))
        { list.SelectedItem = facetDragItem.DataContext; e.Handled = true; }
        deferredFacetClick = false; facetDragItem = null; facetPressedUnselected = null;
    }
    void Facet_Move(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || facetDragItem == null || sender is not ListBox list) return;
        var point = e.GetPosition(list);
        if (Math.Abs(point.X - facetDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - facetDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // The list may already have stretched the selection toward the pointer, so a plain press drags only the value pressed.
        if (facetPressedUnselected is { } pressed && (list.SelectedItems.Count != 1 || !ReferenceEquals(list.SelectedItem, pressed))) list.SelectedItem = pressed;
        facetDragItem = null; deferredFacetClick = false; facetPressedUnselected = null; e.Handled = true;
        var choices = list.SelectedItems.OfType<FacetChoice>().Where(choice => !choice.IsAll).ToArray();
        if (choices.Length == 0) return;
        list.ReleaseMouseCapture();
        using var preview = new TrackDragPreview(this, $"{choices.Length:N0} selected", choices[0].Label + (choices.Length > 1 ? "  + more" : ""));
        var data = BrowserDragData(CurrentBrowserDrag());
        try { DragDrop.DoDragDrop(list, data, DragDropEffects.Copy); }
        finally { ClearDropMarker(); }
    }
    BrowserDrag CurrentBrowserDrag() => new(Query(paged: false), remoteTicket, remoteClient);
    internal DataObject BrowserDragData(BrowserDrag drag)
    {
        var payload = new DataObject("WBTunesBrowserSelection", drag);
        return drag.Client == null
            ? TrackFileDrag.Create(payload, () => store.QueryTracks(drag.Query).Select(track => track.Location))
            : SharedFileDrag.Create(payload, drag.Client, token => SharedBrowserTracksAsync(drag, token), lifetime.Token, SharedDragWarnings());
    }
    static async Task<SharedTrack[]> SharedBrowserTracksAsync(BrowserDrag drag, CancellationToken token)
    {
        // Shared libraries answer at most 500 tracks per request.
        const int pageSize = 500; var tracks = new List<SharedTrack>(); var query = CopyQuery(drag.Query); query.Limit = pageSize;
        for (query.Offset = 0; ; query.Offset += pageSize)
        {
            var (page, summary) = await drag.Client!.BrowseAsync(query, token);
            tracks.AddRange(page);
            if (page.Count < pageSize || tracks.Count >= summary.Tracks) return tracks.ToArray();
        }
    }
    async Task DropBrowserSelectionAsync(BrowserDrag drag, long? playlist)
    {
        if (drag.Client != null) { await ImportRemoteAsync(new RemoteDrag(drag.Ticket!, await SharedBrowserTracksAsync(drag, lifetime.Token)), playlist); return; }
        // Everything shown in a local view is already in the library, so only a playlist has work to do.
        if (!playlist.HasValue) { Status.Text = "Those tracks are already in your library."; return; }
        var added = await AddBrowserSelectionToPlaylistAsync(drag, playlist.Value);
        PlaylistCopyNotice(added.Added, added.Skipped, "the playlist");
        await ReloadPlaylistsAsync();
    }
    void PlaylistCopyNotice(int added, int skipped, string name)
    {
        var message = $"Added {added:N0} tracks to {name}.";
        if (skipped > 0) { message += $" {skipped:N0} already on the playlist were not copied."; ShowNotice(message, warning: true); }
        Status.Text = message;
    }
    async Task<(int Added, int Skipped)> AddBrowserSelectionToPlaylistAsync(BrowserDrag drag, long playlist) => await Task.Run(() =>
    {
        var ids = store.QueryTracks(drag.Query).Select(track => track.Id).ToArray();
        return store.AddNewTracksToPlaylist(playlist, ids);
    });
    AdornerLayer? dropLayer; DropMarker? dropMarker;
    void ClearDropMarker() { if (dropMarker != null) dropLayer?.Remove(dropMarker); dropMarker = null; dropLayer = null; }
    void ShowDropMarker(UIElement target, bool insertion, bool after = false)
    {
        if (dropMarker != null && dropMarker.AdornedElement == target && dropMarker.Insertion == insertion && dropMarker.After == after) return;
        ClearDropMarker(); dropLayer = AdornerLayer.GetAdornerLayer(target);
        if (dropLayer != null) { dropMarker = new DropMarker(target, insertion, after) { IsHitTestVisible = false }; dropLayer.Add(dropMarker); }
    }
    void DropTarget_Leave(object sender, DragEventArgs e) => ClearDropMarker();
    /// <summary>The drop target while dragging: a tinted ring round the playlist under the pointer, or an accent line with a dot where reordered songs will land.</summary>
    sealed class DropMarker(UIElement target, bool insertion, bool after) : Adorner(target)
    {
        public bool Insertion { get; } = insertion; public bool After { get; } = after;
        protected override void OnRender(DrawingContext dc)
        {
            var rect = new Rect(AdornedElement.RenderSize);
            var ink = Application.Current.TryFindResource("AccentInk") as Brush ?? Brushes.Goldenrod;
            var tint = Application.Current.TryFindResource("DropTargetBackground") as Brush ?? Brushes.Transparent;
            var halo = Application.Current.TryFindResource("SurfaceBackground") as Brush ?? Brushes.White;
            if (Insertion)
            {
                var y = After ? Math.Max(1, rect.Height - 1) : 1;
                dc.DrawLine(new Pen(ink, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(6, y), new Point(Math.Max(6, rect.Width - 2), y));
                dc.DrawEllipse(halo, new Pen(ink, 2), new Point(4, y), 3.5, 3.5);
            }
            else dc.DrawRoundedRectangle(tint, new Pen(ink, 1.5), new Rect(0.75, 0.75, Math.Max(0, rect.Width - 1.5), Math.Max(0, rect.Height - 1.5)), 7, 7);
        }
    }
    /// <summary>A playlist's own row, without the playlists nested under it.</summary>
    static UIElement PlaylistRowOf(TreeViewItem node) => node.Template?.FindName("Row", node) as UIElement ?? node;
    void Tracks_DragOver(object sender, DragEventArgs e)
    {
        if (TrackFileDrag.HasOutsideFiles(e.Data))
        {
            e.Effects = !busy && !RemoteView && (!playlistId.HasValue || playlists.Any(p => p.Id == playlistId && !p.IsFolder && !p.IsSmart)) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true; return;
        }
        var regular = playlists.Any(p => p.Id == playlistId && !p.IsFolder && !p.IsSmart);
        var inOrder = sortBy == "PlaylistOrder" && !desc && sortTerms.Count <= 1;
        e.Effects = e.Data.GetData("WBTunesPlaylistOccurrences") is PlaylistDrag d && d.PlaylistId == playlistId && regular && inOrder && FindParent<DataGridRow>(e.OriginalSource as DependencyObject) != null ? DragDropEffects.Copy : DragDropEffects.None;
        var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (e.Effects != DragDropEffects.None && row != null) ShowDropMarker(row, true, e.GetPosition(row).Y > row.ActualHeight / 2); else ClearDropMarker();
        e.Handled = true;
    }
    async void Tracks_Drop(object sender, DragEventArgs e)
    {
        ClearDropMarker();
        if (TrackFileDrag.HasOutsideFiles(e.Data) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            if (RemoteView) { e.Handled = true; return; }
            var targetPlaylistId = playlistId;
            e.Handled = true;
            if (!targetPlaylistId.HasValue || playlists.Any(p => p.Id == targetPlaylistId && !p.IsFolder && !p.IsSmart)) await ImportDroppedAudioAsync(paths, targetPlaylistId);
            return;
        }
        if (e.Data.GetData("WBTunesPlaylistOccurrences") is not PlaylistDrag drag || drag.PlaylistId != playlistId || sortBy != "PlaylistOrder" || desc || sortTerms.Count > 1) return;
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) is not DataGridRow row || row.Item is not TrackRow target || target.Track.PlaylistPosition is not long position) return;
        var after = e.GetPosition(row).Y > row.ActualHeight / 2;
        try { var moved = await Task.Run(() => store.ReorderPlaylistItems(drag.PlaylistId, drag.Positions, position, after)); reselectPlaylistPositions = moved.ToHashSet(); await RefreshAsync(); }
        catch (Exception ex) { Report(ex); }
        e.Handled = true;
    }
    void PlaylistTree_Pressed(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindParent<TextBox>(source) != null) { playlistDragNode = null; return; }
        playlistDragNode = FindParent<TreeViewItem>(e.OriginalSource as DependencyObject);
        playlistDragStart = e.GetPosition(PlaylistsTree);
        // Double-clicking a playlist's name renames it; the chevron still just opens and closes a folder.
        if (e.ClickCount == 2 && playlistDragNode != null && FindParent<System.Windows.Controls.Primitives.ToggleButton>(e.OriginalSource as DependencyObject) == null)
        { e.Handled = true; playlistDragNode.IsSelected = true; var node = playlistDragNode; playlistDragNode = null; Dispatcher.BeginInvoke(DispatcherPriority.Input, () => BeginPlaylistRename(node)); }
    }
    void PlaylistTree_Move(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || playlistDragNode?.Tag is not Playlist p) return;
        var point = e.GetPosition(PlaylistsTree);
        if (Math.Abs(point.X - playlistDragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y - playlistDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        playlistDragNode = null; DragDrop.DoDragDrop(PlaylistsTree, new DataObject("WBTunesPlaylist", p.Id), DragDropEffects.Move);
    }
    void Playlist_DragOver(object sender, DragEventArgs e)
    {
        var data = SharedFileDrag.Payload(e.Data);
        var node = FindParent<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (TrackFileDrag.HasOutsideFiles(data)) e.Effects = !busy && node?.Tag is Playlist { IsFolder: false, IsSmart: false } ? DragDropEffects.Copy : DragDropEffects.None;
        else if (data.GetDataPresent("WBTunesPlaylist")) e.Effects = node == null || node.Tag is Playlist { IsFolder: true } ? DragDropEffects.Move : DragDropEffects.None;
        else if (data.GetDataPresent("WBTunesRemoteTracks")) e.Effects = !busy && node?.Tag is Playlist { IsFolder: false, IsSmart: false } ? DragDropEffects.Copy : DragDropEffects.None;
        else if (data.GetDataPresent("WBTunesTracks")) e.Effects = node?.Tag is Playlist { IsFolder: false, IsSmart: false } ? DragDropEffects.Copy : DragDropEffects.None;
        else if (data.GetData("WBTunesBrowserSelection") is BrowserDrag browser) e.Effects = (browser.Client == null || !busy) && node?.Tag is Playlist { IsFolder: false, IsSmart: false } ? DragDropEffects.Copy : DragDropEffects.None;
        else e.Effects = DragDropEffects.None;
        if (e.Effects != DragDropEffects.None && node != null) ShowDropMarker(PlaylistRowOf(node), false); else ClearDropMarker();
        e.Handled = true;
    }
    async void Playlist_Drop(object sender, DragEventArgs e)
    {
        var data = SharedFileDrag.Payload(e.Data);
        ClearDropMarker();
        var node = FindParent<TreeViewItem>(e.OriginalSource as DependencyObject);
        try
        {
            if (TrackFileDrag.HasOutsideFiles(data) && data.GetData(DataFormats.FileDrop) is string[] paths && node?.Tag is Playlist { IsFolder: false, IsSmart: false } target)
            {
                e.Handled = true; await ImportDroppedAudioAsync(paths, target.Id);
            }
            else if (data.GetData("WBTunesPlaylist") is long movedId && (node == null || node.Tag is Playlist { IsFolder: true }))
            {
                var folderId = (node?.Tag as Playlist)?.Id;
                await Task.Run(() => store.MovePlaylistToFolder(movedId, folderId)); await ReloadPlaylistsAsync(); e.Handled = true;
            }
            else if (data.GetData("WBTunesRemoteTracks") is RemoteDrag remote && node?.Tag is Playlist { IsFolder: false, IsSmart: false } destination)
            { e.Handled = true; await ImportRemoteAsync(remote, destination.Id); }
            else if (data.GetData("WBTunesTracks") is long[] ids && node?.Tag is Playlist p && !p.IsFolder && !p.IsSmart)
            {
                var result = await Task.Run(() => store.AddNewTracksToPlaylist(p.Id, ids)); await ReloadPlaylistsAsync(); PlaylistCopyNotice(result.Added, result.Skipped, p.Name); e.Handled = true;
            }
            else if (data.GetData("WBTunesBrowserSelection") is BrowserDrag browser && node?.Tag is Playlist { IsFolder: false, IsSmart: false } browserTarget)
            { e.Handled = true; await DropBrowserSelectionAsync(browser, browserTarget.Id); }
        }
        catch (Exception ex) { Report(ex); e.Handled = true; }
    }
    void Library_DragOver(object sender, DragEventArgs e)
    {
        var data = SharedFileDrag.Payload(e.Data);
        e.Effects = !busy && (TrackFileDrag.HasOutsideFiles(data) || data.GetDataPresent("WBTunesRemoteTracks") || data.GetDataPresent("WBTunesBrowserSelection")) ? DragDropEffects.Copy : DragDropEffects.None;
        SidebarItem.SetIsDropTarget(LibraryRootButton, e.Effects != DragDropEffects.None);
        e.Handled = true;
    }
    void Library_DragLeave(object sender, DragEventArgs e) => SidebarItem.SetIsDropTarget(LibraryRootButton, false);
    async void Library_Drop(object sender, DragEventArgs e)
    {
        var data = SharedFileDrag.Payload(e.Data);
        SidebarItem.SetIsDropTarget(LibraryRootButton, false);
        if (data.GetData("WBTunesRemoteTracks") is RemoteDrag remote) { e.Handled = true; await ImportRemoteAsync(remote, null); return; }
        if (data.GetData("WBTunesBrowserSelection") is BrowserDrag browser)
        {
            e.Handled = true;
            try { await DropBrowserSelectionAsync(browser, null); } catch (Exception ex) { Report(ex); }
            return;
        }
        if (!TrackFileDrag.HasOutsideFiles(data) || data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true; await ImportDroppedAudioAsync(paths, null);
    }
    async Task ImportRemoteAsync(RemoteDrag drag, long? playlist)
    {
        var duplicates = SharedDuplicateAction.KeepExisting;
        try
        {
            var existing = await Task.Run(() => store.FindExistingSharedTracks(drag.Ticket.LibraryId, drag.Tracks.Select(item => (item.Id, item.Metadata))));
            if (existing.Count > 0)
            {
                if (Dialogs.SharedDuplicates(this, drag.Tracks.Where(item => existing.ContainsKey(item.Id)).Select(item => item.Metadata.Title).ToArray(), drag.Tracks.Length) is not { } choice) return;
                duplicates = choice;
            }
        }
        catch (Exception ex) { Report(ex); return; }
        await RunJob("Copying shared audio…", async () =>
        {
            var service = new HomeShareImportService(store, new HomeShareClient(drag.Ticket), drag.Ticket, jobMediaRoot, Path.Combine(App.DataDirectory, "Share Staging"), Path.Combine(App.DataDirectory, "journals"));
            int copied = 0, overwritten = 0, reused = 0, failed = 0, skippedPlaylist = 0; var errors = new List<string>(); var token = JobToken;
            foreach (var item in drag.Tracks)
            {
                token.ThrowIfCancellationRequested(); SetJobProgress("Copy shared audio", $"Copying {item.Metadata.Title}", copied + overwritten + reused + failed, drag.Tracks.Length);
                try { var result = await Task.Run(() => service.ImportAsync(item, playlist, token, duplicates), token); if (result.SkippedPlaylist) skippedPlaylist++; if (result.AlreadyImported) reused++; else if (result.Overwritten) overwritten++; else copied++; }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failed++; errors.Add($"{item.Metadata.Title}: {ex.Message}"); }
            }
            if (failed > 0) { var dir = Path.Combine(App.DataDirectory, "Import Logs"); Directory.CreateDirectory(dir); var log = Path.Combine(dir, $"share-{Guid.NewGuid():N}.log"); await File.WriteAllLinesAsync(log, errors); ShowNotice($"Home Sharing copy: {copied:N0} copied, {overwritten:N0} overwritten, {reused:N0} reused, {failed:N0} failed. Log: {log}", warning: true); }
            else Status.Text = $"Copied {copied:N0} tracks; overwrote {overwritten:N0}; reused {reused:N0}.";
            if (skippedPlaylist > 0) ShowNotice($"{skippedPlaylist:N0} tracks already on the playlist were not copied to it.", warning: true);
        });
    }
    async Task ImportDroppedAudioAsync(string[] paths, long? targetPlaylist)
    {
        await RunJob("Importing dropped audio…", async () =>
        {
            var service = new AudioDropImportService(store, settings.MediaRoot, settings.ManageImports,
                Path.Combine(App.DataDirectory, "journals"), Path.Combine(App.DataDirectory, "Import Logs"));
            var operation = jobSerial; var token = JobToken;
            var progress = new Progress<AudioDropProgress>(p => { if (operation == jobSerial && !token.IsCancellationRequested) SetJobProgress(p.Phase, p.Message, p.Completed, p.Total); });
            var result = await Task.Run(() => service.ImportAsync(paths, targetPlaylist, progress, token));
            var heading = result.Cancelled ? "Import canceled; completed work was retained." : "Import finished.";
            var playlist = targetPlaylist.HasValue ? $"\n{result.AddedToPlaylist:N0} tracks added to the playlist." : "";
            var skipped = result.SkippedPlaylist > 0 ? $" {result.SkippedPlaylist:N0} already on the playlist were not copied." : "";
            // Files that aren't audio (cover art, cue sheets, text files in an album folder) are passed over, not a problem.
            var notAudio = result.Unsupported > 0 ? $"\n{result.Unsupported:N0} {(result.Unsupported == 1 ? "file wasn't audio and was" : "files weren't audio and were")} skipped." : "";
            var failed = result.Failed > 0 ? $"\n{result.Failed:N0} failed to import." : "";
            var details = result.Failed > 0 || result.Unsupported > 0 ? $"\n\nDetails: {result.LogPath}" : "";
            // Only real failures get the warning icon and stay up until dismissed.
            ShowNotice($"{heading} {result.Imported:N0} imported, {result.Existing:N0} already in the library.{playlist}{skipped}{notAudio}{failed}{details}", warning: result.Failed > 0, sticky: result.Unsupported > 0);
        });
    }
    static T? FindParent<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T t)
                return t;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }
    async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (!FromBrowser(sender)) await EditDetailsForViewAsync(openArtwork: false);
        else if (await BrowserSongsAsync() is { Count: > 0 } tracks) await EditDetailsAsync(openArtwork: false, tracks.ToList());
    }
    async void EditArtwork_Click(object sender, RoutedEventArgs e) => await EditDetailsForViewAsync(openArtwork: true);
    /// <summary>Get Info acts on what the showing view has selected: the focused album or songs in the album gallery, the song list's selection otherwise.</summary>
    async Task EditDetailsForViewAsync(bool openArtwork)
    {
        if (AlbumPaging && VisualLibraryHost.Visibility == Visibility.Visible)
        {
            if (await visualLibrary!.FocusedTracksAsync() is { Count: > 0 } tracks) await EditDetailsAsync(openArtwork, tracks.ToList());
            return;
        }
        await EditDetailsAsync(openArtwork);
    }
    static readonly (string, string)[] SongInfoSpecs = new[] { ("Title", "Title"), ("Artist", "Artist"), ("AlbumArtist", "Album artist"), ("Album", "Album"), ("Genre", "Genre"), ("Composer", "Composer"), ("Grouping", "Grouping"), ("TrackNumber", "Track number"), ("TrackCount", "Track total"), ("DiscNumber", "Disc number"), ("DiscCount", "Disc total"), ("Year", "Year"), ("Rating", "Rating (0–100)"), ("Compilation", "Part of a compilation"), ("MediaCategory", "Section"), ("Comments", "Comments"), ("SortTitle", "Sort title"), ("SortArtist", "Sort artist"), ("SortAlbum", "Sort album"), ("SortAlbumArtist", "Sort album artist"), ("SortComposer", "Sort composer") };
    static readonly System.Reflection.PropertyInfo[] SongInfoProperties = SongInfoSpecs.Select(s => typeof(Track).GetProperty(s.Item1)!).ToArray();
    static (string, string)[] SongInfoFields(IReadOnlyList<Track> tracks)
    {
        var t = tracks[0];
        return SongInfoSpecs.Select((s, i) =>
        {
            var raw = SongInfoProperties[i].GetValue(t);
            var value = raw is int number && number == 0 || raw is long count && count == 0 ? "" : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "";
            if (tracks.Count > 1 && tracks.Skip(1).Any(track => !Equals(SongInfoProperties[i].GetValue(track), SongInfoProperties[i].GetValue(t)))) value = "(Multiple values)";
            return (s.Item2, value);
        }).ToArray();
    }
    /// <param name="given">Songs chosen outside the song list, such as an album in the gallery; Song Info then can't step to neighbouring rows.</param>
    async Task EditDetailsAsync(bool openArtwork, List<Track>? given = null)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        var tracks = given ?? Selection();
        if (tracks.Count == 0)
            return;
        // Comparing every field of hundreds of thousands of songs takes a while.
        var fields = tracks.Count > PageSize ? await Task.Run(() => SongInfoFields(tracks)) : SongInfoFields(tracks);
        TrackRow[] Rows() => TracksGrid.Items.OfType<TrackRow>().ToArray();
        int SelectedIndex(TrackRow[] rows) => given == null && TracksGrid.SelectedItems.Count == 1 && TracksGrid.SelectedItem is TrackRow selected ? Array.IndexOf(rows, selected) : -1;
        async Task<Dialogs.SongInfoStep?> Step(Dialogs.TrackDetailsResult request)
        {
            if (busy) { Status.Text = "Wait for the current library operation to finish."; return null; }
            if (!await ApplySongInfoAsync(tracks, fields, request, stepping: true)) return null;
            var rows = Rows(); var index = SelectedIndex(rows); var target = index < 0 ? -1 : index + request.Move;
            if (target < 0 || target >= rows.Length) return null;
            TracksGrid.SelectedItem = rows[target]; TracksGrid.ScrollIntoView(rows[target]);
            tracks = new List<Track> { rows[target].Track }; fields = SongInfoFields(tracks);
            return new(tracks, fields, target > 0, target + 1 < rows.Length);
        }
        var suggestionFields = new HashSet<string>(new[] { "Artist", "Album", "AlbumArtist", "Composer", "Grouping", "Genre" }, StringComparer.Ordinal);
        var startRows = Rows(); var startIndex = SelectedIndex(startRows);
        var result = Dialogs.TrackDetails(this, tracks, fields, field => suggestionFields.Contains(field) ? store.GetFacets(field) : Array.Empty<string>(), openArtwork, startIndex > 0, startIndex >= 0 && startIndex + 1 < startRows.Length, Step);
        if (result != null) await ApplySongInfoAsync(tracks, fields, result, stepping: false);
        await FinishInlineEditingAsync();
    }
    async Task<bool> ApplySongInfoAsync(List<Track> tracks, (string, string)[] fields, Dialogs.TrackDetailsResult result, bool stepping)
    {
        var specs = SongInfoSpecs; var properties = SongInfoProperties;
        var values = result.Values;
        var parsed = new object[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] == fields[i].Item2) continue;
            if (properties[i].PropertyType == typeof(int))
            {
                if (string.IsNullOrWhiteSpace(values[i])) { parsed[i] = 0; continue; }
                if (!int.TryParse(values[i], out var number) || number < 0 || (properties[i].Name == "Rating" && number > 100))
                {
                    MessageBox.Show(this, $"Enter a valid nonnegative value for {specs[i].Item2}. Ratings range from 0 to 100.");
                    return false;
                }
                parsed[i] = number;
            }
            else if (properties[i].PropertyType == typeof(bool))
            {
                if (!bool.TryParse(values[i], out var value))
                {
                    MessageBox.Show(this, $"Enter true or false for {specs[i].Item2}.");
                    return false;
                }
                parsed[i] = value;
            }
            else
                parsed[i] = values[i];
        }
        var changedFields = properties.Where((property, i) => values[i] != fields[i].Item2).Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        var previousTitles = tracks.ToDictionary(track => track.Id, track => track.Title);
        if (changedFields.Count == 0 && !result.ArtworkChanged && !result.LyricsChanged) return true;
        async Task WriteDetails() { var failures = await Task.Run(() => { var failed = new List<string>(); var done = 0; foreach (var track in tracks) { JobToken.ThrowIfCancellationRequested(); if (!stepping && tracks.Count > 1 && done++ % 20 == 0) { var count = done; Dispatcher.BeginInvoke(() => SetJobProgress("Write tags", $"Writing audio tags {count:N0} of {tracks.Count:N0}…", count - 1, tracks.Count)); } for (var i = 0; i < properties.Length; i++) if (changedFields.Contains(properties[i].Name)) properties[i].SetValue(track, parsed[i]); try { ChangeTrackFile(track, () => { AudioTagWriter.WriteMetadata(track.Location, ToAudioTagMetadata(track), changedFields); if (result.ArtworkChanged) AudioTagWriter.WriteArtwork(track.Location, result.Artwork); if (result.LyricsChanged) AudioTagWriter.WriteLyrics(track.Location, result.Lyrics); if (changedFields.Count > 0) store.SaveTrack(track); }); } catch (Exception ex) { failed.Add($"{track.Title}: {ex.Message}"); } } return failed; }); if (failures.Count > 0) ShowNotice($"Updated {tracks.Count - failures.Count:N0} tracks. {failures.Count:N0} files could not be fully updated; some tag changes may have been written. {string.Join("; ", failures.Take(5))}", warning: true); if (result.ArtworkChanged && current != null && tracks.Any(t => t.Id == current.Id) && failures.Count == 0) SetPlayerArtwork(result.Artwork); }
        var organize = changedFields.Overlaps(new[] { "Artist", "AlbumArtist", "Album", "TrackNumber", "DiscNumber", "Compilation" });
        Task RenameFiles() => RenameRetitledFilesAsync(tracks, previousTitles);
        await inlineSaves;
        if (stepping)
        {
            // Stepping through songs shouldn't wait for the whole list to reload after each one; it reloads when Song Info closes.
            try { await WriteDetails(); if (!organize && changedFields.Contains("Title")) await RenameFiles(); }
            catch (Exception ex) { Report(ex); return false; }
            inlineEditsPending = true; if (organize) inlineEditsToOrganize.AddRange(tracks);
        }
        else
        {
            await RunJob("Writing audio tags…", WriteDetails);
            if (organize) await AutoOrganizeEditedTracksAsync(tracks);
            else if (changedFields.Contains("Title")) await RunJob("Renaming audio files…", RenameFiles);
        }
        if (result.ArtworkChanged) { await InvalidateCoversAsync(tracks.Select(track => track.Location)); albumArt.Clear(); discover?.InvalidateArtwork(); _ = RefreshAsync(); }
        return true;
    }
    async Task InvalidateCoversAsync(IEnumerable<string> files)
    {
        var paths = files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        visualLibrary?.PauseSpectrum();
        try { await spectrumCache.InvalidateAsync(paths); }
        catch (Exception ex) { ShowNotice("Could not refresh Spectrum. " + ex.Message, true); }
        visualLibrary?.InvalidateArtwork(paths);
    }

    async Task RenameRetitledFilesAsync(IReadOnlyList<Track> tracks, IReadOnlyDictionary<long, string> previousTitles)
    {
        var problems = await Task.Run(() => tracks.Where(track => store.GetTrack(track.Id)?.Title == track.Title).Select(track => { string? problem = null; ChangeTrackFile(track, () => problem = ManagedFileRename.Apply(store, settings.MediaRoot, track, previousTitles[track.Id], Path.Combine(App.DataDirectory, "journals"))); return problem; }).OfType<string>().ToArray());
        if (problems.Length > 0) ShowNotice(string.Join("\n", problems.Take(5)), warning: true);
    }
    async void FindReplace_Click(object sender, RoutedEventArgs e) => await FindReplaceForViewAsync();
    /// <summary>Find and Replace acts on the same songs Get Info would.</summary>
    async Task FindReplaceForViewAsync()
    {
        if (AlbumPaging && VisualLibraryHost.Visibility == Visibility.Visible)
        {
            if (await visualLibrary!.FocusedTracksAsync() is { Count: > 0 } tracks) await FindReplaceAsync(tracks.ToList());
            return;
        }
        await FindReplaceAsync(Selection());
    }
    // The text fields of Song Info; numbers, the compilation flag and the section aren't text to search.
    static readonly string[] FindReplaceProperties = { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "Comments", "SortTitle", "SortArtist", "SortAlbum", "SortAlbumArtist", "SortComposer" };
    async Task FindReplaceAsync(List<Track> tracks)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        if (tracks.Count == 0) { Status.Text = "Select the songs or album to search first."; return; }
        var fields = SongInfoSpecs.Where(spec => FindReplaceProperties.Contains(spec.Item1)).ToArray();
        if (Dialogs.FindReplace(this, tracks, fields) is not { } request) return;
        var property = typeof(Track).GetProperty(request.Field)!;
        var changes = tracks.Select(track => (Track: track, Value: request.Apply((string)property.GetValue(track)!))).Where(change => change.Value != (string)property.GetValue(change.Track)!).ToArray();
        if (changes.Length == 0) return;
        var changed = changes.Select(change => change.Track).ToList();
        var changedFields = new HashSet<string>(StringComparer.Ordinal) { request.Field };
        var previousTitles = changed.ToDictionary(track => track.Id, track => track.Title);
        await inlineSaves;
        await RunJob("Writing audio tags…", async () =>
        {
            var failures = await Task.Run(() =>
            {
                var failed = new List<string>();
                foreach (var (track, value) in changes)
                {
                    JobToken.ThrowIfCancellationRequested();
                    property.SetValue(track, value);
                    try { ChangeTrackFile(track, () => { AudioTagWriter.WriteMetadata(track.Location, ToAudioTagMetadata(track), changedFields); store.SaveTrack(track); }); }
                    catch (Exception ex) { failed.Add($"{track.Title}: {ex.Message}"); }
                }
                return failed;
            });
            if (failures.Count > 0) ShowNotice($"Updated {changes.Length - failures.Count:N0} tracks. {failures.Count:N0} files could not be fully updated; some tag changes may have been written. {string.Join("; ", failures.Take(5))}", warning: true);
        });
        if (request.Field is "Artist" or "AlbumArtist" or "Album") await AutoOrganizeEditedTracksAsync(changed);
        else if (request.Field == "Title") await RunJob("Renaming audio files…", () => RenameRetitledFilesAsync(changed, previousTitles));
    }
    async Task AutoOrganizeEditedTracksAsync(IReadOnlyList<Track> tracks)
    {
        if (string.IsNullOrWhiteSpace(settings.MediaRoot)) return;
        var root = Path.GetFullPath(settings.MediaRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // Stepping through Song Info can edit the same song more than once before this runs.
        var managed = tracks.GroupBy(track => track.Id).Select(same => same.Last()).Where(track => ManagedImportMove.IsInside(root, Path.GetFullPath(track.Location))).ToArray();
        if (managed.Length == 0) return;
        try
        {
            await RunJob("Moving audio files…", async () =>
            {
                var token = JobToken; var journals = Path.Combine(App.DataDirectory, "journals");
                var problems = await OrganizeAsync(managed, new FileOrganizer().Preview(managed.Select(ToOrganize), root), root, journals, token);
                if (problems.Count > 0) ShowNotice(string.Join("\n", problems.Take(5)), warning: true);
            });
        }
        catch (Exception ex) { ShowNotice($"Your changes were saved, but the audio files couldn't all be moved: {ex.Message}", warning: true); }
    }
    // A change to the playing song's file closes it for the moment of the write, then playback carries on from the same place, following a rename or move.
    void ChangeTrackFile(Track track, Action change)
    {
        player.ReleaseSourceWhile(track.Location, () =>
        {
            var before = track.Location; change();
            if (string.Equals(before, track.Location, StringComparison.OrdinalIgnoreCase)) return null;
            var location = track.Location;
            Dispatcher.InvokeAsync(() => { if (current?.Id == track.Id) current.Location = location; });
            return location;
        });
    }
    // One song at a time, so only the playing song's own move pauses it.
    Task<List<string>> OrganizeAsync(IReadOnlyCollection<Track> tracks, IReadOnlyList<OrganizeItem> plan, string root, string journals, CancellationToken token) => Task.Run(() =>
    {
        var problems = new List<string>(); var byId = tracks.ToDictionary(track => track.Id);
        foreach (var item in plan) ChangeTrackFile(byId[item.TrackId], () => problems.AddRange(ManagedOrganize.ApplyAsync(store, tracks, new[] { item }, root, journals, token).GetAwaiter().GetResult()));
        return problems;
    }, token);
    static AudioTagMetadata ToAudioTagMetadata(Track t) => new(t.Title, t.Artist, t.AlbumArtist, t.Album, t.Genre, t.Composer, t.Grouping, t.TrackNumber, t.DiscNumber, t.Year, t.Comments, t.Compilation, t.SortTitle, t.SortArtist, t.SortAlbum, t.SortAlbumArtist, t.SortComposer, t.TrackCount, t.DiscCount);
    /// <param name="cover">The decoded <paramref name="bytes"/> from <see cref="ReadPlayerArtwork"/>; without it, as after an artwork edit, they are decoded here.</param>
    void SetPlayerArtwork(byte[]? bytes, ImageSource? cover = null)
    {
        playerArtwork = bytes;
        NowArtwork.Source = null;
        if (bytes != null) try { NowArtwork.Source = cover ?? AlbumArtLoader.DecodeImage(bytes, 0); } catch { NowArtwork.Source = null; }
        NowPlayingButton.IsEnabled = NowArtworkButton.IsEnabled = NowPlayingMenu.IsEnabled = current != null;
        SyncNowPlaying();
    }
    /// <summary>Reads and decodes the playing song's cover off the UI thread; a large cover took long enough to decode that the window stalled at each track change.
    /// It stays full size because the Now Playing stage shows it large.</summary>
    static (byte[]? Bytes, ImageSource? Cover) ReadPlayerArtwork(string path)
    {
        var bytes = AudioTagWriter.ReadArtwork(path);
        if (bytes == null) return (null, null);
        try { return (bytes, AlbumArtLoader.DecodeImage(bytes, 0)); } catch { return (bytes, null); }
    }
    NowPlayingStage? nowPlayingStage; Track? stageTrack; object? stageQueueSource; IReadOnlyList<StageQueueEntry> stageQueueEntries = Array.Empty<StageQueueEntry>();
    bool NowPlayingOpen => nowPlayingStage?.IsOpen == true;
    NowPlayingStage EnsureNowPlayingStage()
    {
        if (nowPlayingStage != null) return nowPlayingStage;
        var stage = new NowPlayingStage(this, VolumeBar, Shuffle, Repeat, MuteButton);
        stage.CloseRequested += CloseNowPlaying;
        stage.PreviousRequested += () => PreviousTrack_Click(this, new RoutedEventArgs());
        stage.PlayPauseRequested += () => Pause_Click(this, new RoutedEventArgs());
        stage.NextRequested += () => NextTrack_Click(this, new RoutedEventArgs());
        stage.MuteRequested += () => Mute_Click(this, new RoutedEventArgs());
        stage.SeekRequested += seconds => { if (current != null) player.Seek(TimeSpan.FromSeconds(seconds)); };
        stage.QueueRowChosen += async index =>
        {
            try
            {
                if (ReferenceEquals(stageQueueSource, sharedPlaybackPage) && sharedPlaybackClient != null) { sharedPlaybackIndex = index; await PlaySharedTrackAsync(); }
                else { queueIndex = index; await PlayAvailableFromCurrentAsync(); }
            }
            catch (Exception e) { Report(e); }
        };
        stage.QueueRowsNeeded += async rows =>
        {
            try
            {
                var found = await Task.Run(() => rows.Select(row => (Row: row, Track: row.TrackId is { } id ? store.GetTrack(id) : null)).ToArray());
                foreach (var (row, track) in found) row.Fill(track?.Title ?? "No longer in your library", track?.Artist ?? "", track?.Duration ?? "", track?.TrackNumber ?? 0, track?.TrackCount ?? 0, track?.DiscNumber ?? 0, track?.DiscCount ?? 0);
            }
            catch (Microsoft.Data.Sqlite.SqliteException e) { Status.Text = $"Could not read the song list: {e.Message}"; }
        };
        RoutedEventHandler shuffleChanged = (_, _) => { if (NowPlayingOpen) RefreshNowPlayingQueue(); };
        Shuffle.Checked += shuffleChanged; Shuffle.Unchecked += shuffleChanged;
        NowPlayingHost.Children.Add(stage);
        return nowPlayingStage = stage;
    }
    void OpenNowPlaying()
    {
        if (current == null) { Status.Text = "Play a song first, then open Now Playing."; return; }
        EnsureNowPlayingStage().Open();
        ThemePalette.SetDarkTitleBar(this);
        stageTrack = null;
        SyncNowPlaying();
        nowPlayingStage!.UpdatePlayback(player.Position, player.Duration, player.WantsPlayback);
    }
    void CloseNowPlaying()
    {
        if (!NowPlayingOpen) return;
        nowPlayingStage!.Close();
        stageTrack = null;
        stageQueueSource = null;
        stageQueueEntries = Array.Empty<StageQueueEntry>();
        nowPlayingStage.SetQueue(stageQueueEntries, -1, "");
        ThemePalette.ApplyTitleBar(this);
    }
    void NowPlaying_Click(object sender, RoutedEventArgs e) => OpenNowPlaying();
    /// <summary>Called whenever the player's artwork changes, which every track change and every stop goes through.</summary>
    void SyncNowPlaying()
    {
        if (!NowPlayingOpen) return;
        if (current == null) { CloseNowPlaying(); return; }
        if (!ReferenceEquals(current, stageTrack))
        {
            stageTrack = current;
            var details = string.Join("  ·  ", new[] { current.Year > 0 ? current.Year.ToString() : "", current.Genre }.Where(part => part.Length > 0));
            nowPlayingStage!.SetTrack(new StageTrack(current.Title, current.Artist, current.Album, details, sharedPlaybackClient != null ? sharedPlaybackPath : current.Location));
            RefreshNowPlayingQueue();
        }
        nowPlayingStage!.SetArtwork(playerArtwork, NowArtwork.Source);
    }
    /// <summary>The whole sequence being played. The rows are kept while the queue stays the same, so moving on a song only moves the marker.</summary>
    void RefreshNowPlayingQueue()
    {
        var shared = sharedPlaybackClient != null;
        object source = shared ? sharedPlaybackPage : queue;
        if (!ReferenceEquals(source, stageQueueSource))
        {
            stageQueueSource = source;
            stageQueueEntries = shared
                ? sharedPlaybackPage.Select((item, index) => { var entry = new StageQueueEntry(index, null); entry.Fill(item.Metadata.Title, item.Metadata.Artist, item.Metadata.Duration, item.Metadata.TrackNumber, item.Metadata.TrackCount, item.Metadata.DiscNumber, item.Metadata.DiscCount); return entry; }).ToArray()
                : new StageQueueRows(queue);
        }
        var note = !shared && Shuffle.IsChecked == true ? "Shuffle is on, so the next song is picked at random." : "";
        nowPlayingStage!.SetQueue(stageQueueEntries, shared ? sharedPlaybackIndex : queueIndex, note);
    }
    bool AlbumGalleryShowing => AlbumPaging && VisualLibraryHost.Visibility == Visibility.Visible;
    /// <summary>Grays out File → Convert… unless the showing view has selected songs. A selection left in the hidden song list doesn't count.</summary>
    async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        var selection = (await CommandSongsAsync(sender, Selection)).ToList();
        if (selection.Count == 0)
        {
            MessageBox.Show(this, "Select the tracks you want to convert.");
            return;
        }
        static int? OptionalNumber(string? value) => int.TryParse(value, out var n) && n > 0 ? n : null;
        var lastOptions = settings.LastConversionOptions ?? new ConversionOptions { RateMode = settings.LastConversionRateMode ?? "bitrate", VbrQuality = OptionalNumber(settings.LastVbrQuality), BitRateKbps = OptionalNumber(settings.LastBitRate),
            SampleRate = OptionalNumber(settings.LastSampleRate), Channels = OptionalNumber(settings.LastChannels), PcmBits = OptionalNumber(settings.LastPcmBits) };
        var editor = new ConversionSettingsWindow(this, settings.ConversionPresets ?? new(), settings.LastConversionFormat, lastOptions, settings.ConversionWorkers, settings.LastConversionPreset, selection);
        var accepted = editor.ShowDialog() == true;
        // The chosen preset is remembered even after Cancel; the options below only once a conversion goes ahead.
        settings.ConversionPresets = editor.Presets.ToList(); settings.LastConversionPreset = editor.SelectedPreset; SaveSettings();
        if (!accepted) return;
        var format = editor.Format; var conversionOptions = editor.Options;
        if (string.IsNullOrWhiteSpace(settings.MediaRoot)) { MessageBox.Show(this, "Choose a managed music folder in Preferences before converting audio.", "Convert audio"); return; }
        settings.LastConversionFormat = format; settings.LastConversionOptions = conversionOptions; settings.ConversionWorkers = editor.Workers;
        SaveSettings();
        await RunJob("Converting audio…", async () =>
        {
            var service = new ManagedConversionService(store, jobMediaRoot, Path.Combine(App.DataDirectory, "journals"));
            var converted = 0; var failedCount = 0; var completed = 0; var failed = new List<string>(); var failureLock = new object();
            // Each FFmpeg audio encode uses one core, so throughput scales with files run side by side (measured ~4x faster at 12 than at 2 on a 12-core CPU).
            var workerCount = Math.Clamp(settings.ConversionWorkers ?? ConversionService.DefaultParallelism, 1, Environment.ProcessorCount);
            using var parallel = new SemaphoreSlim(workerCount, workerCount);
            async Task ConvertOneAsync(Track track, int index)
            {
                await parallel.WaitAsync(JobToken);
                try
                {
                    JobToken.ThrowIfCancellationRequested();
                    Status.Text = $"Converting {index + 1:N0} of {selection.Count:N0}: {track.Title}";
                    SetJobProgress("Convert audio", Status.Text, Volatile.Read(ref completed), selection.Count);
                    var tags = new Dictionary<string, string> { { "title", track.Title }, { "artist", track.Artist }, { "album_artist", track.AlbumArtist }, { "album", track.Album }, { "genre", track.Genre }, { "composer", track.Composer }, { "grouping", track.Grouping }, { "comment", track.Comments }, { "date", track.Year == 0 ? "" : track.Year.ToString(CultureInfo.InvariantCulture) }, { "sort_name", track.SortTitle }, { "sort_artist", track.SortArtist }, { "sort_album", track.SortAlbum } };
                    var token = JobToken;
                    var result = await Task.Run(() => service.ConvertAsync(track, format, conversionOptions with { MetadataTags = tags }, token), token);
                    Interlocked.Increment(ref converted);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Interlocked.Increment(ref failedCount); lock (failureLock) if (failed.Count < 10) failed.Add($"{track.Title}: {ex.Message}"); }
                finally
                {
                    var done = Interlocked.Increment(ref completed);
                    SetJobProgress("Convert audio", Status.Text, done, selection.Count);
                    parallel.Release();
                }
            }
            try { await Task.WhenAll(selection.Select((track, index) => ConvertOneAsync(track, index))); }
            catch (OperationCanceledException) { ShowNotice($"Conversion canceled. Originals and completed files are retained. {converted:N0} converted and added; {failedCount:N0} failed.", failedCount > 0); throw; }
            var details = failed.Count == 0 ? "" : " First errors: " + string.Join("; ", failed);
            ShowNotice($"Conversion finished. Originals are retained. {converted:N0} converted and added to WBTunes; {failedCount:N0} failed{(failedCount > failed.Count ? " (showing the first 10 errors)" : "")}.{details}", failedCount > 0);
        });
    }
    static OrganizeTrack ToOrganize(Track t) => new(t.Id, t.Location, t.Title, t.Artist, t.Album, t.AlbumArtist, t.TrackNumber, t.DiscNumber, t.Compilation);
    async void Organize_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        var tracks = await CommandSongsAsync(sender, Selection);
        if (tracks.Count == 0)
        {
            MessageBox.Show(this, "Select tracks to organize. Use Ctrl+A to select the page, then \"Select all\" at the bottom of the list for every song it holds.");
            return;
        }
        if (Outside.ChooseFolder(this, "Choose the managed audio folder", settings.MediaRoot) is not { } folder)
            return;
        try
        {
            var org = new FileOrganizer();
            var plan = org.Preview(tracks.Select(ToOrganize), folder);
            var preview = string.Join("\n", plan.Take(8).Select(p => $"{Path.GetFileName(p.Source)}\n  → {p.Destination}"));
            var moving = plan.Count(p => !p.AlreadyOrganized && ManagedImportMove.IsInside(folder, p.Source)); var copying = plan.Count(p => !p.AlreadyOrganized) - moving;
            var effect = string.Join(" ", new[] { moving > 0 ? $"{moving:N0} already in this folder will be moved." : "", copying > 0 ? $"{copying:N0} from elsewhere will be copied, keeping the originals." : "", moving + copying < plan.Count ? $"{plan.Count - moving - copying:N0} already in place will stay." : "" }.Where(text => text.Length > 0));
            if (MessageBox.Show(this, $"Organize {plan.Count:N0} selected files into album folders?\n\n{preview}\n\n{effect}", "Organize files — preview", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                return;
            await RunJob("Organizing and verifying audio…", async () =>
            {
                var token = JobToken; var journals = Path.Combine(App.DataDirectory, "journals");
                var problems = await OrganizeAsync(tracks, plan, folder, journals, token);
                if (problems.Count > 0) ShowNotice(string.Join("\n", problems.Take(5)), warning: true);
                settings.MediaRoot = folder; SaveSettings();
            });
        }
        catch (Exception ex) { Report(ex); }
    }
    async void ConsolidateLibrary_Click(object sender, RoutedEventArgs e)
    {
        var root = settings.MediaRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            var picker = new OpenFolderDialog { Title = "Choose your managed music folder", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) };
            if (picker.ShowDialog(this) != true) return;
            root = picker.FolderName;
        }
        await RunJob("Planning library consolidation…", async () =>
        {
            var service = new ConsolidationService(store, Path.Combine(App.DataDirectory, "journals"));
            var plan = await Task.Run(() => service.Plan(root, JobToken));
            var copies = plan.Items.Count(i => !i.AlreadyOrganized);
            var examples = string.Join("\n", plan.Items.Where(i => !i.AlreadyOrganized).Take(5).Select(i => $"{Path.GetFileName(i.Source)} → {i.Destination}"));
            var missing = plan.Missing.Count == 0 ? "" : $"\n{plan.Missing.Count:N0} missing or inaccessible files will be skipped.";
            if (MessageBox.Show(this, $"Consolidate the entire library into:\n{root}\n\n{copies:N0} files to move; {plan.Items.Count - copies:N0} already organized.{missing}\n\n{examples}\n\nWBTunes will verify each managed copy, update the library, then remove its old file. Historical source paths are never removed. Files still used by another library entry or changed since copying are kept. Continue?", "Consolidate Library", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            settings.MediaRoot = root; SaveSettings();
            SetJobProgress("Consolidate", "Consolidating library…", 0, plan.Items.Count);
            var operation = jobSerial;
            var progress = new Progress<ConsolidationProgress>(p => { if (operation == jobSerial) SetJobProgress("Consolidate", p.Message, p.Completed, p.Total); });
            var result = await service.ApplyAsync(plan, cancellationToken: JobToken, itemProgress: progress);
            var issues = plan.Missing.Select(x => "Missing: " + x).Concat(result.Errors).Take(10).ToArray();
            var details = issues.Length == 0 ? "" : "\n\nFirst problems:\n" + string.Join("\n", issues);
            ShowNotice($"{(result.Cancelled ? "Consolidation canceled" : "Consolidation finished")}. {result.Copied:N0} moved and updated, {result.RemovedOriginals:N0} verified old files removed, {result.RetainedOriginals:N0} old files retained, {result.AlreadyOrganized:N0} already organized, {plan.Missing.Count:N0} missing/inaccessible, {result.Failed:N0} failed.{details}", result.Failed > 0 || result.RetainedOriginals > 0 || plan.Missing.Count > 0);
        });
    }
    /// <summary>Artwork Cleanup: reads every song's cover (reusing what earlier checks read from unchanged files), lists albums whose cover is larger
    /// than needed, and rewrites the chosen ones smaller in every song.</summary>
    async void ArtworkCleanup_Click(object sender, RoutedEventArgs e)
    {
        await RunJob("Checking album artwork…", async () =>
        {
            var service = new ArtworkCleanupService(store, ArtworkCleanupWindow.Encode);
            var operation = jobSerial;
            var scanned = new Progress<ArtworkScanProgress>(p => { if (operation == jobSerial) SetJobProgress("Artwork", p.Message, p.Completed, p.Total); });
            var token = JobToken;
            var report = await Task.Run(() => service.ScanAsync(scanned, token), token);
            if (report.Candidates.Count == 0)
            {
                var skipped = report.Missing + report.Unreadable == 0 ? "" : $" {report.Missing:N0} missing and {report.Unreadable:N0} unreadable files were skipped.";
                ShowNotice($"No oversized artwork found. Checked {report.Scanned:N0} songs; {report.WithArtwork:N0} have artwork, using {FormatBytes(report.ArtworkBytes)}.{skipped}", warning: skipped.Length > 0);
                return;
            }
            var backupFolder = Path.Combine(App.DataDirectory, "Artwork Backup");
            var dialog = new ArtworkCleanupWindow(this, report, service.Rules, backupFolder);
            if (dialog.ShowDialog() != true || dialog.Chosen is not { Count: > 0 } chosen) return;
            var operation2 = jobSerial;
            var optimized = new Progress<ArtworkOptimizeProgress>(p => { if (operation2 == jobSerial) SetJobProgress("Optimize", p.Message, p.Completed, p.Total); });
            SetJobProgress("Optimize", "Optimizing artwork…", 0, chosen.Sum(c => c.Tracks.Count));
            var result = await service.OptimizeAsync(chosen, dialog.KeepBackup ? backupFolder : null, (path, change) => player.ReleaseSourceWhile(path, () => { change(); return null; }), optimized, JobToken);
            await InvalidateCoversAsync(chosen.SelectMany(c => c.Tracks.Select(t => t.Location))); albumArt.Clear(); discover?.InvalidateArtwork();
            var problems = result.Errors.Count == 0 ? "" : $" {result.Errors.Count:N0} problems: {string.Join("; ", result.Errors.Take(5))}";
            ShowNotice($"{(result.Cancelled ? "Artwork cleanup canceled" : "Artwork cleanup finished")}. Optimized {result.Covers:N0} covers in {result.Files:N0} songs, saving {FormatBytes(result.BytesSaved)}.{problems}", result.Errors.Count > 0);
        });
    }
    void DarkMode_Click(object sender, RoutedEventArgs e)
    {
        settings.DarkMode = DarkModeMenu.IsChecked;
        ApplyTheme();
        SaveSettings();
    }
    /// <summary>Applies the saved theme and tint everywhere: the window roles, the Windows frame and Mica's light or dark tone.</summary>
    void ApplyTheme()
    {
        ThemePalette.Apply(settings.DarkMode, settings.Tint, settings.TintSelection);
        DarkModeMenu.IsChecked = settings.DarkMode;
        UpdateTitleBarTheme();
        nowPlayingStage?.ApplyTheme();
    }
    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PreferencesWindow(this, settings, AudioPlayer.GetOutputDevices(), App.DataDirectory, () => DlnaStatus);
        var accepted = dialog.ShowDialog() == true;
        // Preferences previews the theme and tint live; Cancel puts back what was saved.
        ApplyTheme();
        if (!accepted) return;
        LibraryRootButton.Content = SidebarLabel(LibraryGlyph, settings.LibraryName);
        if (playlistId == null && !RemoteView) ViewTitle.Text = settings.LibraryName;
        player.OutputDeviceNumber = settings.OutputDeviceNumber;
        VolumeBar.Value = settings.Volume; UpdateMute();
        UseAlbumArtists.IsChecked = settings.UseAlbumArtists;
        ApplyFloatingSearch();
        SaveSettings();
        ApplyDlnaSettings();
    }
    bool SaveSettings()
    {
        settings.Volume = (float)VolumeBar.Value;
        if (SidebarColumn.ActualWidth >= 180) settings.SidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 180, 420);
        // Empty (infinite) once the window is gone, which couldn't be saved.
        var size = WindowState == WindowState.Normal ? new Size(Width, Height) : RestoreBounds.Size;
        if (!size.IsEmpty) { settings.WindowWidth = size.Width; settings.WindowHeight = size.Height; }
        settings.Columns = SongColumns.Select(c => new ColumnLayout { Field = c.SortMemberPath, Width = c.ActualWidth, Index = c.DisplayIndex, Visible = c.Visibility == Visibility.Visible }).ToList();
        if (settings.Save(SettingsPath))
        {
            // The warning stays up until a later save succeeds or the user dismisses it.
            if (NoticeBox.Visibility == Visibility.Visible && Notice.Text == SettingsSaveWarning) NoticeBox.Visibility = Visibility.Collapsed;
            return true;
        }
        if (settings.Unreadable) return false;
        Status.Text = SettingsSaveWarning;
        ShowNotice(SettingsSaveWarning, warning: true);
        return false;
    }
    const string SettingsSaveWarning = "Your settings couldn't be saved because the settings file is in use or can't be written. WBTunes will try again at the next change.";
    // Keeps offering to retry the final save until it works or the user chooses to close without it. Returns whether the settings were saved.
    static bool FinishSettingsSave(Func<bool> trySave, Func<bool> askToRetry)
    {
        while (!trySave())
            if (!askToRetry()) return false;
        return true;
    }
    bool AskToRetrySettingsSave() => MessageBox.Show(this,
        $"WBTunes couldn't save your settings because the settings file is in use by another program or can't be written:\n{SettingsPath}\n\nClose any program that may be using it, then choose Yes to try again. Choose No to close WBTunes without saving your latest settings.",
        "Settings not saved", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes;
    // Antivirus and search indexers can briefly hold these files open, so a busy file gets a few short retries rather than an error.
    static bool TryWriteSettingsFile(string path, string json)
    {
        var temp = path + ".tmp";
        foreach (var wait in new[] { 20, 50, 100, 200, 0 })
        {
            try
            {
                File.WriteAllText(temp, json);
                File.Move(temp, path, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(wait); }
        }
        return false;
    }
    void SetSidebarCollapsed(bool collapsed, bool save = true)
    {
        settings.SidebarCollapsed = collapsed;
        SidebarColumn.MinWidth = collapsed ? 0 : 180;
        SidebarColumn.Width = collapsed ? new GridLength(0) : new GridLength(Math.Clamp(settings.SidebarWidth, 180, 420));
        SidebarSplitterColumn.Width = collapsed ? new GridLength(0) : new GridLength(8);
        SidebarSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarRoot.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarMenu.IsChecked = !collapsed;
        // Hiding is done from the sidebar's own corner; once it's hidden, a button at the start of the player row brings it back.
        ShowSidebarButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        ContentCard.Margin = collapsed ? new Thickness(8, 0, 8, 8) : new Thickness(0, 0, 8, 8);
        PlayerRow.Margin = collapsed ? new Thickness(8, 0, 8, 0) : new Thickness(0, 0, 8, 0);
        if (save) SaveSettings();
    }
    void SidebarToggle_Click(object sender, RoutedEventArgs e) => SetSidebarCollapsed(!settings.SidebarCollapsed);
    void SidebarMenu_Click(object sender, RoutedEventArgs e) => SetSidebarCollapsed(SidebarMenu.IsChecked != true);
    void SidebarSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        settings.SidebarWidth = Math.Clamp(SidebarColumn.ActualWidth, 180, 420);
        SaveSettings();
    }
    void SidebarRoot_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSidebarArtworkSize();
    void UpdateSidebarArtworkSize()
    {
        if (SelectedArtworkPanel != null && SidebarRoot != null && SidebarContent != null && SidebarRoot.ActualWidth > 0)
            SelectedArtworkPanel.Height = Math.Min(Math.Min(260, Math.Max(0, SidebarRoot.ActualWidth - 32)), Math.Max(0, SidebarContent.ActualHeight - 130));
    }
    bool SaveViewSettings()
    {
        settings.SearchText = SearchBox.Text;
        if (!RemoteView) settings.LastPlaylistId = playlistId;
        settings.BrowserSelections ??= new();
        foreach (var pair in facetLists) settings.BrowserSelections[pair.Key] = SelectedValues(pair.Value);
        RememberViewSort();
        return SaveSettings();
    }
    async void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Shared libraries are read-only. Drag tracks to a local playlist or library to copy them."; return; }
        if (FromBrowser(sender)) await RevealBrowserSongsAsync();
        else RevealTracks(await CommandSongsAsync(sender, PageSelection, openAlbum: true));
    }
    /// <summary>Opens the folder of the first song that is still on disk, with its file selected.</summary>
    void RevealTracks(IReadOnlyList<Track> tracks)
    {
        if (RemoteView || tracks.Count == 0) return;
        var t = tracks.FirstOrDefault(track => !string.IsNullOrWhiteSpace(track.Location) && File.Exists(track.Location));
        if (t == null) { Status.Text = tracks.Count == 1 ? "The audio file could not be found." : "None of these audio files could be found."; return; }
        Outside.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{t.Location}\"") { UseShellExecute = true });
    }
    void SongsView_Click(object sender, RoutedEventArgs e) => SetLibraryView(false);
    /// <summary>Queues everything a query matches and starts at <paramref name="entry"/>.</summary>
    async Task PlayQueryAsync(TrackQuery query, QueueEntry entry, bool shuffle)
    {
        sharedPlaybackClient = null; sharedPlaybackId = 0;
        var request = ++playRequest;
        var matching = await Task.Run(() => store.QueryQueue(query));
        if (request != playRequest || closing) return;
        await StartQueueAsync(matching, entry, shuffle);
    }
    async Task StartQueueAsync(IReadOnlyList<QueueEntry> matching, QueueEntry entry, bool shuffle)
    {
        if (shuffle && matching.Count > 0)
        {
            matching = matching.OrderBy(_ => Random.Shared.Next()).ToArray();
            if (matching.Count > 1 && matching[0] == entry)
                matching = matching.Skip(1).Append(matching[0]).ToArray();
            entry = matching[0];
        }
        queue = matching; failedQueueTracks.Clear();
        queueIndex = -1;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i].TrackId == entry.TrackId && queue[i].PlaylistPosition == entry.PlaylistPosition) { queueIndex = i; break; }
        await PlayAvailableFromCurrentAsync();
    }
    /// <summary>The song list is showing exactly one album: its name alone would also match every other "Greatest Hits".</summary>
    sealed record AlbumScope(string Album, string Owner, bool Compilation, bool InAlbumOrder = true);
    AlbumScope? albumScope;
    // Retain recently used views for quick switching. The timer runs only after leaving a view.
    readonly DispatcherTimer idleCacheTimer = new() { Interval = TimeSpan.FromMinutes(10) };
    void ScheduleCacheRelease()
    {
        if (closing) return;
        idleCacheTimer.Stop();
        idleCacheTimer.Start();
    }

    void ReleaseIdleCaches()
    {
        idleCacheTimer.Stop();
        if (!JumpOpen)
        {
            searchIndex = null;
            jump?.ReleaseCaches();
        }
        if (VisualLibraryHost.Visibility != Visibility.Visible) visualLibrary?.ReleaseCaches();
    }

    JumpOverlay? jump;
    LibrarySearchIndex? searchIndex;
    Task? searchIndexTask;
    (long Version, bool Compilations) searchIndexState = (long.MinValue, false);
    bool JumpOpen => jump?.IsOpen == true;
    void Jump_Click(object sender, RoutedEventArgs e) => OpenJump();
    /// <summary>Off means no floating search at all: no shortcut, no menu entry, and no copy of the library held in memory.</summary>
    void ApplyFloatingSearch()
    {
        JumpMenu.Visibility = JumpMenuSeparator.Visibility = settings.FloatingSearch ? Visibility.Visible : Visibility.Collapsed;
        SearchShortcutHint.Tag = settings.FloatingSearch ? "On" : "Off";
        if (settings.FloatingSearch) return;
        jump?.Close();
        jump?.ReleaseCaches();
        searchIndex = null;
    }
    void OpenJump(string text = "")
    {
        if (!settings.FloatingSearch) return;
        if (jump == null)
        {
            jump = new JumpOverlay(id => store.GetTrack(id)?.Location is { Length: > 0 } location && File.Exists(location) ? AudioTagWriter.ReadArtwork(location) : null);
            jump.Closed += ScheduleCacheRelease;
            jump.Activated += (item, showInLibrary) => _ = RunJumpAsync(item, showInLibrary);
            JumpHost.Children.Add(jump);
        }
        jump.SetPlaylists(playlists.Where(p => !p.IsFolder).Select(p => new JumpPlaylist(p.Id, p.Name, p.IsSmart ? "Smart playlist" : "Playlist")).ToArray());
        jump.Index = searchIndex;
        jump.Open(text);
        _ = RefreshSearchIndexAsync();
    }
    /// <summary>Rebuilt in the background when the library has changed; until then searches answer from the previous copy.</summary>
    Task RefreshSearchIndexAsync()
    {
        if (searchIndexTask is { IsCompleted: false } running)
        {
            searchRefreshPending = true;
            return running;
        }
        return searchIndexTask = RefreshPendingSearchesAsync();
    }
    bool searchRefreshPending;
    async Task RefreshPendingSearchesAsync()
    {
        do
        {
            searchRefreshPending = false;
            await BuildSearchIndexAsync();
        } while (searchRefreshPending && !closing && settings.FloatingSearch);
    }
    async Task BuildSearchIndexAsync()
    {
        try
        {
            var token = lifetime.Token;
            var versions = await Task.Run(store.GetViewVersions, token);
            var state = (Version: versions.Search, Compilations: GroupCompilations.IsChecked == true);
            if (closing || !settings.FloatingSearch || (searchIndex != null && state == searchIndexState)) return;
            var built = await Task.Run(() => store.BuildSearchIndex(state.Compilations, token), token);
            if (closing || !settings.FloatingSearch) return;
            searchIndex = built; searchIndexState = state;
            if (jump != null) jump.Index = built;
        }
        catch (OperationCanceledException) { }
        catch (Microsoft.Data.Sqlite.SqliteException e) { if (!closing && !lifetime.IsCancellationRequested) Status.Text = $"Jump could not read the library: {e.Message}"; }
    }
    async Task RunJumpAsync(JumpItem item, bool showInLibrary)
    {
        try
        {
            var compilations = GroupCompilations.IsChecked == true;
            switch (item.Payload)
            {
                case JumpPlaylist playlist: ShowPlaylist(playlist.Id); break;
                case ArtistHit artist when showInLibrary: await ShowInLibraryAsync("Artist", artist.Name); break;
                case AlbumHit album when showInLibrary: await ShowInLibraryAsync("Album", album.Album, scope: new AlbumScope(album.Album, album.Owner, album.Compilation)); break;
                case SongHit { Album.Length: > 0 } song when showInLibrary: await ShowInLibraryAsync("Album", song.Album, song.Id, new AlbumScope(song.Album, song.Owner, song.Compilation)); break;
                case SongHit song when showInLibrary: await ShowInLibraryAsync("Title", song.Title, song.Id); break;
                case ArtistHit artist:
                    await PlayQueryAsync(new TrackQuery { Artists = new() { artist.Name }, Limit = 1000000 }, new QueueEntry(artist.FirstTrackId, null), true);
                    break;
                case AlbumHit album:
                    var albumQuery = VisualAlbumsWindow.AlbumQuery(new TrackQuery(), album.Album, album.Owner, album.Compilation, null, compilations);
                    var first = (await Task.Run(() => store.QueryQueue(albumQuery))).FirstOrDefault();
                    if (first != null) await PlayQueryAsync(albumQuery, first, false);
                    break;
                case SongHit song:
                    // The album plays on from the song, or the song plays alone if it has no album.
                    if (song.Album.Length > 0) await PlayQueryAsync(VisualAlbumsWindow.AlbumQuery(new TrackQuery(), song.Album, song.Owner, song.Compilation, null, compilations), new QueueEntry(song.Id, null), false);
                    else { sharedPlaybackClient = null; sharedPlaybackId = 0; queue = new[] { new QueueEntry(song.Id, null) }; failedQueueTracks.Clear(); queueIndex = 0; await PlayAvailableFromCurrentAsync(); }
                    break;
            }
        }
        catch (Exception e) { Report(e); }
    }
    void ShowPlaylist(long id)
    {
        CloseNowPlaying();
        static TreeViewItem? Find(ItemsControl parent, long playlist, List<TreeViewItem> path)
        {
            foreach (TreeViewItem node in parent.Items)
            {
                if (node.Tag is Playlist p && p.Id == playlist) return node;
                path.Add(node);
                if (Find(node, playlist, path) is { } found) return found;
                path.RemoveAt(path.Count - 1);
            }
            return null;
        }
        var ancestors = new List<TreeViewItem>();
        if (Find(PlaylistsTree, id, ancestors) is not { } target) return;
        foreach (var ancestor in ancestors) ancestor.IsExpanded = true;
        if (settings.SidebarCollapsed) SetSidebarCollapsed(false, save: true);
        target.IsSelected = true; target.BringIntoView();
    }
    async Task ShowInLibraryAsync(string field, string text, long? selectTrack = null, AlbumScope? scope = null)
    {
        CloseNowPlaying();
        await ShowAllAudioAsync();
        SetLibraryView(false);
        SearchField.SelectedItem = SearchField.Items.OfType<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, field)) ?? SearchField.SelectedItem;
        albumScope = scope; UpdateSortControls();
        SearchBox.Text = text;
        // Refreshing now rather than after the typing delay, so that the song can be selected once it is listed.
        searchTimer.Stop(); offset = 0; SaveViewSettings();
        await RefreshAsync();
        if (selectTrack is not { } id || TracksGrid.Items.OfType<TrackRow>().FirstOrDefault(row => row.Track.Id == id) is not { } target) return;
        TracksGrid.SelectedItem = target; TracksGrid.ScrollIntoView(target);
    }
    void UpdateAlbumButtons()
    {
        if (playlistId == null && visualLibrary != null && settings.VisualSpectrum != visualLibrary.ShowingSpectrum)
        {
            settings.VisualSpectrum = visualLibrary.ShowingSpectrum;
            SaveSettings();
        }
        SpectrumViewButton.Visibility = playlistId == null ? Visibility.Visible : Visibility.Collapsed;
        SpectrumViewButton.IsChecked = visualLibrary?.ShowingSpectrum == true;
        AlbumsViewButton.IsChecked = SpectrumViewButton.IsChecked != true;
    }

    void VisualAlbums_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteView) { Status.Text = "Album browsing is available for the local library."; return; }
        if (visualLibrary == null)
        {
            visualLibrary = new VisualAlbumsWindow(store, Query(false), GroupCompilations.IsChecked == true, PlayQueryAsync, settings.VisualAlbumSort, settings.VisualRecentlyAdded, sort => { settings.VisualAlbumSort = sort; SaveSettings(); }, recent => { settings.VisualRecentlyAdded = recent; if (settings.VisualLibraryView && !DiscoverOpen) MarkCurrentSection(); SaveSettings(); }, settings.VisualArtist, settings.VisualArtistMode, settings.VisualAlbumOffset, (artist, artistMode, pageOffset) =>
            {
                if (settings.VisualArtist == artist && settings.VisualArtistMode == artistMode && settings.VisualAlbumOffset == pageOffset) return;
                settings.VisualArtist = artist; settings.VisualArtistMode = artistMode; settings.VisualAlbumOffset = pageOffset; SaveSettings();
            }, settings.VisualRecentlyAddedRange, range => { settings.VisualRecentlyAddedRange = range; SaveSettings(); });
            visualLibrary.EnableSpectrum(spectrumCache, () => player.WantsPlayback);
            if (settings.VisualSpectrum && !settings.VisualRecentlyAdded) visualLibrary.SelectSpectrum(true);
            visualLibrary.Actions = this;
            visualLibrary.ListVersion = LibraryVersionFor;
            visualLibrary.PagingChanged += () =>
            {
                UpdatePageFooter();
                if (VisualLibraryHost.Visibility == Visibility.Visible) UpdateAlbumButtons();
            };
            VisualLibraryHost.Content = visualLibrary;
            VisualHeaderHost.Content = visualLibrary.HeaderBar;
        }
        if (sender == AlbumsViewButton || sender == SpectrumViewButton)
            visualLibrary.SelectSpectrum(sender == SpectrumViewButton);
        visualLibrary.UpdateQuery(Query(false), GroupCompilations.IsChecked == true, ViewTitle.Text);
        SetLibraryView(true);
    }
    /// <summary>Counts the views chosen in the sidebar, so one that was still loading doesn't replace a later choice.</summary>
    int navigationRequest;
    async void LibraryNavigation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (changing) return;
        // Ctrl-clicking the highlighted section clears it, but its view is still open.
        if (LibraryNavigation.SelectedItem is not ListBoxItem item) { MarkCurrentSection(); return; }
        var request = ++navigationRequest;
        var category = (item.Tag as string) switch { "Audiobooks" => MediaCategories.Audiobook, "VoiceMemos" => MediaCategories.VoiceMemo, _ => MediaCategories.Music };
        if (category != mediaView) { LeaveDiscover(); SelectLibrarySection((string)item.Tag); await ShowAllAudioAsync(category); }
        else if (playlistId.HasValue || RemoteView) await ShowAllAudioAsync();
        if (request != navigationRequest) return;
        switch (item.Tag as string)
        {
            case "Audiobooks" or "VoiceMemos":
                SetLibraryView(false);
                break;
            case "Songs":
                settings.VisualRecentlyAdded = false;
                SetLibraryView(false);
                break;
            case "Albums":
                settings.VisualRecentlyAdded = false;
                if (visualLibrary != null) visualLibrary.SetRecentlyAdded(false);
                VisualAlbums_Click(this, new RoutedEventArgs());
                break;
            case "Discover":
                ShowDiscover();
                break;
            case "RecentlyAdded":
                settings.VisualRecentlyAdded = true;
                settings.VisualArtist = null; settings.VisualArtistMode = false; settings.VisualAlbumOffset = 0;
                if (visualLibrary != null) visualLibrary.SetRecentlyAdded(true);
                VisualAlbums_Click(this, new RoutedEventArgs());
                break;
        }
    }
    string MusicSection => settings.VisualLibraryView ? settings.VisualRecentlyAdded ? "RecentlyAdded" : "Albums" : "Songs";
    static string SectionTag(string category) => category == MediaCategories.Audiobook ? "Audiobooks" : category == MediaCategories.VoiceMemo ? "VoiceMemos" : "Songs";
    /// <summary>Shows the Audiobooks and Voice Memos entries only when the library has some, rechecking after catalog changes.</summary>
    bool mediaSectionsUpdating;
    async Task UpdateMediaSectionsAsync()
    {
        if (mediaSectionsUpdating) return;
        mediaSectionsUpdating = true;
        try
        {
            var counts = await Task.Run(() =>
            {
                var version = store.GetCatalogVersion();
                if (version == mediaSectionsVersion) return default((long Version, long Books, long Memos)?);
                return (version, store.CountTracks(new TrackQuery { MediaCategory = MediaCategories.Audiobook }), store.CountTracks(new TrackQuery { MediaCategory = MediaCategories.VoiceMemo }));
            });
            if (counts is not { } found) return;
            mediaSectionsVersion = found.Version;
            // A section stays visible while it's open, even if its last song was just moved out.
            AudiobooksSection.Visibility = found.Books > 0 || mediaView == MediaCategories.Audiobook ? Visibility.Visible : Visibility.Collapsed;
            VoiceMemosSection.Visibility = found.Memos > 0 || mediaView == MediaCategories.VoiceMemo ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException) { }
        finally { mediaSectionsUpdating = false; }
    }
    /// <summary>Highlights the section being shown. An open playlist or shared library is none of them, so that one click on any section, Songs included, goes there.</summary>
    void MarkCurrentSection() => SelectLibrarySection(playlistId.HasValue || RemoteView ? null : DiscoverOpen ? "Discover" : mediaView != MediaCategories.Music ? SectionTag(mediaView) : MusicSection);
    void SelectLibrarySection(string? section)
    {
        var item = LibraryNavigation.Items.OfType<ListBoxItem>().FirstOrDefault(x => Equals(x.Tag, section));
        if (LibraryNavigation.SelectedItem == item) return;
        var before = changing;
        changing = true; LibraryNavigation.SelectedItem = item; changing = before;
    }
    void ColumnBrowserMenu_Click(object sender, RoutedEventArgs e)
    {
        SetColumnBrowserVisible(ColumnBrowserMenu.IsChecked);
        SaveSettings();
    }
    void SetColumnBrowserVisible(bool visible)
    {
        ColumnBrowserMenu.IsChecked = visible;
        BrowserToggle.IsChecked = visible;
        ColumnBrowserBar.Visibility = FacetScroller.Visibility = BrowserSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BrowserRow.MinHeight = visible ? 80 : 0;
        BrowserRow.Height = visible ? new GridLength(Math.Clamp(settings.ColumnBrowserHeight, 80, 800)) : new GridLength(0);
        if (settings.VisualLibraryView) settings.ColumnBrowserVisibleAlbums = visible;
        else settings.ColumnBrowserVisibleSongs = visible;
        if (visible) RefreshReopenedPanes();
    }
    void RefreshReopenedPanes()
    {
        bool NeedsRefresh() => tracksNeedRefresh && TracksView.Visibility == Visibility.Visible
            || facetsNeedRefresh && FacetScroller.Visibility == Visibility.Visible;
        if (!IsLoaded || !NeedsRefresh()) return;
        var version = refreshVersion;
        // Navigation can change the playlist and start its own refresh before this runs.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            if (version == refreshVersion && NeedsRefresh()) await RefreshAsync();
        });
    }
    void BrowserSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        settings.ColumnBrowserHeight = BrowserRow.ActualHeight;
        SaveSettings();
    }
    DiscoverView? discover;
    bool DiscoverOpen => DiscoverHost.Visibility == Visibility.Visible;
    /// <summary>Discover replaces the song list and its filters until another view is chosen.</summary>
    void ShowDiscover()
    {
        if (RemoteView) return;
        CloseNowPlaying();
        discover ??= new DiscoverView(store, albumArt, new DiscoverView.Actions(PlayDiscoverAlbumAsync, OpenDiscoverAlbumAsync, PlayUnheardAsync, ShuffleAlbumsAsync, ShowRecentlyAddedFromDiscover), lifetime.Token);
        DiscoverHost.Content ??= discover;
        TracksView.Visibility = VisualLibraryHost.Visibility = Visibility.Collapsed;
        DiscoverHost.Visibility = Visibility.Visible;
        ViewActions.Visibility = PageNavigation.Visibility = Visibility.Collapsed;
        PlaySelectionButton.Visibility = ShuffleViewButton.Visibility = EditDetailsButton.Visibility = MoreActionsButton.Visibility = Visibility.Collapsed;
        ColumnBrowserBar.Visibility = FacetScroller.Visibility = BrowserSplitter.Visibility = Visibility.Collapsed;
        BrowserRow.MinHeight = 0; BrowserRow.Height = new GridLength(0);
        // Discover has its own shelves; the header just names it.
        if (TitleArea.Visibility == Visibility.Visible || VisualHeaderHost.Visibility == Visibility.Visible) titleBeforeDiscover = ViewTitle.Text;
        ViewTitle.Text = "Discover"; ViewSubtitle.Visibility = Visibility.Collapsed; FilterChips.Visibility = Visibility.Collapsed;
        TitleArea.Visibility = Visibility.Visible; VisualHeaderHost.Visibility = Visibility.Collapsed;
        settings.LastViewDiscover = true; SaveSettings();
        MarkCurrentSection();
        _ = discover.ShowAsync(GroupCompilations.IsChecked == true);
    }
    /// <summary>Back to the songs or albums view that was showing before Discover.</summary>
    void LeaveDiscover()
    {
        if (!DiscoverOpen) return;
        if (settings.VisualLibraryView && !RemoteView) VisualAlbums_Click(this, new RoutedEventArgs()); else SetLibraryView(false, save: false);
    }
    AlbumScope ScopeOf(AlbumSummary album) => new(album.Album, album.Owner, album.Compilation);
    TrackQuery AlbumQueryOf(AlbumSummary album) => VisualAlbumsWindow.AlbumQuery(new TrackQuery(), album.Album, album.Owner, album.Compilation, null, GroupCompilations.IsChecked == true);
    async Task PlayDiscoverAlbumAsync(AlbumSummary album, bool shuffle)
    {
        try
        {
            var query = AlbumQueryOf(album);
            var first = (await Task.Run(() => store.QueryQueue(query))).FirstOrDefault();
            if (first != null) await PlayQueryAsync(query, first, shuffle);
        }
        catch (Exception e) { Report(e); }
    }
    /// <summary>Shows the album in the song list in track order, where its album block has the cover, Play and Shuffle.</summary>
    async Task OpenDiscoverAlbumAsync(AlbumSummary album)
    {
        try { await ShowInLibraryAsync("Album", album.Album, scope: ScopeOf(album)); }
        catch (Exception e) { Report(e); }
    }
    /// <summary>Shuffles every song in the library that has never been played.</summary>
    async Task PlayUnheardAsync()
    {
        try { await PlayQueryAsync(new TrackQuery { MaximumPlayCount = 0, MediaCategory = MediaCategories.Music }, new QueueEntry(0, null), shuffle: true); }
        catch (Exception e) { Report(e); }
    }
    /// <summary>Shuffles together the songs of every album on a Discover shelf.</summary>
    async Task ShuffleAlbumsAsync(IReadOnlyList<AlbumSummary> albums)
    {
        try
        {
            var queries = albums.Select(AlbumQueryOf).ToArray();
            var entries = await Task.Run(() => queries.SelectMany(store.QueryQueue).OrderBy(_ => Random.Shared.Next()).ToArray());
            if (entries.Length == 0) return;
            sharedPlaybackClient = null; sharedPlaybackId = 0; ++playRequest;
            queue = entries; failedQueueTracks.Clear(); queueIndex = 0;
            await PlayAvailableFromCurrentAsync();
        }
        catch (Exception e) { Report(e); }
    }
    void ShowRecentlyAddedFromDiscover()
    {
        if (LibraryNavigation.Items.OfType<ListBoxItem>().FirstOrDefault(item => Equals(item.Tag, "RecentlyAdded")) is { } recent) LibraryNavigation.SelectedItem = recent;
    }
    string? titleBeforeDiscover;
    void SetLibraryView(bool visual, bool save = true)
    {
        if (DiscoverOpen && titleBeforeDiscover != null) { ViewTitle.Text = titleBeforeDiscover; titleBeforeDiscover = null; }
        DiscoverHost.Visibility = Visibility.Collapsed;
        settings.LastViewDiscover = false;
        ViewActions.Visibility = PageNavigation.Visibility = Visibility.Visible;
        FilterChips.Visibility = Visibility.Visible;
        settings.VisualLibraryView = visual;
        // The theme is applied once when it changes; re-applying it here made every view switch restyle the whole window.
        TracksView.Visibility = visual ? Visibility.Collapsed : Visibility.Visible;
        VisualLibraryHost.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
        // In the album gallery the gallery's own heading and sort take the title's place, beside a List / Grid switch.
        VisualHeaderHost.Visibility = visual && VisualHeaderHost.Content != null ? Visibility.Visible : Visibility.Collapsed;
        TitleArea.Visibility = VisualHeaderHost.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ViewModeSwitch.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
        SongsViewButton.IsChecked = !visual;
        if (visual) UpdateAlbumButtons();
        SetColumnBrowserVisible(visual ? settings.ColumnBrowserVisibleAlbums : settings.ColumnBrowserVisibleSongs);
        var songActions = visual ? Visibility.Collapsed : Visibility.Visible;
        PlaySelectionButton.Visibility = ShuffleViewButton.Visibility = EditDetailsButton.Visibility = MoreActionsButton.Visibility = ColumnsButton.Visibility = songActions;
        GroupByActions.Visibility = songActions;
        UpdateSearchPlaceholder();
        MarkCurrentSection();
        UpdatePageFooter();
        UpdateSummary();
        RefreshReopenedPanes();
        if (save) SaveSettings();
    }
    async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (FromBrowser(sender)) { await PlayBrowserSongsAsync(); return; }
        if (!AlbumGalleryShowing) { if (SongListShowing) await PlaySelectionAsync(); return; }
        try { await visualLibrary!.PlaySelectionAsync(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report(ex); }
    }
    async void Tracks_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) != null)
            await PlaySelectionAsync();
    }
    /// <summary>Plays the shared library's list from <paramref name="track"/>, one of those on this page.</summary>
    async Task PlaySharedAsync(Track? track)
    {
        if (track == null || !remoteRows.ContainsKey(track.Id)) return;
        sharedPlaybackClient = remoteClient; sharedPlaybackQuery = Query(); sharedPlaybackOffset = offset;
        sharedPlaybackPage = page.Where(t => remoteRows.ContainsKey(t.Id)).Select(t => remoteRows[t.Id]).ToArray();
        sharedPlaybackIndex = Array.FindIndex(sharedPlaybackPage.ToArray(), item => item.Id == track.Id);
        await PlaySharedTrackAsync();
    }
    async Task PlaySelectionAsync()
    {
        if (RemoteView) { await PlaySharedAsync(PageSelection().FirstOrDefault()); return; }
        sharedPlaybackClient = null; sharedPlaybackId = 0;
        var selected = PageSelection().FirstOrDefault();
        if (selected == null)
            return;
        var request = ++playRequest;
        var q = Query(false);
        var matchingQueue = await Task.Run(() => store.QueryQueue(q));
        if (request != playRequest)
            return;
        queue = matchingQueue;
        failedQueueTracks.Clear();
        queueIndex = -1;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i].TrackId == selected.Id && queue[i].PlaylistPosition == selected.PlaylistPosition)
            {
                queueIndex = i;
                break;
            }
        await PlayAvailableFromCurrentAsync();
    }
    async Task PlaySharedTrackAsync()
    {
        if (sharedPlaybackClient == null || sharedPlaybackIndex < 0 || sharedPlaybackIndex >= sharedPlaybackPage.Count) return;
        var remote = sharedPlaybackPage[sharedPlaybackIndex]; var track = remote.Metadata; var extension = remote.Extension.ToLowerInvariant();
        if (!new[] { ".mp3", ".mp2", ".m4a", ".m4b", ".aac", ".wav", ".aif", ".aiff", ".flac", ".ogg", ".opus", ".wma", ".ape", ".wv", ".mpc", ".mka", ".ac3" }.Contains(extension)) { Status.Text = "Unsupported shared audio format."; return; }
        var remoteRequest = ++playRequest; var client = sharedPlaybackClient;
        var dir = Path.Combine(App.DataDirectory, "Share Playback"); Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + extension);
        try
        {
            Status.Text = "Loading shared audio for playback…";
            await client.DownloadAsync(remote, temp, lifetime.Token);
            if (remoteRequest != playRequest || closing) { File.Delete(temp); return; }
            player.Stop(); if (sharedPlaybackPath != null) { try { File.Delete(sharedPlaybackPath); } catch (IOException) { } }
            sharedPlaybackPath = temp; queue = Array.Empty<QueueEntry>(); queueIndex = -1; current = track;
            NowTitle.Text = track.Title; NowArtist.Text = NowDetail(track.Artist, track.Album);
            (byte[]? Bytes, ImageSource? Cover) artwork = default; try { artwork = await Task.Run(() => ReadPlayerArtwork(temp)); } catch { }
            if (remoteRequest != playRequest || closing) { try { File.Delete(temp); } catch (IOException) { } return; }
            SetPlayerArtwork(artwork.Bytes, artwork.Cover);
            sharedPlaybackId = await player.PlayIdentifiedAsync(temp, lifetime.Token, track.DurationMs > 0 ? TimeSpan.FromMilliseconds(track.DurationMs) : null);
            Status.Text = "Playing from shared library.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } Status.Text = $"Could not play shared audio: {ex.Message}"; }
    }
    async Task AdvanceSharedAsync(int step, bool ended = false)
    {
        if (sharedPlaybackClient == null || sharedPlaybackQuery == null) return;
        if (ended && Repeat.IsChecked == true) { await PlaySharedTrackAsync(); return; }
        if (Shuffle.IsChecked == true && sharedPlaybackPage.Count > 1) sharedPlaybackIndex = (sharedPlaybackIndex + Random.Shared.Next(1, sharedPlaybackPage.Count)) % sharedPlaybackPage.Count;
        else sharedPlaybackIndex += step;
        if (sharedPlaybackIndex < 0 || sharedPlaybackIndex >= sharedPlaybackPage.Count)
        {
            var nextOffset = sharedPlaybackOffset + (step > 0 ? PageSize : -PageSize);
            if (nextOffset < 0 || step > 0 && sharedPlaybackPage.Count < PageSize) { current = null; player.Stop(); Status.Text = "Shared playback finished."; SetPlayerArtwork(null); return; }
            var q = CopyQuery(sharedPlaybackQuery); q.Offset = nextOffset; q.Limit = PageSize;
            var result = await sharedPlaybackClient.BrowseAsync(q, lifetime.Token);
            if (result.Tracks.Count == 0) { current = null; player.Stop(); Status.Text = "Shared playback finished."; SetPlayerArtwork(null); return; }
            sharedPlaybackPage = result.Tracks; sharedPlaybackOffset = nextOffset; sharedPlaybackIndex = step > 0 ? 0 : sharedPlaybackPage.Count - 1;
        }
        await PlaySharedTrackAsync();
    }
    async Task PlayCurrentAsync()
    {
        if (queueIndex < 0 || queueIndex >= queue.Count)
            return;
        SaveBookPosition();
        current = null;
        var request = ++playRequest;
        var entry = queue[queueIndex];
        var track = await Task.Run(() => store.GetTrack(entry.TrackId));
        if (request != playRequest)
            return;
        if (track == null) { failedQueueTracks.Add(entry.TrackId); Status.Text = "This queue entry is no longer in the library; skipping it."; return; }
        try
        {
            current = track;
            NowTitle.Text = track.Title; NowArtist.Text = NowDetail(track.Artist, track.Album); SetPlayerArtwork(null);
            var playbackId = await player.PlayIdentifiedAsync(track.Location, lifetime.Token, track.DurationMs > 0 ? TimeSpan.FromMilliseconds(track.DurationMs) : null);
            if (playbackId == 0 || request != playRequest)
                return;
            playbackTracks[playbackId] = (track.Id, entry.PlaylistPosition, request);
            if (track.MediaCategory == MediaCategories.Audiobook && settings.AudiobookPositions.TryGetValue(track.Id, out var resumeAt) && resumeAt > 0)
            {
                player.Seek(TimeSpan.FromMilliseconds(resumeAt));
                Status.Text = $"Resuming “{track.Title}” at {FormatTime(TimeSpan.FromMilliseconds(resumeAt))}. Press Previous to start from the beginning.";
            }
            foreach (var old in playbackTracks.Keys.Where(k => k < playbackId - 16).ToArray())
                playbackTracks.Remove(old);
            current = track;
            failedQueueTracks.Remove(track.Id);
            NowTitle.Text = track.Title;
            NowArtist.Text = NowDetail(track.Artist, track.Album);
            try { var artwork = await Task.Run(() => ReadPlayerArtwork(track.Location)); if (request == playRequest) SetPlayerArtwork(artwork.Bytes, artwork.Cover); } catch { if (request == playRequest) SetPlayerArtwork(null); }
        }
        catch (Exception e)
        {
            if (request != playRequest) return;
            failedQueueTracks.Add(track.Id);
            Status.Text = $"Could not play {track.Title}; skipping to the next available track. {e.Message}";
            current = null;
        }
    }
    async Task PlayAvailableFromCurrentAsync()
    {
        var attempts = 0;
        while (queueIndex >= 0 && queueIndex < queue.Count && attempts++ < queue.Count)
        {
            await PlayCurrentAsync();
            if (current != null || queueIndex < 0 || queueIndex >= queue.Count || !failedQueueTracks.Contains(queue[queueIndex].TrackId)) return;
            if (Shuffle.IsChecked == true && queue.Count > 1)
            {
                var choices = Enumerable.Range(0, queue.Count).Where(index => index != queueIndex && !failedQueueTracks.Contains(queue[index].TrackId)).ToArray();
                if (choices.Length == 0) break;
                queueIndex = choices[Random.Shared.Next(choices.Length)];
            }
            else
            {
                queueIndex++;
                while (queueIndex < queue.Count && failedQueueTracks.Contains(queue[queueIndex].TrackId)) queueIndex++;
            }
        }
        current = null; player.Stop(); NowTitle.Text = "Queue finished"; NowArtist.Text = ""; SetPlayerArtwork(null); await RefreshAsync();
    }
    async Task AdvanceAsync(int step, bool ended = false)
    {
        if (queue.Count == 0)
            return;
        if (ended && Repeat.IsChecked == true)
        {
            await PlayAvailableFromCurrentAsync();
            return;
        }
        if (Shuffle.IsChecked == true && queue.Count > 1)
        {
            var currentTrackId = queueIndex >= 0 && queueIndex < queue.Count ? queue[queueIndex].TrackId : -1;
            var choices = Enumerable.Range(0, queue.Count).Where(index => queue[index].TrackId != currentTrackId && !failedQueueTracks.Contains(queue[index].TrackId)).ToArray();
            queueIndex = choices.Length == 0 ? queue.Count : choices[Random.Shared.Next(choices.Length)];
        }
        else
        {
            queueIndex += step;
            while (queueIndex >= 0 && queueIndex < queue.Count && failedQueueTracks.Contains(queue[queueIndex].TrackId)) queueIndex += step;
        }
        if (queueIndex < 0 || queueIndex >= queue.Count)
        {
            current = null;
            player.Stop();
            NowTitle.Text = "Queue finished";
            NowArtist.Text = "";
            SetPlayerArtwork(null);
            await RefreshAsync();
            return;
        }
        await PlayAvailableFromCurrentAsync();
    }
    async void PreviousTrack_Click(object sender, RoutedEventArgs e)
    {
        if (player.Position.TotalSeconds > 3)
            player.Seek(TimeSpan.Zero);
        else
            if (sharedPlaybackClient != null) await AdvanceSharedAsync(-1); else await AdvanceAsync(-1);
    }
    async void NextTrack_Click(object sender, RoutedEventArgs e) { if (sharedPlaybackClient != null) await AdvanceSharedAsync(1); else await AdvanceAsync(1); }
    async void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (player.WantsPlayback)
        {
            player.Pause(); SaveBookPosition();
        }
        else if (current != null)
            player.Resume();
        else
            await PlaySelectionAsync();
        PauseButton.Content = player.WantsPlayback ? PauseGlyph : PlayGlyph;
    }
    long bookPositionTrack;
    /// <summary>Keeps the playing audiobook's position in memory; <see cref="SaveBookPosition"/> writes it out.</summary>
    void NoteBookPosition()
    {
        if (current is not { MediaCategory: MediaCategories.Audiobook } book || sharedPlaybackClient != null || !player.WantsPlayback) return;
        var position = player.Position; var duration = player.Duration;
        if (position < TimeSpan.FromSeconds(5)) return;
        // The last few seconds count as finished, so the next listen starts at the beginning.
        if (duration > TimeSpan.Zero && duration - position < TimeSpan.FromSeconds(10)) settings.AudiobookPositions.Remove(book.Id);
        else settings.AudiobookPositions[book.Id] = (long)position.TotalMilliseconds;
        bookPositionTrack = book.Id;
    }
    /// <summary>Saves where the current audiobook was left, before pausing, stopping, switching tracks or closing.</summary>
    void SaveBookPosition()
    {
        NoteBookPosition();
        if (bookPositionTrack == 0) return;
        bookPositionTrack = 0; SaveSettings();
    }
    void Stop_Click(object sender, RoutedEventArgs e)
    {
        playRequest++;
        SaveBookPosition();
        sharedPlaybackClient = null; sharedPlaybackId = 0; current = null;
        player.Stop(); PauseButton.Content = PlayGlyph;
        NowTitle.Text = "Nothing playing";
        NowArtist.Text = "";
        SetPlayerArtwork(null);
    }
    bool isSeeking;
    void Seek_Pressed(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindParent<System.Windows.Controls.Primitives.Thumb>(source) != null)
        {
            isSeeking = true;
            return;
        }
        // The custom slider template uses RepeatButtons; IsMoveToPointEnabled does
        // not reliably move the thumb to the pointer with this template.
        e.Handled = true;
        var track = FindParent<System.Windows.Controls.Primitives.Track>(source);
        if (track != null)
            SeekBar.Value = track.ValueFromPoint(e.GetPosition(track));
        else
        {
            var width = Math.Max(1, SeekBar.ActualWidth - 14);
            var position = Math.Clamp((e.GetPosition(SeekBar).X - 7) / width, 0, 1);
            SeekBar.Value = SeekBar.Minimum + position * (SeekBar.Maximum - SeekBar.Minimum);
        }
        if (current != null) player.Seek(TimeSpan.FromSeconds(SeekBar.Value));
        isSeeking = false;
    }
    void Seek_Released(object sender, MouseButtonEventArgs e)
    {
        if (!isSeeking) return;
        if (current != null) player.Seek(TimeSpan.FromSeconds(SeekBar.Value));
        isSeeking = false;
    }
    void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!isSeeking || ElapsedText == null || RemainingText == null) return;
        var position = TimeSpan.FromSeconds(e.NewValue); var remaining = player.Duration - position;
        ElapsedText.Text = FormatTime(position); RemainingText.Text = "−" + FormatTime(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
    }
    void Seek_KeyUp(object sender, KeyEventArgs e)
    {
        if (current != null && e.Key is Key.Left or Key.Right or Key.Home or Key.End)
            player.Seek(TimeSpan.FromSeconds(SeekBar.Value));
    }
    void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        player.Volume = settings.Muted ? 0 : (float)e.NewValue;
    }
    void Mute_Click(object sender, RoutedEventArgs e) { settings.Muted = !settings.Muted; UpdateMute(); SaveSettings(); }
    void UpdateMute()
    {
        player.Volume = settings.Muted ? 0 : (float)VolumeBar.Value;
        MuteButton.Content = settings.Muted ? MutedGlyph : VolumeGlyph;
        MuteButton.ToolTip = settings.Muted ? "Unmute" : "Mute";
        System.Windows.Automation.AutomationProperties.SetName(MuteButton, settings.Muted ? "Unmute" : "Mute");
    }
    async void Tracks_KeyDown(object sender, KeyEventArgs e)
    {
        if (inlineEditing)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; CommitInlineEditAndMoveDown(); }
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.C or Key.X or Key.V)
        {
            e.Handled = true;
            if (e.Key == Key.C) CopyTracks_Click(sender, e); else if (e.Key == Key.X) CutTracks_Click(sender, e); else PasteTracks_Click(sender, e);
            return;
        }
        if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; BeginInlineEditFromKeyboard(); return; }
        if ((e.Key == Key.Delete || e.Key == Key.Back) && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (playlistId == null) RemoveFromLibrary_Click(sender, new RoutedEventArgs()); else RemoveFromPlaylist_Click(sender, new RoutedEventArgs());
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await PlaySelectionAsync();
        }
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            Pause_Click(sender, e);
        }
    }
    /// <summary>Typing with nothing to type into starts a search, unless the focused control has a use for the letters itself.</summary>
    void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (JumpOpen) { if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]) && jump!.TakeStrayText(e.Text)) e.Handled = true; return; }
        if (!settings.FloatingSearch || JumpOpen || NowPlayingOpen || inlineEditing || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]) || char.IsWhiteSpace(e.Text[0])) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) is ModifierKeys.Control or ModifierKeys.Alt) return;
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or MenuItem) return;
        if (FindParent<ComboBox>(focused) != null || FindParent<System.Windows.Controls.Primitives.MenuBase>(focused) != null) return;
        if (FindParent<ListBox>(focused) is { } list && !ReferenceEquals(list, LibraryNavigation)) return;
        e.Handled = true;
        OpenJump(e.Text);
    }
    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (settings.FloatingSearch && e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            if (JumpOpen) jump!.Close(); else OpenJump();
            return;
        }
        if (JumpOpen)
        {
            if (e.Key == Key.Escape) { e.Handled = true; jump!.Close(); }
            return;
        }
        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            ShowHelp();
            return;
        }
        if (e.Key == Key.F11)
        {
            e.Handled = true;
            if (NowPlayingOpen) CloseNowPlaying(); else OpenNowPlaying();
            return;
        }
        if (NowPlayingOpen)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CloseNowPlaying(); return; }
            // Space on a focused button should press that button.
            if (e.Key == Key.Space && !e.IsRepeat && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase) { e.Handled = true; Pause_Click(sender, new RoutedEventArgs()); return; }
        }
        if (e.Key == Key.I && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            Edit_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == Key.H && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            FindReplace_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            Share_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == Key.OemComma && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            Settings_Click(sender, new RoutedEventArgs());
        }
    }
    void CheckXmlExport()
    {
        if (closing || busy || xmlMonitor == null || xmlTask is { IsCompleted: false } || DateTime.UtcNow < xmlRetryAfter) return;
        try
        {
            var version = xmlMonitor.ExportGeneration;
            // At launch, the XML left by the last run is kept when nothing it lists has changed since; date-based smart playlists are then
            // checked from when it was made, just below.
            if (xmlVersion < 0 && !xmlStampChecked)
            {
                xmlStampChecked = true;
                if (store.ReadXmlExportStamp(XmlLibraryPath) is { } stamp && stamp.Generation == version)
                {
                    var published = new FileInfo(XmlLibraryPath);
                    xmlVersion = version; xmlSnapshotStartedUtc = stamp.SnapshotStartedUtc; xmlFileWriteUtc = published.LastWriteTimeUtc; xmlFileLength = published.Length;
                }
            }
            if (version == xmlVersion && File.Exists(XmlLibraryPath))
            {
                if (DateTime.UtcNow >= xmlRelativeCheckAfter)
                {
                    xmlRelativeCheckAfter = DateTime.UtcNow.AddMinutes(1);
                    xmlTask = CheckRelativeXmlAsync(version);
                }
                return;
            }
            // A missing file is published right away; otherwise wait until the version stops changing.
            if (File.Exists(XmlLibraryPath))
            {
                if (version != xmlPendingVersion) { xmlPendingVersion = version; xmlPendingSince = DateTime.UtcNow; }
                var wait = XmlQuietPeriod - (DateTime.UtcNow - xmlPendingSince);
                if (wait > TimeSpan.Zero)
                {
                    // The first export after launch waits too, and RadioStudio can't sync until it's done, so say so meanwhile.
                    if (xmlVersion < 0) ShowXmlProgress("Preparing library XML for RadioStudio…", $"Starting in {Math.Ceiling(wait.TotalSeconds):0} sec…");
                    return;
                }
            }
            xmlTask = PublishXmlAsync(version);
        }
        catch (Exception ex) { RecordXmlExportFailure(ex); }
    }
    async Task CheckRelativeXmlAsync(long version)
    {
        try
        {
            if (await Task.Run(() => store.RelativeSmartRulesMayHaveChanged(xmlSnapshotStartedUtc, DateTime.UtcNow)))
                await PublishXmlAsync(version);
        }
        catch (Exception ex) { RecordXmlExportFailure(ex); }
    }
    async Task PublishXmlAsync(long version)
    {
        try
        {
            var started = DateTime.UtcNow;
            var estimate = new XmlExportEstimate(settings.XmlExportRates); var showing = false;
            var progress = new Progress<XmlExportProgress>(update => { estimate.Update(update); if (showing) ShowXmlEstimate(estimate); });
            var export = Task.Run(() => store.ExportXml(XmlLibraryPath, progress: progress));
            // Quick exports finish unseen; a long one (minutes on a large library) shows a toast, since RadioStudio can't sync until it's done.
            var shown = XmlProgressPanel.Visibility == Visibility.Visible || await Task.WhenAny(export, Task.Delay(1500)) != export;
            if (shown && !closing) { ShowXmlProgress("Updating library XML for RadioStudio…"); showing = true; ShowXmlEstimate(estimate); }
            try { await export; }
            finally { showing = false; XmlProgressPanel.Visibility = Visibility.Collapsed; }
            // Remembered so the next export, which may be the first after launch, can estimate its time left from the start.
            if (estimate.Progress.Stage == XmlExportStage.Finished) { settings.XmlExportRates = estimate.Rates; SaveSettings(); }
            var published = new FileInfo(XmlLibraryPath);
            xmlSnapshotStartedUtc = started; xmlFileWriteUtc = published.LastWriteTimeUtc; xmlFileLength = published.Length;
            xmlRelativeCheckAfter = DateTime.UtcNow.AddMinutes(1);
            xmlVersion = version; xmlRetryAfter = DateTime.MinValue; xmlBusyFailures = 0;
            var recovered = !string.IsNullOrEmpty(xmlError); xmlError = "";
            if (recovered && !busy && !closing)
            {
                Status.Text = "Ready";
                if (Notice.Text.StartsWith("Library XML update failed:", StringComparison.Ordinal)) NoticeBox.Visibility = Visibility.Collapsed;
            }
            if (shown && !busy && !closing) Status.Text = "Library XML updated. RadioStudio can sync now.";
        }
        catch (Exception ex) { RecordXmlExportFailure(ex); }
    }
    void ShowXmlProgress(string title, string? detail = null)
    {
        XmlProgressTitle.Text = title;
        XmlProgressDetail.Text = detail ?? "Sync RadioStudio once this finishes.";
        XmlProgressBar.IsIndeterminate = true;
        XmlProgressPanel.Visibility = Visibility.Visible;
    }
    void ShowXmlEstimate(XmlExportEstimate estimate)
    {
        if (closing || XmlProgressPanel.Visibility != Visibility.Visible) return;
        XmlProgressDetail.Text = estimate.Describe();
        if (estimate.Fraction is { } fraction) { XmlProgressBar.IsIndeterminate = false; XmlProgressBar.Value = fraction; }
    }
    void RecordXmlExportFailure(Exception ex)
    {
        var locked = ex.ToString().Contains("database is locked", StringComparison.OrdinalIgnoreCase)
            || ex.ToString().Contains("SQLite Error 5", StringComparison.OrdinalIgnoreCase)
            || ex.ToString().Contains("database is busy", StringComparison.OrdinalIgnoreCase);
        xmlRetryAfter = DateTime.UtcNow.AddSeconds(locked ? 5 : 30);
        xmlError = $"Library XML update failed: {ex.Message}";
        if (closing) return;
        if (locked)
        {
            xmlBusyFailures++;
            Status.Text = "Library XML export is waiting for the database to become available; it will retry automatically.";
            if (xmlBusyFailures == 3) ShowNotice(xmlError + " WBTunes will keep retrying in the background.", warning: true);
        }
        else
        {
            xmlBusyFailures = 0;
            Status.Text = xmlError;
            ShowNotice(xmlError, warning: true);
        }
    }
    async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (allowClose) return;
        e.Cancel = true;
        if (closing) return;
        CloseNowPlaying();
        if (busy)
        {
            MessageBox.Show(this, "Wait for the current operation to finish before closing WBTunes.");
            return;
        }
        SaveBookPosition();
        closing = true; idleCacheTimer.Stop(); xmlTimer.Stop();
        var message = new TextBlock { Text = "Finishing the current library export…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        var progress = new ProgressBar { IsIndeterminate = true, Height = 14, Minimum = 0, Maximum = 100 };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(message); panel.Children.Add(progress);
        panel.Children.Add(new TextBlock { Text = "WBTunes will close when the library is saved.", Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
        var closingWindow = new Window { Title = "Closing WBTunes", Owner = this, Width = 420, Height = 160,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Content = panel };
        bool allowProgressClose = false;
        closingWindow.Closing += (_, args) => { if (!allowProgressClose) args.Cancel = true; };
        closingWindow.Show(); IsEnabled = false;
        try
        {
            await inlineSaves;
            if (xmlTask != null) await xmlTask;
            var file = new FileInfo(XmlLibraryPath);
            var current = xmlMonitor != null && string.IsNullOrEmpty(xmlError) && file.Exists
                && xmlVersion == xmlMonitor.ExportGeneration && file.Length == xmlFileLength && file.LastWriteTimeUtc == xmlFileWriteUtc;
            if (current)
            {
                // Relative-date smart rules can change without a database write.
                try { current = !await Task.Run(() => store.RelativeSmartRulesMayHaveChanged(xmlSnapshotStartedUtc, DateTime.UtcNow)); }
                catch { current = false; } // If freshness cannot be established, publish a new snapshot.
                file.Refresh();
                current = current && file.Exists && file.Length == xmlFileLength && file.LastWriteTimeUtc == xmlFileWriteUtc && xmlMonitor!.ExportGeneration == xmlVersion;
            }
            if (!current)
            {
                message.Text = "Saving the final library export…";
                var estimate = new XmlExportEstimate(settings.XmlExportRates);
                var finalProgress = new Progress<XmlExportProgress>(update => { estimate.Update(update); message.Text = $"Saving the final library export… {estimate.Describe()}"; });
                await Task.Run(() => store.ExportXml(XmlLibraryPath, progress: finalProgress));
            }
        }
        catch (Exception ex) { MessageBox.Show(closingWindow, $"The library database was saved, but its XML could not be updated: {ex.Message}", "WBTunes", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            allowProgressClose = true; closingWindow.Close();
            xmlMonitor?.Dispose(); shareTimer.Stop(); sharingSession.Dispose(); shareServer?.Dispose(); StopDlnaServer(); visualLibrary?.Shutdown(); lifetime.Cancel(); searchTimer.Stop(); playerTimer.Stop(); player.Dispose(); if (sharedPlaybackPath != null) { try { File.Delete(sharedPlaybackPath); } catch (IOException) { } }
            if (!settings.Unreadable) FinishSettingsSave(SaveViewSettings, AskToRetrySettingsSave);
            updateTimer.Stop(); LaunchPendingUpdate(); allowClose = true; Close();
        }
    }
    static string FormatTime(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    static string FormatLibraryDuration(long durationMs) { var t = TimeSpan.FromMilliseconds(Math.Max(0, durationMs)); return $"{(long)t.TotalHours:N0}:{t.Minutes:00}:{t.Seconds:00}"; }
    internal static string FormatBytes(long bytes) { string[] units = { "B", "KB", "MB", "GB", "TB", "PB" }; double size = Math.Max(0, bytes); var unit = 0; while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; } return $"{size:N1} {units[unit]}"; }
    public class Settings
    {
        internal bool Unreadable { get; private init; }

        bool warned;

        internal void WarnIfUnreadable(Action<string> show)
        {
            if (!Unreadable || warned) return;
            warned = true;
            show("WBTunes couldn't read your settings, so it's using the standard settings. " +
                "Changes to settings, play positions and views won't be saved until you restart WBTunes.");
        }

        internal static Settings Load(string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new(); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return new(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 20) return new() { Unreadable = true };
                    Thread.Sleep(100);
                }
            }
        }

        internal bool Save(string path) => !Unreadable &&
            TryWriteSettingsFile(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

        /// <summary>Named after the Windows user, as iTunes names a new library.</summary>
        public static string DefaultLibraryName => $"{(string.IsNullOrWhiteSpace(Environment.UserName) ? "My" : Environment.UserName + "'s")} Library";
        public string LibraryName { get; set; } = DefaultLibraryName;
        public string MediaRoot { get; set; } = ""; public bool ManageImports { get; set; } = true;
        public bool UseAlbumArtists
        {
            get; set;
        }
        public bool GroupCompilations { get; set; } = true;
        public float Volume { get; set; } = 0.65f;
        public bool Muted { get; set; }
        public bool DarkMode { get; set; }
        /// <summary>The tint colour's name (see <see cref="ThemePalette.Tints"/>), and whether selected songs take it or a neutral grey.</summary>
        public string Tint { get; set; } = "Butter";
        public bool TintSelection { get; set; } = true;
        public bool VisualLibraryView { get; set; }
        public bool FloatingSearch { get; set; } = true;
        public bool AlbumArtworkInSongList { get; set; } = true;
        public int VisualLayoutVersion { get; set; }
        public bool VisualSpectrum { get; set; }
        public bool VisualRecentlyAdded { get; set; }
        public string VisualRecentlyAddedRange { get; set; } = RecentlyAdded.DefaultRange;
        public long? LastPlaylistId { get; set; }
        public bool LastViewDiscover { get; set; }
        public double ColumnBrowserHeight { get; set; } = 180;
        public bool ColumnBrowserVisibleSongs { get; set; } = true;
        public bool ColumnBrowserVisibleAlbums { get; set; }
        public string VisualAlbumSort { get; set; } = "Artist";
        public string? VisualArtist { get; set; }
        public bool VisualArtistMode { get; set; }
        public int VisualAlbumOffset { get; set; }
        public double WindowWidth { get; set; } = 1460;
        public double WindowHeight { get; set; } = 940;
        public SavedWindowPlacement? WindowPlacement { get; set; }
        public SavedWindowPlacement? SongInfoPlacement { get; set; }
        /// <summary>Where every other window that can be resized was left, by its name.</summary>
        [System.Text.Json.Serialization.JsonConverter(typeof(SavedWindowPlacementsConverter))]
        public Dictionary<string, SavedWindowPlacement> WindowPlacements { get; set; } = new(StringComparer.Ordinal);
        public double SidebarWidth { get; set; } = 240;
        /// <summary>The ids of the playlist folders the sidebar shows collapsed.</summary>
        public List<long> CollapsedPlaylistFolders { get; set; } = new();
        public bool SidebarCollapsed { get; set; }
        public List<ColumnLayout> Columns { get; set; } = new();
        public List<string> VisibleFacetFields { get; set; } = new() { "Genre", "Artist", "Album", "Composer", "Grouping" };
        public Dictionary<string, double> FacetWidths { get; set; } = new(StringComparer.Ordinal);
        public string SearchField { get; set; } = "All";
        public string? SearchText { get; set; }
        /// <summary>Song-list rows moved by one mouse-wheel notch.</summary>
        public int ScrollRows { get; set; } = DefaultScrollRows;
        public Dictionary<string, List<string>> BrowserSelections { get; set; } = new();
        public string SortBy { get; set; } = "Album";
        public Dictionary<string, List<SortTerm>> ViewSorts { get; set; } = new();
        public bool SortDescending { get; set; }
        public List<SortTerm> SortTerms { get; set; } = new();
        public string GroupBy { get; set; } = "None";
        public int OutputDeviceNumber { get; set; } = -1;
        public List<ConversionPreset> ConversionPresets { get; set; } = new();
        /// <summary>The name of the preset last chosen in Conversion settings; null when none was.</summary>
        public string? LastConversionPreset { get; set; }
        public string? LastConversionRateMode { get; set; }
        public string? LastVbrQuality { get; set; }
        public string? LastConversionFormat { get; set; }
        public string? LastBitRate { get; set; }
        public string? LastSampleRate { get; set; }
        public string? LastChannels { get; set; }
        public string? LastPcmBits { get; set; }
        /// <summary>Every option from the last conversion. The separate Last* fields above are read only when this is missing, from settings saved before it existed.</summary>
        public ConversionOptions? LastConversionOptions { get; set; }
        /// <summary>Null runs one conversion per physical core.</summary>
        public int? ConversionWorkers { get; set; }
        public string ConversionOutputDirectory { get; set; } = "";
        /// <summary>Where each audiobook was left, in milliseconds by track id. Kept here, not in the library, so pausing doesn't re-export the library XML.</summary>
        public Dictionary<long, long> AudiobookPositions { get; set; } = new();
        /// <summary>Seconds per track, per smart playlist and per plain playlist in the last library XML export (negative where unknown),
        /// so the next export can show its time left from the start.</summary>
        public double[]? XmlExportRates { get; set; }
        /// <summary>Whether the DLNA media server runs while WBTunes is open. Off until chosen, since DLNA has no passwords.</summary>
        public bool DlnaEnabled { get; set; }
        /// <summary>The name players list the server under; empty uses "WBTunes: " and the library name.</summary>
        public string DlnaName { get; set; } = "";
        /// <summary>The server's UPnP device id, made once so players recognise it after a restart.</summary>
        public string DlnaDeviceId { get; set; } = "";
    }
    public class ColumnLayout
    {
        public string Field { get; set; } = ""; public double Width
        {
            get; set;
        }
        public int Index
        {
            get; set;
        }
        public bool Visible { get; set; } = true;
    }
    public class TrackRow : INotifyPropertyChanged
    {
        readonly string groupField; readonly IReadOnlyDictionary<string, long> groups;
        bool isPlaying;
        public TrackRow(Track t, string groupField = "None", IReadOnlyDictionary<string, long>? groups = null)
        {
            Track = t;
            this.groupField = groupField; this.groups = groups ?? new Dictionary<string, long>();
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>The album this song is listed under while the song list is sorted by album.</summary>
        public AlbumBlock? Block { get; set; }
        public bool IsPlaying { get => isPlaying; set { if (isPlaying == value) return; isPlaying = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying))); } }
        public Track Track
        {
            get;
        }
        // Editable columns need setters, but Tracks_CellEditEnding checks and applies the new text, so the grid's own write-back does nothing.
        public string PlaylistOrderText => (Track.PlaylistPosition ?? Track.SmartPlaylistOrder) is { } order ? (order + 1).ToString(CultureInfo.InvariantCulture) : "";
        public string GroupLabel { get { var key = groupField switch { "Album" => Track.Album, "Artist" => Track.Artist, "AlbumArtist" => Track.AlbumArtist, "Genre" => Track.Genre, "Composer" => Track.Composer, "Grouping" => Track.Grouping, "Year" => Track.Year.ToString(CultureInfo.InvariantCulture), "Rating" => Track.Rating.ToString(CultureInfo.InvariantCulture), "PlayCount" => Track.PlayCount.ToString(CultureInfo.InvariantCulture), "SkipCount" => Track.SkipCount.ToString(CultureInfo.InvariantCulture), "Compilation" => Track.Compilation ? "Yes" : "No", "Enabled" => Track.Enabled ? "Yes" : "No", "Kind" => Track.Kind, "DateAdded" => Track.DateAdded?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", _ => "" }; var name = groupField switch { "Year" when Track.Year == 0 => "Unknown", "DateAdded" when key == "" => "Unknown", "Rating" => key + "/100", "PlayCount" => key + " plays", "SkipCount" => key + " skips", _ => string.IsNullOrWhiteSpace(key) ? "Unknown" : key }; var count = groups.GetValueOrDefault(key); return count > 0 ? $"{name} · {count:N0} tracks" : name; } }
        public string Title { get => Track.Title; set { } } public string Artist { get => Track.Artist; set { } } public string Album => Track.Album; public string AlbumArtist => Track.AlbumArtist; public string Genre => Track.Genre; public string Composer { get => Track.Composer; set { } } public string Grouping => Track.Grouping; public string Kind => Track.Kind; public string BitRateText => Track.BitRateKbps > 0 ? $"{Track.BitRateKbps} kbps" : ""; public string SampleRateText => Track.SampleRate > 0 ? $"{(Track.SampleRate / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)} kHz" : ""; public string Comments => Track.Comments; public string SortTitle => Track.SortTitle; public string SortArtist => Track.SortArtist; public string SortAlbum => Track.SortAlbum; public string SortAlbumArtist => Track.SortAlbumArtist; public string SortComposer => Track.SortComposer; public string TrackNumberText => PositionText(Track.TrackNumber, Track.TrackCount); public string DiscNumberText => PositionText(Track.DiscNumber, Track.DiscCount); public string YearText => EmptyZero(Track.Year); public string RatingText => EmptyZero(Track.Rating); public string PlayCountText => EmptyZero(Track.PlayCount); public string SkipCountText => EmptyZero(Track.SkipCount); public int TrackNumber => Track.TrackNumber; public int DiscNumber => Track.DiscNumber; public int Year => Track.Year; public int Rating => Track.Rating; public long PlayCount => Track.PlayCount; public long SkipCount => Track.SkipCount; public bool Compilation => Track.Compilation; public bool Enabled => Track.Enabled; public long DurationMs => Track.DurationMs; public string DurationText => Track.DurationMs <= 0 ? "" : FormatTime(TimeSpan.FromMilliseconds(Track.DurationMs)); public long FileSizeBytes => Track.FileSizeBytes; public string FileSizeText => Track.FileSizeBytes <= 0 ? "" : FormatBytes(Track.FileSizeBytes); public string Location => Track.Location; public DateTime? DateAdded => Track.DateAdded?.ToLocalTime(); public DateTime? LastPlayed => Track.LastPlayed?.ToLocalTime();
    }
    static string PositionText(int value, int total) => value <= 0 ? "" : total > 0 ? $"{value} of {total}" : value.ToString(CultureInfo.InvariantCulture);
    static string EmptyZero(long value) => value == 0 ? "" : value.ToString(CultureInfo.InvariantCulture);
}
/// <summary>Sidebar row states the SidebarButton style draws: the library being browsed, and a library that will take what is being dragged over it.</summary>
public static class SidebarItem
{
    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.RegisterAttached("IsCurrent", typeof(bool), typeof(SidebarItem), new PropertyMetadata(false));
    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.RegisterAttached("IsDropTarget", typeof(bool), typeof(SidebarItem), new PropertyMetadata(false));
    public static bool GetIsCurrent(DependencyObject element) => (bool)element.GetValue(IsCurrentProperty);
    public static void SetIsCurrent(DependencyObject element, bool value) => element.SetValue(IsCurrentProperty, value);
    public static bool GetIsDropTarget(DependencyObject element) => (bool)element.GetValue(IsDropTargetProperty);
    public static void SetIsDropTarget(DependencyObject element, bool value) => element.SetValue(IsDropTargetProperty, value);
}
