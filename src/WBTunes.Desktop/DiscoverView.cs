using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>Discover: picks from the whole library, based on what has been heard and when, for finding something to play.
/// It ignores the song list's filters and search, and WBTunes never opens on it.</summary>
internal sealed class DiscoverView : UserControl
{
    public sealed record Actions(Func<AlbumSummary, bool, Task> PlayAlbum, Func<AlbumSummary, Task> OpenAlbum, Func<Task> PlayNeverHeard, Func<IReadOnlyList<AlbumSummary>, Task> ShuffleAlbums, Action ShowRecentlyAdded);

    const double CardCover = 152, HeroCover = 168;
    readonly LibraryStore store;
    readonly AlbumArtLoader art;
    readonly Actions actions;
    readonly CancellationToken lifetime;
    readonly StackPanel content = new() { Margin = new Thickness(28, 22, 20, 28) };
    readonly Dictionary<long, string> locations = new();
    IReadOnlyList<AlbumSummary>? albums;
    long neverPlayedSongs;
    (long Version, bool Compilations) loadedFor = (long.MinValue, false);
    int neverPlayedDeal, notHeardDeal, generation, renderGeneration;
    int showRequest;
    DateTime renderedDay;
    (long Version, bool Compilations)? loading;
    public void InvalidateArtwork() => renderedDay = default;
    bool groupCompilations;

    public DiscoverView(LibraryStore store, AlbumArtLoader art, Actions actions, CancellationToken lifetime)
    {
        this.store = store; this.art = art; this.actions = actions; this.lifetime = lifetime;
        SetResourceReference(BackgroundProperty, "SurfaceBackground");
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content, Focusable = false };
    }
    /// <summary>The picks being shown, for checks.</summary>
    internal DiscoverPicks? Picks { get; private set; }

    /// <summary>Shows the last picks at once and reads the library again when it has changed since.</summary>
    public async Task ShowAsync(bool compilations)
    {
        (long Version, bool Compilations) state;
        var show = ++showRequest;
        try { state = ((await Task.Run(store.GetViewVersions, lifetime)).Discover, compilations); }
        catch (OperationCanceledException) { return; }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            if (show == showRequest) Message("Discover couldn't read your library: " + e.Message);
            return;
        }
        if (show != showRequest || loading == state) return;
        var request = ++generation;
        loading = null;
        groupCompilations = compilations;
        if (albums != null && loadedFor == state)
        {
            if (renderedDay != DateTime.Today) Render();
            return;
        }
        if (albums == null || loadedFor.Compilations != compilations) Message("Looking through your library...");
        loading = state;
        try
        {
            var (loaded, unheard) = await Task.Run(() => (store.ReadAlbumSummaries(compilations, lifetime), store.CountTracks(new TrackQuery { MaximumPlayCount = 0, MediaCategory = MediaCategories.Music })), lifetime);
            if (request != generation) return;
            albums = loaded; neverPlayedSongs = unheard; loadedFor = state;
            locations.Clear();
            Render();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { if (request == generation) Message("Discover couldn't read your library: " + e.Message); }
        finally { if (request == generation) loading = null; }
    }

    void Message(string text)
    {
        renderedDay = default;
        renderGeneration++;
        content.Children.Clear();
        content.Children.Add(Muted(text, 13, new Thickness(0, 18, 0, 0)));
    }

    void Render()
    {
        if (albums == null) return;
        renderGeneration++;
        renderedDay = DateTime.Today;
        var picks = DiscoverPicks.Choose(albums, DateTime.Now, neverPlayedDeal, notHeardDeal);
        Picks = picks;
        content.Children.Clear(); pendingCovers.Clear();
        if (albums.Count == 0) { content.Children.Add(Muted("Add music to your library and your picks will appear here.", 13, new Thickness(0, 18, 0, 0))); return; }
        content.Children.Add(Muted("Picks from your library, based on what you've played and when. They change every day.", 13, new Thickness(0, 4, 0, 20)));
        content.Children.Add(TopRow(picks));
        var today = DateTime.Now;
        Shelf("Recently played", "", picks.RecentlyPlayed, a => Played(a.LastPlayedAt, today), null);
        Shelf("Never played", picks.NeverPlayedAlbums == 0 ? "" : $"Today's picks from {Albums(picks.NeverPlayedAlbums)} you've never played", picks.NeverPlayed, a => $"{Songs(a.Tracks)} · added {a.AddedAt?.ToLocalTime().Year.ToString(CultureInfo.InvariantCulture) ?? "earlier"}",
            new[] { ("Deal again", (Action)(() => { neverPlayedDeal++; Render(); })), ("Shuffle these", () => _ = actions.ShuffleAlbums(picks.NeverPlayed)) });
        Shelf("Haven't heard in years", picks.NotHeardInYearsAlbums == 0 ? "" : $"Albums you know but haven't played in over three years · {Albums(picks.NotHeardInYearsAlbums)}", picks.NotHeardInYears, a => "Last played " + (a.LastPlayedAt?.ToLocalTime().ToString("MMM yyyy", CultureInfo.CurrentCulture) ?? "long ago"),
            new[] { ("Deal again", (Action)(() => { notHeardDeal++; Render(); })), ("Shuffle these", () => _ = actions.ShuffleAlbums(picks.NotHeardInYears)) });
        Shelf("On this day", picks.OnThisDayAlbums == 0 ? "" : $"Added on {today.ToString("MMMM d", CultureInfo.CurrentCulture)} in earlier years · {Albums(picks.OnThisDayAlbums)}", picks.OnThisDay, a => a.AddedAt is { } added ? $"Added {added.ToLocalTime().Year} · {YearsAgo(added, today)}" : "",
            new[] { ("Shuffle these", (Action)(() => _ = actions.ShuffleAlbums(picks.OnThisDay))) });
        Shelf("Recently added", "", picks.RecentlyAdded, a => "Added " + Day(a.AddedAt, today), new[] { ("See all", actions.ShowRecentlyAdded) });
        _ = LoadArtworkPathsAsync();
    }

    /// <summary>The album played last, to pick up again, beside the button that shuffles everything not yet heard.</summary>
    FrameworkElement TopRow(DiscoverPicks picks)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 26) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 260 });
        var unheard = UnheardCard();
        if (picks.LastPlayed is { } last) row.Children.Add(Hero(last)); else Grid.SetColumn(unheard, 0);
        if (picks.LastPlayed != null) Grid.SetColumn(unheard, 2); else Grid.SetColumnSpan(unheard, 3);
        row.Children.Add(unheard);
        // Side by side when there's room; stacked in a narrow window.
        row.SizeChanged += (_, e) =>
        {
            if (picks.LastPlayed == null) return;
            var stacked = e.NewSize.Width < 820;
            if (stacked == (row.RowDefinitions.Count > 0)) return;
            row.RowDefinitions.Clear();
            if (stacked) { row.RowDefinitions.Add(new RowDefinition()); row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) }); row.RowDefinitions.Add(new RowDefinition()); }
            Grid.SetColumn(unheard, stacked ? 0 : 2); Grid.SetRow(unheard, stacked ? 2 : 0);
            foreach (UIElement child in row.Children) Grid.SetColumnSpan(child, stacked ? 3 : 1);
        };
        return row;
    }

    FrameworkElement Hero(AlbumSummary album)
    {
        var hero = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, MinHeight = HeroCover + 40, Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24)) };
        // Always dark, like the Now Playing stage, so the cover's backdrop reads the same in both themes.
        ThemePalette.CopyDarkRoles(hero.Resources);
        var layers = new Grid(); hero.Child = layers;
        // A brush rather than an Image, so the backdrop fills the card without setting its height.
        var backdrop = new ImageBrush { Stretch = Stretch.UniformToFill, Opacity = 0 };
        layers.Children.Add(new Border { Background = backdrop, CornerRadius = hero.CornerRadius });
        layers.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), CornerRadius = hero.CornerRadius });
        var body = new DockPanel { Margin = new Thickness(20) }; layers.Children.Add(body);
        var (coverHost, cover) = CoverFrame(HeroCover, 8);
        DockPanel.SetDock(coverHost, Dock.Left); body.Children.Add(coverHost);
        var text = new StackPanel { Margin = new Thickness(20, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center }; body.Children.Add(text);
        var label = Muted("PICK UP WHERE YOU LEFT OFF", 11, new Thickness(0, 0, 0, 8)); label.FontWeight = FontWeights.Bold; text.Children.Add(label);
        var title = new TextBlock { Text = album.Album, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(ForegroundProperty, "TextPrimary"); text.Children.Add(title);
        var artist = new TextBlock { Text = album.Artist, FontSize = 14, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        artist.SetResourceReference(ForegroundProperty, "TextSecondary"); text.Children.Add(artist);
        text.Children.Add(Muted(Played(album.LastPlayedAt, DateTime.Now), 12, new Thickness(0, 4, 0, 14)));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal }; text.Children.Add(buttons);
        var play = new Button { Content = IconLabel("", "Play"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0), FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)), Background = new SolidColorBrush(ArtworkAmbience.NeutralAccent) };
        AutomationProperties.SetName(play, "Play " + album.Album);
        play.Click += (_, _) => _ = actions.PlayAlbum(album, false);
        var shuffle = new Button { Content = IconLabel("", "Shuffle"), Padding = new Thickness(14, 7, 14, 7), Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0) };
        shuffle.SetResourceReference(ForegroundProperty, "TextPrimary");
        AutomationProperties.SetName(shuffle, "Shuffle " + album.Album);
        shuffle.Click += (_, _) => _ = actions.PlayAlbum(album, true);
        buttons.Children.Add(play); buttons.Children.Add(shuffle);
        var open = new Button { Content = "Show in song list", Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(8, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        open.SetResourceReference(ForegroundProperty, "TextSecondary");
        open.Click += (_, _) => _ = actions.OpenAlbum(album);
        buttons.Children.Add(open);
        _ = LoadHeroAsync(album, cover, backdrop, play);
        AttachAlbumDrag(hero, album);
        return hero;
    }
    void AttachAlbumDrag(FrameworkElement source, AlbumSummary album) => VisualAlbumsWindow.AttachDrag(source, () =>
        VisualAlbumsWindow.BeginAlbumDrag(store, source, VisualAlbumsWindow.AlbumQuery(new TrackQuery(), album.Album, album.Owner, album.Compilation, null, groupCompilations), album.Album, album.Artist));

    /// <summary>The cover sets the hero's backdrop and the colour of its Play button, as on the Now Playing stage.</summary>
    async Task LoadHeroAsync(AlbumSummary album, Image cover, ImageBrush backdrop, Button play)
    {
        var request = renderGeneration;
        try
        {
            var path = await Task.Run(() => store.GetTrack(album.FirstTrackId)?.Location ?? "", lifetime);
            var pixels = VisualAlbumsWindow.ArtworkPixelWidth(HeroCover, VisualTreeHelper.GetDpi(this).DpiScaleX);
            var (image, ambience) = await Task.Run(() =>
            {
                var bytes = File.Exists(path) ? AudioTagWriter.ReadArtwork(path) : null;
                if (bytes == null) return ((BitmapSource?)null, ArtworkAmbience.Analyze(null));
                var bitmap = AlbumArtLoader.DecodeImage(bytes, pixels);
                return ((BitmapSource?)bitmap, ArtworkAmbience.Analyze(bytes));
            }, lifetime);
            if (request != renderGeneration || image == null) return;
            cover.Source = image; backdrop.ImageSource = ambience.Backdrop; backdrop.Opacity = 1;
            play.Background = new SolidColorBrush(ambience.Accent);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    FrameworkElement UnheardCard()
    {
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 20, 22, 20), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "SubtleBackground"); card.SetResourceReference(Border.BorderBrushProperty, "Border");
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; card.Child = stack;
        var icon = new TextBlock { Text = "", FontSize = 26, Margin = new Thickness(0, 0, 0, 12) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont"); icon.SetResourceReference(ForegroundProperty, "TextPrimary");
        stack.Children.Add(icon);
        var title = new TextBlock { Text = "Something you've never heard", FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(ForegroundProperty, "TextPrimary"); stack.Children.Add(title);
        var detail = Muted(neverPlayedSongs == 0 ? "You've played every song in your library." : $"Shuffle {Songs(neverPlayedSongs)} you haven't played yet.", 13, new Thickness(0, 6, 0, 16));
        detail.TextWrapping = TextWrapping.Wrap; stack.Children.Add(detail);
        var play = new Button { Content = IconLabel("", "Shuffle unplayed songs"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 7, 16, 7), IsEnabled = neverPlayedSongs > 0 };
        play.SetResourceReference(StyleProperty, "PrimaryButton");
        play.Click += (_, _) => _ = actions.PlayNeverHeard();
        stack.Children.Add(play);
        return card;
    }

    void Shelf(string title, string detail, IReadOnlyList<AlbumSummary> shelf, Func<AlbumSummary, string> describe, (string Label, Action Run)[]? shelfActions)
    {
        if (shelf.Count == 0) return;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actionsPanel, Dock.Right); header.Children.Add(actionsPanel);
        foreach (var (label, run) in shelfActions ?? Array.Empty<(string, Action)>())
        {
            var button = new Button { Content = label, Padding = new Thickness(10, 4, 10, 4), MinHeight = 26, Margin = new Thickness(6, 0, 0, 0) };
            AutomationProperties.SetName(button, $"{label}: {title}");
            button.Click += (_, _) => run();
            actionsPanel.Children.Add(button);
        }
        var titleText = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        titleText.SetResourceReference(ForegroundProperty, "TextPrimary");
        DockPanel.SetDock(titleText, Dock.Left); header.Children.Add(titleText);
        var detailText = Muted(detail, 12, new Thickness(12, 3, 0, 0)); detailText.VerticalAlignment = VerticalAlignment.Center; detailText.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(detailText);
        content.Children.Add(header);
        var cards = new SingleRowPanel { Margin = new Thickness(-8, 0, 0, 18) };
        foreach (var album in shelf) cards.Children.Add(Card(album, describe(album)));
        content.Children.Add(cards);
    }

    readonly Dictionary<Image, (AlbumSummary Album, double Size)> pendingCovers = new();
    Button Card(AlbumSummary album, string detail)
    {
        var card = new Button { Width = CardCover + 16 };
        card.SetResourceReference(StyleProperty, "DiscoverCard");
        card.ToolTip = $"{album.Album}\n{album.Artist}";
        AutomationProperties.SetName(card, $"{album.Album}, {album.Artist}. Show in song list");
        var stack = new StackPanel(); card.Content = stack;
        var (coverHost, cover) = CoverFrame(CardCover, 6);
        stack.Children.Add(coverHost);
        var play = new Button { Content = "", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 8), Visibility = Visibility.Collapsed, ToolTip = "Play album" };
        play.SetResourceReference(StyleProperty, "AlbumCoverButton");
        AutomationProperties.SetName(play, "Play " + album.Album);
        play.Click += (_, e) => { e.Handled = true; _ = actions.PlayAlbum(album, false); };
        coverHost.Children.Add(play);
        void ShowPlay(bool show) => play.Visibility = show || card.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;
        card.MouseEnter += (_, _) => ShowPlay(true); card.MouseLeave += (_, _) => ShowPlay(false);
        card.GotKeyboardFocus += (_, _) => ShowPlay(true); card.LostKeyboardFocus += (_, _) => ShowPlay(card.IsMouseOver);
        var title = new TextBlock { Text = album.Album, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(ForegroundProperty, "TextPrimary"); stack.Children.Add(title);
        var artist = Muted(album.Artist, 12, new Thickness(0, 2, 0, 0)); artist.TextTrimming = TextTrimming.CharacterEllipsis; stack.Children.Add(artist);
        var sub = Muted(detail, 11, new Thickness(0, 2, 0, 0)); sub.TextTrimming = TextTrimming.CharacterEllipsis; stack.Children.Add(sub);
        card.Click += (_, _) => _ = actions.OpenAlbum(album);
        AttachAlbumDrag(card, album);
        pendingCovers[cover] = (album, CardCover);
        return card;
    }

    static (Grid Host, Image Cover) CoverFrame(double size, double radius)
    {
        var host = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Left };
        var placeholder = new Border { CornerRadius = new CornerRadius(radius) };
        placeholder.SetResourceReference(Border.BackgroundProperty, "TrackBackground");
        var glyph = new TextBlock { Text = "", FontSize = size / 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont"); glyph.SetResourceReference(ForegroundProperty, "TextFaint");
        placeholder.Child = glyph; host.Children.Add(placeholder);
        var cover = new Image { Stretch = Stretch.UniformToFill, Clip = new RectangleGeometry(new Rect(0, 0, size, size), radius, radius) };
        RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.Fant);
        host.Children.Add(cover);
        return (host, cover);
    }

    /// <summary>Finds each shown album's first song, whose file holds the cover, then asks the shared loader for the covers.</summary>
    async Task LoadArtworkPathsAsync()
    {
        var request = renderGeneration;
        var wanted = pendingCovers.Values.Select(v => v.Album.FirstTrackId).Where(id => !locations.ContainsKey(id)).Distinct().ToArray();
        try
        {
            if (wanted.Length > 0)
            {
                var found = await Task.Run(() => wanted.Select(id => (id, store.GetTrack(id)?.Location ?? "")).ToArray(), lifetime);
                if (request != renderGeneration) return;
                foreach (var (id, location) in found) locations[id] = location;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or Microsoft.Data.Sqlite.SqliteException) { return; }
        if (request != renderGeneration) return;
        foreach (var (image, (album, size)) in pendingCovers.ToArray())
        {
            if (!locations.TryGetValue(album.FirstTrackId, out var path)) continue;
            var target = image;
            art.Request(AlbumBlock.KeyOf(album.Album, album.Owner, album.Compilation), path, size, cover => target.Source = cover);
        }
        pendingCovers.Clear();
    }

    static TextBlock Muted(string text, double size, Thickness margin)
    {
        var block = new TextBlock { Text = text, FontSize = size, Margin = margin };
        block.SetResourceReference(ForegroundProperty, "TextMuted");
        return block;
    }
    static StackPanel IconLabel(string glyph, string label)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        panel.Children.Add(icon); panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }
    /// <summary>One row of cards: as many as the width fits, and the rest left out rather than wrapped or cut in half.</summary>
    internal sealed class SingleRowPanel : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            double width = 0, height = 0;
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (width + child.DesiredSize.Width > available.Width && width > 0) break;
                width += child.DesiredSize.Width; height = Math.Max(height, child.DesiredSize.Height);
            }
            return new Size(double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width), height);
        }
        protected override Size ArrangeOverride(Size final)
        {
            double x = 0;
            foreach (UIElement child in InternalChildren)
            {
                var fits = x + child.DesiredSize.Width <= final.Width || x == 0;
                // Hidden rather than only moved, so cards left out can't take keyboard focus.
                var visibility = fits ? Visibility.Visible : Visibility.Hidden;
                if (child.Visibility != visibility) child.Visibility = visibility;
                child.Arrange(fits ? new Rect(x, 0, child.DesiredSize.Width, final.Height) : new Rect(0, 0, 0, 0));
                if (fits) x += child.DesiredSize.Width;
                else x = double.PositiveInfinity;
            }
            return final;
        }
    }
    static string Songs(long count) => count == 1 ? "1 song" : $"{count:N0} songs";
    static string Albums(long count) => count == 1 ? "1 album" : $"{count:N0} albums";
    internal static string Day(DateTimeOffset? when, DateTime today)
    {
        if (when is not { } value) return "earlier";
        var date = value.ToLocalTime().Date;
        if (date == today.Date) return "today";
        if (date == today.Date.AddDays(-1)) return "yesterday";
        if (date > today.Date.AddDays(-7)) return date.ToString("dddd", CultureInfo.CurrentCulture);
        return date.Year == today.Year ? date.ToString("MMM d", CultureInfo.CurrentCulture) : date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    }
    static string Played(DateTimeOffset? when, DateTime today) => "Played " + Day(when, today);
    static string YearsAgo(DateTimeOffset added, DateTime today)
    {
        var years = today.Year - added.ToLocalTime().Year;
        return years == 1 ? "a year ago" : $"{years} years ago";
    }
}
