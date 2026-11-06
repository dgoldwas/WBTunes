using System.Windows;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WBTunes.Desktop;
/// <summary>Monochrome colour roles shared by every window, defined once for the light and dark themes.</summary>
internal static class ThemePalette
{
    private static readonly (string Role, string Light, string Dark)[] Roles =
    {
        // Backgrounds, from the window behind everything to the strongest selection.
        ("WindowBackground", "F7F7F7", "181818"),
        ("ChromeBackground", "F0F0F0", "262626"),
        ("SurfaceBackground", "FFFFFF", "1E1E1E"),
        ("SurfaceAltBackground", "F5F5F5", "252525"),
        ("SubtleBackground", "EEEEEE", "2C2C2C"),
        ("HoverBackground", "E6E6E6", "333333"),
        ("SelectedBackground", "DADADA", "404040"),
        ("TrackBackground", "D4D4D4", "474747"),
        // Lines.
        ("Divider", "ECECEC", "2A2A2A"),
        ("Border", "DCDCDC", "383838"),
        ("BorderStrong", "BEBEBE", "555555"),
        ("BorderHover", "8C8C8C", "7A7A7A"),
        // Text, from body copy to placeholders.
        ("TextPrimary", "222222", "EDEDED"),
        ("TextSecondary", "555555", "C2C2C2"),
        ("TextMuted", "777777", "999999"),
        ("TextFaint", "9A9A9A", "707070"),
        // Filled controls: seek fill, scroll thumbs and the primary button.
        ("StrongFill", "555555", "C8C8C8"),
        ("ScrollThumb", "A8A8A8", "4F4F4F"),
        ("ScrollThumbHover", "808080", "6A6A6A"),
        ("PrimaryFill", "2B2B2B", "E6E6E6"),
        ("PrimaryText", "FFFFFF", "141414"),
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    private static bool isDark, titleBarHandlerRegistered;

    /// <summary>Matches the Windows title bar to the current theme; dialogs pick this up as they load.</summary>
    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !OperatingSystem.IsWindows()) return;
        var enabled = isDark ? 1 : 0;
        try { DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)); } catch (DllNotFoundException) { }
    }

    /// <summary>Gives a part of the window the dark roles whatever the theme, for views that are always dark.</summary>
    public static void CopyDarkRoles(ResourceDictionary resources)
    {
        foreach (var (role, _, darkValue) in Roles) resources[role] = Brush(darkValue);
    }

    /// <summary>Darkens the title bar while an always-dark view fills the window. ApplyTitleBar restores the theme's.</summary>
    public static void SetDarkTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !OperatingSystem.IsWindows()) return;
        var enabled = 1;
        try { DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)); } catch (DllNotFoundException) { }
    }

    public static void Apply(bool dark)
    {
        isDark = dark;
        if (!titleBarHandlerRegistered)
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) => ApplyTitleBar((Window)sender)));
            titleBarHandlerRegistered = true;
        }
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        var resources = Application.Current.Resources;
        foreach (var (role, light, darkValue) in Roles)
            resources[role] = Brush(dark ? darkValue : light);
        resources[SystemColors.WindowBrushKey] = resources["SurfaceBackground"];
        resources[SystemColors.ControlBrushKey] = resources["ChromeBackground"];
        resources[SystemColors.MenuBrushKey] = resources["SurfaceAltBackground"];
        resources[SystemColors.MenuTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.WindowTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.ControlTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.HighlightBrushKey] = resources["SelectedBackground"];
        resources[SystemColors.HighlightTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.InactiveSelectionHighlightBrushKey] = resources["HoverBackground"];
        resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = resources["TextPrimary"];
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex));
        brush.Freeze();
        return brush;
    }
}
