using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WBTunes.Audio;

namespace WBTunes.Desktop;

public sealed record StageTrack(string Title, string Artist, string Album, string Details, string? AudioPath);

/// <summary>One song in the sequence. A queue can be the whole library, so its words are filled in only as it scrolls into view.</summary>
public sealed class StageQueueEntry(int index, long? trackId) : System.ComponentModel.INotifyPropertyChanged
{
    string title = "", artist = "", duration = ""; int trackNumber, trackCount, discNumber, discCount; bool isCurrent;
    public int Index { get; } = index;
    public long? TrackId { get; } = trackId;
    public string Number { get; } = (index + 1).ToString("N0");
    public bool LoadRequested { get; set; }
    public string Title => title;
    public string Artist => artist;
    public string Duration => duration;
    /// <summary>Where the song sits on its own album, which a sequence's row number does not say. Empty when its tags do not say either.</summary>
    public string AlbumPosition => trackNumber <= 0 ? "" : OnNamedDisc ? $"Disc {discNumber}, Track {TrackOfTotal}" : HasTrackTotal ? TrackOfTotal : $"Track {TrackOfTotal}";
    bool OnNamedDisc => discNumber > 0 && (discCount > 1 || discNumber > 1);
    bool HasTrackTotal => trackCount >= trackNumber;
    string TrackOfTotal => HasTrackTotal ? $"{trackNumber} of {trackCount}" : $"{trackNumber}";
    public bool IsCurrent { get => isCurrent; set { if (isCurrent == value) return; isCurrent = value; Changed(nameof(IsCurrent)); } }
    public void Fill(string newTitle, string newArtist, string newDuration, int newTrackNumber, int newTrackCount, int newDiscNumber, int newDiscCount)
    {
        title = newTitle; artist = newArtist; duration = newDuration; trackNumber = newTrackNumber; trackCount = newTrackCount; discNumber = newDiscNumber; discCount = newDiscCount; LoadRequested = true;
        Changed(nameof(Title)); Changed(nameof(Artist)); Changed(nameof(Duration)); Changed(nameof(AlbumPosition));
    }
    void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Number}. {title}, {artist}{(trackNumber > 0 ? $", {(OnNamedDisc ? $"disc {discNumber}, " : "")}track {TrackOfTotal}" : "")}{(isCurrent ? ", now playing" : "")}";
}

/// <summary>
/// The full-window listening view. The app itself stays monochrome; here the colour comes from the cover of whatever is
/// playing, so the stage is always dark and carries its own copy of the dark theme roles.
/// </summary>
public sealed class NowPlayingStage : Grid
{
    const int WaveformBars = 480, WaveformCacheSize = 12;
    const int QueueLoadBefore = 10, QueueLoadAfter = 20;
    const double QueueMinimumHeight = 110;
    static readonly TimeSpan CrossfadeTime = TimeSpan.FromMilliseconds(650);

    readonly Image[] backdrops = { NewBackdropImage(), NewBackdropImage() }, covers = { NewCoverImage(), NewCoverImage() };
    int visibleBackdrop, visibleCover;
    readonly Grid backdropLayer = new() { RenderTransformOrigin = new Point(.5, .5) };
    readonly ScaleTransform backdropScale = new(1.12, 1.12), coverScale = new(1, 1);
    readonly Border coverFrame, coverPlaceholder;
    readonly SolidColorBrush accent = new(ArtworkAmbience.NeutralAccent), onAccent = new(Color.FromRgb(0x1A, 0x1A, 0x1C));
    readonly System.Windows.Media.Effects.DropShadowEffect coverShadow = new() { BlurRadius = 60, ShadowDepth = 24, Direction = 270, Opacity = .5, Color = Colors.Black, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
    readonly TextBlock title = NewText(40, FontWeights.SemiBold), artist = NewText(20, FontWeights.Normal), details = NewText(14, FontWeights.Normal), elapsed = NewText(12, FontWeights.Normal), remaining = NewText(12, FontWeights.Normal), upNextNote = NewText(12, FontWeights.Normal);
    readonly TranslateTransform textOffset = new();
    readonly StackPanel textBlock = new();
    // The sequence sits in a panel of its own: a heading row over the songs.
    readonly Border queuePanel = new() { Margin = new Thickness(0, 22, 0, 0), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
    readonly ListBox queueList = new();
    readonly Button jumpToCurrent = new() { Content = "Show current", Height = 26, MinHeight = 26,
        Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock queueHeading = NewText(12, FontWeights.Normal);
    readonly Border scrim = new();
    bool lightStage;
    ImageSource? shownCover;
    readonly DispatcherTimer queueLoadTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    IReadOnlyList<StageQueueEntry> queueEntries = Array.Empty<StageQueueEntry>(); int queueCurrent = -1;
    readonly Button playPause, muteButton;
    readonly Grid body = new(), waveformRow = new(), words = new() { Margin = new Thickness(52, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer artworkClearTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly Dictionary<string, float[]> waveformCache = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<string> waveformOrder = new();
    byte[]? shownArtwork; bool hasArtwork, shownPlaying = true; string? waveformPath; int artworkVersion; CancellationTokenSource? waveformCancel;

    public WaveformSeekBar Waveform { get; } = new() { Height = 72 };
    public bool IsOpen => Visibility == Visibility.Visible;
    /// <summary>The colour the current cover gave the stage.</summary>
    public Color AccentColor => accent.Color;
    public event Action? CloseRequested, PreviousRequested, PlayPauseRequested, NextRequested, MuteRequested;
    public event Action<double>? SeekRequested;
    /// <summary>A row of the sequence was chosen, by its position in the queue.</summary>
    public event Action<int>? QueueRowChosen;
    /// <summary>These rows have scrolled into view and need their words.</summary>
    public event Action<IReadOnlyList<StageQueueEntry>>? QueueRowsNeeded;
    public IReadOnlyList<StageQueueEntry> QueueEntries => queueEntries;
    public string QueueHeading => queueHeading.Text;

    public NowPlayingStage(FrameworkElement owner, Slider volume, ToggleButton shuffle, ToggleButton repeat, Button mute)
    {
        Visibility = Visibility.Collapsed; ClipToBounds = true; Focusable = true; FocusVisualStyle = null;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        System.Windows.Automation.AutomationProperties.SetName(this, "Now Playing");

        // The backdrop is the cover, blurred once per track; a scrim keeps the words readable whatever the cover is.
        backdropLayer.Children.Add(backdrops[0]); backdropLayer.Children.Add(backdrops[1]); backdropLayer.RenderTransform = backdropScale;
        Children.Add(backdropLayer);
        Children.Add(scrim);

        var layout = new Grid { Margin = new Thickness(72, 0, 72, 10) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(layout);

        // Back to the library, in the title bar where the menus usually are.
        var back = new Button { Style = (Style)owner.FindResource("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-64, 4, 0, 4), MinHeight = 26, Height = 26, Padding = new Thickness(6, 0, 10, 0), ToolTip = "Back to your library (Esc)" };
        back.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(back, true);
        var backContent = new StackPanel { Orientation = Orientation.Horizontal };
        backContent.Children.Add(new TextBlock { Text = "\uE70D", FontFamily = (FontFamily)owner.FindResource("IconFont"), FontSize = 11, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        backContent.Children.Add(new TextBlock { Text = "Library", VerticalAlignment = VerticalAlignment.Center });
        back.Content = backContent; back.Click += (_, _) => CloseRequested?.Invoke();
        layout.Children.Add(back);

        // Cover on the left, words on the right.
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Margin = new Thickness(0, 30, 0, 26); body.SizeChanged += (_, _) => FitToSize();
        SetRow(body, 1); layout.Children.Add(body);

        coverPlaceholder = new Border { Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), Child = new TextBlock { Text = "\uEC4F", FontFamily = (FontFamily)owner.FindResource("IconFont"), FontSize = 96, Foreground = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var coverContent = new Grid(); coverContent.Children.Add(coverPlaceholder); coverContent.Children.Add(covers[0]); coverContent.Children.Add(covers[1]);
        var coverClip = new Border { CornerRadius = new CornerRadius(14), Child = coverContent, ClipToBounds = true };
        coverClip.SizeChanged += (_, e) => { var clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14); clip.Freeze(); coverClip.Clip = clip; };
        coverFrame = new Border { Child = coverClip, Effect = coverShadow, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(.5, .5), RenderTransform = coverScale };
        body.Children.Add(coverFrame);

        title.TextWrapping = TextWrapping.Wrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.MaxHeight = 124; title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        artist.Margin = new Thickness(0, 6, 0, 0); artist.TextTrimming = TextTrimming.CharacterEllipsis;
        details.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); details.Margin = new Thickness(0, 4, 0, 0); details.TextTrimming = TextTrimming.CharacterEllipsis;
        textBlock.Children.Add(title); textBlock.Children.Add(artist); textBlock.Children.Add(details); textBlock.RenderTransform = textOffset;
        textBlock.VerticalAlignment = VerticalAlignment.Top;
        // The words take what they need and the sequence takes the rest, scrolling through as many songs as there are.
        words.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        words.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        queueHeading.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); queueHeading.VerticalAlignment = VerticalAlignment.Center;
        upNextNote.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); upNextNote.TextWrapping = TextWrapping.Wrap; upNextNote.Margin = new Thickness(16, 6, 16, 0);
        var queueHeader = new DockPanel { Height = 40, Margin = new Thickness(16, 0, 16, 0) };
        DockPanel.SetDock(queueHeading, Dock.Right); queueHeader.Children.Add(queueHeading);
        jumpToCurrent.Style = (Style)owner.FindResource("GhostButton");
        jumpToCurrent.ToolTip = "Scroll to the current song";
        jumpToCurrent.Click += (_, _) => CenterCurrentRow();
        DockPanel.SetDock(jumpToCurrent, Dock.Right);
        queueHeader.Children.Add(jumpToCurrent);
        queueHeader.Children.Add(new TextBlock { Text = "Queue", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var queueRule = new Border { Height = 1 }; queueRule.SetResourceReference(Border.BackgroundProperty, "Divider");
        var queueBody = new DockPanel();
        DockPanel.SetDock(queueHeader, Dock.Top); DockPanel.SetDock(queueRule, Dock.Top); DockPanel.SetDock(upNextNote, Dock.Top);
        queueBody.Children.Add(queueHeader); queueBody.Children.Add(queueRule); queueBody.Children.Add(upNextNote); queueBody.Children.Add(queueList);
        queuePanel.Child = queueBody; queuePanel.SetResourceReference(Border.BorderBrushProperty, "Border");
        queueList.Foreground = accent; queueList.Background = Brushes.Transparent; queueList.BorderThickness = new Thickness(0); queueList.Padding = new Thickness(6);
        queueList.ItemContainerStyle = (Style)owner.FindResource("StageQueueItem"); queueList.ItemTemplate = (DataTemplate)owner.FindResource("StageQueueRow");
        queueList.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(queueList, ScrollBarVisibility.Disabled); ScrollViewer.SetCanContentScroll(queueList, true);
        VirtualizingPanel.SetIsVirtualizing(queueList, true); VirtualizingPanel.SetVirtualizationMode(queueList, VirtualizationMode.Recycling);
        System.Windows.Automation.AutomationProperties.SetName(queueList, "Songs in this sequence");
        queueList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(queueList, e.OriginalSource as DependencyObject) is ListBoxItem { Content: StageQueueEntry entry }) ChooseRow(entry);
        };
        queueList.KeyDown += (_, e) => { if (e.Key == Key.Enter && queueList.SelectedItem is StageQueueEntry entry) { e.Handled = true; ChooseRow(entry); } };
        queueList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => { queueLoadTimer.Stop(); queueLoadTimer.Start(); }));
        queueLoadTimer.Tick += (_, _) => { queueLoadTimer.Stop(); RequestVisibleRows(); };
        words.Children.Add(textBlock); SetRow(queuePanel, 1); words.Children.Add(queuePanel);
        SetColumn(words, 1); body.Children.Add(words);

        // The waveform runs the full width of the window: the song is the biggest control on the stage.
        waveformRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        waveformRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        waveformRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        elapsed.VerticalAlignment = remaining.VerticalAlignment = VerticalAlignment.Center;
        elapsed.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); remaining.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        remaining.HorizontalAlignment = HorizontalAlignment.Right;
        Waveform.PlayedBrush = accent; System.Windows.Automation.AutomationProperties.SetName(Waveform, "Playback position");
        Waveform.Scrubbed += ShowScrubTime;
        Waveform.SeekCommitted += seconds => SeekRequested?.Invoke(seconds);
        SetColumn(Waveform, 1); SetColumn(remaining, 2);
        waveformRow.Children.Add(elapsed); waveformRow.Children.Add(Waveform); waveformRow.Children.Add(remaining);
        SetRow(waveformRow, 2); layout.Children.Add(waveformRow);

        var controls = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        modes.Children.Add(MirrorToggle(owner, shuffle, "Shuffle tracks", "\uE8B1")); modes.Children.Add(MirrorToggle(owner, repeat, "Repeat current track", "\uE8ED"));
        controls.Children.Add(modes);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var previous = TransportButton(owner, "\uE892", "Previous track"); previous.Click += (_, _) => PreviousRequested?.Invoke();
        playPause = TransportButton(owner, "\uE769", "Play or pause", primary: true); playPause.Background = accent; playPause.Foreground = onAccent; playPause.Click += (_, _) => PlayPauseRequested?.Invoke();
        var next = TransportButton(owner, "\uE893", "Next track"); next.Click += (_, _) => NextRequested?.Invoke();
        transport.Children.Add(previous); transport.Children.Add(playPause); transport.Children.Add(next);
        SetColumn(transport, 1); controls.Children.Add(transport);
        var loudness = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        muteButton = new Button { Style = (Style)owner.FindResource("IconButton"), ToolTip = "Mute" };
        muteButton.SetBinding(ContentControl.ContentProperty, new Binding(nameof(Button.Content)) { Source = mute, Mode = BindingMode.OneWay });
        System.Windows.Automation.AutomationProperties.SetName(muteButton, "Mute");
        muteButton.Click += (_, _) => MuteRequested?.Invoke();
        var volumeSlider = new Slider { Style = (Style)owner.FindResource("PlaybackSeekSlider"), Width = 130, Margin = new Thickness(6, 0, 0, 0), Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Volume" };
        volumeSlider.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        volumeSlider.SetBinding(RangeBase.ValueProperty, new Binding(nameof(Slider.Value)) { Source = volume, Mode = BindingMode.TwoWay });
        System.Windows.Automation.AutomationProperties.SetName(volumeSlider, "Volume");
        loudness.Children.Add(muteButton); loudness.Children.Add(volumeSlider);
        SetColumn(loudness, 2); controls.Children.Add(loudness);
        SetRow(controls, 3); layout.Children.Add(controls);

        artworkClearTimer.Tick += (_, _) => { artworkClearTimer.Stop(); ShowArtwork(null, null); };
        ApplyTheme();
    }

    /// <summary>Follows the app's light or dark theme. The cover only gives the stage its hue; the lightness is fixed per theme, so
    /// the words keep their contrast whatever the artwork is.</summary>
    public void ApplyTheme()
    {
        lightStage = !ThemePalette.IsDark;
        ThemePalette.CopyRoles(Resources, !lightStage);
        Background = new SolidColorBrush(lightStage ? Color.FromRgb(0xF1, 0xF1, 0xF3) : Color.FromRgb(0x14, 0x14, 0x16));
        TextElement.SetForeground(this, Resources["TextPrimary"] as Brush);
        artist.Foreground = Resources["TextPrimary"] as Brush;
        scrim.Background = lightStage
            ? new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 0), new(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF), .6), new(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF), 1) }, 90)
            : new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0x26, 0, 0, 0), 0), new(Color.FromArgb(0x59, 0, 0, 0), .6), new(Color.FromArgb(0xCC, 0, 0, 0), 1) }, 90);
        queuePanel.Background = new SolidColorBrush(lightStage ? Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0, 0, 0));
        coverShadow.Opacity = lightStage ? .22 : .5;
        // The backdrop and tint were worked out for the other theme.
        if (shownArtwork is { } artwork) { var cover = shownCover; shownArtwork = null; hasArtwork = false; ShowArtwork(artwork, cover); }
        else SetAccent(ArtworkAmbience.Neutral(lightStage), animate: false);
    }

    void SetAccent(Color color, bool animate)
    {
        if (animate && SystemParameters.ClientAreaAnimation) accent.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, CrossfadeTime));
        else { accent.BeginAnimation(SolidColorBrush.ColorProperty, null); accent.Color = color; }
        onAccent.Color = ArtworkAmbience.IsLight(color) ? Color.FromRgb(0x1A, 0x1A, 0x1C) : Colors.White;
    }

    static Image NewBackdropImage() { var image = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear); return image; }
    static Image NewCoverImage() { var image = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 }; RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Fant); return image; }
    static TextBlock NewText(double size, FontWeight weight) => new() { FontSize = size, FontWeight = weight };
    static CheckBox MirrorToggle(FrameworkElement owner, ToggleButton source, string name, string glyph)
    {
        var toggle = new CheckBox { Style = (Style)owner.FindResource("TransportToggle"), Content = glyph, ToolTip = name, FontSize = 15, Margin = new Thickness(0, 0, 6, 0) };
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(ToggleButton.IsChecked)) { Source = source, Mode = BindingMode.TwoWay });
        System.Windows.Automation.AutomationProperties.SetName(toggle, name);
        return toggle;
    }
    static Button TransportButton(FrameworkElement owner, string glyph, string name, bool primary = false)
    {
        var button = new Button { Style = (Style)owner.FindResource(primary ? "PrimaryTransportButton" : "TransportButton"), Content = glyph, ToolTip = name, Margin = new Thickness(7, 0, 7, 0) };
        if (primary) { button.Width = button.Height = 68; button.FontSize = 24; } else { button.Width = button.Height = 48; button.FontSize = 20; button.SetResourceReference(Control.ForegroundProperty, "TextPrimary"); }
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    public static string FormatTime(TimeSpan time) => time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    public void Open()
    {
        if (IsOpen) return;
        Visibility = Visibility.Visible; Opacity = 1;
        FitToSize();
        // The backdrop holds still: a drifting full-window image kept the window redrawing for as long as the stage was open.
        if (SystemParameters.ClientAreaAnimation) BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsOpen) Focus(); });
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        BeginAnimation(OpacityProperty, null);
        backdropScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); backdropScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        artworkClearTimer.Stop();
        waveformCancel?.Cancel(); waveformPath = null;
    }

    /// <summary>Shrinks the type and cover together so the stage holds up at the smallest window size.</summary>
    void FitToSize()
    {
        if (body.ActualWidth <= 0 || body.ActualHeight <= 0) return;
        var side = Math.Floor(Math.Max(160, Math.Min(body.ActualHeight, body.ActualWidth * .44)));
        coverFrame.Width = coverFrame.Height = side;
        var large = ActualWidth >= 1200 && ActualHeight >= 780;
        title.FontSize = large ? 40 : 30; title.LineHeight = large ? 48 : 37; title.MaxHeight = title.LineHeight * 2;
        artist.FontSize = large ? 20 : 16;
        Waveform.Height = ActualHeight >= 780 ? 72 : 52;
        words.Height = side;
        // The sequence gets what the words leave beside the cover: two title lines, artist and details.
        queuePanel.Visibility = queueEntries.Count > 0 && side - (large ? 150 : 110) >= QueueMinimumHeight ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The arrow keys seek from anywhere on the stage, unless a control has a use for them.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.OriginalSource != this || e.Key is not (Key.Left or Key.Right)) return;
        Waveform.Focus();
        Waveform.Value += e.Key == Key.Left ? -Waveform.SmallChange : Waveform.SmallChange;
        e.Handled = true;
    }

    public void SetTrack(StageTrack track)
    {
        title.Text = track.Title; artist.Text = track.Artist;
        details.Text = string.Join("  ·  ", new[] { track.Album, track.Details }.Where(part => !string.IsNullOrWhiteSpace(part)));
        if (SystemParameters.ClientAreaAnimation)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            textBlock.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
            textOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        }
        LoadWaveform(track.AudioPath);
    }

    /// <summary>Artwork arrives a moment after the track starts, so a brief "none" must not flash the stage to black.</summary>
    public void SetArtwork(byte[]? artwork, ImageSource? cover)
    {
        if (artwork == null) { artworkClearTimer.Stop(); artworkClearTimer.Start(); return; }
        artworkClearTimer.Stop();
        ShowArtwork(artwork, cover);
    }

    async void ShowArtwork(byte[]? artwork, ImageSource? cover)
    {
        var sameCover = artwork != null && shownArtwork != null && artwork.AsSpan().SequenceEqual(shownArtwork);
        if (sameCover || artwork == null && !hasArtwork) return;
        var sameImage = ReferenceEquals(cover, shownCover);
        shownArtwork = artwork; hasArtwork = artwork != null; shownCover = cover;
        var version = ++artworkVersion;
        if (!sameImage || covers[visibleCover].Source == null) Crossfade(covers, ref visibleCover, cover);
        coverPlaceholder.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
        var light = lightStage;
        var ambience = await Task.Run(() => ArtworkAmbience.Analyze(artwork, light));
        if (version != artworkVersion) return;
        Crossfade(backdrops, ref visibleBackdrop, ambience.Backdrop);
        SetAccent(ambience.Accent, animate: true);
        Waveform.InvalidateVisual();
    }

    internal static void Crossfade(Image[] layers, ref int visible, ImageSource? source)
    {
        var outgoing = layers[visible]; visible = 1 - visible; var incoming = layers[visible];
        incoming.Source = source;
        var time = SystemParameters.ClientAreaAnimation ? CrossfadeTime : TimeSpan.Zero;
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(source == null ? 0 : 1, time));
        outgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(0, time));
    }

    /// <summary>Shows the whole sequence with the current song marked and brought into the middle of the list.</summary>
    public void SetQueue(IReadOnlyList<StageQueueEntry> entries, int current, string note)
    {
        if (queueCurrent >= 0 && queueCurrent < queueEntries.Count) queueEntries[queueCurrent].IsCurrent = false;
        if (!ReferenceEquals(queueEntries, entries)) { queueEntries = entries; queueList.ItemsSource = entries; }
        queueCurrent = current >= 0 && current < entries.Count ? current : -1;
        if (queueCurrent >= 0) entries[queueCurrent].IsCurrent = true;
        jumpToCurrent.Visibility = Visibility.Collapsed;
        queueHeading.Text = queueCurrent >= 0 ? $"Song {queueCurrent + 1:N0} of {entries.Count:N0}" : $"{entries.Count:N0} {(entries.Count == 1 ? "song" : "songs")}";
        upNextNote.Text = note; upNextNote.Visibility = note.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        FitToSize();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { CenterCurrentRow(); RequestVisibleRows(); });
    }

    ScrollViewer? QueueScroller()
    {
        for (DependencyObject? node = queueList; node != null;)
        {
            if (node is ScrollViewer found) return found;
            node = VisualTreeHelper.GetChildrenCount(node) > 0 ? VisualTreeHelper.GetChild(node, 0) : null;
        }
        return null;
    }

    void CenterCurrentRow()
    {
        if (queueCurrent < 0 || !IsOpen || QueueScroller() is not { } scroller) return;
        // The list scrolls by whole rows, so an offset here is a row number.
        scroller.ScrollToVerticalOffset(Math.Max(0, queueCurrent - Math.Floor(scroller.ViewportHeight / 2)));
    }

    void RequestVisibleRows()
    {
        if (!IsOpen || queueEntries.Count == 0 || QueueScroller() is not { } scroller) return;
        var offscreen = queueCurrent >= 0 && (queueCurrent < scroller.VerticalOffset ||
            queueCurrent >= scroller.VerticalOffset + scroller.ViewportHeight);
        jumpToCurrent.Visibility = offscreen ? Visibility.Visible : Visibility.Collapsed;
        var first = Math.Max(0, (int)scroller.VerticalOffset - QueueLoadBefore);
        var last = Math.Min(queueEntries.Count - 1, (int)(scroller.VerticalOffset + Math.Max(scroller.ViewportHeight, 1)) + QueueLoadAfter);
        var needed = new List<StageQueueEntry>();
        for (var i = first; i <= last; i++) if (!queueEntries[i].LoadRequested) { queueEntries[i].LoadRequested = true; needed.Add(queueEntries[i]); }
        if (needed.Count > 0) QueueRowsNeeded?.Invoke(needed);
    }

    void ChooseRow(StageQueueEntry entry)
    {
        Focus();
        if (!entry.IsCurrent) QueueRowChosen?.Invoke(entry.Index);
    }

    public void UpdatePlayback(TimeSpan position, TimeSpan duration, bool playing)
    {
        if (!Waveform.IsScrubbing) { Waveform.ShowPlayback(position.TotalSeconds, Math.Max(1, duration.TotalSeconds)); ShowTimes(position, duration); }
        var glyph = playing ? "\uE769" : "\uE768";
        if (!Equals(playPause.Content, glyph)) playPause.Content = glyph;
        if (playing != shownPlaying)
        {
            shownPlaying = playing;
            // A paused record sits back slightly, and the backdrop stops drifting.
            var scale = playing ? 1 : .94;
            if (SystemParameters.ClientAreaAnimation)
            {
                var settle = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                coverScale.BeginAnimation(ScaleTransform.ScaleXProperty, settle); coverScale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
            }
            else coverScale.ScaleX = coverScale.ScaleY = scale;
        }
    }

    void ShowScrubTime(double seconds) => ShowTimes(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(Waveform.Maximum));
    void ShowTimes(TimeSpan position, TimeSpan duration)
    {
        elapsed.Text = FormatTime(position);
        remaining.Text = "−" + FormatTime(duration > position ? duration - position : TimeSpan.Zero);
    }

    async void LoadWaveform(string? path)
    {
        if (string.Equals(path, waveformPath, StringComparison.OrdinalIgnoreCase)) return;
        waveformCancel?.Cancel(); waveformPath = path;
        var cancel = waveformCancel = new CancellationTokenSource();
        if (path == null) { Waveform.SetPeaks(Array.Empty<float>(), false); return; }
        if (waveformCache.TryGetValue(path, out var cached)) { Waveform.SetPeaks(cached, true); return; }
        Waveform.SetPeaks(Array.Empty<float>(), false);
        try
        {
            var peaks = await Task.Run(() => WaveformReader.ReadAsync(path, WaveformBars, cancel.Token));
            if (cancel.IsCancellationRequested) return;
            waveformCache[path] = peaks; waveformOrder.Enqueue(path);
            while (waveformOrder.Count > WaveformCacheSize) waveformCache.Remove(waveformOrder.Dequeue());
            Waveform.SetPeaks(peaks, true);
        }
        // No outline is not a failure worth interrupting the music for: the seek bar still works.
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException) { }
    }
}
