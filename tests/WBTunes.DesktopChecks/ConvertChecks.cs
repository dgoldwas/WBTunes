using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WBTunes.Audio;
using WBTunes.Core;
using WBTunes.Desktop;

/// <summary>File → Convert…, and the preset Conversion settings opens with.</summary>
internal static class ConvertChecks
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly ConversionOptions MineOptions = new() { RateMode = "vbr", VbrQuality = 3, SampleRate = 44100, Channels = 2 };
    static ConversionPreset Mine => new() { Name = "Mine", Format = "aac", Options = MineOptions };

    static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    static Button ButtonIn(Window window, string text) => Program.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, text));
    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    public static async Task RunAsync(MainWindow window)
    {
        CheckStartingPreset(window);
        CheckOldSettings();
        await CheckMenuAndMemory(window);
    }

    static void CheckStartingPreset(MainWindow owner)
    {
        void Opens(string what, ConversionPreset[] saved, string? format, ConversionOptions last, string? name, string? expectedPreset, string expectedFormat, ConversionOptions expected)
        {
            var dialog = new ConversionSettingsWindow(owner, saved, format, last, null, name) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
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
                Field<ComboBox>(dialog, "format").SelectedItem = "flac";
            });
            Expect(settings.ConversionPresets is [{ Name: "Mine", Format: "aac" } kept] && kept.Options == MineOptions, "Changing values by hand changed the saved preset");
            await Convert(menu, dialog => { Expect(dialog is { SelectedPreset: "Mine", Format: "aac" }, "Values changed by hand came back in place of the preset's"); Press(ButtonIn(dialog, "Delete")); });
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
