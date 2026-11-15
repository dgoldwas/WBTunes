using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WBTunes.Desktop;

/// <summary>The main window's restored bounds, in screen pixels, and whether it was maximized.</summary>
public sealed class SavedWindowPlacement
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>Saves and restores a window through Windows' own placement record, so position, size and maximized state come back on the right monitor.</summary>
internal static class WindowPlacement
{
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePlacement { public int Length; public int Flags; public int ShowCmd; public NativePoint MinPosition; public NativePoint MaxPosition; public NativeRect NormalPosition; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref NativePlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref NativePlacement placement);
    private const int ShowNormal = 1, ShowMinimized = 2, ShowMaximized = 3, RestoreToMaximized = 2;

    public static SavedWindowPlacement? Read(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var placement = new NativePlacement { Length = Marshal.SizeOf<NativePlacement>() };
        if (hwnd == IntPtr.Zero || !GetWindowPlacement(hwnd, ref placement)) return null;
        var bounds = placement.NormalPosition;
        // A window closed while minimized reopens as it was before minimizing.
        var maximized = placement.ShowCmd == ShowMaximized || placement.ShowCmd == ShowMinimized && (placement.Flags & RestoreToMaximized) != 0;
        return new SavedWindowPlacement { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom, Maximized = maximized };
    }

    /// <summary>Call from SourceInitialized, before the window is shown. Windows moves bounds that would be entirely off screen back onto one.</summary>
    public static bool Apply(Window window, SavedWindowPlacement? saved)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || saved == null || saved.Right - saved.Left < 200 || saved.Bottom - saved.Top < 200) return false;
        var placement = new NativePlacement
        {
            Length = Marshal.SizeOf<NativePlacement>(), ShowCmd = saved.Maximized ? ShowMaximized : ShowNormal,
            NormalPosition = new NativeRect { Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom }
        };
        return SetWindowPlacement(hwnd, ref placement);
    }
}
