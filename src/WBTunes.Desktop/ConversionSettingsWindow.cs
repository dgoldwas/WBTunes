using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using WBTunes.Audio;
using WBTunes.Core;

namespace WBTunes.Desktop;

public sealed class ConversionPreset
{
    public string Name { get; set; } = "";
    public string Format { get; set; } = "aac";
    public ConversionOptions Options { get; set; } = new();
    public override string ToString() => Name;
}

/// <summary>Chooses what selected songs are converted to: a preset first, then its sound settings, then how hard the computer works.
/// Settings that don't apply to the format are hidden, and the rest keep their place, so the window never changes size by itself.</summary>
internal sealed class ConversionSettingsWindow : Window
{
    /// <summary>An option in a dropdown; null means the default or the source's own value.</summary>
    private sealed record Choice(string Label, int? Value) { public override string ToString() => Label; }

    private static readonly string[] AacVbrLevels = { "1 · Smallest files", "2 · Smaller files", "3 · Balanced", "4 · High quality", "5 · Highest quality" };
    // LAME's own VBR ladder, labeled with the typical average bitrates EZ CD Audio Converter shows for each level.
    private static readonly string[] Mp3VbrLevels = { "V0 · Extreme (250–275 kbps)", "V1 · Hi-fi (210–235 kbps)", "V2 · CD+ (180–200 kbps)", "V3 · CD (160–180 kbps)", "V4 · CD− (140–160 kbps)",
        "V5 · Portable (120–140 kbps)", "V6 · Radio (100–120 kbps)", "V7 · Small (90–110 kbps)", "V8 · Smaller (80–100 kbps)", "V9 · Smallest (60–80 kbps)" };
    private static readonly string[] CompressionLevels = { "0 · Fastest", "1", "2", "3", "4", "5", "6", "7", "8 · Smallest file" };
    private static readonly Choice[] EncoderQualities = { new("Default (3)", null), new("0 · Best, slowest", 0), new("2 · High", 2), new("5 · Normal", 5), new("7 · Fast", 7), new("9 · Fastest", 9) };
    private static readonly int[] Lowpasses = { 15000, 16000, 17000, 18000, 19000, 19500, 20000, 20500 };
    private static readonly int[] AacBitRates = { 64, 96, 128, 160, 192, 224, 256, 320, 384, 512 };
    private static readonly ConversionPreset[] BuiltInPresets =
    {
        new() { Name = "AAC / M4A · VBR quality 2 · 44.1 kHz", Format = "aac", Options = new ConversionOptions { RateMode = "vbr", VbrQuality = 2, SampleRate = 44100, Channels = 2 } },
        new() { Name = "AAC / M4A · 256 kbps · 44.1 kHz", Format = "aac", Options = new ConversionOptions { BitRateKbps = 256, SampleRate = 44100, Channels = 2 } },
        new() { Name = "MP3 · V0 VBR (Extreme)", Format = "mp3", Options = new ConversionOptions { RateMode = "vbr", VbrQuality = 0 } },
        new() { Name = "MP3 · V2 VBR (CD+)", Format = "mp3", Options = new ConversionOptions { RateMode = "vbr", VbrQuality = 2 } },
        new() { Name = "MP3 · 320 kbps CBR", Format = "mp3", Options = new ConversionOptions { BitRateKbps = 320 } },
        new() { Name = "MP3 · 192 kbps CBR", Format = "mp3", Options = new ConversionOptions { BitRateKbps = 192 } },
        new() { Name = "FLAC · level 8 (smallest)", Format = "flac", Options = new ConversionOptions { CompressionLevel = 8 } },
        new() { Name = "FLAC · CD quality (16-bit, 44.1 kHz)", Format = "flac", Options = new ConversionOptions { PcmBits = 16, SampleRate = 44100 } },
        new() { Name = "Apple Lossless · source quality", Format = "alac", Options = new ConversionOptions() },
        new() { Name = "WAV · CD quality (16-bit, 44.1 kHz)", Format = "wav", Options = new ConversionOptions { PcmBits = 16, SampleRate = 44100 } }
    };
    private readonly List<ConversionPreset> presets;
    private readonly IReadOnlyList<Track> tracks;
    private readonly ComboBox preset = new() { MinWidth = 0 };
    private readonly TextBlock presetHint = new() { Text = "Choose a preset", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
    private readonly TextBlock presetState = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button reset = new() { Content = "Reset", FontSize = 12, MinHeight = 22, Height = 22, Padding = new Thickness(8, 0, 8, 0), ToolTip = "Go back to the preset's own settings" };
    private readonly Button remove = new() { Content = "\uE74D", Margin = new Thickness(4, 0, 0, 0) };
    private readonly SegmentPicker format = new(), mode = new();
    private readonly Slider vbrQuality = QualitySlider(), compression = QualitySlider();
    private readonly TextBlock vbrText = ValueText(), compressionText = ValueText();
    private readonly CheckBox defaultCompression = new() { Content = "Default (5)", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 4, 0), ToolTip = "Leave the level to the encoder, which uses 5" };
    private readonly ComboBox bitrate = Dropdown(190), sampleRate = Dropdown(), channels = Dropdown(), lowpass = Dropdown(), encoderQuality = Dropdown(), depth = Dropdown(190), workers = Dropdown(170);
    private readonly TextBlock help = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap }, sourceHint = new() { Text = "Source keeps what each song already has.", FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock summary = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, outcome = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock bitrateLabel = Label("Bitrate");
    private readonly FrameworkElement modeRow, vbrRow, bitrateRow, depthRow, compressionRow, mp3Fields;
    /// <summary>What the chosen preset gave when it was applied, to tell whether anything was changed since.</summary>
    private (string Format, ConversionOptions Options)? applied;
    private string shownFormat = "";
    private bool updating;
    private string? deleted;

    public string Format => format.Selected ?? "aac";
    public ConversionOptions Options { get; private set; } = new();
    public IReadOnlyList<ConversionPreset> Presets => presets;
    /// <summary>The name of the preset last picked or saved here; null when none was, or it was deleted.</summary>
    public string? SelectedPreset => (preset.SelectedItem as ConversionPreset)?.Name;
    /// <summary>Null runs one conversion per physical core.</summary>
    public int? Workers => Value(workers);
    internal string Summary => summary.Text;
    internal string Outcome => outcome.Text;
    internal bool PresetChanged => applied is { } start && preset.SelectedItem != null && (start.Format != Format || start.Options != Current());
    private bool Lossy => Format is "aac" or "mp3";
    private string Mode => Lossy ? mode.Selected ?? "bitrate" : "bitrate";

    public ConversionSettingsWindow(Window owner, IEnumerable<ConversionPreset> saved, string? lastFormat, ConversionOptions lastOptions, int? lastWorkers, string? lastPreset, IReadOnlyList<Track> tracks)
    {
        // Remembered under a new name: a size left by the taller window this replaced would open with an empty area.
        Owner = owner; Title = "Conversion settings"; Width = 640; Height = 532; MinWidth = 580; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "Conversion");
        this.tracks = tracks;
        presets = saved.Where(p => !string.IsNullOrWhiteSpace(p.Name)).Select(p => new ConversionPreset { Name = p.Name, Format = p.Format, Options = p.Options }).ToList();
        foreach (var text in new[] { presetHint, presetState, help, sourceHint, outcome }) text.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");

        // The preset, with saving and deleting beside it.
        var save = new Button { Content = "Save preset…", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Save these settings under a name" };
        remove.SetResourceReference(StyleProperty, "IconButton"); reset.SetResourceReference(StyleProperty, "GhostButton");
        ToolTipService.SetShowOnDisabled(remove, true); Announce(remove, "Delete preset"); Announce(preset, "Preset"); preset.ToolTip = "Your presets come first, then the built-in ones";
        var presetRow = new DockPanel();
        DockPanel.SetDock(remove, Dock.Right); DockPanel.SetDock(save, Dock.Right); presetRow.Children.Add(remove); presetRow.Children.Add(save);
        var presetBox = new Grid(); presetBox.Children.Add(preset); presetBox.Children.Add(presetHint); presetRow.Children.Add(presetBox);
        TabOrder(presetRow, preset, save, remove);
        AutomationProperties.SetLiveSetting(presetState, AutomationLiveSetting.Polite);
        var stateRow = new StackPanel { Orientation = Orientation.Horizontal, Height = 22, Margin = new Thickness(11, 4, 0, 6) }; stateRow.Children.Add(presetState); stateRow.Children.Add(reset);

        // Format and quality. The two rows under the format hold whatever that format offers.
        format.Fill("Format", ("aac", "AAC", "Small files that play almost anywhere (.m4a)"), ("mp3", "MP3", "Small files that play everywhere (.mp3)"), ("flac", "FLAC", "Lossless and compressed (.flac)"),
            ("alac", "Apple Lossless", "Lossless and compressed, for iTunes and Apple devices (ALAC, .m4a)"), ("wav", "WAV", "Uncompressed (.wav)"), ("aiff", "AIFF", "Uncompressed (.aiff)"));
        Announce(vbrQuality, "Quality"); Announce(compression, "Compression"); Announce(bitrate, "Bitrate"); Announce(depth, "Bit depth");
        depth.ToolTip = "How finely each moment of the sound is stored";
        modeRow = Row(Label("Rate control"), mode); vbrRow = Row(Label("Quality"), Scale(vbrQuality, vbrText, "Smaller file", "Better sound")); bitrateRow = Row(bitrateLabel, bitrate);
        depthRow = Row(Label("Bit depth"), depth);
        var level = new DockPanel(); DockPanel.SetDock(defaultCompression, Dock.Right); level.Children.Add(defaultCompression); level.Children.Add(Scale(compression, compressionText, "Faster", "Smaller file", 110)); compressionRow = Row(Label("Compression"), level);
        TabOrder(level, compression, defaultCompression);
        var sound = new StackPanel { Height = 152 };
        foreach (var row in new[] { Row(Label("Format"), format), modeRow, depthRow, vbrRow, bitrateRow, compressionRow }) sound.Children.Add(row);
        help.Margin = new Thickness(LabelWidth, 0, 0, 0); sound.Children.Add(help);

        // Sample rate and channels, with MP3's own two settings beside them.
        Announce(sampleRate, "Sample rate"); Announce(channels, "Channels"); Announce(lowpass, "Lowpass"); Announce(encoderQuality, "Encoder quality");
        lowpass.ToolTip = "Removes sound above this frequency. Automatic picks one to suit the bitrate."; encoderQuality.ToolTip = "How carefully MP3 is encoded. Better takes longer.";
        channels.ToolTip = "Joint stereo makes better use of the bitrate than simple stereo";
        var output = Columns(new(1, GridUnitType.Star), new(18), new(1.35, GridUnitType.Star));
        var common = new StackPanel(); common.Children.Add(Row(Label("Sample rate"), sampleRate)); common.Children.Add(Row(Label("Channels"), channels, last: true)); output.Children.Add(common);
        var extra = new StackPanel(); extra.Children.Add(Row(Label("Lowpass", 104), lowpass)); extra.Children.Add(Row(Label("Encoder quality", 104), encoderQuality, last: true)); mp3Fields = extra;
        Grid.SetColumn(mp3Fields, 2); output.Children.Add(mp3Fields); Grid.SetColumn(sourceHint, 2); output.Children.Add(sourceHint);

        // The computer, apart from the sound.
        Announce(workers, "Simultaneous conversions"); workers.ToolTip = "How many songs are converted side by side. It changes the speed, not the sound.";
        var speed = new DockPanel { Margin = new Thickness(14, 12, 14, 4) };
        var speedLabel = Label("Simultaneous conversions", double.NaN); speedLabel.Margin = new Thickness(0, 0, 12, 0); speed.Children.Add(speedLabel); speed.Children.Add(workers);
        var speedHint = new TextBlock { Text = "Changes the speed, not the sound.", FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        speedHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); speed.Children.Add(speedHint);

        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 4) };
        foreach (var part in new UIElement[] { presetRow, stateRow, Card(sound), Card(output), speed }) body.Children.Add(part);

        // What will happen, next to the button that does it.
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var convert = new Button { Content = "Convert", MinWidth = 96, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 84, IsCancel = true, Margin = new Thickness(16, 0, 0, 0) };
        var footer = new DockPanel { Margin = new Thickness(20, 12, 20, 16) };
        foreach (var button in new[] { convert, cancel }) { DockPanel.SetDock(button, Dock.Right); button.VerticalAlignment = VerticalAlignment.Center; }
        var result = new StackPanel { MinHeight = 36, VerticalAlignment = VerticalAlignment.Center }; result.Children.Add(summary); result.Children.Add(outcome);
        TabOrder(footer, cancel, convert);
        footer.Children.Add(convert); footer.Children.Add(cancel); footer.Children.Add(result);
        var foot = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footer }; foot.SetResourceReference(Border.BorderBrushProperty, "Divider");
        var root = new DockPanel(); DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }); Content = root;
        // The footer comes first so it keeps its height, but Tab reaches it last.
        KeyboardNavigation.SetTabIndex(foot, 2); KeyboardNavigation.SetTabNavigation(foot, KeyboardNavigationMode.Local);

        encoderQuality.ItemsSource = EncoderQualities;
        lowpass.ItemsSource = Lowpasses.Select(x => new Choice(Kilohertz(x), x)).Prepend(new("Automatic", null)).ToArray();
        workers.ItemsSource = Enumerable.Range(1, Environment.ProcessorCount).Select(x => new Choice(x.ToString(), x)).Prepend(new($"Automatic ({ConversionService.DefaultParallelism})", null)).ToArray();
        Select(workers, lastWorkers);
        compression.Maximum = CompressionLevels.Length - 1;

        void Changed() { if (updating) return; deleted = null; Refresh(); }
        format.Changed += Changed; mode.Changed += Changed;
        foreach (var box in new[] { bitrate, sampleRate, channels, lowpass, encoderQuality, depth }) box.SelectionChanged += (_, _) => Changed();
        vbrQuality.ValueChanged += (_, _) => Changed();
        compression.ValueChanged += (_, _) => { if (updating) return; updating = true; defaultCompression.IsChecked = false; updating = false; Refresh(); };
        defaultCompression.Click += (_, _) => { updating = true; if (defaultCompression.IsChecked == true) compression.Value = 5; updating = false; Refresh(); };
        preset.SelectionChanged += (_, _) => { if (updating || preset.SelectedItem is not ConversionPreset selected) return; deleted = null; Apply(selected.Format, selected.Options); };
        reset.Click += (_, _) => { if (preset.SelectedItem is ConversionPreset selected) { Apply(selected.Format, selected.Options); preset.Focus(); } };
        save.Click += (_, _) => SavePreset();
        remove.Click += (_, _) =>
        {
            if (preset.SelectedItem is not ConversionPreset selected || !presets.Remove(selected)) return;
            deleted = selected.Name; applied = null; ListPresets(); Refresh(); preset.Focus();
        };
        convert.Click += (_, _) => { if (!TryOptions(out var options)) return; Options = options; DialogResult = true; };
        Loaded += (_, _) => preset.Focus();

        ListPresets(); var startFormat = ConversionService.Formats.Contains(lastFormat ?? "") ? lastFormat! : "aac";
        if (StartingPreset(lastPreset, startFormat, lastOptions) is { } start) preset.SelectedItem = start; // Fills in its values.
        else Apply(startFormat, lastOptions);
    }

    /// <summary>The preset last chosen. When its name is unknown (settings from before it was kept, or a preset renamed or removed), one with exactly the last conversion's options, if any.</summary>
    private ConversionPreset? StartingPreset(string? name, string lastFormat, ConversionOptions lastOptions)
    {
        var usable = presets.Concat(BuiltInPresets).Where(p => p.Options != null && ConversionService.Formats.Contains(p.Format)).ToArray();
        return usable.FirstOrDefault(p => name != null && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? usable.FirstOrDefault(p => p.Format == lastFormat && p.Options == lastOptions);
    }

    private void ListPresets()
    {
        updating = true; preset.ItemsSource = presets.Concat(BuiltInPresets).ToArray(); preset.SelectedIndex = -1; updating = false;
    }

    private void SavePreset()
    {
        if (!TryOptions(out var options)) return;
        var own = preset.SelectedItem is ConversionPreset selected && presets.Contains(selected) ? selected.Name : "";
        var name = Dialogs.Text(this, "Save conversion preset", "Name (using a saved preset's name replaces it)", own)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var item = new ConversionPreset { Name = name, Format = Format, Options = options };
        var existing = presets.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) presets[existing] = item; else presets.Add(item);
        ListPresets(); preset.SelectedItem = item;
    }

    /// <summary>Fills every control from a preset or the last conversion.</summary>
    internal void Apply(string selectedFormat, ConversionOptions options)
    {
        updating = true;
        format.Selected = selectedFormat; ListChoices();
        mode.Selected = options.RateMode; ListBitRates();
        Select(bitrate, options.BitRateKbps);
        vbrQuality.Value = selectedFormat == "mp3" ? 9 - Math.Clamp(options.VbrQuality ?? 2, 0, 9) : Math.Clamp(options.VbrQuality ?? 2, 1, 5) - 1;
        Select(encoderQuality, options.EncoderQuality); Select(sampleRate, options.SampleRate); Select(lowpass, options.LowpassHz); Select(depth, options.PcmBits);
        channels.SelectedIndex = options.Channels switch { 1 => 1, 2 => selectedFormat == "mp3" && options.JointStereo == false ? 3 : 2, _ => 0 };
        defaultCompression.IsChecked = options.CompressionLevel == null; compression.Value = Math.Clamp(options.CompressionLevel ?? 5, 0, 8);
        updating = false;
        applied = (Format, Current()); Refresh();
    }

    internal void ChooseFormat(string value) { format.Selected = value; Refresh(); }

    /// <summary>Lists what the format offers. Values it shares with the format before stay chosen; the quality level returns to its usual one, as the scales differ.</summary>
    private void ListChoices()
    {
        var f = Format;
        if (f != shownFormat)
        {
            var mp3 = f == "mp3"; var priorMode = mode.Selected; var priorChannels = channels.SelectedIndex; shownFormat = f;
            mode.Fill("Rate control", (mp3, Lossy) switch
            {
                (true, _) => new[] { ("bitrate", "Constant (CBR)", "The same bitrate throughout"), ("vbr", "Variable (VBR)", "The bitrate follows the music"), ("abr", "Average (ABR)", "Close to a bitrate of your choice on average") },
                (_, true) => new[] { ("bitrate", "Target bitrate", "Aims for a bitrate of your choice"), ("vbr", "Variable bitrate", "The bitrate follows the music") },
                _ => new[] { ("bitrate", "", "") }
            });
            mode.Selected = "bitrate"; mode.Selected = priorMode;
            vbrQuality.Maximum = mp3 ? 9 : 4; vbrQuality.Value = mp3 ? 7 : 1;
            Refill(sampleRate, ConversionService.SampleRates.Where(x => x <= (f switch { "mp3" => 48000, "aac" => 96000, _ => int.MaxValue })).Select(x => new Choice(Kilohertz(x), x)).Prepend(new("Source", null)));
            Refill(depth, (f is "wav" or "aiff" ? new[] { 16, 24, 32 } : new[] { 16, 24 }).Select(x => new Choice($"{x}-bit", x)).Prepend(new(f is "wav" or "aiff" ? "Default (24-bit)" : "Source", null)));
            channels.ItemsSource = mp3 ? new Choice[] { new("Source", null), new("Mono", 1), new("Joint stereo", 2), new("Simple stereo", 2) } : new Choice[] { new("Source", null), new("Mono", 1), new("Stereo", 2) };
            channels.SelectedIndex = Math.Clamp(priorChannels, 0, channels.Items.Count - 1);
        }
        ListBitRates();
    }

    private void ListBitRates()
    {
        var usual = (Format, Mode) switch { ("mp3", "abr") => 192, ("mp3", _) => 320, _ => 256 };
        Refill(bitrate, (Format == "mp3" ? ConversionService.Mp3BitRates : AacBitRates).Select(x => new Choice($"{x} kbps", x)).Prepend(new($"Default ({usual} kbps)", null)));
    }

    /// <summary>Shows what applies to the current choices, and says what they mean.</summary>
    private void Refresh()
    {
        var was = updating; updating = true;
        ListChoices();
        var f = Format; var vbr = Mode == "vbr"; var mp3 = f == "mp3";
        Show(modeRow, Lossy); Show(vbrRow, vbr); Show(bitrateRow, Lossy && !vbr); Show(depthRow, !Lossy); Show(compressionRow, f == "flac"); Show(mp3Fields, mp3); Show(sourceHint, !mp3);
        bitrateLabel.Text = Mode == "abr" ? "Average bitrate" : "Bitrate"; Announce(bitrate, bitrateLabel.Text);
        Say(vbrQuality, vbrText, mp3 ? Mp3VbrLevels[9 - (int)vbrQuality.Value] : AacVbrLevels[(int)vbrQuality.Value]);
        Say(compression, compressionText, CompressionLevels[(int)compression.Value]);
        help.Text = (f, Mode) switch
        {
            ("mp3", "vbr") => "V2 suits most listening. V0 is close to transparent.",
            ("mp3", "abr") => "Stays near this bitrate on average, varying from moment to moment.",
            ("mp3", _) => "Works on the oldest players, but isn't the best use of space.",
            ("aac", "vbr") => "Size depends on the music. Level 2 averages about 165–180 kbps.",
            ("aac", _) => "Higher sounds better and takes more space.",
            ("flac", _) => "Every level sounds the same. Smaller files take longer to make.",
            ("alac", _) => "Sounds the same as the source, in a smaller file than WAV.",
            _ => "Uncompressed, so files are large."
        };
        var chosen = preset.SelectedItem as ConversionPreset; var own = chosen != null && presets.Contains(chosen); var changed = PresetChanged;
        presetHint.Visibility = chosen == null ? Visibility.Visible : Visibility.Collapsed;
        presetState.Text = deleted != null ? $"“{deleted}” was deleted. Its settings are still here." : chosen == null ? "Using your own settings" : changed ? "Changed from this preset" : own ? "Saved preset" : "Built-in preset";
        presetState.SetResourceReference(TextBlock.ForegroundProperty, changed ? "AccentInk" : "TextMuted");
        Show(reset, changed);
        remove.IsEnabled = own; remove.ToolTip = own ? "Delete this preset" : chosen == null ? "Choose a saved preset to delete it" : "Built-in presets can't be deleted";
        Summarize();
        updating = was;
    }

    private void Summarize()
    {
        var options = Current();
        var name = Format switch { "aac" => "AAC", "mp3" => "MP3", "flac" => "FLAC", "alac" => "Apple Lossless", "wav" => "WAV", _ => "AIFF" };
        var stereo = options.Channels switch { 1 => "mono", 2 => "stereo", _ => null }; var rate = options.SampleRate is { } hertz ? Kilohertz(hertz) : null;
        var sound = (rate, stereo) switch { (null, null) => "source sample rate and channels", (null, _) => $"{stereo}, source sample rate", (_, null) => $"{rate}, source channels", _ => $"{rate} {stereo}" };
        summary.Text = $"{tracks.Count:N0} {(tracks.Count == 1 ? "song" : "songs")} to {name}, {sound}";
        outcome.Text = (EstimateBytes(Format, options, tracks) is { } bytes ? $"About {MainWindow.FormatBytes(bytes)} in all. " : "") + "The originals stay in place.";
    }

    /// <summary>The size of the audio to be written, or null where it depends on the music (variable bitrate and compressed lossless) or on something unknown about a song.</summary>
    internal static long? EstimateBytes(string format, ConversionOptions options, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0 || tracks.Any(t => t.DurationMs <= 0)) return null;
        if (format is "aac" or "mp3")
            return options.RateMode == "vbr" ? null : (long)(tracks.Sum(t => (double)t.DurationMs) / 8 * (options.BitRateKbps ?? (format == "aac" ? 256 : options.RateMode == "abr" ? 192 : 320)));
        if (format is not ("wav" or "aiff") || options.Channels is not { } count || options.SampleRate == null && tracks.Any(t => t.SampleRate <= 0)) return null;
        return (long)tracks.Sum(t => t.DurationMs / 1000.0 * (options.SampleRate ?? t.SampleRate) * count * (options.PcmBits ?? 24) / 8);
    }

    private ConversionOptions Current()
    {
        var mp3 = Format == "mp3"; var rateMode = Mode;
        return new ConversionOptions
        {
            RateMode = rateMode, VbrQuality = rateMode == "vbr" ? (mp3 ? 9 - (int)vbrQuality.Value : (int)vbrQuality.Value + 1) : null, BitRateKbps = Lossy && rateMode != "vbr" ? Value(bitrate) : null,
            SampleRate = Value(sampleRate), Channels = Value(channels), JointStereo = mp3 && channels.SelectedIndex == 3 ? false : null,
            EncoderQuality = mp3 ? Value(encoderQuality) : null, LowpassHz = mp3 ? Value(lowpass) : null,
            CompressionLevel = Format == "flac" && defaultCompression.IsChecked != true ? (int)compression.Value : null, PcmBits = Lossy ? null : Value(depth)
        };
    }

    private bool TryOptions(out ConversionOptions result)
    {
        result = Current();
        try { ConversionService.ValidateOptions(Format, result); return true; }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Conversion settings"); return false; }
    }

    private const double LabelWidth = 104;
    private static string Kilohertz(int hertz) => $"{hertz / 1000.0:0.#} kHz";
    private static int? Value(ComboBox box) => (box.SelectedItem as Choice)?.Value;
    /// <summary>Chooses a value, or the first option (the default) when it isn't offered.</summary>
    private static void Select(ComboBox box, int? value) => box.SelectedIndex = Math.Max(0, box.Items.Cast<Choice>().ToList().FindIndex(c => c.Value == value));
    private static void Refill(ComboBox box, IEnumerable<Choice> choices)
    {
        var next = choices.ToArray();
        if (box.ItemsSource is Choice[] now && now.SequenceEqual(next)) return;
        var value = Value(box); box.ItemsSource = next; Select(box, value);
    }
    private static void Announce(DependencyObject control, string name) => AutomationProperties.SetName(control, name);
    /// <summary>Tab follows what is seen; a dock panel's own order starts at its edges.</summary>
    private static void TabOrder(Panel panel, params Control[] controls)
    {
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Local);
        for (var i = 0; i < controls.Length; i++) controls[i].TabIndex = i;
    }
    private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    private static void Say(Slider slider, TextBlock text, string value) { text.Text = value; AutomationProperties.SetItemStatus(slider, value); }
    private static ComboBox Dropdown(double width = double.NaN) => new() { MinWidth = 0, Height = 32, Width = width, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
    private static TextBlock ValueText() => new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 2, 0, 0) };
    private static TextBlock Label(string text, double width = LabelWidth) => new() { Text = text, Width = width, VerticalAlignment = VerticalAlignment.Center };
    private static Slider QualitySlider()
    {
        var slider = new Slider { Minimum = 0, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 1, IsMoveToPointEnabled = true };
        slider.SetResourceReference(FocusVisualStyleProperty, "FocusRing");
        return slider;
    }
    /// <summary>A slider with a word at each end and its current value beside it.</summary>
    private static FrameworkElement Scale(Slider slider, TextBlock value, string low, string high, double valueWidth = 190)
    {
        var grid = Columns(new(1, GridUnitType.Star), new(valueWidth)); grid.VerticalAlignment = VerticalAlignment.Center;
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var ends = new DockPanel { LastChildFill = false };
        foreach (var (text, side) in new[] { (low, Dock.Left), (high, Dock.Right) })
        {
            var end = new TextBlock { Text = text, FontSize = 11 }; end.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); DockPanel.SetDock(end, side); ends.Children.Add(end);
        }
        Grid.SetRow(ends, 1); Grid.SetColumn(value, 1); grid.Children.Add(slider); grid.Children.Add(ends); grid.Children.Add(value);
        return grid;
    }
    private static Grid Columns(params GridLength[] widths)
    {
        var grid = new Grid(); foreach (var width in widths) grid.ColumnDefinitions.Add(new() { Width = width });
        return grid;
    }
    private static FrameworkElement Row(TextBlock label, FrameworkElement value, bool last = false)
    {
        var row = new DockPanel { Height = 36, Margin = new Thickness(0, 0, 0, last ? 0 : 8) }; // Beside a slider the label lines up with the slider, not with the words under it.
        if (value is Panel) { label.VerticalAlignment = VerticalAlignment.Top; label.Margin = new Thickness(0, 2, 0, 0); }
        row.Children.Add(label); row.Children.Add(value);
        return row;
    }
    private static Border Card(UIElement content)
    {
        var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 10), Child = content };
        card.SetResourceReference(Border.BackgroundProperty, "SubtleBackground");
        return card;
    }
}
