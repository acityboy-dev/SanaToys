using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using US88.Core.Capture;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace US88Control.App;

/// <summary>
/// Full-virtual-desktop overlay for dragging out a capture region.
///
/// Coordinates are the subtle part. WPF works in device-independent units, but the
/// capture region has to be in physical pixels, because that is what BitBlt and
/// Desktop Duplication use. On a machine with display scaling the two differ, so
/// this window is made per-monitor DPI aware and converts on the way out.
/// </summary>
public partial class RegionSelectWindow : Window
{
    private Point _start;
    private bool _dragging;

    /// <summary>Selected region in physical desktop pixels, or null if cancelled.</summary>
    public CaptureRegion? Selection { get; private set; }

    public RegionSelectWindow()
    {
        InitializeComponent();

        // Cover every monitor, including those at negative coordinates.
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        _virtualOrigin = new Point(vx, vy);
        Left = vx;
        Top = vy;
        Width = vw;
        Height = vh;

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        Loaded += (_, _) => { Activate(); Focus(); };
    }

    private readonly Point _virtualOrigin;

    /// <summary>
    /// Scale from WPF units to physical pixels for this window. With
    /// PerMonitorV2 awareness the window's own transform reports the factor.
    /// </summary>
    private (double X, double Y) DpiScale
    {
        get
        {
            var src = PresentationSource.FromVisual(this);
            var m = src?.CompositionTarget?.TransformToDevice;
            return (m?.M11 ?? 1.0, m?.M22 ?? 1.0);
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(Root);
        _dragging = true;
        SelectionRect.Visibility = Visibility.Visible;
        UpdateRect(_start);
        HintBox.Visibility = Visibility.Collapsed;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        UpdateRect(e.GetPosition(Root));
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;

        var end = e.GetPosition(Root);
        var (sx, sy) = DpiScale;

        double x = Math.Min(_start.X, end.X), y = Math.Min(_start.Y, end.Y);
        double w = Math.Abs(end.X - _start.X), h = Math.Abs(end.Y - _start.Y);

        // Ignore a click without a drag: it is almost always a mis-click, and a
        // 1-pixel region would silently produce a useless capture.
        if (w < 8 || h < 8)
        {
            DialogResult = false;
            Close();
            return;
        }

        Selection = new CaptureRegion(
            (int)Math.Round(_virtualOrigin.X + x * sx),
            (int)Math.Round(_virtualOrigin.Y + y * sy),
            Math.Max(1, (int)Math.Round(w * sx)),
            Math.Max(1, (int)Math.Round(h * sy)));

        DialogResult = true;
        Close();
    }

    private void UpdateRect(Point current)
    {
        double x = Math.Min(_start.X, current.X), y = Math.Min(_start.Y, current.Y);
        double w = Math.Abs(current.X - _start.X), h = Math.Abs(current.Y - _start.Y);
        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = w;
        SelectionRect.Height = h;

        var (sx, sy) = DpiScale;
        CoordText.Text = $"{(int)Math.Round(w * sx)}x{(int)Math.Round(h * sy)}" +
                         $"+{(int)Math.Round(_virtualOrigin.X + x * sx)}" +
                         $"+{(int)Math.Round(_virtualOrigin.Y + y * sy)}";
        HintBox.Visibility = Visibility.Visible;
        Canvas.SetLeft(HintBox, Math.Max(0, x));
        Canvas.SetTop(HintBox, Math.Max(0, y - 54));
    }

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
