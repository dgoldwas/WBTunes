using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WBTunes.Desktop;

/// <summary>The two-row top bar: icon, wordmark, open view and gear beside the window buttons, with the menus below.</summary>
internal static class TopBarChecks
{
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    const int WmNcHitTest = 0x84, HtClient = 1, HtCaption = 2, HtMaxButton = 9, HtTop = 12;

    /// <summary>No menu name loses part of its last letter when its width is rounded to whole pixels, at any display scale.</summary>
    static void CheckMenuNames(MainWindow window)
    {
        var real = ((Menu)window.FindName("MainMenu")).Items.OfType<MenuItem>().Select(item => (string)item.Header).ToArray();
        // Whether a name's width rounds up or down depends on the name, so many are tried besides the real ones.
        var names = real.Concat(Enumerable.Range(1, 40).Select(n => new string('i', n) + "e")).ToArray();
        var theme = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.ThemePalette", throwOnError: true)!.GetMethod("Apply", [typeof(bool), typeof(string), typeof(bool)])!;
        var cut = new List<string>(); var seen = 0;
        try
        {
            foreach (var dark in new[] { true, false })
            {
                theme.Invoke(null, [dark, "Butter", true]);
                foreach (var scale in new[] { 1, 1.25, 1.5, 2 })
                {
                    // The same menus outside the window, because a window has only the scale of its monitor.
                    var bar = new Menu(); var host = new Border { Child = bar, UseLayoutRounding = true, SnapsToDevicePixels = true };
                    TextOptions.SetTextFormattingMode(host, TextFormattingMode.Display); host.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
                    foreach (var name in names)
                    {
                        var item = new MenuItem { Header = name, Style = (Style)window.FindResource("MenuBarItem") };
                        item.Items.Add(new MenuItem()); bar.Items.Add(item);
                    }
                    VisualTreeHelper.SetRootDpi(host, new DpiScale(scale, scale));
                    // One long row, so that no menu wraps.
                    host.Measure(new Size(20000, 40)); host.Arrange(new Rect(0, 0, 20000, 40)); host.UpdateLayout();
                    foreach (var item in bar.Items.OfType<MenuItem>()) CutIn(item, $"{scale:P0} {(dark ? "dark" : "light")}");
                }
            }
        }
        finally { theme.Invoke(null, [false, "Butter", true]); }
        foreach (var part in new[] { "TitleBar", "MainMenu" }) CutIn((FrameworkElement)window.FindName(part), "in the window");
        if (seen < names.Length * 8) throw new Exception($"Only {seen} menu names were drawn");
        if (cut.Count > 0) throw new Exception($"{cut.Count} names in the top bar are cut: {string.Join("; ", cut.Take(12))}");
        Console.WriteLine($"PASS No menu name in the top bar loses part of its last letter at 100, 125, 150 or 200%, dark or light ({seen} checked)");

        void CutIn(FrameworkElement part, string where)
        {
            foreach (var text in Program.Descendants(part).OfType<FrameworkElement>().Where(t => t.ActualWidth > 0 && t is AccessText or TextBlock { TextTrimming: TextTrimming.None }))
            {
                if (text is AccessText) seen++;
                for (FrameworkElement? around = text; around != null && around != part; around = VisualTreeHelper.GetParent(around) as FrameworkElement)
                    if (System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(around) is { } clip && clip.Bounds.Right < text.TranslatePoint(new Point(text.ActualWidth, 0), around).X - .01)
                        cut.Add($"{where}: \"{(text as AccessText ?? VisualTreeHelper.GetParent(text) as AccessText)?.Text ?? (text as TextBlock)?.Text}\" by {around.GetType().Name} at {clip.Bounds.Right:0.00} of {text.ActualWidth:0.00}");
            }
        }
    }

    public static async Task RunAsync(MainWindow window)
    {
        T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        var root = Find<Grid>("RootGrid"); var bar = Find<Grid>("TitleBar"); var menu = Find<Menu>("MainMenu");
        var wordmark = Find<Border>("Wordmark"); var view = Find<TextBlock>("OpenViewText"); var gear = Find<Button>("PreferencesButton"); var buttons = Find<StackPanel>("CaptionButtons");
        Rect Place(FrameworkElement element) => new(element.TranslatePoint(new Point(), root), element.RenderSize);
        async Task Settle() { window.UpdateLayout(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); window.UpdateLayout(); }
        int Hit(Rect place, double x = .5)
        {
            var point = root.PointToScreen(new Point(place.Left + place.Width * x, place.Top + place.Height / 2));
            return SendMessage(new WindowInteropHelper(window).Handle, WmNcHitTest, IntPtr.Zero, new IntPtr(((int)point.Y << 16) | ((int)point.X & 0xFFFF))).ToInt32();
        }

        CheckMenuNames(window);
        // Sizes allow for rounding to whole pixels at display scales such as 125%.
        var (width, height) = (window.Width, window.Height);
        foreach (var smallest in new[] { false, true })
        {
            if (smallest) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            await Settle();
            if (Math.Abs(root.RowDefinitions[0].ActualHeight - 40) > .6 || Math.Abs(root.RowDefinitions[1].ActualHeight - 32) > .6) throw new Exception("The top bar's rows aren't 40 and 32 px high");
            var order = new[] { Place(bar.Children.OfType<Image>().Single()), Place(wordmark), Place(view), Place(gear), Place(buttons) };
            for (var i = 1; i < order.Length; i++) if (order[i].Left < order[i - 1].Right - .01) throw new Exception("Two parts of the top bar overlap");
            if (Math.Abs(gear.ActualWidth - 36) > .6 || Math.Abs(gear.ActualHeight - 32) > .6 || Math.Abs(buttons.ActualWidth - 138) > 1.6 || Math.Abs(Place(buttons).Right - root.ActualWidth) > .6)
                throw new Exception($"The gear ({Place(gear)}) or window buttons ({Place(buttons)}) have the wrong size or place in {root.ActualWidth}");
            var menus = menu.Items.OfType<MenuItem>().Select(Place).ToArray();
            if (menus.Length != 8 || menus.Any(item => item.Top < 40 || item.Bottom > 72 || Math.Abs(item.Height - 26) > .6 || item.Right > root.ActualWidth)) throw new Exception($"The menus don't fit in the top bar's second row: {string.Join(" ", menus)}");
            if (Hit(Place(wordmark)) != HtCaption || Hit(Place(view), .9) != HtCaption) throw new Exception("The top bar's first row doesn't drag the window");
            if (Hit(Place(gear)) != HtClient || Hit(menus[0]) != HtClient) throw new Exception("The gear or menus can't be clicked");
            if (Hit(Place(Find<Button>("MaximizeButton"))) != HtMaxButton) throw new Exception("Windows doesn't get told about the maximize button, so it can't offer Snap layouts");
        }
        view.Text = "— " + new string('W', 300); window.UpdateLayout();
        if (Place(view).Right > Place(gear).Left) throw new Exception("A long name runs under the gear");
        window.Width = width; window.Height = height;
        await Settle();
        CheckDragArea("normal");
        window.WindowState = WindowState.Maximized; await Settle();
        try { CheckDragArea("maximized"); }
        finally { window.WindowState = WindowState.Normal; await Settle(); }

        // Asks the window about every row of pixels: the first row drags it all the way down, and nothing in the menus' row does.
        void CheckDragArea(string state)
        {
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleY;
            var menus = menu.Items.OfType<MenuItem>().Select(Place).ToArray();
            var columns = new[] { ("the wordmark", Place(wordmark).Left + 10), ("the space before the gear", Place(gear).Left - 20), ("the File menu", menus[0].Left + 12), ("the gap between menus", menus[0].Right + 1), ("the space after the menus", menus[^1].Right + 40) };
            var problems = new List<string>();
            foreach (var (name, x) in columns)
            {
                for (var row = 0; row < Math.Floor(72 * scale); row++)
                {
                    var y = row / scale; // Whole pixels, because PointToScreen rounds.
                    var hit = Hit(new Rect(x, y, 0, 0));
                    var expected = state == "normal" && y < 6 ? HtTop : y < 40 ? HtCaption : HtClient;
                    if (hit != expected) problems.Add($"{name} at {y:0.#}: {hit} instead of {expected}");
                }
            }
            if (problems.Count > 0) throw new Exception($"The {state} window drags or resizes from the wrong place ({problems.Count} spots): {string.Join("; ", problems.Take(12))}");
        }

        var title = Find<TextBlock>("ViewTitle"); var original = title.Text;
        title.Text = "Another view"; await Settle();
        var section = ((Panel)((ListBoxItem)Find<ListBox>("LibraryNavigation").SelectedItem).Content).Children.OfType<TextBlock>().Last().Text;
        if (view.Text != "— " + section) throw new Exception($"The top bar says \"{view.Text}\" while {section} is open");
        title.Text = original; await Settle();

        if (gear.ToolTip as string != "Preferences (Ctrl+,)" || AutomationProperties.GetName(gear) != "Preferences") throw new Exception("The gear has no tooltip or screen reader name");
        var ring = Application.Current.FindResource("FocusRing");
        var topMenus = menu.Items.OfType<MenuItem>().ToArray();
        if (!gear.Focusable || gear.FocusVisualStyle != ring || topMenus.Any(item => item.FocusVisualStyle != ring)) throw new Exception("The gear or a menu doesn't show the standard focus ring");
        if (!topMenus.Single(item => Equals(item.Header, "_Edit")).Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Preferences…") && item.InputGestureText == "Ctrl+,")) throw new Exception("Preferences left the Edit menu");
        var words = ((TextBlock)wordmark.Child).Inlines.OfType<Run>().ToArray();
        if (string.Concat(words.Select(word => word.Text)) != "WBTunes") throw new Exception("The wordmark doesn't read WBTunes");
        static double Luminance(Color color)
        {
            static double Channel(byte value) { var c = value / 255d; return c <= .03928 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
            return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        }
        var palette = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.ThemePalette", throwOnError: true)!;
        var apply = palette.GetMethod("Apply", [typeof(bool), typeof(string), typeof(bool)])!;
        // The chip is the same see-through dark one as in the other apps, so it is lighter on a light window. 3:1 is the least for bold graphic text.
        var chip = ((SolidColorBrush)wordmark.Background).Color;
        foreach (var dark in new[] { true, false })
        {
            foreach (var tint in ((System.Collections.IEnumerable)(palette.GetField("Tints")?.GetValue(null) ?? palette.GetProperty("Tints")!.GetValue(null)!)).Cast<object>().Select(tint => (string)tint.GetType().GetProperty("Name")!.GetValue(tint)!))
            {
                apply.Invoke(null, [dark, tint, true]); window.UpdateLayout();
                var behind = ((SolidColorBrush)Application.Current.FindResource("WindowBackground")).Color;
                byte Mix(byte over, byte under) => (byte)(over * chip.A / 255d + under * (1 - chip.A / 255d));
                var surface = Luminance(Color.FromRgb(Mix(chip.R, behind.R), Mix(chip.G, behind.G), Mix(chip.B, behind.B)));
                foreach (var word in words)
                    if ((Luminance(((SolidColorBrush)word.Foreground).Color) + .05) / (surface + .05) < 3) throw new Exception($"\"{word.Text}\" is hard to read with the {tint} accent in the {(dark ? "dark" : "light")} theme");
            }
        }
        apply.Invoke(null, [false, "Butter", true]);
        Console.WriteLine("PASS The top bar's two rows fit at the normal and smallest size, drag, take clicks, name the open view and stay readable");
    }
}
