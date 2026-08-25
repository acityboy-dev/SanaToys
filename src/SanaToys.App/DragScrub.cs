using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

// The project references WinForms for the tray icon, so these names are ambiguous
// without an alias.
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace US88Control.App;

/// <summary>
/// Drag a label sideways to change the number next to it, the way Unity's inspector
/// works.
///
/// Typing into a four-character box to nudge a capture region by ten pixels is a poor
/// way to find an alignment, and it was the only way this window offered. Dragging gives
/// continuous adjustment without giving up the box, which is still there for exact
/// values.
///
/// Attach it to the label, not the field:
///
///     &lt;TextBlock Text="W" app:DragScrub.Target="{Binding ElementName=RegionW}" /&gt;
///
/// The target may be a <see cref="TextBox"/> or anything deriving from
/// <see cref="RangeBase"/> (the sliders). Sliders update live, because that is cheap and
/// they already behave that way when dragged directly. Text boxes update their text live
/// but only commit when the drag ends: committing a capture region on every pixel would
/// tear down and rebuild the capture source dozens of times per drag.
/// </summary>
public static class DragScrub
{
    /// <summary>The control whose value this label drives.</summary>
    public static readonly DependencyProperty TargetProperty =
        DependencyProperty.RegisterAttached(
            "Target", typeof(FrameworkElement), typeof(DragScrub),
            new PropertyMetadata(null, OnTargetChanged));

    public static void SetTarget(DependencyObject o, FrameworkElement? v) => o.SetValue(TargetProperty, v);
    public static FrameworkElement? GetTarget(DependencyObject o) => (FrameworkElement?)o.GetValue(TargetProperty);

    /// <summary>Value change per drag increment. Shift multiplies it by ten.</summary>
    public static readonly DependencyProperty StepProperty =
        DependencyProperty.RegisterAttached("Step", typeof(double), typeof(DragScrub),
                                           new PropertyMetadata(1.0));

    public static void SetStep(DependencyObject o, double v) => o.SetValue(StepProperty, v);
    public static double GetStep(DependencyObject o) => (double)o.GetValue(StepProperty);

    /// <summary>Lower bound for text-box targets. NaN leaves it unbounded.</summary>
    public static readonly DependencyProperty MinProperty =
        DependencyProperty.RegisterAttached("Min", typeof(double), typeof(DragScrub),
                                           new PropertyMetadata(double.NaN));

    public static void SetMin(DependencyObject o, double v) => o.SetValue(MinProperty, v);
    public static double GetMin(DependencyObject o) => (double)o.GetValue(MinProperty);

    /// <summary>Upper bound for text-box targets. NaN leaves it unbounded.</summary>
    public static readonly DependencyProperty MaxProperty =
        DependencyProperty.RegisterAttached("Max", typeof(double), typeof(DragScrub),
                                           new PropertyMetadata(double.NaN));

    public static void SetMax(DependencyObject o, double v) => o.SetValue(MaxProperty, v);
    public static double GetMax(DependencyObject o) => (double)o.GetValue(MaxProperty);

    /// <summary>
    /// Wrap past the bounds instead of stopping at them. The LED ring alignment is a
    /// position on a circle, so 59 + 1 is 0.
    /// </summary>
    public static readonly DependencyProperty WrapProperty =
        DependencyProperty.RegisterAttached("Wrap", typeof(bool), typeof(DragScrub),
                                           new PropertyMetadata(false));

    public static void SetWrap(DependencyObject o, bool v) => o.SetValue(WrapProperty, v);
    public static bool GetWrap(DependencyObject o) => (bool)o.GetValue(WrapProperty);

    /// <summary>Pixels of travel per increment. Fine enough to aim, coarse enough to hold still.</summary>
    private const double PixelsPerStep = 4.0;

    private static void OnTargetChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement label) return;

        // The plain horizontal resize cursor. ScrollWE, the four-headed scroll one, was
        // busier than this interaction deserves.
        label.Cursor = System.Windows.Input.Cursors.SizeWE;
        // A hit-testable background: a TextBlock with no background does not receive
        // mouse events over the gaps between its glyphs.
        if (label is TextBlock { Background: null } tb) tb.Background = System.Windows.Media.Brushes.Transparent;

        label.MouseLeftButtonDown -= OnDown;
        label.MouseMove -= OnMove;
        label.MouseLeftButtonUp -= OnUp;
        label.MouseLeftButtonDown += OnDown;
        label.MouseMove += OnMove;
        label.MouseLeftButtonUp += OnUp;
    }

    // One drag at a time, and it belongs to whichever label captured the mouse.
    private static FrameworkElement? _active;
    private static Point _origin;
    private static double _startValue;

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement label) return;
        var target = GetTarget(label);
        if (target is null) return;
        if (!TryRead(target, out double value)) return;

        _active = label;
        _origin = e.GetPosition(null);
        _startValue = value;
        label.CaptureMouse();
        e.Handled = true;
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        if (!ReferenceEquals(sender, _active) || _active is null) return;
        var target = GetTarget(_active);
        if (target is null) return;

        double step = GetStep(_active);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) step *= 10;

        double dx = e.GetPosition(null).X - _origin.X;
        double value = _startValue + Math.Round(dx / PixelsPerStep) * step;
        Write(target, _active, value);
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(sender, _active) || _active is null) return;
        var label = _active;
        _active = null;
        label.ReleaseMouseCapture();

        // Text boxes deferred their commit until now; reuse the window's own LostFocus
        // handler so the apply path is exactly the one typing a value takes.
        if (GetTarget(label) is TextBox box)
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
    }

    private static bool TryRead(FrameworkElement target, out double value)
    {
        switch (target)
        {
            case RangeBase range:
                value = range.Value;
                return true;
            case TextBox box:
                return double.TryParse(box.Text.Trim(), NumberStyles.Integer | NumberStyles.AllowLeadingSign,
                                       CultureInfo.InvariantCulture, out value);
            default:
                value = 0;
                return false;
        }
    }

    private static void Write(FrameworkElement target, FrameworkElement label, double value)
    {
        switch (target)
        {
            case RangeBase range:
                // The slider carries its own bounds; honour those rather than Min/Max.
                range.Value = Math.Clamp(value, range.Minimum, range.Maximum);
                break;

            case TextBox box:
                double min = GetMin(label), max = GetMax(label);
                if (!double.IsNaN(min) && !double.IsNaN(max))
                {
                    if (GetWrap(label))
                    {
                        double span = max - min + 1;
                        value = min + ((value - min) % span + span) % span;
                    }
                    else
                    {
                        value = Math.Clamp(value, min, max);
                    }
                }
                box.Text = ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
                break;
        }
    }
}
