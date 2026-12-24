using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace WBTunes.Desktop;

/// <summary>Repair the current user's links after switching to the machine-wide installer.</summary>
internal static class LegacyInstallation
{
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    public static void Repair()
    {
        try
        {
            var installed = Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "WarmButter", "WBTunes", "WBTunes.exe");
            if (!Same(Environment.ProcessPath ?? "", installed)) return;
            // Setup can be launched under another account. Only touch links from a normal user session.
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return;
            var local = Folder(Environment.SpecialFolder.LocalApplicationData);
            var old = Path.Combine(local, "Programs", "WBTunes");
            if (!File.Exists(Path.Combine(old, "WBTunes.exe"))) return;
            Migrate(old, installed, Path.Combine(local, "WarmButter", "Previous installations"),
                Path.Combine(Folder(Environment.SpecialFolder.CommonPrograms), "WarmButter", "WBTunes.lnk"),
                Path.Combine(Folder(Environment.SpecialFolder.Programs), "WBTunes.lnk"),
                Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), "WBTunes.lnk"),
                Path.Combine(Folder(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", "WBTunes.lnk"));
        }
        catch (Exception error)
        {
            // A locked shortcut or disabled Windows Script Host must never prevent startup.
            Trace.TraceWarning("Could not migrate old WBTunes shortcuts: {0}", error.Message);
        }
    }

    static void Migrate(string old, string installed, string backups, string common, string menu, string desktop, string pin)
    {
        var original = Path.Combine(old, "WBTunes.exe");
        var prior = FileVersionInfo.GetVersionInfo(original);
        var current = FileVersionInfo.GetVersionInfo(installed);
        if (prior.ProductName != "WBTunes" || current.ProductName != "WBTunes" ||
            !Version.TryParse(prior.ProductVersion, out var before) ||
            !Version.TryParse(current.ProductVersion, out var after) || before > after ||
            File.Exists(Path.Combine(old, "unins000.exe")) || IsLink(old) || IsLink(original)) return;

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        bool matched = false, custom = false;
        foreach (var path in new[] { pin, desktop, menu })
        {
            if (!File.Exists(path) || IsLink(path)) continue;
            dynamic link = shell.CreateShortcut(path);
            if (!Same((string)link.TargetPath, original)) continue;
            if (!string.IsNullOrWhiteSpace((string)link.Arguments)) { custom = true; continue; }
            matched = true;
            if (path == menu && File.Exists(common) && Same((string)shell.CreateShortcut(common).TargetPath, installed))
            {
                File.Delete(menu);
                continue;
            }
            link.TargetPath = installed;
            link.WorkingDirectory = Path.GetDirectoryName(installed);
            link.IconLocation = installed + ",0";
            link.Save();
            if (!Same((string)shell.CreateShortcut(path).TargetPath, installed)) return;
        }

        // An extracted portable build has no uninstall log. Keep a recoverable copy
        // outside Programs. Never relocate a custom data folder or a registered install.
        if (!matched || custom || !IsPortablePayload(old, Path.GetDirectoryName(installed)!)) return;
        Directory.CreateDirectory(backups);
        var destination = Path.Combine(backups, $"WBTunes-{prior.ProductVersion}");
        if (!Directory.Exists(destination)) Directory.Move(old, destination);
    }

    static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    static bool IsPortablePayload(string folder, string installed)
    {
        foreach (var file in new[] { "WBTunes.dll", "WBTunes.Core.dll", "coreclr.dll", "VERSION.txt" })
            if (!File.Exists(Path.Combine(folder, file))) return false;

        // The self-contained package adds runtime libraries and language resources.
        // Walk manually so we never follow a junction.
        return OnlyProgramFiles(folder);

        bool OnlyProgramFiles(string directory)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (IsLink(path)) return false;
                var relative = Path.GetRelativePath(folder, path);
                var counterpart = Path.Combine(installed, relative);
                if (Directory.Exists(path))
                {
                    if (!Directory.Exists(counterpart) &&
                        !(directory == folder && relative is "cs" or "de" or "es" or "fr" or "it" or "ja" or "ko" or "pl" or "pt-BR" or "ru" or "tr" or "zh-Hans" or "zh-Hant"))
                        return false;
                    if (!OnlyProgramFiles(path)) return false;
                }
                else if (!File.Exists(counterpart) && !relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && relative != "createdump.exe")
                    return false;
            }
            return true;
        }
    }
}
