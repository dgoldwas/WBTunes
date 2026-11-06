using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WBTunes.Desktop;

/// <summary>A seek bar drawn as the track's loudness. Being a Slider keeps its keyboard and screen reader behaviour.</summary>
public sealed class WaveformSeekBar : Slider
{
    const double BarWidth = 3, BarPitch = 5, MinimumBarHeight = 3, EmptyBarLevel = .05;
    static readonly DependencyProperty RevealProperty = DependencyProperty.Register(nameof(Reveal), typeof(double), typeof(WaveformSeekBar), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    double Reveal { get => (double)GetValue(RevealProperty); set => SetValue(RevealProperty, value); }

    float[] peaks = Array.Empty<float>(); StreamGeometry? bars; Size barsSize; double? hoverX; bool dragging, keyboardMoved, followingPlayback, showFocusRing;
    readonly Brush restBrush = Frozen(Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF)), hoverBrush = Frozen(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), labelBackground = Frozen(Color.FromArgb(0xE0, 0x10, 0x10, 0x10));
    static SolidColorBrush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

    public Brush PlayedBrush { get; set; } = Brushes.White;
    public bool IsScrubbing => dragging || keyboardMoved;
    /// <summary>Raised when the listener lets go or finishes moving with the keyboard: the moment to actually seek.</summary>
    public event Action<double>? SeekCommitted;
    /// <summary>Raised while the position moves under the listener's hand, so the times can follow.</summary>
    public event Action<double>? Scrubbed;

    public WaveformSeekBar() { Template = null; Cursor = Cursors.Hand; SmallChange = 5; LargeChange = 15; FocusVisualStyle = null; }

    /// <summary>Moves the bar with the music, as opposed to the listener moving it.</summary>
    public void ShowPlayback(double seconds, double length) { followingPlayback = true; Maximum = length; Value = seconds; followingPlayback = false; }

    public void SetPeaks(float[] values, bool animate)
    {
        peaks = values; bars = null;
        BeginAnimation(RevealProperty, null);
        if (animate && values.Length > 0 && SystemParameters.ClientAreaAnimation) BeginAnimation(RevealProperty, new DoubleAnimation(.15, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        InvalidateVisual();
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue); InvalidateVisual();
        if (followingPlayback) return;
        keyboardMoved = !dragging && IsKeyboardFocused;
        Scrubbed?.Invoke(newValue);
    }
    protected override void OnMaximumChanged(double oldMaximum, double newMaximum) { base.OnMaximumChanged(oldMaximum, newMaximum); InvalidateVisual(); }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); showFocusRing = InputManager.Current.MostRecentInputDevice is KeyboardDevice; InvalidateVisual(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus(); CaptureMouse(); dragging = true; MoveTo(e.GetPosition(this).X); e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        hoverX = e.GetPosition(this).X;
        if (dragging) MoveTo(hoverX.Value);
        InvalidateVisual();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false; ReleaseMouseCapture(); e.Handled = true;
        SeekCommitted?.Invoke(Value);
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); dragging = false; }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); hoverX = null; InvalidateVisual(); }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (keyboardMoved && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown) { keyboardMoved = false; SeekCommitted?.Invoke(Value); }
    }
    void MoveTo(double x) { if (ActualWidth > 0) Value = Minimum + Math.Clamp(x / ActualWidth, 0, 1) * (Maximum - Minimum); }

    protected override void OnRender(DrawingContext context)
    {
        var size = new Size(ActualWidth, ActualHeight);
        if (size.Width <= 0 || size.Height <= 0) return;
        context.DrawRectangle(Brushes.Transparent, null, new Rect(size)); // The gaps between bars still take clicks.
        bars = bars != null && barsSize == size ? bars : BuildBars(size);
        barsSize = size;
        var playedX = Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) * size.Width : 0;
        context.PushTransform(new ScaleTransform(1, Reveal, 0, size.Height / 2));
        context.DrawGeometry(restBrush, null, bars);
        context.PushClip(new RectangleGeometry(new Rect(0, 0, playedX, size.Height)));
        context.DrawGeometry(PlayedBrush, null, bars);
        context.Pop();
        context.Pop();
        if (IsKeyboardFocused && showFocusRing) context.DrawRoundedRectangle(null, new Pen(hoverBrush, 1), new Rect(-5, -3, size.Width + 10, size.Height + 6), 5, 5);
        if (hoverX is { } hover) DrawHover(context, hover, size);
    }

    void DrawHover(DrawingContext context, double x, Size size)
    {
        x = Math.Clamp(x, 0, size.Width);
        context.DrawRectangle(hoverBrush, null, new Rect(x - .5, 0, 1, size.Height));
        var seconds = Minimum + x / size.Width * (Maximum - Minimum);
        var label = new FormattedText(NowPlayingStage.FormatTime(TimeSpan.FromSeconds(seconds)), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var box = new Rect(Math.Clamp(x - label.Width / 2 - 7, 0, Math.Max(0, size.Width - label.Width - 14)), -24, label.Width + 14, 20);
        context.DrawRoundedRectangle(labelBackground, null, box, 4, 4);
        context.DrawText(label, new Point(box.X + 7, box.Y + (box.Height - label.Height) / 2));
    }

    StreamGeometry BuildBars(Size size)
    {
        var count = Math.Max(1, (int)((size.Width + BarPitch - BarWidth) / BarPitch));
        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
            for (var bar = 0; bar < count; bar++)
            {
                var height = Math.Max(MinimumBarHeight, LevelAt(bar, count) * size.Height);
                double x = bar * BarPitch, top = (size.Height - height) / 2;
                stream.BeginFigure(new Point(x, top), true, true);
                stream.PolyLineTo(new[] { new Point(x + BarWidth, top), new Point(x + BarWidth, top + height), new Point(x, top + height) }, false, false);
            }
        geometry.Freeze();
        return geometry;
    }

    double LevelAt(int bar, int count)
    {
        if (peaks.Length == 0) return EmptyBarLevel;
        var start = bar * peaks.Length / count; var end = Math.Max(start + 1, (bar + 1) * peaks.Length / count);
        var level = 0f;
        for (var i = start; i < end && i < peaks.Length; i++) level = Math.Max(level, peaks[i]);
        return level;
    }
}
