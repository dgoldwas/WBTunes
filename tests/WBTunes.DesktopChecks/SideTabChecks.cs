using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WBTunes.Audio;
using WBTunes.Desktop;

/// <summary>Preferences keeps its sections in tabs down the left side that stay put while the pages scroll.</summary>
internal static class SideTabChecks
{
    static readonly string[] Sections = ["General", "Appearance", "Playback", "Files", "Sharing", "Advanced"];

    public static void Run(MainWindow window)
    {
        var settings = (MainWindow.Settings)typeof(MainWindow).GetField("settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var type = typeof(MainWindow).Assembly.GetType("WBTunes.Desktop.PreferencesWindow", throwOnError: true)!;
        var preferences = (Window)Activator.CreateInstance(type, window, settings, Array.Empty<AudioOutputDevice>(), App.DataDirectory, new Func<WBTunes.Audio.Dlna.DlnaStatus?>(() => null))!;
        preferences.ShowActivated = false; preferences.Opacity = 0; preferences.ShowInTaskbar = false;
        preferences.Width = preferences.MinWidth; preferences.Height = preferences.MinHeight;
        preferences.Show(); preferences.UpdateLayout();
        try
        {
            var tabs = Program.Descendants(preferences).OfType<TabControl>().Single();
            var items = tabs.Items.OfType<TabItem>().ToArray();
            if (!items.Select(item => item.Header as string).SequenceEqual(Sections)) throw new Exception("Preferences lost, renamed or reordered a section");

            var places = items.Select(item => item.TranslatePoint(new Point(), preferences)).ToArray();
            for (var i = 0; i < items.Length; i++)
            {
                if (places[i].X != places[0].X || i > 0 && places[i].Y < places[i - 1].Y + 32) throw new Exception("The Preferences tabs don't run down the left side");
                if (items[i].ActualHeight != 32 || items[i].ActualWidth != 180) throw new Exception($"A side tab is {items[i].ActualWidth} × {items[i].ActualHeight} instead of 180 × 32");
                if (items[i].Tag is not string { Length: 1 }) throw new Exception($"The {items[i].Header} tab has no icon");
                if (i > 0 && (items[i - 1].PredictFocus(FocusNavigationDirection.Down) != items[i] || items[i].PredictFocus(FocusNavigationDirection.Up) != items[i - 1]))
                    throw new Exception("Up and Down don't move between the Preferences tabs");
            }

            var peer = UIElementAutomationPeer.CreatePeerForElement(tabs);
            if (peer.GetAutomationControlType() != AutomationControlType.Tab || peer.GetChildren().Count(child => child.GetAutomationControlType() == AutomationControlType.TabItem) != Sections.Length)
                throw new Exception("Screen readers don't get a list of the Preferences tabs");
            var buttons = Program.Descendants(preferences).OfType<Button>().Where(button => button.IsCancel || button.IsDefault).ToArray();
            if (!buttons.Select(button => button.Content as string).SequenceEqual(["Cancel", "OK"]) || !buttons[0].IsCancel || !buttons[1].IsDefault)
                throw new Exception("Preferences doesn't end with Cancel, then OK");
            var footer = buttons[1].TranslatePoint(new Point(), preferences);

            foreach (var item in items)
            {
                tabs.SelectedItem = item; preferences.UpdateLayout();
                var selected = ((ISelectionProvider)peer.GetPattern(PatternInterface.Selection)).GetSelection();
                var tabPeer = peer.GetChildren().Single(child => child.GetName() == (string)item.Header && child.GetAutomationControlType() == AutomationControlType.TabItem);
                if (selected.Length != 1 || !((ISelectionItemProvider)tabPeer.GetPattern(PatternInterface.SelectionItem)).IsSelected) throw new Exception($"Screen readers don't hear that {item.Header} is selected");
                var page = (ScrollViewer)tabs.SelectedContent;
                if (page.ExtentWidth > page.ViewportWidth + .5) throw new Exception($"{item.Header} is cut off at the smallest window size");
                if (page.FontWeight != FontWeights.Normal) throw new Exception("The selected tab's bold text spreads to its page");
                var heading = Program.Descendants(page).OfType<TextBlock>().First();
                var firstLabel = Program.Descendants(items[0]).OfType<TextBlock>().Single(text => text.Text == Sections[0]);
                var offset = Middle(heading, preferences) - Middle(firstLabel, preferences);
                if (Math.Abs(offset) > .75) throw new Exception($"{item.Header} starts {offset:0.##} px away from the line of the first tab");
                var marker = Program.Descendants(item).OfType<Border>().Single(border => border.Name == "ActiveMarker");
                if (!marker.IsVisible || marker.Background != Application.Current.FindResource("SelectionMark")) throw new Exception("The selected tab's bar doesn't match the main sidebar's");
                page.ScrollToEnd(); preferences.UpdateLayout();
                if (page.ExtentHeight > page.ViewportHeight && page.VerticalOffset <= 0) throw new Exception($"{item.Header} doesn't scroll");
                if (items.Where((other, i) => other.TranslatePoint(new Point(), preferences) != places[i]).Any() || buttons[1].TranslatePoint(new Point(), preferences) != footer)
                    throw new Exception("The Preferences tabs or footer moved with the page");
            }
            if (((Border)window.FindName("ContentCard")).CornerRadius != new CornerRadius(12) || ((Border)window.FindName("Capsule")).CornerRadius != new CornerRadius(12))
                throw new Exception("The content card and player bar should share the 12 px panel radius");
        }
        finally { preferences.Close(); }
        Console.WriteLine("PASS Preferences has its six sections in side tabs that stay put and read as tabs");
        CheckKeyboard(type, window, settings);
    }

    static double Middle(FrameworkElement element, Window window) => element.TranslatePoint(new Point(0, element.ActualHeight / 2), window).Y;

    /// <summary>Types into the open dialog through WPF's own input pipeline, so it doesn't matter which program is in front.</summary>
    static void CheckKeyboard(Type type, MainWindow window, MainWindow.Settings settings)
    {
        foreach (var (closeKey, accepted) in new[] { (Key.Escape, false), (Key.Enter, true) })
        {
            var preferences = (Window)Activator.CreateInstance(type, window, settings, Array.Empty<AudioOutputDevice>(), App.DataDirectory, new Func<WBTunes.Audio.Dlna.DlnaStatus?>(() => null))!;
            preferences.ShowActivated = false; preferences.Opacity = 0; preferences.ShowInTaskbar = false;
            Exception? problem = null;
            preferences.ContentRendered += (_, _) =>
            {
                try
                {
                    var tabs = Program.Descendants(preferences).OfType<TabControl>().Single();
                    void Press(Key key)
                    {
                        var source = PresentationSource.FromVisual(preferences)!;
                        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
                    }
                    ((TabItem)tabs.SelectedItem).Focus();
                    if (Keyboard.FocusedElement != tabs.SelectedItem) throw new Exception("The selected Preferences tab doesn't take the keyboard");
                    foreach (var (key, expected) in new[] { (Key.Down, 1), (Key.Down, 2), (Key.Up, 1), (Key.Up, 0), (Key.Up, 5), (Key.Down, 0), (Key.Down, 1) })
                    {
                        Press(key);
                        if (tabs.SelectedIndex != expected || Keyboard.FocusedElement != tabs.SelectedItem) throw new Exception($"{key} went to Preferences tab {tabs.SelectedIndex} instead of {expected}");
                    }
                    if (((TabItem)tabs.SelectedItem).FocusVisualStyle != Application.Current.FindResource("FocusRing")) throw new Exception("The Preferences tabs have no focus ring");
                    Press(Key.Tab);
                    if (Keyboard.FocusedElement is TabItem or null) throw new Exception("Tab doesn't move from the Preferences tabs into the page");
                    ((TabItem)tabs.SelectedItem).Focus();
                    Press(closeKey);
                }
                catch (Exception ex) { problem = ex; }
                if (preferences.IsVisible) { problem ??= new Exception($"{closeKey} didn't close Preferences"); preferences.Close(); }
            };
            var result = preferences.ShowDialog();
            if (problem != null) throw problem;
            if (result != accepted) throw new Exception($"{closeKey} closed Preferences with {result} instead of {accepted}");
        }
        Console.WriteLine("PASS Up and Down move between the Preferences tabs, Tab enters the page, Esc cancels and Enter accepts");
    }
}
