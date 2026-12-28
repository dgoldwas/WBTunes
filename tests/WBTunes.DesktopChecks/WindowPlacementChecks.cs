using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using WBTunes.Audio;
using WBTunes.Desktop;

/// <summary>Every window that can be resized reopens where it was left, on a monitor that is still there.</summary>
internal static class WindowPlacementChecks
{
    // Three monitors: the main one, one to its left at 150%, and one above it. The main one has a taskbar.
    static readonly ScreenArea MainScreen = Screen(0, 0, 1920, 1080, 96, taskbar: 40), LeftScreen = Screen(-2880, 0, 0, 1620, 144), UpperScreen = Screen(0, -1200, 1920, 0, 96);
    static readonly ScreenArea[] AllScreens = [MainScreen, LeftScreen, UpperScreen];
    static ScreenArea Screen(int left, int top, int right, int bottom, int dpi, int taskbar = 0) => new(new(left, top, right, bottom), new(left, top, right, bottom - taskbar), dpi);
    static SavedWindowPlacement Saved(int left, int top, int right, int bottom, int dpi = 0) => new() { Left = left, Top = top, Right = right, Bottom = bottom, Dpi = dpi };

    static readonly List<Window> open = [];

    public static async Task RunAsync(MainWindow window)
    {
        CheckFit();
        CheckDamagedSettings();
        var (load, save) = (WindowPlacement.Load, WindowPlacement.Save);
        try { await CheckWindows(); }
        finally { foreach (var left in open) left.Close(); WindowPlacement.Load = load; WindowPlacement.Save = save; }
        await CheckPreferences(window);
    }

    static void CheckFit()
    {
        void Expect(string what, SavedWindowPlacement? saved, ScreenArea[] screens, PixelRect? expected, double minWidth = 0, double minHeight = 0, int border = 0)
        {
            var actual = WindowPlacement.Fit(saved, screens, minWidth, minHeight, border);
            if (actual != expected) throw new Exception($"{what}: a window reopened at {actual} instead of {expected}");
        }
        Expect("Same place", Saved(100, 100, 1100, 800, 96), AllScreens, new(100, 100, 1100, 800));
        Expect("Monitor to the left", Saved(-2000, 200, -500, 1200, 144), AllScreens, new(-2000, 200, -500, 1200));
        Expect("Monitor above", Saved(200, -1100, 1200, -300, 96), AllScreens, new(200, -1100, 1200, -300));
        Expect("Across two monitors", Saved(-600, 100, 800, 900, 96), AllScreens, new(-600, 100, 800, 900));
        Expect("Snapped, with its invisible borders", Saved(-8, 0, 968, 1048, 96), [MainScreen], new(-8, 0, 968, 1048), border: 8);
        Expect("Left monitor gone", Saved(-2000, 200, -500, 1200, 144), [MainScreen], new(0, 200, 1000, 867));
        Expect("Upper monitor gone", Saved(200, -1100, 1200, -300, 96), [MainScreen], new(200, 0, 1200, 800));
        Expect("Main monitor gone", Saved(300, 300, 1300, 900, 96), [LeftScreen], new(-1500, 300, 0, 1200));
        Expect("Off the right edge", Saved(1800, 900, 2800, 1700, 96), [MainScreen], new(920, 240, 1920, 1040));
        Expect("Title bar above the screen", Saved(200, -300, 1200, 500, 96), [MainScreen], new(200, 0, 1200, 800));
        Expect("Under the taskbar", Saved(200, 300, 1200, 1080, 96), [MainScreen], new(200, 260, 1200, 1040));
        Expect("Larger than the screen", Saved(-100, -100, 5000, 4000, 96), [MainScreen], new(0, 0, 1920, 1040));
        Expect("Scale raised to 150%", Saved(-2000, 100, -1200, 700, 96), AllScreens, new(-2000, 100, -800, 1000));
        Expect("Saved before the scale was kept", Saved(-2000, 100, -1200, 700), AllScreens, new(-2000, 100, -1200, 700));
        Expect("Smaller than its minimum", Saved(100, 100, 300, 300, 96), [MainScreen], new(100, 100, 860, 620), 760, 520);
        Expect("Nothing saved", null, AllScreens, null);
        Expect("No size", Saved(100, 100, 100, 100), AllScreens, null);
        Expect("Backwards", Saved(900, 900, 100, 100), AllScreens, null);
        Expect("Absurd numbers", Saved(int.MinValue, 0, int.MaxValue, 900), AllScreens, null);
        Console.WriteLine("PASS Windows return to their monitor, or fit a visible one when it is gone, off screen, too small or at another scale");
    }

    static void CheckDamagedSettings()
    {
        var damaged = JsonSerializer.Deserialize<MainWindow.Settings>("""
            { "LibraryName": "Kept", "WindowPlacement": { "Left": "abc", "Top": 1, "Right": 900, "Bottom": 900 }, "SongInfoPlacement": [1, 2],
              "WindowPlacements": { "Preferences": { "Left": 1e99, "Top": 0, "Right": 1, "Bottom": 1 }, "Help": 7, "ActiveShares": { "Left": -900, "Top": 5, "Right": 100, "Bottom": 700, "Maximized": true, "Dpi": 144 } }, "ScrollRows": 5 }
            """)!;
        if (damaged.LibraryName != "Kept" || damaged.ScrollRows != 5 || damaged.WindowPlacement != null || damaged.SongInfoPlacement != null || damaged.WindowPlacements.Count != 1)
            throw new Exception("A damaged window placement affected other settings");
        if (JsonSerializer.Deserialize<MainWindow.Settings>("""{ "LibraryName": "Kept", "WindowPlacements": "none" }""")! is not { LibraryName: "Kept", WindowPlacements.Count: 0 }) throw new Exception("Damaged window placements affected other settings");
        var again = JsonSerializer.Deserialize<MainWindow.Settings>(JsonSerializer.Serialize(damaged))!;
        if (again.WindowPlacements["ActiveShares"] != new SavedWindowPlacement { Left = -900, Top = 5, Right = 100, Bottom = 700, Maximized = true, Dpi = 144 }) throw new Exception("A window placement changed when it was saved and read back");
        // As written by earlier versions.
        var old = JsonSerializer.Deserialize<MainWindow.Settings>("""{ "WindowPlacement": { "Left": 696, "Top": 46, "Right": 1735, "Bottom": 900, "Maximized": true } }""")!;
        if (old.WindowPlacement != new SavedWindowPlacement { Left = 696, Top = 46, Right = 1735, Bottom = 900, Maximized = true }) throw new Exception("A window placement from an earlier version was lost");
        Console.WriteLine("PASS Damaged window placements are ignored without losing other settings, and earlier ones still load");
    }

    static async Task CheckWindows()
    {
        var store = new Dictionary<string, SavedWindowPlacement>(); var saves = 0;
        WindowPlacement.Load = store.GetValueOrDefault; WindowPlacement.Save = (name, placement) => { store[name] = placement; saves++; };
        async Task<Window> Open(bool activate = false)
        {
            var opened = new Window { Width = 500, Height = 400, Opacity = 0, ShowInTaskbar = false, ShowActivated = activate, WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = new TextBlock { Text = "Check" } };
            open.Add(opened);
            WindowPlacement.Remember(opened, "Check");
            var rendered = new TaskCompletionSource(); opened.ContentRendered += (_, _) => rendered.TrySetResult();
            opened.Show(); await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10)); await Task.Delay(50);
            return opened;
        }
        static SavedWindowPlacement At(Window window) => WindowPlacement.Read(window) ?? throw new Exception("An open window has no placement");
        static bool SamePlace(SavedWindowPlacement a, SavedWindowPlacement b) => a with { Maximized = false } == b with { Maximized = false };

        var first = await Open(); var centered = At(first);
        first.Close();
        if (saves != 0) throw new Exception("A window that was only opened and closed saved its place");
        store["Check"] = Saved(500, 500, 400, 400); // Damaged: opens as if nothing were saved.
        var second = await Open();
        if (!SamePlace(At(second), centered)) throw new Exception("A window with a damaged place didn't open centered at its usual size");
        second.Left = 60; second.Top = 70; second.Width = 640; second.Height = 480;
        for (var i = 0; i < 40 && saves == 0; i++) await Task.Delay(100);
        var left = At(second);
        if (saves != 1 || store["Check"] != left) throw new Exception("Moving a window didn't save its place before it closed");
        second.WindowState = WindowState.Minimized; await Task.Delay(100); second.Close();
        if (store["Check"] != left) throw new Exception("Closing a minimized window didn't keep the place it had before");
        var third = await Open();
        if (At(third) != left || third.WindowState != WindowState.Normal) throw new Exception($"A window reopened at {At(third)} instead of {left}");
        third.WindowState = WindowState.Maximized; await Task.Delay(100); third.Close();
        if (!store["Check"].Maximized || !SamePlace(store["Check"], left)) throw new Exception($"A maximized window saved {store["Check"]} instead of {left}");
        var fourth = await Open(activate: true);
        if (fourth.WindowState != WindowState.Maximized) throw new Exception("A maximized window didn't reopen maximized");
        fourth.WindowState = WindowState.Normal; await Task.Delay(100);
        if (At(fourth) != left) throw new Exception($"A window reopened maximized went back to {At(fourth)} instead of {left}");
        fourth.Close();
        // Left on a monitor that is gone: it opens in view, and keeps its saved place until it is moved.
        var away = Saved(-60000, -60000, -59400, -59500, left.Dpi); store["Check"] = away; saves = 0;
        var fifth = await Open(); var shown = At(fifth); fifth.Close();
        if (!WindowPlacement.Screens().Any(screen => new PixelRect(shown.Left, shown.Top, shown.Right, shown.Bottom).Overlap(screen.Work) > 0) || shown.Right - shown.Left != 600) throw new Exception("A window left on a missing monitor opened out of view");
        if (saves != 0) throw new Exception("Opening a window without its monitor replaced its saved place");
        Console.WriteLine("PASS Windows reopen at their place, size and maximized state, and save them after a move and on closing");
    }

    static async Task CheckPreferences(MainWindow window)
    {
        var settings = (MainWindow.Settings)typeof(MainWindow).GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        settings.WindowPlacements.Remove("Preferences");
        async Task<SavedWindowPlacement> Visit(bool move)
        {
            var preferences = new PreferencesWindow(window, settings, Array.Empty<AudioOutputDevice>(), App.DataDirectory, () => null) { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
            var rendered = new TaskCompletionSource(); preferences.ContentRendered += (_, _) => rendered.TrySetResult();
            preferences.Show(); await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10)); await Task.Delay(50);
            if (move) { preferences.Left = 40; preferences.Top = 30; preferences.Width = 800; preferences.Height = 540; }
            var place = WindowPlacement.Read(preferences)!;
            preferences.Close();
            return place;
        }
        var left = await Visit(move: true);
        if (settings.WindowPlacements.GetValueOrDefault("Preferences") != left) throw new Exception("Preferences closed without OK didn't remember its place");
        using var file = JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(App.DataDirectory, "settings.json")));
        if (file.RootElement.GetProperty("WindowPlacements").GetProperty("Preferences").GetProperty("Left").GetInt32() != left.Left) throw new Exception("The place of Preferences wasn't written to the settings file");
        if (await Visit(move: false) != left) throw new Exception("Preferences didn't reopen where it was left");
        Console.WriteLine("PASS Preferences reopens where it was left, even after Cancel");
    }
}
