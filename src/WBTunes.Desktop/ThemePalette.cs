using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace WBTunes.Desktop;
/// <summary>
/// The Glass colour roles shared by every window, defined once for the light and dark themes, plus the tint colour that
/// primary buttons, the playing song, progress and focus rings take. Every brush is frozen, so drawing them costs nothing extra.
/// </summary>
internal static class ThemePalette
{
    /// <summary>A tint colour: its fill in the dark theme, its fill in the light theme, and a darker ink for lines and icons on light surfaces.</summary>
    public sealed record Tint(string Name, string Dark, string LightFill, string LightInk);
    public static readonly Tint[] Tints =
    {
        new("Butter", "F5C451", "F5C451", "8F6400"),
        new("Graphite", "E6E6E6", "2B2B2B", "2B2B2B"),
        new("Sky", "6CB6FF", "3B82D9", "2F6FC0"),
        new("Mint", "7FD1A6", "3FA676", "2B7F57"),
        new("Rose", "F29BB0", "D9577A", "B8405F"),
        new("Violet", "B9A4F5", "7C62D6", "6A4FC8"),
        new("Coral", "FF9B7A", "E5673F", "C2502C"),
    };
    public static Tint FindTint(string? name) => Tints.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Tints[0];

    // Translucent roles (eight-digit values) lay a little white or black over whatever is underneath, so one role works on
    // the window backdrop, the content card and dialogs alike.
    private static readonly (string Role, string Light, string Dark)[] Roles =
    {
        // The window behind everything. With Mica, Windows draws the backdrop and this only shows where Mica isn't available.
        ("WindowBackground", "F0F0F3", "1B1B1E"),
        ("ChromeBackground", "E8E8EC", "26262A"),
        // Glass tint: the player capsule, search pill and sidebar states over the backdrop.
        ("GlassFill", "9EFFFFFF", "0FFFFFFF"),
        ("GlassBorder", "14000000", "17FFFFFF"),
        // The solid layer: song lists and album grids sit on it, so scrolling stays fast and text keeps ClearType.
        ("SurfaceBackground", "FFFFFF", "222225"),
        ("SurfaceAltBackground", "F7F7F9", "2A2A2E"),
        ("DialogBackground", "FBFBFC", "232326"),
        // Menus and tooltips are glass, as in WBDAW: nearly opaque so text stays legible over anything, with a lit top
        // edge (MenuGlint). No blur, so opening a menu never waits on the compositor. Toasts stay solid.
        ("MenuBackground", "F0FCFCFD", "F02C2C30"),
        ("MenuBorder", "1A000000", "1FFFFFFF"),
        ("MenuGlint", "FFFFFFFF", "14FFFFFF"),
        ("MenuHighlight", "12000000", "1CFFFFFF"),
        ("ToastBackground", "FFFFFF", "343439"),
        ("ToastBorder", "1F000000", "24FFFFFF"),
        // States, from the faintest block to the strongest track.
        ("SubtleBackground", "08000000", "09FFFFFF"),
        ("HoverBackground", "0D000000", "0FFFFFFF"),
        ("SelectedBackground", "12000000", "17FFFFFF"),
        ("TrackBackground", "1F000000", "24FFFFFF"),
        // Quiet buttons and fields.
        ("QuietFill", "0D000000", "12FFFFFF"),
        ("QuietFillHover", "17000000", "1FFFFFFF"),
        ("QuietFillPressed", "08000000", "0DFFFFFF"),
        ("SegmentFill", "0D000000", "0FFFFFFF"),
        ("SegmentSelected", "FFFFFF", "21FFFFFF"),
        ("FieldBackground", "FFFFFF", "0FFFFFFF"),
        ("FieldBackgroundFocused", "FFFFFF", "17FFFFFF"),
        ("FieldBorder", "1F000000", "17FFFFFF"),
        // Lines.
        ("Divider", "12000000", "12FFFFFF"),
        ("Border", "17000000", "1AFFFFFF"),
        ("BorderStrong", "29000000", "29FFFFFF"),
        ("BorderHover", "4D000000", "47FFFFFF"),
        // Text, from titles to placeholders.
        ("TextPrimary", "1B1B1E", "F2F2F3"),
        ("TextBody", "2C2C31", "D6D6DA"),
        ("TextSecondary", "55555C", "B4B4BA"),
        ("TextMuted", "6B6B73", "9A9AA2"),
        ("TextFaint", "9B9BA3", "6F6F77"),
        // Fills.
        ("StrongFill", "55555C", "D6D6DA"),
        ("ScrollThumb", "33000000", "33FFFFFF"),
        ("ScrollThumbHover", "59000000", "59FFFFFF"),
        ("DangerFill", "C4453B", "C4453B"),
        ("DangerText", "B3261E", "FF9F96"),
        ("ErrorBorder", "D93025", "E5645A"),
        ("SuccessText", "2E7D4F", "8FD6AE"),
        ("CoverScrim", "8C000000", "8C000000"),
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    private const int DwmUseImmersiveDarkMode = 20, DwmWindowCornerPreference = 33, DwmSystemBackdropType = 38;
    private static bool isDark, titleBarHandlerRegistered;
    private static Tint tint = Tints[0];
    private static bool tintSelection = true;
    public static bool IsDark => isDark;
    public static bool IsApplied { get; private set; }
    public static Tint CurrentTint => tint;
    public static bool TintSelection => tintSelection;
    /// <summary>Mica needs the Windows 11 2022 Update or later; earlier versions get the solid backdrop colour.</summary>
    public static bool BackdropSupported { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    /// <summary>Matches the Windows title bar to the current theme; dialogs pick this up as they load.</summary>
    public static void ApplyTitleBar(Window window) => SetTitleBar(window, isDark);

    /// <summary>Darkens the title bar while an always-dark view fills the window. ApplyTitleBar restores the theme's.</summary>
    public static void SetDarkTitleBar(Window window) => SetTitleBar(window, true);

    static void SetTitleBar(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !OperatingSystem.IsWindows()) return;
        var enabled = dark ? 1 : 0;
        try { DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int)); } catch (DllNotFoundException) { }
    }

    /// <summary>Asks Windows to draw Mica behind the window. The window must be transparent and its frame extended into the client area,
    /// which WindowChrome does; Windows composites the backdrop, so it costs the app no drawing. Returns false where Mica isn't available.</summary>
    public static bool EnableBackdrop(Window window)
    {
        if (!BackdropSupported) return false;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return false;
        try
        {
            if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
            var mica = 2;
            return DwmSetWindowAttribute(handle, DwmSystemBackdropType, ref mica, sizeof(int)) == 0;
        }
        catch (DllNotFoundException) { return false; }
    }

    /// <summary>Rounds a top-level window or popup's corners on Windows 11; Windows also draws its border and shadow. Does nothing elsewhere.</summary>
    public static void RoundCorners(IntPtr handle, bool small = false)
    {
        if (handle == IntPtr.Zero || !BackdropSupported) return;
        var preference = small ? 3 : 2;
        try { DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref preference, sizeof(int)); } catch (DllNotFoundException) { }
    }

    /// <summary>Gives a part of the window the dark roles whatever the theme, for views that are always dark.</summary>
    public static void CopyDarkRoles(ResourceDictionary resources) => CopyRoles(resources, true);

    /// <summary>Gives a part of the window one theme's roles, for views that pick their own theme.</summary>
    public static void CopyRoles(ResourceDictionary resources, bool dark)
    {
        foreach (var (role, light, darkValue) in Roles) resources[role] = Brush(dark ? darkValue : light);
        foreach (var (role, brush) in AccentRoles(dark)) resources[role] = brush;
    }

    public static void Apply(bool dark) => Apply(dark, tint.Name, tintSelection);

    public static void Apply(bool dark, string? tintName, bool tintSelectedSongs)
    {
        isDark = dark; tint = FindTint(tintName); tintSelection = tintSelectedSongs;
        if (!titleBarHandlerRegistered)
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) => ApplyTitleBar((Window)sender)));
            titleBarHandlerRegistered = true;
        }
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        var resources = Application.Current.Resources;
        // Only brushes whose colour changed are replaced, so switching the tint leaves the rest of the window alone.
        foreach (var (role, light, darkValue) in Roles) Set(resources, role, Brush(dark ? darkValue : light));
        foreach (var (role, brush) in AccentRoles(dark)) Set(resources, role, brush);
        resources[SystemColors.WindowBrushKey] = resources["SurfaceBackground"];
        resources[SystemColors.ControlBrushKey] = resources["ChromeBackground"];
        resources[SystemColors.MenuBrushKey] = resources["MenuBackground"];
        resources[SystemColors.MenuTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.WindowTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.ControlTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.HighlightBrushKey] = resources["RowSelectedBackground"];
        resources[SystemColors.HighlightTextBrushKey] = resources["TextPrimary"];
        resources[SystemColors.InactiveSelectionHighlightBrushKey] = resources["RowSelectedBackground"];
        resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = resources["TextPrimary"];
        IsApplied = true;
    }

    static void Set(ResourceDictionary resources, string role, SolidColorBrush brush)
    {
        if (resources[role] is SolidColorBrush existing && existing.Color == brush.Color) return;
        resources[role] = brush;
    }

    /// <summary>The roles the tint colour drives.</summary>
    static IEnumerable<(string Role, SolidColorBrush Brush)> AccentRoles(bool dark)
    {
        var fill = Parse(dark ? tint.Dark : tint.LightFill);
        var ink = Parse(dark ? tint.Dark : tint.LightInk);
        var onFill = Luminance(fill) > .4 ? Color.FromRgb(0x1A, 0x1A, 0x1C) : Colors.White;
        yield return ("AccentFill", Brush(fill));
        yield return ("AccentText", Brush(onFill));
        yield return ("AccentInk", Brush(ink));
        // The wordmark's chip is dark in both themes, so its accent half takes the tint's fill for dark surfaces.
        yield return ("WordmarkAccent", Brush(Parse(tint.Dark)));
        yield return ("PrimaryFill", Brush(fill));
        yield return ("PrimaryText", Brush(onFill));
        // The bar beside the selected sidebar row: the tint in the dark theme, near-black in the light one, where a pale tint would vanish.
        yield return ("SelectionMark", Brush(dark ? ink : Parse("1B1B1E")));
        yield return ("RowSelectedBackground", Brush(tintSelection ? WithAlpha(fill, (byte)(dark ? 0x33 : 0x38)) : Parse(dark ? "1CFFFFFF" : "14000000")));
        yield return ("DropTargetBackground", Brush(WithAlpha(fill, 0x24)));
        yield return ("FocusSelectionBackground", Brush(WithAlpha(ink, 0x4D)));
    }

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString("#" + hex);
    static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
    static double Luminance(Color c)
    {
        static double Channel(byte value) { var v = value / 255d; return v <= .03928 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
        return .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
    }
    private static SolidColorBrush Brush(string hex) => Brush(Parse(hex));
    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
