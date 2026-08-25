using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace US88.Core.Capture;

/// <summary>How captured content is fitted to the panel.</summary>
public enum ScalingMode
{
    /// <summary>Stretch to fill. Uses every panel pixel, distorts aspect.</summary>
    Stretch,
    /// <summary>Preserve aspect, letterbox with black. Nothing is cut off.</summary>
    Fit,
    /// <summary>Preserve aspect, fill the panel, crop the overflow.</summary>
    Fill,
}

/// <summary>
/// Turns a captured BGRA frame into a 480x1920 JPEG for the panel.
///
/// Rotation, scaling and letterboxing are done by direct resampling into a reused
/// buffer, NOT by WPF rendering. The first version used a RenderTargetBitmap and
/// measured 46 ms per frame with 451 KiB allocated -- WPF's software renderer has
/// to composite a 3.7 MB surface every frame, which caps the pipeline around
/// 13 fps and feeds the collector continuously. Resampling directly costs a few
/// milliseconds and allocates nothing per frame except the JPEG itself, which has
/// to be a fresh array because it is handed to the USB layer.
///
/// Sampling is nearest-neighbour by design: the source is a screen region being
/// minified onto a small panel, the panel is physically tiny, and a separable
/// index table makes the inner loop a pair of lookups plus a 4-byte copy.
/// </summary>
public sealed class FrameComposer : IDisposable
{
    private readonly byte[] _dst =
        new byte[Us88Protocol.PanelWidth * Us88Protocol.PanelHeight * 4];
    private readonly WriteableBitmap _dstBitmap =
        new(Us88Protocol.PanelWidth, Us88Protocol.PanelHeight, 96, 96, PixelFormats.Bgra32, null);
    private readonly MemoryStream _encodeBuffer = new(128 * 1024);

    // Separable panel->buffer tables, rebuilt only when the geometry changes. Each entry
    // is an index into whichever buffer feeds the blit -- the captured frame for nearest
    // sampling, the pre-scaled intermediate for smooth. -1 means "outside the image",
    // which is drawn black.
    private int[] _tableRow = [];      // one entry per panel row
    private int[] _tableCol = [];      // one entry per panel column
    private bool _swapAxes;

    // Smooth path: separable filter weights, and the buffers its two passes use.
    private int _destW, _destH;
    private int _tapsX, _tapsY;
    private int[] _wxIdx = [], _wxWt = [];
    private int[] _wyIdx = [], _wyWt = [];
    private byte[] _temp = [];         // destW x srcH, after the horizontal pass
    private byte[] _scaled = [];       // destW x destH, ready to blit
    private int[] _acc = [];           // one output row of BGR accumulators

    private int _geoSrcW, _geoSrcH;
    private PanelRotation _geoRotation = (PanelRotation)(-1);
    private ScalingMode _geoScaling = (ScalingMode)(-1);
    private bool _geoSmooth;

    /// <summary>
    /// Filtered resampling instead of nearest-neighbour.
    ///
    /// The filter width follows the scale factor, which is the part that matters here.
    /// A fixed four-tap bilinear only looks at two source pixels per axis, so reducing
    /// a 3840-wide region to 480 would read two pixels out of every eight and throw the
    /// rest away -- aliasing, not smoothing, and worse than nearest-neighbour on text.
    /// A tent kernel of radius max(1, scale) averages the whole footprint when
    /// minifying and degrades to ordinary bilinear when magnifying.
    ///
    /// Cost scales with the reduction: roughly one tap per axis per source pixel
    /// covered. At 1:1 or 2:1 it is close to free; at 8:1 it is several times the
    /// nearest-neighbour path. Off by default, offered in the UI.
    /// </summary>
    public bool Smooth { get; set; }

    public PanelRotation Rotation { get; set; } = PanelRotation.None;
    public ScalingMode Scaling { get; set; } = ScalingMode.Fill;
    public int Quality { get; set; } = JpegFrame.DefaultQuality;

    /// <summary>Last composed JPEG size, for the status UI.</summary>
    public int LastJpegBytes { get; private set; }

    /// <summary>
    /// The composed 480x1920 BGRA frame, i.e. exactly what the panel is showing.
    ///
    /// Exposed for ambient lighting. Sampling the raw capture instead would spread the
    /// LEDs around the SOURCE region's perimeter, and unless that region happens to be
    /// 1:4 the per-edge counts come out wrong -- which is why the ring did not line up
    /// with the screen. The composed frame also already has rotation, scaling and
    /// letterboxing applied, so the correspondence is exact.
    /// </summary>
    public ReadOnlySpan<byte> OutputBuffer => _dst;

    /// <summary>Stride of <see cref="OutputBuffer"/>.</summary>
    public int OutputStride => Us88Protocol.PanelWidth * 4;

    public byte[] Compose(in CapturedFrame frame)
    {
        if (!frame.IsValid) throw new ArgumentException("invalid frame", nameof(frame));

        EnsureGeometry(frame.Width, frame.Height);
        Resample(frame);

        _dstBitmap.WritePixels(
            new Int32Rect(0, 0, Us88Protocol.PanelWidth, Us88Protocol.PanelHeight),
            _dst, Us88Protocol.PanelWidth * 4, 0);

        _encodeBuffer.SetLength(0);
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(Quality, 1, 100) };
        encoder.Frames.Add(BitmapFrame.Create(_dstBitmap));
        encoder.Save(_encodeBuffer);

        var jpeg = _encodeBuffer.ToArray();
        LastJpegBytes = jpeg.Length;
        return jpeg;
    }

    private unsafe void Resample(in CapturedFrame frame)
    {
        if (Smooth && _destW > 0 && _destH > 0)
        {
            BuildScaled(frame);
            Blit(_scaled, _destW * 4);
        }
        else
        {
            Blit(frame.Buffer, frame.Stride);
        }
    }

    /// <summary>
    /// Copy from a source buffer into the panel buffer through the coordinate tables.
    ///
    /// This is the only place rotation and letterboxing are applied, so both sampling
    /// modes share it: nearest passes the captured frame, smooth passes its already
    /// scaled intermediate, and neither has to know about orientation.
    /// </summary>
    private unsafe void Blit(byte[] source, int stride)
    {
        int panelW = Us88Protocol.PanelWidth, panelH = Us88Protocol.PanelHeight;
        fixed (byte* srcBase = source)
        fixed (byte* dstBase = _dst)
        fixed (int* rowTable = _tableRow)
        fixed (int* colTable = _tableCol)
        {
            for (int y = 0; y < panelH; y++)
            {
                uint* dst = (uint*)(dstBase + (long)y * panelW * 4);
                int a = rowTable[y];
                if (a < 0)
                {
                    for (int x = 0; x < panelW; x++) dst[x] = 0xFF000000;
                    continue;
                }

                if (!_swapAxes)
                {
                    // Panel rows map to source rows, so one scanline feeds the whole row
                    // and the inner loop is a column lookup.
                    uint* srcRow = (uint*)(srcBase + (long)a * stride);
                    for (int x = 0; x < panelW; x++)
                    {
                        int c = colTable[x];
                        dst[x] = c < 0 ? 0xFF000000 : srcRow[c];
                    }
                }
                else
                {
                    // Rotated 90/270: a panel row walks DOWN a source column.
                    for (int x = 0; x < panelW; x++)
                    {
                        int r = colTable[x];
                        dst[x] = r < 0
                            ? 0xFF000000
                            : *(uint*)(srcBase + (long)r * stride + (long)a * 4);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Scale the captured frame into <see cref="_scaled"/> with a separable tent filter.
    ///
    /// Two passes rather than one: filtering both axes at once costs tapsX * tapsY per
    /// output pixel, while a horizontal pass followed by a vertical one costs
    /// tapsX + tapsY. At an 8:1 reduction that is 18 taps per pixel instead of 81.
    /// </summary>
    private unsafe void BuildScaled(in CapturedFrame frame)
    {
        int srcH = frame.Height;

        // ---- horizontal: source -> _temp (destW x srcH) ----
        fixed (byte* srcBase = frame.Buffer)
        fixed (byte* tmpBase = _temp)
        fixed (int* wIdx = _wxIdx)
        fixed (int* wWt = _wxWt)
        {
            for (int y = 0; y < srcH; y++)
            {
                byte* srcRow = srcBase + (long)y * frame.Stride;
                byte* tmpRow = tmpBase + (long)y * _destW * 4;
                for (int dx = 0; dx < _destW; dx++)
                {
                    int baseIdx = dx * _tapsX;
                    int b = 0, g = 0, r = 0;
                    for (int t = 0; t < _tapsX; t++)
                    {
                        int w = wWt[baseIdx + t];
                        if (w == 0) continue;
                        byte* px = srcRow + (long)wIdx[baseIdx + t] * 4;
                        b += px[0] * w;
                        g += px[1] * w;
                        r += px[2] * w;
                    }
                    byte* outPx = tmpRow + dx * 4;
                    outPx[0] = (byte)(b >> 8);
                    outPx[1] = (byte)(g >> 8);
                    outPx[2] = (byte)(r >> 8);
                    outPx[3] = 0xFF;
                }
            }
        }

        // ---- vertical: _temp -> _scaled (destW x destH) ----
        //
        // Taps are the outer loop so each pass over a row is sequential in memory;
        // making dx the outer loop would jump between rows for every pixel.
        fixed (byte* tmpBase = _temp)
        fixed (byte* outBase = _scaled)
        fixed (int* wIdx = _wyIdx)
        fixed (int* wWt = _wyWt)
        fixed (int* accBase = _acc)
        {
            for (int dy = 0; dy < _destH; dy++)
            {
                int baseIdx = dy * _tapsY;
                new Span<int>(accBase, _destW * 3).Clear();

                for (int t = 0; t < _tapsY; t++)
                {
                    int w = wWt[baseIdx + t];
                    if (w == 0) continue;
                    byte* row = tmpBase + (long)wIdx[baseIdx + t] * _destW * 4;
                    for (int dx = 0; dx < _destW; dx++)
                    {
                        byte* px = row + dx * 4;
                        int a = dx * 3;
                        accBase[a] += px[0] * w;
                        accBase[a + 1] += px[1] * w;
                        accBase[a + 2] += px[2] * w;
                    }
                }

                byte* outRow = outBase + (long)dy * _destW * 4;
                for (int dx = 0; dx < _destW; dx++)
                {
                    int a = dx * 3;
                    byte* px = outRow + dx * 4;
                    px[0] = (byte)(accBase[a] >> 8);
                    px[1] = (byte)(accBase[a + 1] >> 8);
                    px[2] = (byte)(accBase[a + 2] >> 8);
                    px[3] = 0xFF;
                }
            }
        }
    }

    /// <summary>
    /// Tent-filter weights for one axis, in 8.8 fixed point summing to 256 per output
    /// pixel.
    ///
    /// The radius follows the scale: at or above 1:1 it is a single pixel, which makes
    /// this ordinary bilinear; below it the radius grows with the reduction so every
    /// source pixel that falls inside an output pixel contributes.
    /// </summary>
    private static (int Taps, int[] Idx, int[] Wt) BuildWeights(int srcLen, int destLen,
                                                                double scale)
    {
        double radius = Math.Max(1.0, scale);
        int taps = (int)Math.Ceiling(radius * 2) + 1;
        var idx = new int[destLen * taps];
        var wt = new int[destLen * taps];
        var raw = new double[taps];

        for (int d = 0; d < destLen; d++)
        {
            // Centre of this output pixel, in source coordinates. The half-pixel terms
            // are what keep the result centred; without them the image drifts by half an
            // output pixel and the two ends sample outside the image.
            double centre = (d + 0.5) * scale - 0.5;
            int first = (int)Math.Ceiling(centre - radius);

            double sum = 0;
            for (int t = 0; t < taps; t++)
            {
                int sIdx = first + t;
                double weight = sIdx < 0 || sIdx >= srcLen
                    ? 0
                    : Math.Max(0, 1.0 - Math.Abs(sIdx - centre) / radius);
                raw[t] = weight;
                sum += weight;
                // Clamp rather than skip: a zero weight still needs a valid index.
                idx[d * taps + t] = Math.Clamp(sIdx, 0, srcLen - 1);
            }

            int total = 0, biggest = 0;
            for (int t = 0; t < taps; t++)
            {
                int w = sum > 0 ? (int)Math.Round(raw[t] / sum * 256.0) : 0;
                wt[d * taps + t] = w;
                total += w;
                if (w > wt[d * taps + biggest]) biggest = t;
            }
            // Rounding leaves the row a shade off 256, which would darken or brighten
            // the output; put the difference on the dominant tap.
            wt[d * taps + biggest] += 256 - total;
        }

        return (taps, idx, wt);
    }

    /// <summary>
    /// Rebuild the coordinate tables when the source size, rotation, scaling mode or
    /// sampling mode changes. Everything geometric is decided here, once, instead of
    /// per pixel.
    /// </summary>
    private void EnsureGeometry(int srcW, int srcH)
    {
        if (_geoSrcW == srcW && _geoSrcH == srcH &&
            _geoRotation == Rotation && _geoScaling == Scaling && _geoSmooth == Smooth)
            return;

        int panelW = Us88Protocol.PanelWidth, panelH = Us88Protocol.PanelHeight;
        var (canvasW, canvasH) = Rotation.CanvasSize();
        var dest = FitRect(srcW, srcH, canvasW, canvasH, Scaling);

        int destX = (int)Math.Round(dest.X), destY = (int)Math.Round(dest.Y);
        _destW = Math.Max(0, (int)Math.Round(dest.Width));
        _destH = Math.Max(0, (int)Math.Round(dest.Height));

        double scaleX = _destW <= 0 ? 0 : (double)srcW / _destW;
        double scaleY = _destH <= 0 ? 0 : (double)srcH / _destH;

        bool smooth = Smooth && _destW > 0 && _destH > 0;
        if (smooth)
        {
            (_tapsX, _wxIdx, _wxWt) = BuildWeights(srcW, _destW, scaleX);
            (_tapsY, _wyIdx, _wyWt) = BuildWeights(srcH, _destH, scaleY);
            _temp = new byte[_destW * srcH * 4];
            _scaled = new byte[_destW * _destH * 4];
            _acc = new int[_destW * 3];
        }
        else
        {
            _temp = _scaled = [];
            _acc = [];
        }

        // Canvas -> feeding buffer, per axis. Smooth has already scaled the image, so
        // its mapping inside the destination rectangle is one to one.
        var canvasToX = new int[canvasW];
        for (int cx = 0; cx < canvasW; cx++)
        {
            int d = cx - destX;
            if (d < 0 || d >= _destW) { canvasToX[cx] = -1; continue; }
            canvasToX[cx] = smooth
                ? d
                // Sample the centre of the destination pixel, not its leading edge.
                : Math.Clamp((int)Math.Floor((d + 0.5) * scaleX), 0, srcW - 1);
        }
        var canvasToY = new int[canvasH];
        for (int cy = 0; cy < canvasH; cy++)
        {
            int d = cy - destY;
            if (d < 0 || d >= _destH) { canvasToY[cy] = -1; continue; }
            canvasToY[cy] = smooth
                ? d
                : Math.Clamp((int)Math.Floor((d + 0.5) * scaleY), 0, srcH - 1);
        }

        _tableRow = new int[panelH];
        _tableCol = new int[panelW];

        // Panel -> canvas, per rotation. Each panel axis maps to one canvas axis, so the
        // mapping stays separable. Reversed indexing gives the flips.
        void FillRow(int[] table, bool reverse, int span)
        {
            for (int y = 0; y < panelH; y++)
                _tableRow[y] = table[reverse ? span - 1 - y : y];
        }
        void FillCol(int[] table, bool reverse, int span)
        {
            for (int x = 0; x < panelW; x++)
                _tableCol[x] = table[reverse ? span - 1 - x : x];
        }

        switch (Rotation)
        {
            case PanelRotation.None:
                _swapAxes = false;
                FillRow(canvasToY, false, canvasH);
                FillCol(canvasToX, false, canvasW);
                break;

            case PanelRotation.Deg180:
                _swapAxes = false;
                FillRow(canvasToY, true, canvasH);
                FillCol(canvasToX, true, canvasW);
                break;

            case PanelRotation.Cw90:
                // panel(x,y) <- canvas(cx = y, cy = canvasH-1-x)
                _swapAxes = true;
                FillRow(canvasToX, false, canvasW);
                FillCol(canvasToY, true, canvasH);
                break;

            case PanelRotation.Ccw270:
                // panel(x,y) <- canvas(cx = canvasW-1-y, cy = x)
                _swapAxes = true;
                FillRow(canvasToX, true, canvasW);
                FillCol(canvasToY, false, canvasH);
                break;
        }

        _geoSrcW = srcW;
        _geoSrcH = srcH;
        _geoRotation = Rotation;
        _geoScaling = Scaling;
        _geoSmooth = Smooth;
    }

    /// <summary>Where the source image lands inside the logical canvas.</summary>
    internal static Rect FitRect(int srcW, int srcH, int canvasW, int canvasH, ScalingMode mode)
    {
        if (mode == ScalingMode.Stretch) return new Rect(0, 0, canvasW, canvasH);

        double srcAspect = (double)srcW / srcH;
        double dstAspect = (double)canvasW / canvasH;
        double w, h;

        bool matchWidth = mode == ScalingMode.Fill
            ? srcAspect < dstAspect     // Fill: overflow on the taller axis
            : srcAspect > dstAspect;    // Fit: fit the tighter axis

        if (matchWidth)
        {
            w = canvasW;
            h = canvasW / srcAspect;
        }
        else
        {
            h = canvasH;
            w = canvasH * srcAspect;
        }
        return new Rect((canvasW - w) / 2.0, (canvasH - h) / 2.0, w, h);
    }

    public void Dispose() => _encodeBuffer.Dispose();
}
