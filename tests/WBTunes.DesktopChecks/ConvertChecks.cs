using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;

/// <summary>File → Convert…, and the Conversion settings window it opens.</summary>
internal static class ConvertChecks
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly ConversionOptions MineOptions = new() { RateMode = "vbr", VbrQuality = 3, SampleRate = 44100, Channels = 2 };
    static ConversionPreset Mine => new() { Name = "Mine", Format = "aac", Options = MineOptions };

    static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    public static async Task RunAsync(MainWindow window)
    {
        CheckStartingPreset(window);
        CheckOldSettings();
        CheckEveryOptionSurvives(window);
        CheckWindow(window);
        await CheckMenuAndMemory(window);
    }

    static void CheckStartingPreset(MainWindow owner)
    {
        void Opens(string what, ConversionPreset[] saved, string? format, ConversionOptions last, string? name, string? expectedPreset, string expectedFormat, ConversionOptions expected)
        {
            var dialog = new ConversionSettingsWindow(owner, saved, format, last, null, name, []) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            dialog.Show(); dialog.UpdateLayout();
            try
            {
                object?[] options = { null };
                Expect((bool)typeof(ConversionSettingsWindow).GetMethod("TryOptions", Hidden)!.Invoke(dialog, options)!, $"{what}: the settings aren't valid");
                Expect(dialog.SelectedPreset == expectedPreset && dialog.Format == expectedFormat && expected.Equals(options[0]), $"{what}: opened with {dialog.SelectedPreset ?? "no preset"}, {dialog.Format}, {options[0]}");
            }
            finally { dialog.Close(); }
        }
        var flac = new ConversionOptions { CompressionLevel = 7 };
        Opens("Last chosen preset", [Mine], "flac", flac, "Mine", "Mine", "aac", MineOptions);
        Opens("Last chosen preset in other letter case", [Mine], "flac", flac, "MINE", "Mine", "aac", MineOptions);
        Opens("Built-in preset", [Mine], "flac", flac, "Apple Lossless · source quality", "Apple Lossless · source quality", "alac", new());
        Opens("Deleted preset", [], "flac", flac, "Mine", null, "flac", flac);
        Opens("Renamed preset", [new() { Name = "Renamed", Format = "aac", Options = MineOptions }], "aac", MineOptions, "Mine", "Renamed", "aac", MineOptions);
        Opens("Settings from before the preset was kept", [Mine], "aac", MineOptions, null, "Mine", "aac", MineOptions);
        Opens("Nothing chosen yet", [Mine], null, new(), null, null, "aac", new());
        Opens("Damaged preset", [new() { Name = "Mine", Format = "nonsense" }], "flac", flac, "Mine", null, "flac", flac);
        Console.WriteLine("PASS Conversion settings opens with the preset last chosen, and falls back cleanly when it is gone");
    }

    static void CheckOldSettings()
    {
        var old = JsonSerializer.Deserialize<MainWindow.Settings>("""{ "LibraryName": "Kept", "LastConversionFormat": "mp3", "ConversionPresets": [ { "Name": "Mine", "Format": "aac", "Options": { "RateMode": "vbr", "VbrQuality": 3 } } ] }""")!;
        Expect(old is { LibraryName: "Kept", LastConversionFormat: "mp3", LastConversionPreset: null, ConversionPresets.Count: 1 }, "Settings from before the preset was kept no longer load");
        Console.WriteLine("PASS Settings saved before the last preset was kept still load");
    }

    static ConversionOptions Read(ConversionSettingsWindow dialog)
    {
        object?[] options = { null };
        Expect((bool)typeof(ConversionSettingsWindow).GetMethod("TryOptions", Hidden)!.Invoke(dialog, options)!, "The settings aren't valid");
        return (ConversionOptions)options[0]!;
    }

    static ConversionSettingsWindow Open(MainWindow owner, IReadOnlyList<Track> tracks)
    {
        var dialog = new ConversionSettingsWindow(owner, [Mine], null, new(), null, "Mine", tracks) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
        dialog.Show(); dialog.UpdateLayout();
        return dialog;
    }

    /// <summary>Whatever the window offers reaches the converter as it was saved.</summary>
    static void CheckEveryOptionSurvives(MainWindow owner)
    {
        var dialog = Open(owner, []);
        try
        {
            var checkedCount = 0;
            void Same(string format, ConversionOptions options)
            {
                dialog.Apply(format, options); checkedCount++;
                Expect(dialog.Format == format && Read(dialog) == options, $"{format} {options} became {dialog.Format} {Read(dialog)}");
                Expect(!dialog.PresetChanged, $"{format} {options} counts as changed when nothing was");
            }
            int?[] With(params int[] values) => [null, .. values];
            foreach (var rate in With(64, 96, 128, 160, 192, 224, 256, 320, 384, 512)) Same("aac", new() { BitRateKbps = rate });
            foreach (var quality in Enumerable.Range(1, 5)) Same("aac", new() { RateMode = "vbr", VbrQuality = quality });
            foreach (var mode in new[] { "bitrate", "abr" }) foreach (var rate in With([.. ConversionService.Mp3BitRates])) Same("mp3", new() { RateMode = mode, BitRateKbps = rate });
            foreach (var quality in Enumerable.Range(0, 10)) Same("mp3", new() { RateMode = "vbr", VbrQuality = quality });
            foreach (var quality in With(0, 2, 5, 7, 9)) foreach (var cutoff in With(15000, 16000, 17000, 18000, 19000, 19500, 20000, 20500)) Same("mp3", new() { EncoderQuality = quality, LowpassHz = cutoff });
            Same("mp3", new() { Channels = 2, JointStereo = false });
            foreach (var level in With(0, 1, 2, 3, 4, 5, 6, 7, 8)) Same("flac", new() { CompressionLevel = level });
            foreach (var format in ConversionService.Formats)
            {
                foreach (var rate in With([.. ConversionService.SampleRates.Where(r => format switch { "mp3" => r <= 48000, "aac" => r <= 96000, _ => true })])) Same(format, new() { SampleRate = rate });
                foreach (var channels in With(1, 2)) Same(format, new() { Channels = channels });
                if (format is not ("mp3" or "aac")) foreach (var bits in format is "wav" or "aiff" ? With(16, 24, 32) : With(16, 24)) Same(format, new() { PcmBits = bits });
            }
            Console.WriteLine($"PASS Conversion settings keeps every choice it offers exactly ({checkedCount} checked)");
        }
        finally { dialog.Close(); }
    }

    static void CheckWindow(MainWindow owner)
    {
        static Track Song(long ms) => new() { Title = "Song", DurationMs = ms, SampleRate = 48000 };
        var dialog = Open(owner, [Song(60000), Song(120000)]);
        try
        {
            Expect(dialog.Summary == "2 songs to AAC, 44.1 kHz stereo" && dialog.Outcome == "The originals stay in place.", $"The summary is wrong: {dialog.Summary} / {dialog.Outcome}");
            var scroll = Program.Descendants(dialog).OfType<ScrollViewer>().First();
            dialog.Width = 640; dialog.Height = 532;
            foreach (var format in ConversionService.Formats)
            {
                dialog.ChooseFormat(format); dialog.UpdateLayout();
                var spare = scroll.ActualHeight - ((FrameworkElement)scroll.Content).DesiredSize.Height;
                Expect(scroll.ScrollableHeight == 0 && spare < 16, $"{format} doesn't fit the window ({scroll.ScrollableHeight:0} hidden, {spare:0} spare)");
            }
            var reset = Field<Button>(dialog, "reset"); Expect(reset.IsVisible && dialog.PresetChanged, "A changed preset can't be reset");
            Press(reset);
            Expect(!dialog.PresetChanged && !reset.IsVisible && dialog.Format == "aac" && Read(dialog) == MineOptions, "Reset didn't bring back the preset");
            var presets = Field<ComboBox>(dialog, "preset"); var remove = Field<Button>(dialog, "remove");
            Expect(remove.IsEnabled, "A saved preset can't be deleted");
            presets.SelectedItem = presets.Items.Cast<ConversionPreset>().First(p => p.Name != "Mine");
            Expect(!remove.IsEnabled, "A built-in preset can be deleted");

            var format1 = Field<SegmentPicker>(dialog, "format"); format1.Selected = "aac";
            foreach (var (key, expected) in new[] { (Key.Right, "mp3"), (Key.End, "aiff"), (Key.Right, "aiff"), (Key.Left, "wav"), (Key.Home, "aac") })
            {
                format1.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Expect(dialog.Format == expected, $"{key} chose {dialog.Format} instead of {expected}");
            }
            Expect(Program.Descendants(format1).OfType<RadioButton>().Count(b => b.IsTabStop) == 1, "Tab doesn't stop once on the format");

            // Only what can be worked out gets a size.
            long? Size(string format, ConversionOptions options, params Track[] songs) => ConversionSettingsWindow.EstimateBytes(format, options, songs);
            Expect(Size("mp3", new() { BitRateKbps = 320 }, Song(60000), Song(120000)) == 7_200_000 && Size("aac", new(), Song(1000)) == 32_000, "The estimated size of a fixed bitrate is wrong");
            Expect(Size("wav", new() { Channels = 2, PcmBits = 16, SampleRate = 44100 }, Song(1000)) == 176_400 && Size("aiff", new() { Channels = 1 }, Song(1000)) == 144_000, "The estimated size of uncompressed audio is wrong");
            Expect(Size("aac", MineOptions, Song(1000)) == null && Size("flac", new(), Song(1000)) == null && Size("wav", new(), Song(1000)) == null && Size("mp3", new(), Song(0)) == null, "A size is given where it can't be known");
            Console.WriteLine("PASS Conversion settings fits every format, marks and resets changes, sums up the result and works from the keyboard");
        }
        finally { dialog.Close(); }
    }

    static async Task CheckMenuAndMemory(MainWindow window)
    {
        var settings = Field<MainWindow.Settings>(window, "settings"); var store = Field<LibraryStore>(window, "store");
        var grid = (DataGrid)window.FindName("TracksGrid"); var menu = (MenuItem)window.FindName("ConvertMenu"); var file = (MenuItem)menu.Parent;
        var visual = settings.VisualLibraryView; var remembered = (settings.ConversionPresets, settings.LastConversionPreset);
        void Show(bool albums) => typeof(MainWindow).GetMethod("SetLibraryView", Hidden)!.Invoke(window, [albums, false]);
        async Task Refresh() { await (Task)typeof(MainWindow).GetMethod("RefreshAsync", Hidden)!.Invoke(window, null)!; await Task.Delay(100); }
        bool Enabled() { file.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, file)); return menu.IsEnabled; }
        var added = Enumerable.Range(1, 2).Select(i => store.AddTrack(new Track { Title = $"Convert {i}", Artist = "Convert artist", Album = "Convert album", TrackNumber = i, Location = Path.Combine(App.DataDirectory, $"convert-{i}.wav") })).ToArray();
        // Runs the command, acting on the dialog it opens. The dialog is modal, so the action is queued first.
        async Task Convert(MenuItem item, Action<ConversionSettingsWindow> act)
        {
            Exception? failure = null; var opened = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (window.OwnedWindows.OfType<ConversionSettingsWindow>().FirstOrDefault(d => d.IsLoaded) is not { } dialog) return;
                timer.Stop(); opened = true;
                try { act(dialog); } catch (Exception ex) { failure = ex; }
                if (dialog.IsVisible) dialog.Close();
            };
            timer.Start();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            for (var i = 0; i < 100 && !opened; i++) await Task.Delay(50);
            await Task.Delay(50);
            timer.Stop();
            if (failure != null) throw failure;
            Expect(opened, "Convert… didn't open Conversion settings");
        }
        static ComboBox Presets(ConversionSettingsWindow dialog) => Field<ComboBox>(dialog, "preset");
        static void Pick(ConversionSettingsWindow dialog, string name) => Presets(dialog).SelectedItem = Presets(dialog).Items.Cast<ConversionPreset>().Single(p => p.Name == name);
        string? OnDisk() => JsonSerializer.Deserialize<MainWindow.Settings>(File.ReadAllText(Path.Combine(App.DataDirectory, "settings.json")))!.LastConversionPreset;
        try
        {
            Show(false); await Refresh();
            grid.UnselectAll();
            Expect(!Enabled() && Equals(menu.ToolTip, "Select the songs to convert first.") && ToolTipService.GetShowOnDisabled(menu), "File → Convert… isn't grayed out, with a reason, while nothing is selected");
            grid.SelectedItems.Add(grid.Items.Cast<MainWindow.TrackRow>().First(r => added.Contains(r.Track.Id)));
            Expect(Enabled(), "File → Convert… is grayed out while a song is selected");
            var context = grid.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Convert…"));
            Expect(Equals(menu.Header, context.Header), "File → Convert… and the right-click item have different names");

            settings.ConversionPresets = [Mine]; settings.LastConversionPreset = null;
            await Convert(menu, dialog => { Pick(dialog, "Mine"); dialog.Close(); });
            Expect(settings.LastConversionPreset == "Mine" && OnDisk() == "Mine", "A preset picked before Cancel wasn't remembered");
            await Convert(context, dialog =>
            {
                Expect(dialog.SelectedPreset == "Mine", "The right-click item didn't open with the preset chosen from the menu");
                dialog.ChooseFormat("flac"); Expect(dialog.PresetChanged, "A changed preset isn't marked as changed");
            });
            Expect(settings.ConversionPresets is [{ Name: "Mine", Format: "aac" } kept] && kept.Options == MineOptions, "Changing values by hand changed the saved preset");
            await Convert(menu, dialog => { Expect(dialog is { SelectedPreset: "Mine", Format: "aac" }, "Values changed by hand came back in place of the preset's"); Press(Field<Button>(dialog, "remove")); });
            Expect(settings.ConversionPresets.Count == 0 && settings.LastConversionPreset == null && OnDisk() == null, "A deleted preset is still remembered");

            // A selection left in the hidden song list must not be converted from the album gallery.
            Show(true); await Refresh();
            Expect(!Enabled(), "File → Convert… takes songs selected in the hidden song list");
            var albums = Field<VisualAlbumsWindow>(window, "visualLibrary"); var chosen = Field<HashSet<LibraryStore.VisualAlbum>>(albums, "selectedAlbums");
            var album = store.QueryVisualAlbums(new TrackQuery(), 0, 500, true).First(a => a.Album == "Convert album");
            chosen.Add(album);
            Expect(Enabled(), "File → Convert… is grayed out while an album is selected");
            chosen.Clear();
            Console.WriteLine("PASS File → Convert… follows the selection and shares the right-click command and its remembered preset");
        }
        finally
        {
            (settings.ConversionPresets, settings.LastConversionPreset) = remembered;
            grid.UnselectAll();
            store.RemoveTracks(added);
            Show(visual); await Refresh();
        }
    }
}
