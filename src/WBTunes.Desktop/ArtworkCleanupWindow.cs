using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBTunes.Audio;

namespace WBTunes.Desktop;

/// <summary>Artwork Cleanup's results: each album whose cover is larger than needed, what it would shrink to, and which to optimize.</summary>
internal sealed class ArtworkCleanupWindow : Window
{
    readonly Row[] rows;
    readonly TextBlock summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button optimize = new() { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
    readonly CheckBox backup;
    readonly Image preview = new() { Width = 220, Height = 220, Stretch = Stretch.Uniform };
    readonly TextBlock previewCaption = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Width = 220 };
    int previewRequest;

    /// <summary>The covers chosen for optimizing, once the window closes with Optimize.</summary>
    public IReadOnlyList<ArtworkCandidate> Chosen => rows.Where(row => row.IsChecked).Select(row => row.Candidate).ToArray();
    public bool KeepBackup => backup.IsChecked == true;

    sealed class Row(ArtworkCandidate candidate, Action changed) : INotifyPropertyChanged
    {
        bool isChecked = true;
        public ArtworkCandidate Candidate { get; } = candidate;
        public bool IsChecked { get => isChecked; set { if (isChecked == value) return; isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); changed(); } }
        public string Album => Candidate.Album.Length > 0 ? Candidate.Album : "(No album)";
        public string Artist => Candidate.Artist;
        public string Tracks => Candidate.Tracks.Count.ToString("N0");
        public string Cover => Candidate.Width > 0 ? $"{Candidate.Width:N0} × {Candidate.Height:N0} {Candidate.Format}" : Candidate.Format;
        public string Size => MainWindow.FormatBytes(Candidate.Bytes);
        public string NewSize => MainWindow.FormatBytes(Candidate.OptimizedBytes);
        public string Saves => MainWindow.FormatBytes(Candidate.Saving);
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>What a screen reader announces for the row.</summary>
        public override string ToString() => $"{Album}, {Artist}, saves {Saves}";
    }

    public ArtworkCleanupWindow(Window owner, ArtworkScanReport report, ArtworkCleanupRules rules, string backupFolder)
    {
        SetResourceReference(StyleProperty, typeof(Window));
        Owner = owner; Title = "Artwork Cleanup"; Width = 1120; Height = 640; MinWidth = 820; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowPlacement.Remember(this, "ArtworkCleanup");
        rows = report.Candidates.Select(candidate => new Row(candidate, UpdateSummary)).ToArray();
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;

        var problems = report.Missing + report.Unreadable == 0 ? "" : $" {report.Missing:N0} missing and {report.Unreadable:N0} unreadable files were skipped.";
        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = $"Checked {report.Scanned:N0} songs ({report.Reread:N0} read from their files, the rest unchanged since the last check). {report.WithArtwork:N0} have artwork, using {MainWindow.FormatBytes(report.ArtworkBytes)} in all.{problems}\n"
                + $"These covers are over {rules.FlagSide:N0} pixels or {MainWindow.FormatBytes(rules.FlagBytes)}. Optimizing makes each a JPEG of at most {rules.TargetSide:N0} pixels, written into every song of the album; other pictures in the files are kept.",
        };
        DockPanel.SetDock(intro, Dock.Top); panel.Children.Add(intro);

        backup = new CheckBox { IsChecked = true, Margin = new Thickness(0, 10, 0, 0), Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = $"Keep a copy of each original cover in {backupFolder}" } };
        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var all = new Button { Content = "Select all", Padding = new Thickness(10, 4, 10, 4) };
        var none = new Button { Content = "Select none", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Close", Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
        all.Click += (_, _) => { foreach (var row in rows) row.IsChecked = true; };
        none.Click += (_, _) => { foreach (var row in rows) row.IsChecked = false; };
        optimize.Click += (_, _) => DialogResult = true;
        DockPanel.SetDock(all, Dock.Left); DockPanel.SetDock(none, Dock.Left); DockPanel.SetDock(optimize, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(all); buttons.Children.Add(none); buttons.Children.Add(optimize); buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        DockPanel.SetDock(backup, Dock.Bottom); panel.Children.Add(backup);
        DockPanel.SetDock(summary, Dock.Bottom); panel.Children.Add(summary);

        var side = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        side.Children.Add(new Border { Child = preview, Width = 220, Height = 220, CornerRadius = new CornerRadius(6), ClipToBounds = true });
        side.Children.Add(previewCaption); previewCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        DockPanel.SetDock(side, Dock.Right); panel.Children.Add(side);

        var list = new ListView { SelectionMode = SelectionMode.Single, ItemsSource = rows };
        VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        var columns = new GridView();
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(Row.IsChecked)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        check.SetValue(AutomationProperties.NameProperty, "Optimize this cover");
        columns.Columns.Add(new GridViewColumn { Header = "", CellTemplate = new DataTemplate { VisualTree = check }, Width = 34 });
        foreach (var (header, path, width) in new[] { ("Album", nameof(Row.Album), 210.0), ("Album artist", nameof(Row.Artist), 140.0), ("Songs", nameof(Row.Tracks), 50.0), ("Cover", nameof(Row.Cover), 125.0), ("Size", nameof(Row.Size), 70.0), ("Optimized", nameof(Row.NewSize), 75.0), ("Saves", nameof(Row.Saves), 75.0) })
            columns.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(path), Width = width });
        list.View = columns; panel.Children.Add(list);
        list.SelectionChanged += async (_, _) => { if (list.SelectedItem is Row row) await ShowPreviewAsync(row.Candidate); };
        list.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Space && list.SelectedItem is Row row) { row.IsChecked = !row.IsChecked; e.Handled = true; } };
        Loaded += (_, _) => { if (rows.Length > 0) list.SelectedIndex = 0; };
        UpdateSummary();
    }

    void UpdateSummary()
    {
        var chosen = rows.Where(row => row.IsChecked).ToArray();
        var songs = chosen.Sum(row => row.Candidate.Tracks.Count);
        summary.Text = $"{rows.Length:N0} oversized covers across {rows.Sum(row => row.Candidate.Tracks.Count):N0} songs; optimizing all would save about {MainWindow.FormatBytes(rows.Sum(row => row.Candidate.Saving))}. "
            + $"Selected: {chosen.Length:N0} covers in {songs:N0} songs, saving about {MainWindow.FormatBytes(chosen.Sum(row => row.Candidate.Saving))}.";
        optimize.Content = chosen.Length == 1 ? "Optimize 1 cover" : $"Optimize {chosen.Length:N0} covers";
        optimize.IsEnabled = chosen.Length > 0;
    }

    async Task ShowPreviewAsync(ArtworkCandidate candidate)
    {
        var request = ++previewRequest;
        preview.Source = null; previewCaption.Text = $"{candidate.Album}\n{candidate.Artist}";
        var pixels = VisualAlbumsWindow.ArtworkPixelWidth(220, VisualTreeHelper.GetDpi(this).DpiScaleX);
        BitmapSource? image = null;
        try { image = await Task.Run(() => AudioTagWriter.ReadArtwork(candidate.Tracks[0].Location) is { } bytes ? AlbumArtLoader.DecodeImage(bytes, pixels) : null); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* The preview is optional. */ }
        if (request == previewRequest) preview.Source = image;
    }

    /// <summary>
    /// Fits a cover within <paramref name="maxSide"/> pixels and encodes it as a JPEG, for <see cref="ArtworkCleanupService"/>. Runs on worker threads, so everything made is frozen.
    /// Covers that are partly see-through or in CMYK are declined, as a JPEG can't keep them faithfully; an EXIF rotation is applied so the cover still faces up.
    /// </summary>
    internal static byte[]? Encode(byte[] data, int maxSide, int quality)
    {
        // Some covers carry broken EXIF that stops WPF reading them at all; without it, the picture itself reads fine.
        return EncodeOnce(data, maxSide, quality) ?? (ImageHeader.WithoutJpegMetadata(data) is { } stripped ? EncodeOnce(stripped, maxSide, quality) : null);
    }

    static byte[]? EncodeOnce(byte[] data, int maxSide, int quality)
    {
        try
        {
            using var input = new MemoryStream(data);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || frame.Format == PixelFormats.Cmyk32 || HasTransparency(frame)) return null;
            var orientation = Orientation(decoder.Frames[0]);
            if (decoder.Frames[0].ColorContexts is { Count: > 0 } contexts)
            {
                // Bring a cover with its own colour profile (Adobe RGB, say) into sRGB, as the JPEG won't carry the profile.
                try { var converted = new ColorConvertedBitmap(frame, contexts[0], new ColorContext(PixelFormats.Bgra32), PixelFormats.Bgra32); converted.Freeze(); frame = converted; }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            }
            var scale = Math.Min(1.0, (double)maxSide / Math.Max(frame.PixelWidth, frame.PixelHeight));
            if (scale < 1) frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            Transform? turn = orientation switch
            {
                2 => new ScaleTransform(-1, 1), 3 => new RotateTransform(180), 4 => new ScaleTransform(1, -1),
                5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } }, 6 => new RotateTransform(90),
                7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } }, 8 => new RotateTransform(270), _ => null,
            };
            if (turn != null) frame = new TransformedBitmap(frame, turn);
            if (frame.Format != PixelFormats.Bgr24 && frame.Format != PixelFormats.Bgr32 && frame.Format != PixelFormats.Gray8) frame = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
            frame.Freeze();
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException or OverflowException or OutOfMemoryException or System.Runtime.InteropServices.COMException) { return null; }
    }

    static int Orientation(BitmapFrame frame)
    {
        try { return frame.Metadata is BitmapMetadata metadata && metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort value ? value : 1; }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { return 1; }
    }

    static bool HasTransparency(BitmapSource frame)
    {
        var format = frame.Format;
        var alpha = format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64 || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float
            || frame.Palette?.Colors.Any(color => color.A < 255) == true;
        if (!alpha) return false;
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        // Many covers carry an alpha channel that is opaque but for a stray pixel or two; only real see-through areas count.
        var clear = 0;
        for (var i = 3; i < pixels.Length; i += 4) if (pixels[i] != 255) clear++;
        return clear > pixels.Length / 4 / 200;
    }
}
