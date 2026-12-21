using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WBTunes.Core;

namespace WBTunes.Desktop;

public enum JumpKind { Artist, Album, Song, Playlist, ShowAll }
public sealed record JumpItem(JumpKind Kind, string Title, string Subtitle, string Detail, long? ArtworkTrackId, object Payload);
public sealed record JumpPlaylist(long Id, string Name, string Detail);

/// <summary>
/// Search from anywhere: floats over whatever is on screen and answers as you type, then gets out of the way. Like the
/// Now Playing stage it is always dark, and the highlighted result's cover gives it its colour.
/// </summary>
public sealed class JumpOverlay : Grid
{
    const double RowHeight = 50, PanelMaxWidth = 860, PanelMaxHeight = 560, PreviewMinPanelWidth = 720, PreviewSide = 244, ThumbSide = 36;
    const int ThumbCacheSize = 300, PreviewCacheSize = 30, RecentSize = 6, ExpandedLimit = 100;
    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly Func<long, byte[]?> readArtwork;
    readonly Border panel;
    readonly TextBox input = new();
    readonly StackPanel rows = new();
    readonly ScrollViewer rowScroller;
    readonly TextBlock message = NewText(15, FontWeights.Normal), hints = NewText(12, FontWeights.Normal), stat = NewText(12, FontWeights.Normal);
    readonly FrameworkElement previewPane;
    readonly Image[] backdrops = { NewImage(BitmapScalingMode.Linear), NewImage(BitmapScalingMode.Linear) }, covers = { NewImage(BitmapScalingMode.Fant), NewImage(BitmapScalingMode.Fant) };
    int visibleBackdrop, visibleCover;
    readonly TextBlock previewGlyph = NewText(56, FontWeights.Normal), previewTitle = NewText(18, FontWeights.SemiBold), previewSubtitle = NewText(13, FontWeights.SemiBold), previewDetail = NewText(12, FontWeights.Normal);
    readonly SolidColorBrush accent = new(ArtworkAmbience.NeutralAccent);
    readonly TranslateTransform panelOffset = new();
    readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    readonly SemaphoreSlim thumbGate = new(3);
    readonly Dictionary<long, BitmapImage> thumbs = new();
    readonly Dictionary<long, (BitmapSource? Cover, ArtworkAmbienceResult Ambience)> previews = new();
    readonly List<Row> shown = new();
    readonly List<JumpItem> recent = new();
    readonly HashSet<string> expanded = new();
    int? selectAfterRender;
    IReadOnlyList<JumpPlaylist> playlists = Array.Empty<JumpPlaylist>();
    LibrarySearchIndex? index;
    CancellationTokenSource? activeSearch;
    int selected = -1, searchVersion, renderVersion, previewVersion;
    long? previewTrack = -1;
    Point lastMouse;
    IInputElement? returnFocus;

    public bool IsOpen => Visibility == Visibility.Visible;
    public event Action<JumpItem, bool>? Activated;
    /// <summary>What is on screen, for checks.</summary>
    public IReadOnlyList<JumpItem> Results => shown.Select(row => row.Item).ToArray();
    public JumpItem? SelectedItem => selected >= 0 && selected < shown.Count ? shown[selected].Item : null;
    public string Text => input.Text;
    public LibrarySearchIndex? Index { get => index; set { index = value; if (IsOpen) _ = SearchAsync(); } }

    public JumpOverlay(Func<long, byte[]?> readArtwork)
    {
        this.readArtwork = readArtwork;
        Visibility = Visibility.Collapsed;
        ThemePalette.CopyDarkRoles(Resources);
        TextElement.SetForeground(this, Brushes.White);
        System.Windows.Automation.AutomationProperties.SetName(this, "Jump");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
        dim.MouseLeftButtonDown += (_, _) => Close();
        Children.Add(dim);

        // The shadow lives on an outer border because the rounded clip on the inner one would cut it off.
        var clip = new Border { CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16)) };
        clip.SizeChanged += (_, e) => clip.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        panel = new Border { Child = clip, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, RenderTransform = panelOffset, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 60, ShadowDepth = 14, Direction = 270, Opacity = .6, Color = Colors.Black } };
        panel.MouseLeftButtonDown += (_, e) => { e.Handled = true; input.Focus(); };
        Children.Add(panel);
        SizeChanged += (_, _) => FitToWindow();

        var layers = new Grid { ClipToBounds = true };
        layers.Children.Add(backdrops[0]); layers.Children.Add(backdrops[1]);
        layers.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0xA8, 0x0C, 0x0C, 0x0C)) });
        clip.Child = layers;
        var body = new Grid();
        layers.Children.Add(body);
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The search line.
        var searchLine = new DockPanel { Margin = new Thickness(22, 16, 22, 14) };
        var glyph = new TextBlock { Text = "\uE721", FontFamily = IconFont, FontSize = 20, Foreground = accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(glyph, Dock.Left); searchLine.Children.Add(glyph);
        input.Background = Brushes.Transparent; input.BorderThickness = new Thickness(0); input.FontSize = 22; input.Padding = new Thickness(0); input.Foreground = Brushes.White; input.CaretBrush = accent; input.SelectionBrush = accent;
        input.VerticalContentAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(input, "Jump to an artist, album, song or playlist");
        input.TextChanged += (_, _) => { expanded.Clear(); _ = SearchAsync(); };
        input.PreviewKeyDown += Input_PreviewKeyDown;
        var placeholder = NewText(22, FontWeights.Normal); placeholder.Text = "Artist, album, song or playlist"; placeholder.Foreground = Muted(0x80); placeholder.IsHitTestVisible = false; placeholder.VerticalAlignment = VerticalAlignment.Center;
        input.TextChanged += (_, _) => placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var inputHost = new Grid(); inputHost.Children.Add(placeholder); inputHost.Children.Add(input); searchLine.Children.Add(inputHost);
        body.Children.Add(searchLine);

        // Results on the left, the highlighted one large on the right.
        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowScroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rows, Focusable = false, Padding = new Thickness(10, 0, 8, 8) };
        message.TextWrapping = TextWrapping.Wrap; message.Foreground = Muted(0xC0); message.Margin = new Thickness(22, 18, 22, 0); message.VerticalAlignment = VerticalAlignment.Top;
        middle.Children.Add(rowScroller); middle.Children.Add(message);
        previewPane = BuildPreview();
        Grid.SetColumn(previewPane, 1); middle.Children.Add(previewPane);
        Grid.SetRow(middle, 1); body.Children.Add(middle);

        // What the keys do, and how long the answer took.
        var footer = new DockPanel { Margin = new Thickness(22, 10, 22, 12) };
        stat.Foreground = hints.Foreground = Muted(0xA8);
        stat.TextTrimming = TextTrimming.CharacterEllipsis;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(stat, System.Windows.Automation.AutomationLiveSetting.Polite);
        DockPanel.SetDock(hints, Dock.Left); footer.Children.Add(hints);
        stat.TextAlignment = TextAlignment.Right; stat.Margin = new Thickness(18, 0, 0, 0); footer.Children.Add(stat);
        Grid.SetRow(footer, 2); body.Children.Add(footer);

        previewTimer.Tick += (_, _) => { previewTimer.Stop(); _ = ShowPreviewAsync(SelectedItem); };
    }

    static SolidColorBrush Muted(byte alpha) => new(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));
    static TextBlock NewText(double size, FontWeight weight) => new() { FontSize = size, FontWeight = weight };
    static Image NewImage(BitmapScalingMode scaling) { var image = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; RenderOptions.SetBitmapScalingMode(image, scaling); return image; }

    FrameworkElement BuildPreview()
    {
        var pane = new StackPanel { Width = PreviewSide, Margin = new Thickness(6, 2, 22, 10) };
        var content = new Grid { Background = Muted(0x1C) };
        previewGlyph.FontFamily = IconFont; previewGlyph.Foreground = Muted(0x60); previewGlyph.HorizontalAlignment = HorizontalAlignment.Center; previewGlyph.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(previewGlyph); content.Children.Add(covers[0]); content.Children.Add(covers[1]);
        var frame = new Border { Width = PreviewSide, Height = PreviewSide, Child = content, ClipToBounds = true, Clip = new RectangleGeometry(new Rect(0, 0, PreviewSide, PreviewSide), 8, 8) };
        pane.Children.Add(new Border { Child = frame, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Direction = 270, Opacity = .5, Color = Colors.Black } });
        previewTitle.Margin = new Thickness(0, 14, 0, 0); previewTitle.TextWrapping = TextWrapping.Wrap; previewTitle.TextTrimming = TextTrimming.CharacterEllipsis; previewTitle.MaxHeight = 50;
        previewSubtitle.Foreground = accent; previewSubtitle.Margin = new Thickness(0, 3, 0, 0); previewSubtitle.TextWrapping = TextWrapping.Wrap; previewSubtitle.TextTrimming = TextTrimming.CharacterEllipsis; previewSubtitle.MaxHeight = 36;
        previewDetail.Foreground = Muted(0xB0); previewDetail.Margin = new Thickness(0, 3, 0, 0); previewDetail.TextTrimming = TextTrimming.CharacterEllipsis;
        pane.Children.Add(previewTitle); pane.Children.Add(previewSubtitle); pane.Children.Add(previewDetail);
        return pane;
    }

    public void SetPlaylists(IReadOnlyList<JumpPlaylist> items) => playlists = items;

    public void Open(string text = "")
    {
        if (!IsOpen)
        {
            returnFocus = Keyboard.FocusedElement;
            Visibility = Visibility.Visible;
            FitToWindow();
            if (SystemParameters.ClientAreaAnimation)
            {
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
                panelOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        }
        expanded.Clear();
        if (input.Text == text) _ = SearchAsync();
        else input.Text = text;
        input.CaretIndex = input.Text.Length;
        // Focus moves now, not later: the next letter of a word typed quickly is already on its way.
        UpdateLayout();
        input.Focus(); Keyboard.Focus(input);
    }

    /// <summary>Takes a letter that arrived while focus was still somewhere else, so that nothing typed is ever lost.</summary>
    public bool TakeStrayText(string text)
    {
        if (input.IsKeyboardFocused) return false;
        input.Focus(); Keyboard.Focus(input);
        input.SelectedText = text; input.CaretIndex = input.Text.Length;
        return true;
    }

    public event Action? Closed;

    internal void ReleaseCaches()
    {
        if (IsOpen) return;
        index = null;
        thumbs.Clear(); previews.Clear();
        rows.Children.Clear(); shown.Clear(); selected = -1;
        playlists = Array.Empty<JumpPlaylist>();
        previewTrack = -1;
        foreach (var image in covers.Concat(backdrops)) image.Source = null;
    }

    public void Close()
    {
        if (!IsOpen) return;
        activeSearch?.Cancel();
        searchVersion++; renderVersion++; previewVersion++; previewTimer.Stop();
        Visibility = Visibility.Collapsed;
        BeginAnimation(OpacityProperty, null);
        if (returnFocus is UIElement { IsVisible: true } element) element.Focus();
        else Keyboard.ClearFocus();
        returnFocus = null;
        Closed?.Invoke();
    }

    void FitToWindow()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var top = Math.Max(24, ActualHeight * .1);
        panel.Width = Math.Min(PanelMaxWidth, ActualWidth - 48);
        panel.Height = Math.Min(PanelMaxHeight, ActualHeight - top - 24);
        panel.Margin = new Thickness(0, top, 0, 0);
        ShowPreviewPane();
    }

    void ShowPreviewPane() => previewPane.Visibility = shown.Count > 0 && panel.Width >= PreviewMinPanelWidth && panel.Height >= 420 ? Visibility.Visible : Visibility.Collapsed;

    void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: Move(1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.PageDown: Move(5); e.Handled = true; break;
            case Key.PageUp: Move(-5); e.Handled = true; break;
            case Key.Enter: Activate((Keyboard.Modifiers & ModifierKeys.Control) != 0); e.Handled = true; break;
        }
    }

    void Move(int step)
    {
        if (shown.Count == 0) return;
        Select(step is 1 or -1 ? (selected + step + shown.Count) % shown.Count : Math.Clamp(selected + step, 0, shown.Count - 1));
    }

    /// <summary>Choosing a result shows it in the library; holding Ctrl plays it instead.</summary>
    public void Activate(bool play)
    {
        if (SelectedItem is not { } item) return;
        if (item is { Kind: JumpKind.ShowAll, Payload: string section })
        {
            // The highlight lands on the first newly revealed result, where the row that was chosen used to be.
            expanded.Add(section); selectAfterRender = selected;
            _ = SearchAsync();
            return;
        }
        recent.RemoveAll(x => x.Kind == item.Kind && x.Title == item.Title && x.Subtitle == item.Subtitle);
        recent.Insert(0, item);
        if (recent.Count > RecentSize) recent.RemoveRange(RecentSize, recent.Count - RecentSize);
        Close();
        Activated?.Invoke(item, !play);
    }

    /// <summary>The search runs off the UI thread so that typing never waits for it. Awaitable for checks.</summary>
    public async Task SearchAsync()
    {
        activeSearch?.Cancel();
        var version = ++searchVersion; var text = input.Text; var library = index;
        if (text.Trim().Length == 0) { RenderIdle(); return; }
        if (library == null) { Render(Array.Empty<(string, JumpItem[])>(), text, "Getting your library ready…", ""); return; }
        int Limit(string section, int usual) => expanded.Contains(section) ? ExpandedLimit : usual;
        int artistLimit = Limit("ARTISTS", 5), albumLimit = Limit("ALBUMS", 8), songLimit = Limit("SONGS", 8);
        using var request = new CancellationTokenSource();
        activeSearch = request;
        SearchResults found;
        try
        {
            found = await Task.Run(() => library.Search(text, artistLimit, albumLimit, songLimit, request.Token), request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        finally { if (activeSearch == request) activeSearch = null; }
        if (version != searchVersion || !IsOpen) return;
        var sections = BuildSections(found, MatchingPlaylists(text));
        Render(sections, text, sections.Length == 0 ? $"Nothing in your library matches “{text.Trim()}”." : "", $"Searched {library.SongCount:N0} songs in {Math.Max(1, found.Elapsed.TotalMilliseconds):N0} ms");
    }

    void RenderIdle()
    {
        var sections = recent.Count == 0 ? Array.Empty<(string, JumpItem[])>() : new[] { ("RECENT", recent.ToArray()) };
        Render(sections, "", recent.Count == 0 ? "Start typing. Results appear as you go, and Enter shows the highlighted one in your library." : "", index == null ? "" : $"{index.SongCount:N0} songs ready");
    }

    JumpItem[] MatchingPlaylists(string text)
    {
        var words = LibrarySearchIndex.Fold(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return playlists.Where(p => { var name = LibrarySearchIndex.Fold(p.Name); return words.All(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)); })
            .OrderBy(p => LibrarySearchIndex.Fold(p.Name).StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(3)
            .Select(p => new JumpItem(JumpKind.Playlist, p.Name, p.Detail, "", null, p)).ToArray();
    }

    /// <summary>The section holding the strongest match comes first, so its top row is what Enter chooses.</summary>
    static (string Heading, JumpItem[] Items)[] BuildSections(SearchResults found, JumpItem[] playlistItems)
    {
        static string Songs(long count) => count == 1 ? "1 song" : $"{count:N0} songs";
        var artists = found.Artists.Select(x => new JumpItem(JumpKind.Artist, x.Name, x.Albums == 1 ? "1 album" : $"{x.Albums:N0} albums", "Artist", x.FirstTrackId, x)).ToArray();
        var albums = found.Albums.Select(x => new JumpItem(JumpKind.Album, x.Album, x.Owner, Songs(x.Songs), x.FirstTrackId, x)).ToArray();
        static JumpItem[] WithShowAll(JumpItem[] items, long total, string section, string noun)
        {
            if (total <= items.Length) return items;
            var label = total <= ExpandedLimit ? $"Show all {total:N0} {noun}" : items.Length >= ExpandedLimit ? "" : $"Show {ExpandedLimit:N0} of {total:N0} {noun}";
            var more = items.Length >= ExpandedLimit
                ? new JumpItem(JumpKind.ShowAll, $"First {ExpandedLimit:N0} of {total:N0} {noun}", "Type more to narrow these down", "", null, "")
                : new JumpItem(JumpKind.ShowAll, label, "", "", null, section);
            return items.Append(more).ToArray();
        }
        var songs = found.Songs.Select(x => new JumpItem(JumpKind.Song, x.Title, x.Artist, string.Join("  ·  ", new[] { x.Album, x.DurationMs > 0 ? NowPlayingStage.FormatTime(TimeSpan.FromMilliseconds(x.DurationMs)) : "" }.Where(part => part.Length > 0)), x.Id, x)).ToArray();
        return new (string Heading, JumpItem[] Items, double Best)[]
        {
            ("ARTISTS", WithShowAll(artists, found.ArtistTotal, "ARTISTS", "artists"), found.Artists.Select(x => x.Score).DefaultIfEmpty().Max()),
            ("ALBUMS", WithShowAll(albums, found.AlbumTotal, "ALBUMS", "albums"), found.Albums.Select(x => x.Score).DefaultIfEmpty().Max()),
            ("SONGS", WithShowAll(songs, found.SongTotal, "SONGS", "songs"), found.Songs.Select(x => x.Score).DefaultIfEmpty().Max()),
            ("PLAYLISTS", playlistItems, playlistItems.Length > 0 ? 450 : 0)
        }.Where(x => x.Items.Length > 0).OrderByDescending(x => x.Best).Select(x => (x.Heading, x.Items)).ToArray();
    }

    void Render(IReadOnlyList<(string Heading, JumpItem[] Items)> sections, string query, string note, string statText)
    {
        renderVersion++;
        rows.Children.Clear(); shown.Clear(); selected = -1;
        foreach (var (heading, items) in sections)
        {
            var label = NewText(10, FontWeights.Bold); label.Text = heading; label.Foreground = Muted(0x90); label.Margin = new Thickness(12, rows.Children.Count == 0 ? 4 : 12, 0, 4);
            rows.Children.Add(label);
            foreach (var item in items) { var row = BuildRow(item, query, shown.Count); shown.Add(row); rows.Children.Add(row.Chrome); }
        }
        var keepPlace = selectAfterRender; selectAfterRender = null;
        if (keepPlace == null) rowScroller.ScrollToTop();
        message.Text = note; message.Visibility = note.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        stat.Text = statText;
        ShowPreviewPane();
        if (shown.Count > 0) Select(Math.Clamp(keepPlace ?? 0, 0, shown.Count - 1));
        else { hints.Text = "Esc  Close"; previewTitle.Text = previewSubtitle.Text = previewDetail.Text = previewGlyph.Text = ""; previewTimer.Stop(); _ = ShowPreviewAsync(null); }
    }

    sealed record Row(JumpItem Item, Border Chrome, Border Marker);

    Row BuildRow(JumpItem item, string query, int position)
    {
        var line = new Grid { Height = RowHeight };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var marker = new Border { Background = accent, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 10, 0, 10), Visibility = Visibility.Hidden };
        line.Children.Add(marker);

        var thumbBox = new Grid { Width = ThumbSide, Height = ThumbSide, Background = Muted(0x1C), Margin = new Thickness(8, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        thumbBox.Clip = item.Kind == JumpKind.Artist ? new EllipseGeometry(new Point(ThumbSide / 2, ThumbSide / 2), ThumbSide / 2, ThumbSide / 2) : new RectangleGeometry(new Rect(0, 0, ThumbSide, ThumbSide), 4, 4);
        thumbBox.Children.Add(new TextBlock { Text = Glyph(item.Kind), FontFamily = IconFont, FontSize = 15, Foreground = Muted(0x90), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(thumbBox, 1); line.Children.Add(thumbBox);
        if (item.ArtworkTrackId is { } trackId)
        {
            var thumb = new Image { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(thumb, BitmapScalingMode.Fant);
            thumbBox.Children.Add(thumb);
            _ = LoadThumbAsync(trackId, thumb, renderVersion);
        }

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var title = NewText(14, FontWeights.SemiBold); title.TextTrimming = TextTrimming.CharacterEllipsis; AddHighlighted(title, item.Title, query);
        var subtitle = NewText(12, FontWeights.Normal); subtitle.Foreground = Muted(0xB0); subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        AddHighlighted(subtitle, string.Join("  ·  ", new[] { item.Subtitle, item.Kind == JumpKind.Artist ? "" : item.Detail }.Where(x => x.Length > 0)), query);
        words.Children.Add(title); words.Children.Add(subtitle);
        Grid.SetColumn(words, 2); line.Children.Add(words);

        var chrome = new Border { Child = line, CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        chrome.MouseMove += (_, e) =>
        {
            // A list that redraws under a still pointer must not steal the highlight from the arrow keys.
            var now = e.GetPosition(this);
            if (now == lastMouse) return;
            lastMouse = now; if (selected != position) Select(position);
        };
        chrome.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (selected != position) Select(position); Activate((Keyboard.Modifiers & ModifierKeys.Control) != 0); };
        return new Row(item, chrome, marker);
    }

    static string Glyph(JumpKind kind) => kind switch { JumpKind.Artist => "\uE77B", JumpKind.Album => "\uE93C", JumpKind.Playlist => "\uE8FD", JumpKind.ShowAll => "\uE712", _ => "\uEC4F" };

    /// <summary>Marks the typed words in a result, which is how the eye finds why it matched.</summary>
    void AddHighlighted(TextBlock target, string text, string query)
    {
        if (text.Length == 0) return;
        var marks = new bool[text.Length];
        foreach (var word in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = at + word.Length < text.Length ? text.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase) : -1)
                for (var i = at; i < at + word.Length; i++) marks[i] = true;
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && marks[i] == marks[start]) continue;
            var run = new Run(text[start..i]);
            if (marks[start]) run.Foreground = accent;
            target.Inlines.Add(run);
            start = i;
        }
    }

    void Select(int position)
    {
        if (position < 0 || position >= shown.Count) return;
        if (selected >= 0 && selected < shown.Count) { shown[selected].Chrome.Background = Brushes.Transparent; shown[selected].Marker.Visibility = Visibility.Hidden; }
        selected = position;
        var row = shown[position];
        row.Chrome.Background = Muted(0x22); row.Marker.Visibility = Visibility.Visible;
        row.Chrome.BringIntoView();
        var item = row.Item;
        hints.Text = item.Kind switch
        {
            JumpKind.Playlist => "↵  Open   ·   Esc  Close",
            JumpKind.ShowAll => item.Payload is string { Length: > 0 } ? "↵  Show all   ·   Esc  Close" : "Esc  Close",
            JumpKind.Artist => "↵  Show in library   ·   Ctrl+↵  Shuffle   ·   Esc  Close",
            _ => "↵  Show in library   ·   Ctrl+↵  Play   ·   Esc  Close"
        };
        System.Windows.Automation.AutomationProperties.SetHelpText(input, $"{item.Kind}: {item.Title}, {item.Subtitle}");
        previewTitle.Text = item.Title; previewSubtitle.Text = item.Subtitle; previewDetail.Text = item.Detail;
        previewGlyph.Text = Glyph(item.Kind);
        previewTimer.Stop(); previewTimer.Start();
    }

    async Task LoadThumbAsync(long trackId, Image target, int version)
    {
        try
        {
            if (!thumbs.TryGetValue(trackId, out var bitmap))
            {
                await thumbGate.WaitAsync();
                try
                {
                    // Results typed past while waiting no longer need their covers read.
                    if (version != renderVersion) return;
                    var pixels = (int)Math.Ceiling(ThumbSide * VisualTreeHelper.GetDpi(this).DpiScaleX * 2);
                    bitmap = await Task.Run(() => Decode(readArtwork(trackId), pixels));
                }
                finally { thumbGate.Release(); }
                if (bitmap == null || version != renderVersion) return;
                if (thumbs.Count >= ThumbCacheSize) thumbs.Clear();
                thumbs[trackId] = bitmap;
            }
            target.Source = bitmap;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { /* Keeps its glyph. */ }
    }

    async Task ShowPreviewAsync(JumpItem? item)
    {
        var trackId = item?.ArtworkTrackId;
        if (trackId == previewTrack) return;
        var version = ++previewVersion;
        var none = (Cover: (BitmapSource?)null, Ambience: new ArtworkAmbienceResult(null, ArtworkAmbience.NeutralAccent));
        var art = none;
        if (trackId is { } id && !previews.TryGetValue(id, out art))
        {
            try
            {
                art = await Task.Run(() =>
                {
                    var bytes = readArtwork(id);
                    return ((BitmapSource?)Decode(bytes, 512), ArtworkAmbience.Analyze(bytes));
                });
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { art = none; }
            if (version != previewVersion || !IsOpen) return;
            if (previews.Count >= PreviewCacheSize) previews.Clear();
            previews[id] = art;
        }
        previewTrack = trackId;
        NowPlayingStage.Crossfade(covers, ref visibleCover, art.Cover);
        NowPlayingStage.Crossfade(backdrops, ref visibleBackdrop, art.Ambience.Backdrop);
        if (SystemParameters.ClientAreaAnimation) accent.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(art.Ambience.Accent, TimeSpan.FromMilliseconds(400)));
        else { accent.BeginAnimation(SolidColorBrush.ColorProperty, null); accent.Color = art.Ambience.Accent; }
    }

    static BitmapImage? Decode(byte[]? bytes, int pixels)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            return AlbumArtLoader.DecodeImage(bytes, pixels);
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or InvalidOperationException) { return null; }
    }
}
