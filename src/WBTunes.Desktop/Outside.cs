using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace WBTunes.Desktop;

/// <summary>What the main window's commands ask Windows to do outside WBTunes. The checks replace these, so that running a command
/// never opens a window on the desktop of whoever is using the computer.</summary>
internal static class Outside
{
    public static Action<ProcessStartInfo> Start { get; set; } = info => Process.Start(info);
    /// <summary>Asks for a folder, starting in <c>initial</c>; null when canceled.</summary>
    public static Func<Window, string, string?, string?> ChooseFolder { get; set; } = (owner, title, initial) =>
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = initial };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    };
}

/// <summary>Stands in for <see cref="System.Windows.Clipboard"/> everywhere in the app, so the checks can copy and paste without the real clipboard.</summary>
internal static class Clipboard
{
    /// <summary>Holds what is copied in place of the real clipboard; null, as always outside the checks, uses the real one.</summary>
    public static IDataObject? StandIn { get; set; }
    public static void SetText(string text) { if (StandIn == null) System.Windows.Clipboard.SetText(text); else StandIn = new DataObject(DataFormats.UnicodeText, text); }
    public static void SetData(string format, object data) { if (StandIn == null) System.Windows.Clipboard.SetData(format, data); else StandIn = new DataObject(format, data); }
    public static bool ContainsData(string format) => StandIn?.GetDataPresent(format) ?? System.Windows.Clipboard.ContainsData(format);
    public static object? GetData(string format) => StandIn == null ? System.Windows.Clipboard.GetData(format) : StandIn.GetData(format);
    public static bool ContainsText() => StandIn?.GetDataPresent(DataFormats.UnicodeText) ?? System.Windows.Clipboard.ContainsText();
    public static string GetText() => StandIn == null ? System.Windows.Clipboard.GetText() : StandIn.GetData(DataFormats.UnicodeText) as string ?? "";
}
