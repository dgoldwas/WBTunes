using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WBTunes.Desktop;

internal static class Program
{
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    [STAThread]
    private static int Main()
    {
        var application = new Application();
        var window = new MainWindow { ShowActivated = false, Opacity = 0, ShowInTaskbar = false };
        int exitCode = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                window.UpdateLayout();
                await Task.Delay(200);
                var grid = (DataGrid)window.FindName("TracksGrid");
                var header = Descendants(grid).OfType<DataGridColumnHeader>().FirstOrDefault(h => h.Column != null);
                if (header?.ContextMenu == null || ReferenceEquals(header.ContextMenu, grid.ContextMenu)) throw new Exception("Column header did not get its own context menu");
                Console.WriteLine("PASS Column headers have a dedicated context menu separate from track actions");
                if (window.FindName("ElapsedText") is not TextBlock || window.FindName("RemainingText") is not TextBlock || window.FindName("SeekBar") is not Slider) throw new Exception("Playback status bar controls are missing");
                Console.WriteLine("PASS Player bar exposes elapsed time, remaining time and seek controls");
                var type = typeof(MainWindow);
                var job = type.GetMethod("RunJob", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var report = type.GetMethod("SetJobProgress", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var running = (Task)job.Invoke(window, new object[] { "Testing import", (Func<Task>)(() => gate.Task) })!;
                report.Invoke(window, new object[] { "Import audio", "Importing audio", 2L, 10L, false });
                await Task.Delay(1300);
                var panel = (FrameworkElement)window.FindName("JobProgressPanel");
                var bar = (ProgressBar)window.FindName("JobProgressBar");
                var timing = (TextBlock)window.FindName("JobProgressTiming");
                if (panel.Visibility != Visibility.Visible || bar.IsIndeterminate || Math.Abs(bar.Value - 20) > .01 || !timing.Text.Contains("Remaining ~") || !timing.Text.Contains("2 / 10")) throw new Exception("Determinate progress or ETA did not appear");
                Console.WriteLine("PASS Determinate progress displays completion, elapsed time and estimated remaining time");
                report.Invoke(window, new object[] { "Scan", "Scanning folders", 0L, 0L, false });
                if (!bar.IsIndeterminate || !timing.Text.Contains("Calculating")) throw new Exception("Unknown totals did not switch to indeterminate progress");
                Console.WriteLine("PASS Unknown scan totals show indeterminate progress without a fabricated ETA");
                gate.SetResult(); await running;
                if (panel.Visibility != Visibility.Collapsed) throw new Exception("Progress panel remained visible after completion");
                Console.WriteLine("PASS Progress panel closes after the operation");
                exitCode = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { window.Close(); }
        };
        application.Run(window);
        return exitCode;
    }
}
