using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>Noninteractive chip that follows the cursor while songs are dragged: a count in the tint, the first title, and how many more.
/// One small chip rather than a picture of the rows, so the drag stays light however much is selected.</summary>
internal sealed class TrackDragPreview : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { public int X; public int Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    private const int ExtendedStyle = -20, Transparent = 0x20;
    private readonly Window owner;
    private readonly Popup popup;
    private readonly DispatcherTimer timer;
    public TrackDragPreview(Window owner, IReadOnlyList<WBTunes.Core.Track> tracks)
        : this(owner, tracks.Count.ToString("N0"), tracks[0].Title, tracks.Count > 1 ? $"and {tracks.Count - 1:N0} more" : "") { }
    public TrackDragPreview(Window owner, string heading, string detail) : this(owner, null, detail, heading) { }
    private TrackDragPreview(Window owner, string? count, string title, string note)
    {
        this.owner = owner;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (count != null)
        {
            var badge = new Border { MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 8, 0), Child = new TextBlock { Text = count, FontSize = 12, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            badge.SetResourceReference(Border.BackgroundProperty, "AccentFill"); ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
            row.Children.Add(badge);
        }
        var titleText = new TextBlock { Text = title, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary"); row.Children.Add(titleText);
        if (note.Length > 0) { var noteText = new TextBlock { Text = note, FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; noteText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary"); row.Children.Add(noteText); }
        var chip = new Border { Child = row, Height = 34, Padding = new Thickness(count != null ? 7 : 12, 0, 12, 0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), IsHitTestVisible = false };
        chip.SetResourceReference(Border.BackgroundProperty, "ToastBackground"); chip.SetResourceReference(Border.BorderBrushProperty, "ToastBorder");
        TextOptions.SetTextFormattingMode(chip, TextFormattingMode.Display);
        popup = new Popup { PlacementTarget = owner, Placement = PlacementMode.Relative, AllowsTransparency = true, StaysOpen = true, IsHitTestVisible = false, Child = chip };
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += UpdatePosition; UpdatePosition(null, EventArgs.Empty); popup.IsOpen = true; timer.Start();
        // At a screen edge the chip is pushed back under the pointer, where it would take the drop from the folder below it.
        if (PresentationSource.FromVisual(chip) is HwndSource window) SetWindowLong(window.Handle, ExtendedStyle, GetWindowLong(window.Handle, ExtendedStyle) | Transparent);
    }
    private void UpdatePosition(object? sender, EventArgs e)
    {
        if (!GetCursorPos(out var point)) return;
        var relative = owner.PointFromScreen(new Point(point.X, point.Y));
        popup.HorizontalOffset = relative.X + 14; popup.VerticalOffset = relative.Y + 16;
    }
    public void Dispose() { timer.Stop(); popup.IsOpen = false; popup.Child = null; }
}
