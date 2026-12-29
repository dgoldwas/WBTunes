using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using WBTunes.Desktop;

/// <summary>Opens the main window while another program holds settings.json: the window says so once, nothing replaces the file, and closing asks nothing.</summary>
/// <remarks>The settings are read as the window is made, so this runs in a process of its own, started with --locked-settings.</remarks>
internal static class LockedSettingsChecks
{
    internal const string Argument = "--locked-settings";
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static int Run(Application application)
    {
        var path = Path.Combine(App.DataDirectory, "settings.json");
        File.WriteAllText(path, """{"LibraryName":"Kept library","Tint":"Example","AudiobookPositions":{"7":90000},"VisualLayoutVersion":1}""");
        var before = File.ReadAllBytes(path);
        var held = Hold(path);
        var window = new MainWindow { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
        var box = (Border)window.FindName("SettingsWarningBox"); var text = (TextBlock)window.FindName("SettingsWarning");
        var noticeBox = (Border)window.FindName("NoticeBox"); var notice = (TextBlock)window.FindName("Notice");
        const string start = "WBTunes couldn't read your settings";
        var shown = 0;
        DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Border)).AddValueChanged(box, (_, _) => Note());
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(text, (_, _) => { if (box.Visibility == Visibility.Visible) Note(); });
        void Note() { if (box.Visibility == Visibility.Visible) shown++; }
        // A question would wait for an answer forever, so a timer notes it and closes it, which answers No or Cancel.
        var questions = new List<string>(); var started = DateTime.UtcNow;
        var watcher = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(50) };
        watcher.Tick += (_, _) =>
        {
            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(1)) { Console.Error.WriteLine("The main window with locked settings didn't finish within a minute"); Environment.Exit(3); }
            foreach (var question in application.Windows.OfType<Window>().Where(w => w != window && w.IsVisible && w.Title != "Closing WBTunes").ToArray()) { questions.Add(question.Title); question.Close(); }
        };
        var exitCode = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                var restored = typeof(MainWindow).GetField("columnsRestored", Hidden)!;
                for (var i = 0; i < 200 && !(bool)restored.GetValue(window)!; i++) await Task.Delay(50);
                await Task.Delay(1500); window.UpdateLayout();
                Expect(shown == 1 && box.IsVisible && text.Text.StartsWith(start) && text.Text.Contains("until you restart WBTunes"), $"The warning isn't in the window after startup (shown {shown} times, now \"{text.Text}\")");
                var content = (FrameworkElement)window.Content;
                var bounds = box.TransformToAncestor(content).TransformBounds(new Rect(box.RenderSize));
                Expect(bounds.Width > 100 && bounds.Height > 30 && new Rect(content.RenderSize).Contains(bounds), $"The warning is outside the window: {bounds}");
                var middle = text.TransformToAncestor(content).Transform(new Point(text.ActualWidth / 2, text.ActualHeight / 2));
                Expect(content.InputHitTest(middle) is DependencyObject hit && (hit == box || box.IsAncestorOf(hit)), "Something covers the warning");
                // An empty library's welcome shows at the same time; neither hides the other.
                Expect(noticeBox.IsVisible && notice.Text.StartsWith("Import your iTunes XML"), "The empty library's welcome is missing, so nothing checks that another notice leaves the warning alone");
                Console.WriteLine("PASS Settings that stay locked at startup show a warning in the main window");

                bool Save() => (bool)typeof(MainWindow).GetMethod("SaveSettings", Hidden)!.Invoke(window, null)!;
                Expect(!Save() && shown == 1 && text.Text.StartsWith(start), "A change replaced the warning or showed it again");
                Program.Descendants(box).OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Expect(!box.IsVisible, "The warning can't be dismissed");
                held.Dispose();
                Expect(!Save(), "Standard settings were saved after the file was released");
                typeof(MainWindow).GetMethod("SetSidebarCollapsed", Hidden)!.Invoke(window, new object[] { true, true });
                await Task.Delay(300);
                Expect(!box.IsVisible && shown == 1 && !notice.Text.Contains("settings"), $"A later change warned about settings again (shown {shown} times, notice \"{notice.Text}\")");
                Expect(File.ReadAllBytes(path).SequenceEqual(before), "The settings that couldn't be read were replaced");
                Console.WriteLine("PASS The warning shows once, and later changes leave the settings file as it was");
                held = Hold(path);
                exitCode = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            window.Close();
        };
        watcher.Start();
        application.Run(window);
        watcher.Stop(); held.Dispose();
        if (exitCode != 0) return exitCode;
        if (questions.Count > 0) { Console.Error.WriteLine($"Closing with locked settings asked: {string.Join("; ", questions)}"); return 1; }
        if (shown != 1 || !File.ReadAllBytes(path).SequenceEqual(before)) { Console.Error.WriteLine("Closing showed the warning again or replaced the settings"); return 1; }
        Console.WriteLine("PASS Closing with settings that couldn't be read asks nothing and leaves the file as it was");
        return 0;
    }

    static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.None);
    static void Expect(bool ok, string problem) { if (!ok) throw new Exception(problem); }
}
