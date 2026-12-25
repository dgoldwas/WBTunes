using System.Windows;
using System.Windows.Controls;

namespace WBTunes.Desktop;

// Keep a single ListBox in playback order so range selection and dragging work across columns.
internal sealed class AlbumTrackPanel : Panel
{
    const double Gap = 24;
    double rowHeight;

    static int Columns(double width, int count) =>
        Math.Clamp((int)((width + Gap) / (390 + Gap)), 1, Math.Clamp(count / 5, 1, 4));

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 390 : availableSize.Width;
        int count = InternalChildren.Count, columns = Columns(width, count);
        var cell = new Size((width + Gap) / columns - Gap, double.PositiveInfinity);
        rowHeight = 0;
        foreach (UIElement item in InternalChildren)
        {
            item.Measure(cell);
            rowHeight = Math.Max(rowHeight, item.DesiredSize.Height);
        }
        return new Size(width, rowHeight * Math.Ceiling((double)count / columns));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count, columns = Columns(finalSize.Width, count);
        var stride = (finalSize.Width + Gap) / columns;
        int index = 0;
        for (int col = 0; col < columns; col++)
        {
            int rows = count / columns + (col < count % columns ? 1 : 0);
            for (int row = 0; row < rows; row++)
                InternalChildren[index++].Arrange(new Rect(col * stride, row * rowHeight, stride - Gap, rowHeight));
        }
        return finalSize;
    }
}
