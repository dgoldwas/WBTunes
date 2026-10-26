using System.IO;
using System.Windows;
namespace WBTunes.Desktop;
public partial class App : Application
{
    public static string DataDirectory { get; } = GetDataDirectory();
    static string GetDataDirectory()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--data");
        return i >= 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WBTunes");
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        Directory.CreateDirectory(DataDirectory);
        DispatcherUnhandledException += (_, a) => { MessageBox.Show(a.Exception.Message, "WBTunes", MessageBoxButton.OK, MessageBoxImage.Error); a.Handled = true; };
        base.OnStartup(e);
    }
}
