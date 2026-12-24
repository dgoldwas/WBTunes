using System.IO;
using System.Windows;
using WBTunes.Core;
namespace WBTunes.Desktop;
public partial class App : Application
{
    static readonly bool HasDataOverride = Array.IndexOf(Environment.GetCommandLineArgs(), "--data") >= 0;
    public static string DataDirectory { get; } = GetDataDirectory();
    static string GetDataDirectory()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "WBTunes");
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        if (!HasDataOverride) LegacyInstallation.Repair();
        if (e.Args is ["--repair-legacy-install"])
        {
            Shutdown();
            return;
        }
        try
        {
            if (!HasDataOverride) LibraryDataMigration.MigrateIfNeeded(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WBTunes"), DataDirectory);
            Directory.CreateDirectory(DataDirectory);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"WBTunes could not prepare the library in:\n{DataDirectory}\n\n{ex.Message}\n\nYour original library has not been removed.", "WBTunes library", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1); return;
        }
        DispatcherUnhandledException += (_, a) => { MessageBox.Show(a.Exception.Message, "WBTunes", MessageBoxButton.OK, MessageBoxImage.Error); a.Handled = true; };
        base.OnStartup(e);
    }
}
