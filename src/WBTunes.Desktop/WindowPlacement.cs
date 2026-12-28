using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;

namespace WBTunes.Desktop;

/// <summary>A window's normal (not maximized) bounds in screen pixels, the display scale they were measured at, and whether it was maximized.</summary>
[JsonConverter(typeof(SavedWindowPlacementConverter))]
public sealed record SavedWindowPlacement
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public bool Maximized { get; set; }
    /// <summary>The monitor's dots per inch; 0 in settings saved before it was kept.</summary>
    public int Dpi { get; set; }
}

/// <summary>Reads a damaged placement as none, so it can't stop the other settings from loading.</summary>
internal sealed class SavedWindowPlacementConverter : JsonConverter<SavedWindowPlacement>
{
    public override SavedWindowPlacement? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return Parse(document.RootElement);
    }

    internal static SavedWindowPlacement? Parse(JsonElement saved)
    {
        if (saved.ValueKind != JsonValueKind.Object) return null;
        int? Number(string name) => saved.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
        if (Number("Left") is not { } left || Number("Top") is not { } top || Number("Right") is not { } right || Number("Bottom") is not { } bottom) return null;
        var maximized = saved.TryGetProperty("Maximized", out var flag) && flag.ValueKind == JsonValueKind.True;
        return new SavedWindowPlacement { Left = left, Top = top, Right = right, Bottom = bottom, Maximized = maximized, Dpi = Number("Dpi") ?? 0 };
    }

    public override void Write(Utf8JsonWriter writer, SavedWindowPlacement value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("Left", value.Left); writer.WriteNumber("Top", value.Top); writer.WriteNumber("Right", value.Right); writer.WriteNumber("Bottom", value.Bottom);
        writer.WriteBoolean("Maximized", value.Maximized); writer.WriteNumber("Dpi", value.Dpi);
        writer.WriteEndObject();
    }
}

/// <summary>The placements of the secondary windows by name; damaged ones are left out.</summary>
internal sealed class SavedWindowPlacementsConverter : JsonConverter<Dictionary<string, SavedWindowPlacement>>
{
    public override Dictionary<string, SavedWindowPlacement> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var placements = new Dictionary<string, SavedWindowPlacement>(StringComparer.Ordinal);
        if (document.RootElement.ValueKind == JsonValueKind.Object)
            foreach (var item in document.RootElement.EnumerateObject())
                if (SavedWindowPlacementConverter.Parse(item.Value) is { } placement) placements[item.Name] = placement;
        return placements;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, SavedWindowPlacement> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (name, placement) in value) { writer.WritePropertyName(name); JsonSerializer.Serialize(writer, placement, options); }
        writer.WriteEndObject();
    }
}

/// <summary>A rectangle in screen pixels.</summary>
internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);
    public long Overlap(PixelRect other) => new PixelRect(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom)).Area;
    public double Distance(PixelRect other)
    {
        double x = Math.Max(0, Math.Max(other.Left - Right, Left - other.Right)), y = Math.Max(0, Math.Max(other.Top - Bottom, Top - other.Bottom));
        return x * x + y * y;
    }
}

/// <summary>A monitor: all of it, the part the taskbar leaves free, and its dots per inch.</summary>
internal sealed record ScreenArea(PixelRect Bounds, PixelRect Work, int Dpi);

/// <summary>Remembers where each window was, how large, and whether it was maximized. The main window supplies the storage.</summary>
internal static class WindowPlacement
{
    /// <summary>The main window and Song Info keep their own settings, from before the other windows were remembered.</summary>
    public const string Main = "Main", SongInfo = "SongInfo";
    internal static Func<string, SavedWindowPlacement?>? Load;
    internal static Action<string, SavedWindowPlacement>? Save;
    static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(800);
    // Coordinates beyond these can only be damage, and would overflow or be refused by Windows.
    const int SmallestSide = 100, FarthestEdge = 100_000;

    /// <summary>Call while building a window. It opens where it was last left, moved or shrunk if that no longer fits the monitors, and
    /// otherwise at its own size and startup location. Its place is saved shortly after it moves and when it closes, however it is closed.</summary>
    public static void Remember(Window window, string name)
    {
        // Only what changes after the window opened is saved: a place adjusted because a monitor is off must not replace the one left there.
        SavedWindowPlacement? saved = null, latest = null;
        var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = SaveDelay };
        void Track()
        {
            if (saved == null || Read(window) is not { } now || now == latest) return;
            latest = now; timer.Stop(); timer.Start();
        }
        void Flush()
        {
            timer.Stop();
            if (latest == null || latest == saved) return;
            saved = latest; Save?.Invoke(name, latest);
        }
        timer.Tick += (_, _) => Flush();
        window.SourceInitialized += (_, _) => Restore(window, Load?.Invoke(name));
        window.ContentRendered += (_, _) => saved ??= latest = Read(window);
        window.LocationChanged += (_, _) => Track(); window.SizeChanged += (_, _) => Track(); window.StateChanged += (_, _) => Track();
        window.Closing += (_, _) => { Track(); Flush(); };
        window.Closed += (_, _) => timer.Stop();
    }

    /// <summary>The window's place now, or null while it is minimized or has no handle: it reopens as it was before.</summary>
    internal static SavedWindowPlacement? Read(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd) || !GetWindowRect(hwnd, out var rect)) return null;
        var screens = Screens();
        if (screens.Count == 0) return null;
        var maximized = IsZoomed(hwnd);
        if (maximized)
        {
            var placement = new NativePlacement { Length = Marshal.SizeOf<NativePlacement>() };
            if (!GetWindowPlacement(hwnd, ref placement)) return null;
            // Windows gives these bounds relative to the work area, which starts lower or further right beside a taskbar at the top or left.
            var screen = ScreenOf(rect.Pixels, screens); int x = screen.Work.Left - screen.Bounds.Left, y = screen.Work.Top - screen.Bounds.Top;
            var normal = placement.NormalPosition;
            rect = new NativeRect { Left = normal.Left + x, Top = normal.Top + y, Right = normal.Right + x, Bottom = normal.Bottom + y };
        }
        return new SavedWindowPlacement { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom, Maximized = maximized, Dpi = ScreenOf(rect.Pixels, screens).Dpi };
    }

    static void Restore(Window window, SavedWindowPlacement? saved)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var screens = Screens();
        if (hwnd == IntPtr.Zero || screens.Count == 0) return;
        // Windows draws an invisible border for resizing around a standard frame, but not around the main window, which draws its own.
        var border = WindowChrome.GetWindowChrome(window) == null ? 8 : 0;
        var place = Fit(saved, screens, window.MinWidth, window.MinHeight, border);
        if (place == null)
        {
            // The default size, centered; a small screen may still need it smaller.
            if (!GetWindowRect(hwnd, out var current)) return;
            place = Fit(new SavedWindowPlacement { Left = current.Left, Top = current.Top, Right = current.Right, Bottom = current.Bottom }, screens, border: border);
            if (place == current.Pixels) return;
        }
        if (place is not { } target) return;
        // Moving to a monitor with another scale makes Windows resize the window, so the bounds are set again once it is there.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            SetWindowPos(hwnd, IntPtr.Zero, target.Left, target.Top, target.Width, target.Height, NoZOrder | NoActivate);
            if (GetWindowRect(hwnd, out var now) && now.Pixels == target) break;
        }
        // WPF doesn't allow opening maximized without activating, which only checks do.
        if (saved is { Maximized: true } && window.ShowActivated) window.WindowState = WindowState.Maximized;
    }

    /// <summary>Where a saved window belongs on these monitors, or null if the saved place is missing or damaged. It stays where it was while all of it
    /// can be seen, even across monitors; otherwise it moves, and shrinks if it must, into the free part of its own monitor or the nearest one.</summary>
    internal static PixelRect? Fit(SavedWindowPlacement? saved, IReadOnlyList<ScreenArea> screens, double minWidth = 0, double minHeight = 0, int border = 0)
    {
        if (saved == null || screens.Count == 0) return null;
        if (new[] { saved.Left, saved.Top, saved.Right, saved.Bottom }.Any(edge => edge is < -FarthestEdge or > FarthestEdge)) return null;
        var rect = new PixelRect(saved.Left, saved.Top, saved.Right, saved.Bottom);
        if (rect.Width < SmallestSide || rect.Height < SmallestSide) return null;
        var screen = ScreenOf(rect, screens);
        // The same size to the eye when the monitor's scale has changed.
        var scale = saved.Dpi is >= 48 and <= 960 ? (double)screen.Dpi / saved.Dpi : 1;
        var width = (int)Math.Round(Math.Max(rect.Width * scale, minWidth * screen.Dpi / 96));
        var height = (int)Math.Round(Math.Max(rect.Height * scale, minHeight * screen.Dpi / 96));
        rect = new PixelRect(rect.Left, rect.Top, rect.Left + width, rect.Top + height);
        var edge = (int)Math.Ceiling(border * screen.Dpi / 96.0);
        var visible = new PixelRect(rect.Left + edge, rect.Top, rect.Right - edge, rect.Bottom - edge);
        if (screens.Sum(area => visible.Overlap(area.Work)) >= visible.Area) return rect;
        var work = screen.Work;
        width = Math.Min(width, work.Width + 2 * edge); height = Math.Min(height, work.Height + edge);
        var left = Math.Clamp(rect.Left, work.Left - edge, work.Right + edge - width);
        var top = Math.Clamp(rect.Top, work.Top, work.Bottom + edge - height);
        return new PixelRect(left, top, left + width, top + height);
    }

    /// <summary>The monitor showing most of these bounds, or the nearest when none does.</summary>
    static ScreenArea ScreenOf(PixelRect rect, IReadOnlyList<ScreenArea> screens)
    {
        var best = screens.MaxBy(screen => rect.Overlap(screen.Bounds))!;
        return rect.Overlap(best.Bounds) > 0 ? best : screens.MinBy(screen => rect.Distance(screen.Bounds))!;
    }

    internal static List<ScreenArea> Screens()
    {
        var screens = new List<ScreenArea>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref NativeRect _, IntPtr _) =>
        {
            var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info)) screens.Add(new ScreenArea(info.Monitor.Pixels, info.Work.Pixels, GetDpiForMonitor(monitor, 0, out var dpi, out var _) == 0 ? (int)dpi : 96));
            return true;
        }, IntPtr.Zero);
        return screens;
    }

    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; public readonly PixelRect Pixels => new(Left, Top, Right, Bottom); }
    [StructLayout(LayoutKind.Sequential)] struct NativePlacement { public int Length, Flags, ShowCmd; public NativePoint MinPosition, MaxPosition; public NativeRect NormalPosition; }
    [StructLayout(LayoutKind.Sequential)] struct NativeMonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }
    delegate bool MonitorCallback(IntPtr monitor, IntPtr context, ref NativeRect rect, IntPtr data);
    const uint NoZOrder = 0x4, NoActivate = 0x10;
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd, ref NativePlacement placement);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr context, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
}
