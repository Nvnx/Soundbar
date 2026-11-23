using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Soundbar.UI;

/// <summary>
/// A slim 0-100 slider that draws itself: track, accent fill, a live peak meter inside the fill
/// and a Windows 11 style thumb. Click anywhere to jump, drag, scroll or use the arrow keys.
/// </summary>
public sealed class VolumeSlider : RangeBase
{
    private const double ThumbRadius = 9;
    private const double TrackHeight = 4;
    private const double WheelStep = 1;

    public static readonly DependencyProperty PeakProperty = Register(nameof(Peak), 0.0);
    public static readonly DependencyProperty IsMutedProperty = Register(nameof(IsMuted), false);
    public static readonly DependencyProperty AccentBrushProperty = Register<Brush?>(nameof(AccentBrush), null);
    public static readonly DependencyProperty MutedBrushProperty = Register<Brush?>(nameof(MutedBrush), null);
    public static readonly DependencyProperty TrackBrushProperty = Register<Brush?>(nameof(TrackBrush), null);
    public static readonly DependencyProperty PeakBrushProperty = Register<Brush?>(nameof(PeakBrush), null);
    public static readonly DependencyProperty ThumbBrushProperty = Register<Brush?>(nameof(ThumbBrush), null);
    public static readonly DependencyProperty ThumbStrokeBrushProperty = Register<Brush?>(nameof(ThumbStrokeBrush), null);
    private static readonly DependencyProperty HoverProperty = Register("Hover", 0.0);

    private bool _showFocus;

    static VolumeSlider()
    {
        MaximumProperty.OverrideMetadata(typeof(VolumeSlider), new FrameworkPropertyMetadata(100.0));
        FocusableProperty.OverrideMetadata(typeof(VolumeSlider), new FrameworkPropertyMetadata(true));
        FocusVisualStyleProperty.OverrideMetadata(typeof(VolumeSlider), new FrameworkPropertyMetadata(null));
    }

    public double Peak
    {
        get => (double)GetValue(PeakProperty);
        set => SetValue(PeakProperty, value);
    }

    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public Brush? MutedBrush
    {
        get => (Brush?)GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? PeakBrush
    {
        get => (Brush?)GetValue(PeakBrushProperty);
        set => SetValue(PeakBrushProperty, value);
    }

    public Brush? ThumbBrush
    {
        get => (Brush?)GetValue(ThumbBrushProperty);
        set => SetValue(ThumbBrushProperty, value);
    }

    public Brush? ThumbStrokeBrush
    {
        get => (Brush?)GetValue(ThumbStrokeBrushProperty);
        set => SetValue(ThumbStrokeBrushProperty, value);
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(VolumeSlider),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override Size MeasureOverride(Size constraint) =>
        new(double.IsInfinity(constraint.Width) ? 120 : 0, 32);

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, centerY = ActualHeight / 2;
        if (width <= ThumbRadius * 2) return;

        // Transparent backdrop so the whole row height is clickable, not just the thin track.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, ActualHeight));

        double start = ThumbRadius, end = width - ThumbRadius;
        double range = Maximum - Minimum;
        double fraction = range > 0 ? Math.Clamp((Value - Minimum) / range, 0, 1) : 0;
        double thumbX = start + (end - start) * fraction;
        double trackLeft = start - 2, trackTop = centerY - TrackHeight / 2, radius = TrackHeight / 2;

        dc.DrawRoundedRectangle(TrackBrush, null,
            new Rect(trackLeft, trackTop, end + 2 - trackLeft, TrackHeight), radius, radius);

        double fillWidth = thumbX - trackLeft;
        if (fillWidth > 0)
        {
            dc.DrawRoundedRectangle(IsMuted ? MutedBrush : AccentBrush, null,
                new Rect(trackLeft, trackTop, fillWidth, TrackHeight), radius, radius);

            double peakWidth = IsMuted ? 0 : fillWidth * Math.Clamp(Peak, 0, 1);
            if (peakWidth > 1)
                dc.DrawRoundedRectangle(PeakBrush, null,
                    new Rect(trackLeft, trackTop, peakWidth, TrackHeight), radius, radius);
        }

        var center = new Point(thumbX, centerY);
        Brush? stroke = ThumbStrokeBrush;
        dc.DrawEllipse(ThumbBrush, stroke == null ? null : new Pen(stroke, 1), center, ThumbRadius, ThumbRadius);
        double hover = (double)GetValue(HoverProperty);
        double inner = IsMouseCaptured ? 4.0 : 4.6 + 1.6 * hover;
        dc.DrawEllipse(IsMuted ? MutedBrush : AccentBrush, null, center, inner, inner);

        if (_showFocus && IsKeyboardFocused && AccentBrush != null)
            dc.DrawEllipse(null, new Pen(AccentBrush, 1.5), center, ThumbRadius + 3, ThumbRadius + 3);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        AnimateHover(1);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        AnimateHover(0);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _showFocus = false;
        Focus();
        CaptureMouse();
        SetFromPoint(e.GetPosition(this));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) SetFromPoint(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Step(Math.Sign(e.Delta) * WheelStep);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left or Key.Down: Step(-1); break;
            case Key.Right or Key.Up: Step(1); break;
            case Key.PageDown: Step(-10); break;
            case Key.PageUp: Step(10); break;
            case Key.Home: Value = Minimum; break;
            case Key.End: Value = Maximum; break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _showFocus = InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    private void Step(double amount) => Value = Math.Clamp(Value + amount, Minimum, Maximum);

    private void SetFromPoint(Point p)
    {
        double start = ThumbRadius, end = ActualWidth - ThumbRadius;
        if (end <= start) return;
        double fraction = Math.Clamp((p.X - start) / (end - start), 0, 1);
        Value = Math.Round(Minimum + fraction * (Maximum - Minimum));
    }

    private void AnimateHover(double to) =>
        BeginAnimation(HoverProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(120)));
}
