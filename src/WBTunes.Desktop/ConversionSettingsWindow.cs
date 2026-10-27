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
    private readonly List<ConversionPreset> presets;
    private readonly ComboBox preset = new() { MinWidth = 240 };
    private readonly ComboBox format = new() { MinWidth = 180 };
    private readonly ComboBox mode = new() { MinWidth = 180 };
    private readonly ComboBox vbrQuality = new() { MinWidth = 180 };
    private readonly ComboBox bitrate = new() { MinWidth = 180 };
    private readonly ComboBox sampleRate = new() { MinWidth = 180 };
    private readonly ComboBox channels = new() { MinWidth = 180 };
    private readonly ComboBox depth = new() { MinWidth = 180 };
    private readonly TextBlock rateLabel = new() { Text = "Bit rate" };
    private readonly TextBlock qualityLabel = new() { Text = "VBR quality" };
    private readonly TextBlock depthLabel = new() { Text = "Bit depth" };
    private readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private bool updating;
    public string Format => (string)format.SelectedItem;
    public ConversionOptions Options { get; private set; } = new();
    public IReadOnlyList<ConversionPreset> Presets => presets;

    public ConversionSettingsWindow(Window owner, IEnumerable<ConversionPreset> saved, string? lastFormat, ConversionOptions lastOptions)
    {
        Owner = owner; Title = "Conversion settings"; Width = 600; Height = 560; MinWidth = 520; MinHeight = 490; WindowStartupLocation = WindowStartupLocation.CenterOwner;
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
        AddField(body, new TextBlock { Text = "Format" }, format); AddField(body, new TextBlock { Text = "Rate control" }, mode); AddField(body, qualityLabel, vbrQuality);
        AddField(body, rateLabel, bitrate); AddField(body, new TextBlock { Text = "Sample rate" }, sampleRate); AddField(body, new TextBlock { Text = "Channels" }, channels); AddField(body, depthLabel, depth); body.Children.Add(note);
        format.ItemsSource = ConversionService.Formats; mode.ItemsSource = new[] { "Target bitrate", "Variable bitrate (quality based)" };
        vbrQuality.ItemsSource = new[] { "1 · Higher quality / larger files", "2 · High quality", "3 · Balanced", "4 · Smaller files", "5 · Smallest files" };
        channels.ItemsSource = new[] { "Source", "Mono", "Stereo" };
        format.SelectionChanged += (_, _) => { if (!updating) RefreshFields(); }; mode.SelectionChanged += (_, _) => { if (!updating) RefreshFields(); };
        preset.SelectionChanged += (_, _) => { if (!updating && preset.SelectedItem is ConversionPreset selected) Apply(selected.Format, selected.Options); };
        save.Click += (_, _) => { if (!TryOptions(out var options)) return; var name = Dialogs.Text(this, "Save conversion preset", "Preset name"); if (string.IsNullOrWhiteSpace(name)) return; var existing = presets.FindIndex(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)); var item = new ConversionPreset { Name = name.Trim(), Format = Format, Options = options }; if (existing >= 0) presets[existing] = item; else presets.Add(item); RefreshPresets(); preset.SelectedItem = item; };
        remove.Click += (_, _) => { if (preset.SelectedItem is ConversionPreset selected && presets.Contains(selected)) { presets.Remove(selected); RefreshPresets(); } };
        convert.Click += (_, _) => { if (!TryOptions(out var options)) return; Options = options; DialogResult = true; };
        RefreshPresets(); Apply(ConversionService.Formats.Contains(lastFormat ?? "") ? lastFormat! : "aac", lastOptions);
    }
    private static void AddField(Panel parent, TextBlock label, Control value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; parent.Children.Add(row);
        label.Width = 160; label.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(label); row.Children.Add(value);
    }
    private void RefreshPresets()
    {
        updating = true;
        var builtIn = new ConversionPreset { Name = "AAC / M4A · VBR quality 2 · 44.1 kHz", Format = "aac", Options = new ConversionOptions { RateMode = "vbr", VbrQuality = 2, SampleRate = 44100, Channels = 2 } };
        preset.ItemsSource = new[] { builtIn }.Concat(presets).ToArray(); preset.SelectedIndex = -1; updating = false;
    }
    private void Apply(string selectedFormat, ConversionOptions options)
    {
        updating = true; format.SelectedItem = selectedFormat; mode.SelectedIndex = options.RateMode == "vbr" ? 1 : 0;
        RefreshFields();
        bitrate.SelectedItem = options.BitRateKbps?.ToString() ?? "Default";
        vbrQuality.SelectedIndex = Math.Clamp((options.VbrQuality ?? 2) - 1, 0, 4);
        sampleRate.SelectedItem = options.SampleRate?.ToString() ?? "Source";
        channels.SelectedItem = options.Channels switch { 1 => "Mono", 2 => "Stereo", _ => "Source" };
        depth.SelectedItem = options.PcmBits?.ToString() ?? "Default / source";
        updating = false;
    }
    private void RefreshFields()
    {
        var wasUpdating = updating; updating = true;
        var f = format.SelectedItem as string ?? "aac"; var lossy = f is "aac" or "mp3";
        var priorRate = bitrate.SelectedItem as string; var priorSample = sampleRate.SelectedItem as string; var priorDepth = depth.SelectedItem as string;
        mode.IsEnabled = f == "aac"; if (f != "aac") mode.SelectedIndex = 0; else if (mode.SelectedIndex < 0) mode.SelectedIndex = 0;
        var vbr = f == "aac" && mode.SelectedIndex == 1;
        bitrate.ItemsSource = new[] { "Default" }.Concat((f == "mp3" ? ConversionService.Mp3BitRates : new[] { 64, 96, 128, 160, 192, 224, 256, 320, 384, 512 }).Select(x => x.ToString())).ToArray();
        bitrate.SelectedItem = bitrate.Items.Contains(priorRate) ? priorRate : "Default"; bitrate.IsEnabled = lossy && !vbr; rateLabel.IsEnabled = bitrate.IsEnabled;
        vbrQuality.IsEnabled = vbr; qualityLabel.IsEnabled = vbr;
        sampleRate.ItemsSource = new[] { "Source" }.Concat(ConversionService.SampleRates.Where(x => f != "mp3" || x <= 48000).Where(x => f != "aac" || x <= 96000).Select(x => x.ToString())).ToArray();
        sampleRate.SelectedItem = sampleRate.Items.Contains(priorSample) ? priorSample : "Source";
        depth.ItemsSource = new[] { "Default / source", "16", "24" }.Concat(f is "wav" or "aiff" ? new[] { "32" } : Array.Empty<string>()).ToArray();
        depth.SelectedItem = depth.Items.Contains(priorDepth) ? priorDepth : "Default / source"; depth.IsEnabled = !lossy; depthLabel.IsEnabled = !lossy;
        if (channels.SelectedIndex < 0) channels.SelectedIndex = 0;
        note.Text = vbr ? "AAC quality-based VBR lets bitrate rise or fall with the audio. It does not guarantee a 192 kbps average or cap; complex audio may average above 192 kbps. AAC bit depth is handled by the codec; choose the output sample rate below." : lossy ? "Choose a target bitrate, sample rate and channel count. AAC bit depth is handled by the codec." : "Lossless format: choose output sample rate, channels and bit depth. Source keeps the original value.";
        updating = wasUpdating;
    }
    private bool TryOptions(out ConversionOptions result)
    {
        static int? Number(object? value) => int.TryParse(value as string, out var n) ? n : null;
        result = new ConversionOptions { RateMode = mode.SelectedIndex == 1 && Format == "aac" ? "vbr" : "bitrate", VbrQuality = mode.SelectedIndex == 1 && Format == "aac" ? vbrQuality.SelectedIndex + 1 : null, BitRateKbps = bitrate.IsEnabled ? Number(bitrate.SelectedItem) : null,
            SampleRate = Number(sampleRate.SelectedItem), Channels = channels.SelectedIndex switch { 1 => 1, 2 => 2, _ => null }, PcmBits = depth.IsEnabled ? Number(depth.SelectedItem) : null };
        try { ConversionService.ValidateOptions(Format, result); return true; }
        catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, "Conversion settings"); return false; }
    }
}
