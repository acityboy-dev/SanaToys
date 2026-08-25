using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace US88.Core;

/// <summary>
/// JPEG encoding for panel frames, and a self-describing test pattern.
///
/// Uses WIC (System.Windows.Media.Imaging) rather than System.Drawing so there is
/// no NuGet dependency and the same code path serves the WPF application.
/// </summary>
public static class JpegFrame
{
    /// <summary>
    /// Captured frames were quality-95-ish 480x1920 YCbCr JPEGs. 90 keeps the
    /// payload comfortably under the largest observed transfer while staying
    /// visually clean.
    /// </summary>
    public const int DefaultQuality = 90;

    /// <summary>Encode a BGRA32 buffer of panel dimensions to JPEG.</summary>
    public static byte[] EncodeBgra32(byte[] bgra, int width, int height,
                                      int quality = DefaultQuality)
    {
        int stride = width * 4;
        if (bgra.Length < stride * height)
            throw new ArgumentException("buffer smaller than width*height*4", nameof(bgra));

        var source = BitmapSource.Create(width, height, 96, 96,
                                         PixelFormats.Bgra32, null, bgra, stride);
        return Encode(source, quality);
    }

    public static byte[] Encode(BitmapSource source, int quality = DefaultQuality)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// A calibration card for the panel: it identifies the orientation unambiguously and
    /// shows up scaling, colour and liveness problems.
    ///
    /// Orientation is encoded three times over, because one marker leaves cases
    /// indistinguishable. Four differently coloured corner brackets pin down all four
    /// rotations AND separate a rotation from a mirror image, which matters here: the
    /// device applies a 180 flip of its own at some settings, and a pattern with only a
    /// top/bottom marker cannot tell "rotated" from "flipped". A red band with an arrow
    /// marks the top, a blue band the bottom, and edge stripes mark left and right.
    ///
    /// The measurement elements:
    ///
    ///   - colour bars, for channel order and saturation
    ///   - a smooth ramp and a stepped wedge, for banding and black/white clipping
    ///   - a hue ring around a true circle: the ring covers colour, and any aspect-ratio
    ///     error turns both into ovals, which is the fastest way to catch a wrong
    ///     capture region
    ///   - a line wedge at 1, 2 and 3 pixel pitch, which greys out where the scaler is
    ///     losing detail
    ///   - a registration grid down the lower half, for geometry across the whole panel
    ///   - a frame counter in binary and a marker walking a graduated track, so a frozen
    ///     or repeating stream is obvious without reading a number
    ///
    /// Antialiasing is left ON. An earlier version disabled it for the whole visual to
    /// keep hairlines crisp, which also turned every circle and the arrow into
    /// staircases. Axis-aligned elements are drawn on integer pixel boundaries instead,
    /// which is crisp either way, and the curves get to be smooth.
    ///
    /// Draws no text: WPF's font stack does not initialize reliably in a plain console
    /// process (US88TestSender is one), and a test pattern must not depend on it.
    /// Everything here is geometry.
    /// </summary>
    public static byte[] TestPattern(int frameNumber,
                                     int width = Us88Protocol.PanelWidth,
                                     int height = Us88Protocol.PanelHeight)
        => Encode(TestPatternBitmap(frameNumber, width, height));

    /// <summary>
    /// The same card as <see cref="TestPattern"/>, before encoding.
    ///
    /// The panel applies a 180 degree flip of its own at some rotation settings, so the
    /// card sometimes has to be turned before it is sent. That needs pixels, not a JPEG.
    /// </summary>
    public static BitmapSource TestPatternBitmap(int frameNumber,
                                                 int width = Us88Protocol.PanelWidth,
                                                 int height = Us88Protocol.PanelHeight)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double bandH = Math.Round(height * 0.034);
            double edgeW = Math.Round(width * 0.030);
            double left = Math.Round(width * 0.10);
            double contentW = Math.Round(width * 0.80);
            double right = left + contentW;

            // A faint vertical gradient rather than flat black: it reveals banding in the
            // panel itself, which flat fill hides.
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(14, 16, 21),
                                                     Color.FromRgb(8, 9, 12), 90),
                             null, new Rect(0, 0, width, height));

            // ---- orientation ------------------------------------------------
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(255, 40, 40),
                                                     Color.FromRgb(206, 0, 0), 90),
                             null, new Rect(0, 0, width, bandH));
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(30, 80, 255),
                                                     Color.FromRgb(0, 30, 190), 90),
                             null, new Rect(0, height - bandH, width, bandH));
            dc.DrawRectangle(Brushes.Lime, null, new Rect(0, bandH, edgeW, height - bandH * 2));
            dc.DrawRectangle(Brushes.Magenta, null,
                             new Rect(width - edgeW, bandH, edgeW, height - bandH * 2));

            // An arrow in the top band: "this edge is up", independent of band colour.
            double ah = bandH * 0.58, aw = ah * 1.6, acx = width / 2.0, acy = bandH / 2.0;
            var arrow = new StreamGeometry();
            using (var gc = arrow.Open())
            {
                gc.BeginFigure(new Point(acx, acy - ah / 2), isFilled: true, isClosed: true);
                gc.LineTo(new Point(acx + aw / 2, acy + ah / 2), true, true);
                gc.LineTo(new Point(acx, acy + ah * 0.22), true, true);
                gc.LineTo(new Point(acx - aw / 2, acy + ah / 2), true, true);
            }
            arrow.Freeze();
            dc.DrawGeometry(Brushes.White, null, arrow);

            // A ring in the bottom band, so the two ends never read alike.
            dc.DrawEllipse(null, new Pen(Brushes.White, 3),
                           new Point(width / 2.0, height - bandH / 2.0), bandH * 0.26, bandH * 0.26);

            DrawBracket(dc, Brushes.Red, left, bandH + 16, +1, +1, contentW);
            DrawBracket(dc, Brushes.Yellow, right, bandH + 16, -1, +1, contentW);
            DrawBracket(dc, Brushes.Lime, left, height - bandH - 16, +1, -1, contentW);
            DrawBracket(dc, Brushes.DeepSkyBlue, right, height - bandH - 16, -1, -1, contentW);

            // ---- colour bars ------------------------------------------------
            double y = Math.Round(height * 0.088);
            Color[] bars =
            [
                Color.FromRgb(255, 255, 255), Color.FromRgb(255, 255, 0),
                Color.FromRgb(0, 255, 255), Color.FromRgb(0, 255, 0),
                Color.FromRgb(255, 0, 255), Color.FromRgb(255, 0, 0),
                Color.FromRgb(0, 0, 255), Color.FromRgb(10, 10, 10),
            ];
            double barH = Math.Round(height * 0.046);
            dc.PushClip(new RectangleGeometry(new Rect(left, y, contentW, barH), 6, 6));
            for (int i = 0; i < bars.Length; i++)
            {
                double bx = left + Math.Round(contentW * i / bars.Length);
                double bw = left + Math.Round(contentW * (i + 1) / bars.Length) - bx;
                dc.DrawRectangle(new SolidColorBrush(bars[i]), null, new Rect(bx, y, bw, barH));
            }
            dc.Pop();

            // ---- smooth ramp, then a stepped wedge --------------------------
            y += barH + Math.Round(height * 0.011);
            double rampH = Math.Round(height * 0.024);
            dc.PushClip(new RectangleGeometry(new Rect(left, y, contentW, rampH), 5, 5));
            dc.DrawRectangle(new LinearGradientBrush(Colors.Black, Colors.White, 0), null,
                             new Rect(left, y, contentW, rampH));
            dc.Pop();

            y += rampH + 4;
            const int steps = 11;
            double wedgeH = Math.Round(height * 0.019);
            dc.PushClip(new RectangleGeometry(new Rect(left, y, contentW, wedgeH), 5, 5));
            for (int i = 0; i < steps; i++)
            {
                byte v = (byte)Math.Round(255.0 * i / (steps - 1));
                double sx = left + Math.Round(contentW * i / steps);
                double sw = left + Math.Round(contentW * (i + 1) / steps) - sx;
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(v, v, v)), null,
                                 new Rect(sx, y, sw, wedgeH));
            }
            dc.Pop();

            // ---- hue ring around a geometry circle ---------------------------
            y += wedgeH + Math.Round(height * 0.024);
            double d = contentW * 0.92;
            double cx = width / 2.0, cy = y + d / 2, outer = d / 2;
            double ringT = Math.Round(d * 0.085);

            // Twelve wedges of a donut: cheaper than a conic brush and it reads as a
            // colour wheel at this size.
            for (int i = 0; i < 60; i++)
            {
                double a0 = i * 6 * Math.PI / 180 - Math.PI / 2;
                double a1 = (i + 1) * 6 * Math.PI / 180 - Math.PI / 2 + 0.012;
                var (r8, g8, b8) = HueToRgb(i * 6);
                var seg = new StreamGeometry();
                using (var gc = seg.Open())
                {
                    gc.BeginFigure(new Point(cx + Math.Cos(a0) * outer, cy + Math.Sin(a0) * outer),
                                   true, true);
                    gc.ArcTo(new Point(cx + Math.Cos(a1) * outer, cy + Math.Sin(a1) * outer),
                             new Size(outer, outer), 0, false, SweepDirection.Clockwise, true, true);
                    gc.LineTo(new Point(cx + Math.Cos(a1) * (outer - ringT),
                                        cy + Math.Sin(a1) * (outer - ringT)), true, true);
                    gc.ArcTo(new Point(cx + Math.Cos(a0) * (outer - ringT),
                                       cy + Math.Sin(a0) * (outer - ringT)),
                             new Size(outer - ringT, outer - ringT), 0, false,
                             SweepDirection.Counterclockwise, true, true);
                }
                seg.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(r8, g8, b8)), null, seg);
            }

            double inner = outer - ringT - Math.Round(d * 0.035);
            var hair = new Pen(new SolidColorBrush(Color.FromRgb(120, 132, 150)), 1);
            var brightPen = new Pen(Brushes.White, 1.6);
            dc.DrawEllipse(null, brightPen, new Point(cx, cy), inner, inner);
            dc.DrawEllipse(null, hair, new Point(cx, cy), inner * 0.55, inner * 0.55);
            dc.DrawLine(hair, new Point(cx - inner, cy), new Point(cx + inner, cy));
            dc.DrawLine(hair, new Point(cx, cy - inner), new Point(cx, cy + inner));
            double diag = inner * 0.7071;
            dc.DrawLine(hair, new Point(cx - diag, cy - diag), new Point(cx + diag, cy + diag));
            dc.DrawLine(hair, new Point(cx + diag, cy - diag), new Point(cx - diag, cy + diag));

            // Ticks every 15 degrees on the inner circle, for rotation read-off.
            for (int i = 0; i < 24; i++)
            {
                double a = i * 15 * Math.PI / 180;
                double t0 = i % 6 == 0 ? inner * 0.86 : inner * 0.93;
                dc.DrawLine(hair,
                            new Point(cx + Math.Cos(a) * t0, cy + Math.Sin(a) * t0),
                            new Point(cx + Math.Cos(a) * inner, cy + Math.Sin(a) * inner));
            }

            // ---- resolution wedge -------------------------------------------
            y = cy + outer + Math.Round(height * 0.020);
            double wedgeBlockH = Math.Round(height * 0.030);
            double groupW = Math.Round(contentW / 3);
            for (int gi = 0; gi < 3; gi++)
            {
                int barW = gi + 1;                  // 1, 2, 3 px on, the same off
                double gx = left + gi * groupW;
                for (double x = gx; x + barW <= gx + groupW - 1; x += barW * 2)
                    dc.DrawRectangle(Brushes.White, null, new Rect(x, y, barW, wedgeBlockH));
                Outline(dc, new Rect(gx, y, groupW, wedgeBlockH));
            }

            // ---- frame counter, as dots -------------------------------------
            y += wedgeBlockH + Math.Round(height * 0.016);
            double dotR = Math.Round(contentW * 0.022);
            double pitch = contentW / 8;
            for (int bit = 0; bit < 8; bit++)
            {
                bool set = ((frameNumber >> (7 - bit)) & 1) != 0;
                var c = new Point(left + pitch * (bit + 0.5), y + dotR);
                dc.DrawEllipse(set ? Brushes.White : null, hair, c, dotR, dotR);
            }

            // ---- registration grid ------------------------------------------
            y += dotR * 2 + Math.Round(height * 0.016);
            double gridH = Math.Round(height * 0.30);
            var dim = new SolidColorBrush(Color.FromRgb(48, 55, 68));
            var lit = new SolidColorBrush(Color.FromRgb(112, 124, 142));
            const int cell = 24;
            for (double gx = 0; gx <= contentW; gx += cell)
                dc.DrawRectangle(((int)(gx / cell) % 4 == 0) ? lit : dim, null,
                                 new Rect(left + Math.Round(gx), y, 1, gridH));
            for (double gy = 0; gy <= gridH; gy += cell)
                dc.DrawRectangle(((int)(gy / cell) % 4 == 0) ? lit : dim, null,
                                 new Rect(left, y + Math.Round(gy), contentW, 1));
            Outline(dc, new Rect(left, y, contentW, gridH));

            // ---- liveness track ---------------------------------------------
            y += gridH + Math.Round(height * 0.016);
            double trackH = height - bandH - 16 - y;
            const int slots = 16;
            double slotH = trackH / slots;
            Outline(dc, new Rect(left, y, contentW, trackH));
            for (int i = 1; i < slots; i++)
            {
                double ty = Math.Round(y + i * slotH);
                bool major = i % 4 == 0;
                double len = major ? contentW : contentW * 0.16;
                dc.DrawRectangle(major ? lit : dim, null, new Rect(left, ty, len, 1));
                if (!major)
                    dc.DrawRectangle(dim, null, new Rect(left + contentW - len, ty, len, 1));
            }
            var slot = new Rect(left + 4, Math.Round(y + (frameNumber % slots) * slotH) + 2,
                                contentW - 8, Math.Max(3, slotH - 4));
            dc.DrawRoundedRectangle(
                new LinearGradientBrush(Color.FromRgb(255, 190, 60), Color.FromRgb(255, 130, 0), 90),
                null, slot, 3, 3);
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    /// <summary>BGRA32 pixels of the card, for callers that need to transform it.</summary>
    public static (byte[] Bgra, int Width, int Height, int Stride) TestPatternPixels(
        int frameNumber,
        int width = Us88Protocol.PanelWidth,
        int height = Us88Protocol.PanelHeight)
    {
        var bmp = new FormatConvertedBitmap(
            TestPatternBitmap(frameNumber, width, height), PixelFormats.Bgra32, null, 0);
        int stride = width * 4;
        var bgra = new byte[stride * height];
        bmp.CopyPixels(bgra, stride, 0);
        return (bgra, width, height, stride);
    }

    /// <summary>Fully saturated, full value hue, for the colour ring.</summary>
    private static (byte R, byte G, byte B) HueToRgb(double degrees)
    {
        double h = ((degrees % 360) + 360) % 360 / 60.0;
        double x = 1 - Math.Abs(h % 2 - 1);
        (double r, double g, double b) = (int)h switch
        {
            0 => (1.0, x, 0.0),
            1 => (x, 1.0, 0.0),
            2 => (0.0, 1.0, x),
            3 => (0.0, x, 1.0),
            4 => (x, 0.0, 1.0),
            _ => (1.0, 0.0, x),
        };
        return ((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    /// <summary>Hairline box around a measurement block, so its extent is unambiguous.</summary>
    private static void Outline(DrawingContext dc, Rect rect) =>
        dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(90, 100, 116)), 1), rect);

    /// <summary>
    /// An L-shaped corner mark. <paramref name="sx"/> and <paramref name="sy"/> point the
    /// arms inwards, so one routine serves all four corners.
    /// </summary>
    private static void DrawBracket(DrawingContext dc, Brush brush, double x, double y,
                                    int sx, int sy, double contentW)
    {
        double len = Math.Round(contentW * 0.17);
        double t = 4;
        dc.DrawRectangle(brush, null,
                         new Rect(sx > 0 ? x : x - len, sy > 0 ? y : y - t, len, t));
        dc.DrawRectangle(brush, null,
                         new Rect(sx > 0 ? x : x - t, sy > 0 ? y : y - len, t, len));
    }
}
