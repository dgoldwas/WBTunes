using System.Windows;
using System.Windows.Controls;
using WBTunes.Audio;

namespace WBTunes.Desktop;

public sealed class ConversionPreset
{
    public string Name { get; set; } = "";
    public string Format { get; set; } = "aac";
    public ConversionOptions Options { get; set; } = new();
    public override string ToString() => Name;
}

internal sealed class ConversionSettingsWindow : Window
{
    private static readonly string[] AacVbrLevels = { "1 · Smallest files", "2 · Smaller files", "3 · Balanced", "4 · High quality", "5 · Highest quality / largest files" };
    // LAME's own VBR ladder, labelled with the typical average bitrates EZ CD Audio Converter shows for each level.
    private static readonly string[] Mp3VbrLevels = { "V0 · Extreme (250–275 kbps)", "V1 · Hi-fi (210–235 kbps)", "V2 · CD+ (180–200 kbps)", "V3 · CD (160–180 kbps)", "V4 · CD− (140–160 kbps)",
        "V5 · Portable (120–140 kbps)", "V6 · Radio (100–120 kbps)", "V7 · Small file (90–110 kbps)", "V8 · Smaller file (80–100 kbps)", "V9 · Smallest file (60–80 kbps)" };
    private static readonly (string Label, int? Value)[] Mp3Qualities = { ("Default (3)", null), ("Highest (0) · slowest", 0), ("High (2)", 2), ("Normal (5)", 5), ("Fast (7)", 7), ("Very fast (9)", 9) };
    private static readonly int[] Lowpasses = { 15000, 16000, 17000, 18000, 19000, 19500, 20000, 20500 };
    private static readonly string[] Compressions = { "Default (5)", "0 · Fastest", "1", "2", "3", "4", "5", "6", "7", "8 · Smallest" };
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
    private readonly ComboBox preset = new() { MinWidth = 280 };
    private readonly ComboBox format = new() { MinWidth = 200 };
    private readonly ComboBox mode = new() { MinWidth = 200 };
    private readonly ComboBox vbrQuality = new() { MinWidth = 200 };
    private readonly ComboBox bitrate = new() { MinWidth = 200 };
    private readonly ComboBox encoderQuality = new() { MinWidth = 200 };
    private readonly ComboBox sampleRate = new() { MinWidth = 200 };
    private readonly ComboBox channels = new() { MinWidth = 200 };
    private readonly ComboBox lowpass = new() { MinWidth = 200 };
    private readonly ComboBox compression = new() { MinWidth = 200 };
    private readonly ComboBox depth = new() { MinWidth = 200 };
    private readonly ComboBox workers = new() { MinWidth = 200 };
    private readonly TextBlock rateLabel = new() { Text = "Bit rate" };
    private readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private FrameworkElement modeRow = null!, vbrRow = null!, encoderQualityRow = null!, lowpassRow = null!, compressionRow = null!, depthRow = null!;
    private string[] modeCodes = { "bitrate" };
    private bool updating;
    public string Format => (string)format.SelectedItem;
    public ConversionOptions Options { get; private set; } = new();
    public IReadOnlyList<ConversionPreset> Presets => presets;
    /// <summary>The name of the preset last picked or saved here; null when none was, or it was deleted.</summary>
    public string? SelectedPreset => (preset.SelectedItem as ConversionPreset)?.Name;
    /// <summary>Null runs one conversion per physical core.</summary>
    public int? Workers => workers.SelectedIndex > 0 ? workers.SelectedIndex : null;
    private string SelectedMode => mode.SelectedIndex >= 0 && mode.SelectedIndex < modeCodes.Length ? modeCodes[mode.SelectedIndex] : "bitrate";

    public ConversionSettingsWindow(Window owner, IEnumerable<ConversionPreset> saved, string? lastFormat, ConversionOptions lastOptions, int? lastWorkers, string? lastPreset)
    {
        Owner = owner; Title = "Conversion settings"; Width = 620; Height = 680; MinWidth = 540; MinHeight = 520; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "ConversionSettings");
        presets = saved.Where(p => !string.IsNullOrWhiteSpace(p.Name)).Select(p => new ConversionPreset { Name = p.Name, Format = p.Format, Options = p.Options }).ToList();
        var panel = new DockPanel { Margin = new Thickness(18) }; Content = panel;
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) }; DockPanel.SetDock(bottom, Dock.Bottom); panel.Children.Add(bottom);
        bottom.Children.Add(new Button { Content = "Cancel", Width = 90, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var convert = new Button { Content = "Continue…", Width = 110, IsDefault = true }; bottom.Children.Add(convert);
        var body = new StackPanel(); panel.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(new TextBlock { Text = "Create converted copies. Your original files stay in place.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var presetRow = new StackPanel { Orientation = Orientation.Horizontal }; body.Children.Add(presetRow); presetRow.Children.Add(preset);
        var save = new Button { Content = "Save preset…", Margin = new Thickness(6, 0, 0, 0) }; presetRow.Children.Add(save);
        var remove = new Button { Content = "Delete", Margin = new Thickness(6, 0, 0, 0) }; presetRow.Children.Add(remove);
        AddField(body, "Format", format); modeRow = AddField(body, "Rate control", mode); vbrRow = AddField(body, "VBR quality", vbrQuality);
        AddField(body, rateLabel, bitrate); encoderQualityRow = AddField(body, "Encoder quality", encoderQuality); AddField(body, "Sample rate", sampleRate); AddField(body, "Channels", channels);
        lowpassRow = AddField(body, "Lowpass", lowpass); compressionRow = AddField(body, "Compression level", compression); depthRow = AddField(body, "Bit depth", depth); body.Children.Add(note);
        AddField(body, "Simultaneous conversions", workers).Margin = new Thickness(0, 18, 0, 0);
        format.ItemsSource = ConversionService.Formats;
        encoderQuality.ItemsSource = Mp3Qualities.Select(q => q.Label).ToArray();
        lowpass.ItemsSource = new[] { "Automatic" }.Concat(Lowpasses.Select(x => x.ToString())).ToArray();
        compression.ItemsSource = Compressions;
        workers.ItemsSource = new[] { $"Automatic ({ConversionService.DefaultParallelism})" }.Concat(Enumerable.Range(1, Environment.ProcessorCount).Select(x => x.ToString())).ToArray();
        workers.SelectedIndex = lastWorkers is { } n && n >= 1 && n <= Environment.ProcessorCount ? n : 0;
        format.SelectionChanged += (_, _) => { if (!updating) RefreshFields(); }; mode.SelectionChanged += (_, _) => { if (!updating) RefreshFields(); };
        preset.SelectionChanged += (_, _) => { if (!updating && preset.SelectedItem is ConversionPreset selected) Apply(selected.Format, selected.Options); };
        save.Click += (_, _) => { if (!TryOptions(out var options)) return; var name = Dialogs.Text(this, "Save conversion preset", "Preset name"); if (string.IsNullOrWhiteSpace(name)) return; var existing = presets.FindIndex(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)); var item = new ConversionPreset { Name = name.Trim(), Format = Format, Options = options }; if (existing >= 0) presets[existing] = item; else presets.Add(item); RefreshPresets(); preset.SelectedItem = item; };
        remove.Click += (_, _) => { if (preset.SelectedItem is ConversionPreset selected && presets.Contains(selected)) { presets.Remove(selected); RefreshPresets(); } };
        convert.Click += (_, _) => { if (!TryOptions(out var options)) return; Options = options; DialogResult = true; };
        RefreshPresets(); var startFormat = ConversionService.Formats.Contains(lastFormat ?? "") ? lastFormat! : "aac";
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
    private static FrameworkElement AddField(Panel parent, string label, Control value) => AddField(parent, new TextBlock { Text = label }, value);
    private static FrameworkElement AddField(Panel parent, TextBlock label, Control value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; parent.Children.Add(row);
        label.Width = 170; label.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(label); row.Children.Add(value);
        return row;
    }
    private static void Show(FrameworkElement row, bool visible) => row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    private void RefreshPresets()
    {
        updating = true;
        preset.ItemsSource = BuiltInPresets.Concat(presets).ToArray(); preset.SelectedIndex = -1; updating = false;
    }
    private void Apply(string selectedFormat, ConversionOptions options)
    {
        updating = true; format.SelectedItem = selectedFormat;
        RefreshFields();
        mode.SelectedIndex = Math.Max(0, Array.IndexOf(modeCodes, options.RateMode));
        RefreshFields();
        bitrate.SelectedItem = options.BitRateKbps?.ToString() ?? "Default";
        vbrQuality.SelectedIndex = selectedFormat == "mp3" ? Math.Clamp(options.VbrQuality ?? 2, 0, 9) : Math.Clamp((options.VbrQuality ?? 2) - 1, 0, 4);
        encoderQuality.SelectedIndex = Math.Max(0, Array.FindIndex(Mp3Qualities, q => q.Value == options.EncoderQuality));
        sampleRate.SelectedItem = options.SampleRate?.ToString() ?? "Source";
        channels.SelectedIndex = options.Channels switch { 1 => 1, 2 => selectedFormat == "mp3" && options.JointStereo == false ? 3 : 2, _ => 0 };
        lowpass.SelectedItem = options.LowpassHz?.ToString() ?? "Automatic";
        compression.SelectedIndex = options.CompressionLevel is { } level ? Math.Clamp(level + 1, 1, 9) : 0;
        depth.SelectedItem = options.PcmBits?.ToString() ?? "Default / source";
        RefreshFields();
        updating = false;
    }
    private void RefreshFields()
    {
        var wasUpdating = updating; updating = true;
        var f = format.SelectedItem as string ?? "aac"; var lossy = f is "aac" or "mp3";
        var priorRate = bitrate.SelectedItem as string; var priorSample = sampleRate.SelectedItem as string; var priorDepth = depth.SelectedItem as string;
        var priorMode = SelectedMode; var priorChannels = channels.SelectedIndex;
        modeCodes = f switch { "mp3" => new[] { "bitrate", "vbr", "abr" }, "aac" => new[] { "bitrate", "vbr" }, _ => new[] { "bitrate" } };
        if (!Equals(mode.Tag, f))
        {
            mode.Tag = f;
            mode.ItemsSource = f == "mp3" ? new[] { "Constant bitrate (CBR)", "Variable bitrate (VBR)", "Average bitrate (ABR)" } : new[] { "Target bitrate", "Variable bitrate (quality based)" }.Take(modeCodes.Length).ToArray();
            mode.SelectedIndex = Math.Max(0, Array.IndexOf(modeCodes, priorMode));
            vbrQuality.ItemsSource = f == "mp3" ? Mp3VbrLevels : AacVbrLevels; vbrQuality.SelectedIndex = f == "mp3" ? 2 : 1;
            channels.ItemsSource = f == "mp3" ? new[] { "Source", "Mono", "Joint stereo", "Simple stereo" } : new[] { "Source", "Mono", "Stereo" };
            channels.SelectedIndex = Math.Clamp(priorChannels, 0, channels.Items.Count - 1);
        }
        var rateMode = SelectedMode; var vbr = rateMode == "vbr";
        Show(modeRow, lossy); Show(vbrRow, vbr);
        bitrate.ItemsSource = new[] { "Default" }.Concat((f == "mp3" ? ConversionService.Mp3BitRates : new[] { 64, 96, 128, 160, 192, 224, 256, 320, 384, 512 }).Select(x => x.ToString())).ToArray();
        bitrate.SelectedItem = bitrate.Items.Contains(priorRate) ? priorRate : "Default"; bitrate.IsEnabled = lossy && !vbr; rateLabel.IsEnabled = bitrate.IsEnabled;
        rateLabel.Text = rateMode == "abr" ? "Average bit rate" : "Bit rate";
        Show(encoderQualityRow, f == "mp3"); Show(lowpassRow, f == "mp3"); Show(compressionRow, f == "flac"); Show(depthRow, !lossy);
        sampleRate.ItemsSource = new[] { "Source" }.Concat(ConversionService.SampleRates.Where(x => f != "mp3" || x <= 48000).Where(x => f != "aac" || x <= 96000).Select(x => x.ToString())).ToArray();
        sampleRate.SelectedItem = sampleRate.Items.Contains(priorSample) ? priorSample : "Source";
        depth.ItemsSource = new[] { "Default / source", "16", "24" }.Concat(f is "wav" or "aiff" ? new[] { "32" } : Array.Empty<string>()).ToArray();
        depth.SelectedItem = depth.Items.Contains(priorDepth) ? priorDepth : "Default / source";
        if (channels.SelectedIndex < 0) channels.SelectedIndex = 0;
        if (encoderQuality.SelectedIndex < 0) encoderQuality.SelectedIndex = 0;
        if (lowpass.SelectedIndex < 0) lowpass.SelectedIndex = 0;
        if (compression.SelectedIndex < 0) compression.SelectedIndex = 0;
        note.Text = f switch
        {
            "mp3" => (rateMode switch
            {
                "vbr" => "LAME VBR keeps quality steady and lets the bitrate follow the music. V0 is close to transparent; V2 suits most listening.",
                "abr" => "Average bitrate aims for the chosen rate across the song while still varying from frame to frame.",
                _ => "Constant bitrate uses the same rate for every frame; most compatible with older players."
            }) + " Encoder quality trades speed for accuracy; joint stereo is usually more efficient than simple stereo.",
            "aac" => vbr ? "AAC quality-based VBR lets bitrate rise or fall with the audio, so the average depends on the music. Quality 1 makes the smallest files and 5 the largest; 2 averages roughly 165–180 kbps on typical music. AAC bit depth is handled by the codec; choose the output sample rate below." : "Choose a target bitrate, sample rate and channel count. AAC bit depth is handled by the codec.",
            "flac" => "Lossless format. Higher compression levels make smaller files and take longer to encode; every level decodes to the same audio.",
            _ => "Lossless format: choose output sample rate, channels and bit depth. Source keeps the original value."
        };
        updating = wasUpdating;
    }
    private bool TryOptions(out ConversionOptions result)
    {
        static int? Number(object? value) => int.TryParse(value as string, out var n) ? n : null;
        var f = Format; var rateMode = SelectedMode; var mp3 = f == "mp3";
        result = new ConversionOptions
        {
            RateMode = rateMode, VbrQuality = rateMode == "vbr" ? (mp3 ? vbrQuality.SelectedIndex : vbrQuality.SelectedIndex + 1) : null, BitRateKbps = bitrate.IsEnabled ? Number(bitrate.SelectedItem) : null,
            SampleRate = Number(sampleRate.SelectedItem), Channels = channels.SelectedIndex switch { 1 => 1, 2 or 3 => 2, _ => null }, JointStereo = mp3 && channels.SelectedIndex == 3 ? false : null,
            EncoderQuality = mp3 ? Mp3Qualities[Math.Max(0, encoderQuality.SelectedIndex)].Value : null, LowpassHz = mp3 ? Number(lowpass.SelectedItem) : null,
            CompressionLevel = f == "flac" && compression.SelectedIndex > 0 ? compression.SelectedIndex - 1 : null, PcmBits = depthRow.Visibility == Visibility.Visible ? Number(depth.SelectedItem) : null
        };
        try { ConversionService.ValidateOptions(f, result); return true; }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Conversion settings"); return false; }
    }
}
