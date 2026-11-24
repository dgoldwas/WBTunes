using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WBTunes.Desktop;

public partial class MainWindow
{
    public const int DefaultScrollRows = 4;
    ScrollViewer? tracksScroller;
    // Where the last wheel notch asked to go, until the viewer catches up; quick notches add to it instead of to a stale offset.
    double? pendingWheelOffset;

    // The song list scrolls by pixels, which WPF moves only 48 per wheel notch (under two rows). Scroll by whole rows instead,
    // as many as Preferences asks for.
    void InitializeWheelScrolling() => TracksGrid.PreviewMouseWheel += Tracks_MouseWheel;

    void Tracks_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (tracksScroller == null)
        {
            tracksScroller = FindDescendant<ScrollViewer>(TracksGrid);
            if (tracksScroller == null) return;
            tracksScroller.ScrollChanged += (_, _) => pendingWheelOffset = null;
        }
        var rows = Math.Clamp(settings.ScrollRows, 1, 12);
        var from = pendingWheelOffset ?? tracksScroller.VerticalOffset;
        var target = Math.Clamp(from - e.Delta / 120.0 * rows * TracksGrid.RowHeight, 0, tracksScroller.ScrollableHeight);
        e.Handled = true;
        if (Math.Abs(target - tracksScroller.VerticalOffset) < .5) { pendingWheelOffset = null; return; }
        pendingWheelOffset = target;
        tracksScroller.ScrollToVerticalOffset(target);
    }

    static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus(); Keyboard.Focus(SearchBox);
    }
}
