using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using WBTunes.Core;

namespace WBTunes.Desktop;

/// <summary>Noninteractive count and title preview that follows the cursor during an in-app track drag.</summary>
internal sealed class TrackDragPreview : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { public int X; public int Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    private readonly Window owner;
    private readonly Popup popup;
    private readonly DispatcherTimer timer;
    public TrackDragPreview(Window owner, IReadOnlyList<WBTunes.Core.Track> tracks)
        : this(owner, tracks.Count == 1 ? "1 track" : $"{tracks.Count:N0} tracks", tracks[0].Title + (tracks.Count > 1 ? "  + more" : "")) { }
    public TrackDragPreview(Window owner, string heading, string detail)
    {
        this.owner = owner;
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        panel.Children.Add(new TextBlock { Text = detail, Foreground = Brushes.WhiteSmoke, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240, Margin = new Thickness(0, 3, 0, 0) });
        var border = new Border { Child = panel, Padding = new Thickness(10, 7, 10, 7), Background = new SolidColorBrush(Color.FromArgb(235, 43, 43, 43)), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), IsHitTestVisible = false };
        popup = new Popup { PlacementTarget = owner, Placement = PlacementMode.Relative, AllowsTransparency = true, StaysOpen = true, IsHitTestVisible = false, Child = border };
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += UpdatePosition; UpdatePosition(null, EventArgs.Empty); popup.IsOpen = true; timer.Start();
    }
    private void UpdatePosition(object? sender, EventArgs e)
    {
        if (!GetCursorPos(out var point)) return;
        var relative = owner.PointFromScreen(new Point(point.X, point.Y));
        popup.HorizontalOffset = relative.X + 16; popup.VerticalOffset = relative.Y + 18;
    }
    public void Dispose() { timer.Stop(); popup.IsOpen = false; popup.Child = null; }
}
