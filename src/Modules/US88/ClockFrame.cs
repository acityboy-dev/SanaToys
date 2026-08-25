using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace US88.Core;

/// <summary>
/// Standby clock rendered on the host.
///
/// Digits are drawn as seven-segment shapes out of plain rectangles rather than
/// with text. Two reasons:
///   - WPF's font stack does not initialize reliably outside a real WPF app
///     (MS.Internal.FontCache throws in a plain console process), and a standby
///     screen must not depend on that
///   - a segment display stays legible on a small panel viewed from across a room
///
/// The clock is drawn into the rotated logical canvas, so the same rotation
/// setting that orients mirrored screen content also orients the clock.
/// </summary>
public static class ClockFrame
{
    /// <summary>
    /// Render the standby clock as a JPEG ready for <see cref="Us88Panel.PushJpeg"/>.
    /// </summary>
    /// <param name="now">Time to display.</param>
    /// <param name="rotation">Panel orientation.</param>
    /// <param name="showSeconds">Draw a seconds pair under the HH:MM block.</param>
    /// <param name="showDate">Draw YYYY-MM-DD under the time.</param>
    public static byte[] Render(DateTime now, PanelRotation rotation,
                                bool showSeconds = false, bool showDate = true,
                                int quality = JpegFrame.DefaultQuality)
    {
        var (cw, ch) = rotation.CanvasSize();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, cw, ch));

            // Lay the time out across the shorter dimension so the digits are as
            // large as they can be in either orientation.
            double digitH = Math.Min(ch * 0.30, cw * 0.34);
            double digitW = digitH * 0.58;
            double gap = digitW * 0.18;
            double colonW = digitW * 0.34;

            // HH:MM -> 4 digits + one colon
            double blockW = digitW * 4 + gap * 3 + colonW + gap * 2;
            double x = (cw - blockW) / 2.0;
            double y = ch * 0.5 - digitH / 2.0 - (showDate || showSeconds ? ch * 0.06 : 0);

            var fg = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xF0));
            var dim = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

            int hh = now.Hour, mm = now.Minute;
            x = DrawDigit(dc, hh / 10, x, y, digitW, digitH, fg, dim) + gap;
            x = DrawDigit(dc, hh % 10, x, y, digitW, digitH, fg, dim) + gap;
            x = DrawColon(dc, x, y, colonW, digitH, fg) + gap;
            x = DrawDigit(dc, mm / 10, x, y, digitW, digitH, fg, dim) + gap;
            x = DrawDigit(dc, mm % 10, x, y, digitW, digitH, fg, dim);

            if (showSeconds)
            {
                double sh = digitH * 0.42;
                double sw = sh * 0.58;
                double sgap = sw * 0.18;
                double totalW = sw * 2 + sgap;
                double sx = (cw - totalW) / 2.0;
                double sy = y + digitH + ch * 0.03;
                sx = DrawDigit(dc, now.Second / 10, sx, sy, sw, sh, fg, dim) + sgap;
                DrawDigit(dc, now.Second % 10, sx, sy, sw, sh, fg, dim);
            }

            if (showDate)
            {
                // Date as small segment digits: YYYY-MM-DD
                double dh = digitH * 0.26;
                double dw = dh * 0.58;
                double dgap = dw * 0.20;
                double dashW = dw * 0.6;
                double totalW = dw * 8 + dgap * 7 + (dashW + dgap * 2) * 2;
                double dx = (cw - totalW) / 2.0;
                double dy = showSeconds
                    ? y + digitH + ch * 0.03 + digitH * 0.42 + ch * 0.03
                    : y + digitH + ch * 0.05;

                foreach (var digit in SplitDigits(now.Year, 4))
                    dx = DrawDigit(dc, digit, dx, dy, dw, dh, fg, dim) + dgap;
                dx = DrawDash(dc, dx + dgap, dy, dashW, dh, fg) + dgap * 2;
                foreach (var digit in SplitDigits(now.Month, 2))
                    dx = DrawDigit(dc, digit, dx, dy, dw, dh, fg, dim) + dgap;
                dx = DrawDash(dc, dx + dgap, dy, dashW, dh, fg) + dgap * 2;
                foreach (var digit in SplitDigits(now.Day, 2))
                    dx = DrawDigit(dc, digit, dx, dy, dw, dh, fg, dim) + dgap;
            }
        }

        return RenderRotated(visual, cw, ch, rotation, quality);
    }

    /// <summary>
    /// Render a logical canvas into the panel's native 480x1920 frame, applying
    /// the rotation, and encode it as JPEG.
    /// </summary>
    public static byte[] RenderRotated(Visual content, int canvasWidth, int canvasHeight,
                                       PanelRotation rotation, int quality)
    {
        var host = new DrawingVisual();
        using (var dc = host.RenderOpen())
        {
            // Rotate about the canvas centre, then move that centre onto the
            // centre of the panel frame.
            var group = new TransformGroup();
            group.Children.Add(new RotateTransform((double)rotation,
                                                   canvasWidth / 2.0, canvasHeight / 2.0));
            group.Children.Add(new TranslateTransform(
                Us88Protocol.PanelWidth / 2.0 - canvasWidth / 2.0,
                Us88Protocol.PanelHeight / 2.0 - canvasHeight / 2.0));
            dc.PushTransform(group);
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None },
                             null, new Rect(0, 0, canvasWidth, canvasHeight));
            dc.Pop();
        }

        var target = new RenderTargetBitmap(Us88Protocol.PanelWidth, Us88Protocol.PanelHeight,
                                            96, 96, PixelFormats.Pbgra32);
        target.Render(host);
        return JpegFrame.Encode(target, quality);
    }

    private static IEnumerable<int> SplitDigits(int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
            yield return (value / (int)Math.Pow(10, i)) % 10;
    }

    // Seven-segment layout:
    //      aaa
    //     f   b
    //      ggg
    //     e   c
    //      ddd
    private static readonly bool[][] Segments =
    [
        [true,  true,  true,  true,  true,  true,  false], // 0
        [false, true,  true,  false, false, false, false], // 1
        [true,  true,  false, true,  true,  false, true ], // 2
        [true,  true,  true,  true,  false, false, true ], // 3
        [false, true,  true,  false, false, true,  true ], // 4
        [true,  false, true,  true,  false, true,  true ], // 5
        [true,  false, true,  true,  true,  true,  true ], // 6
        [true,  true,  true,  false, false, false, false], // 7
        [true,  true,  true,  true,  true,  true,  true ], // 8
        [true,  true,  true,  true,  false, true,  true ], // 9
    ];

    /// <summary>Draw one digit. Returns the right edge x.</summary>
    private static double DrawDigit(DrawingContext dc, int digit, double x, double y,
                                    double w, double h, Brush on, Brush off)
    {
        var seg = Segments[Math.Clamp(digit, 0, 9)];
        double t = Math.Max(2, h * 0.13);          // segment thickness
        double half = (h - t) / 2.0;

        // a: top horizontal
        Bar(dc, seg[0] ? on : off, x + t, y, w - 2 * t, t);
        // b: upper right vertical
        Bar(dc, seg[1] ? on : off, x + w - t, y + t, t, half - t);
        // c: lower right vertical
        Bar(dc, seg[2] ? on : off, x + w - t, y + half + t, t, half - t);
        // d: bottom horizontal
        Bar(dc, seg[3] ? on : off, x + t, y + h - t, w - 2 * t, t);
        // e: lower left vertical
        Bar(dc, seg[4] ? on : off, x, y + half + t, t, half - t);
        // f: upper left vertical
        Bar(dc, seg[5] ? on : off, x, y + t, t, half - t);
        // g: middle horizontal
        Bar(dc, seg[6] ? on : off, x + t, y + half, w - 2 * t, t);

        return x + w;
    }

    private static double DrawColon(DrawingContext dc, double x, double y,
                                    double w, double h, Brush on)
    {
        double d = Math.Max(2, h * 0.11);
        double cx = x + (w - d) / 2.0;
        Bar(dc, on, cx, y + h * 0.30 - d / 2, d, d);
        Bar(dc, on, cx, y + h * 0.70 - d / 2, d, d);
        return x + w;
    }

    private static double DrawDash(DrawingContext dc, double x, double y,
                                   double w, double h, Brush on)
    {
        double t = Math.Max(2, h * 0.13);
        Bar(dc, on, x, y + (h - t) / 2.0, w, t);
        return x + w;
    }

    private static void Bar(DrawingContext dc, Brush brush, double x, double y,
                            double w, double h)
    {
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(brush, null, new Rect(x, y, w, h));
    }
}
