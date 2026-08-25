using System.Runtime.InteropServices;

namespace US88.Core.Capture;

/// <summary>
/// Screen capture via GDI BitBlt into a reused DIB section.
///
/// Role: the dependable fallback. Desktop Duplication is the preferred path, but
/// it can fail for reasons outside our control -- a virtual display driver that
/// does not implement it, an output already duplicated by another process, a
/// session switch. This path has none of those failure modes.
///
/// It is not free: BitBlt reads through the CPU. For the small regions this
/// project feeds a 480x1920 panel that cost is minor, but for a full 3440x1440
/// monitor the DXGI path should be used instead.
///
/// Allocation behaviour: one DIB section and one managed buffer are created per
/// region size and reused for every frame afterwards.
/// </summary>
public sealed class GdiScreenSource : IScreenSource
{
    private IntPtr _screenDc;
    private IntPtr _memDc;
    private IntPtr _bitmap;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private byte[] _managed = [];
    private int _bufW, _bufH;

    public MonitorInfo Monitor { get; }
    public CaptureRegion Region { get; private set; }
    public string Method => "GDI BitBlt";

    /// <summary>
    /// Draw the mouse cursor into the captured frame.
    ///
    /// Neither BitBlt nor Desktop Duplication includes the cursor: Windows composites
    /// it separately, and DXGI hands it over as separate pointer metadata. So if the
    /// cursor is wanted on the panel, it has to be drawn in explicitly.
    /// </summary>
    public bool DrawCursor { get; set; }

    public GdiScreenSource(MonitorInfo monitor, CaptureRegion region)
    {
        Monitor = monitor;
        // The whole virtual desktop is addressable through a NULL-window DC, which
        // is why negative coordinates work: monitors left of the primary one have
        // negative X on this machine.
        _screenDc = GetDC(IntPtr.Zero);
        if (_screenDc == IntPtr.Zero)
            throw new InvalidOperationException("GetDC(NULL) failed");
        _memDc = CreateCompatibleDC(_screenDc);
        SetRegion(region);
    }

    public void SetRegion(CaptureRegion region)
    {
        if (region.IsEmpty) throw new ArgumentException("empty region", nameof(region));
        Region = region;
        if (region.Width == _bufW && region.Height == _bufH) return;
        AllocateSurface(region.Width, region.Height);
    }

    private void AllocateSurface(int w, int h)
    {
        ReleaseSurface();

        var bmi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            // Negative height gives a top-down DIB, so row 0 is the top row and the
            // buffer layout matches what WPF and JPEG encoders expect.
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB,
        };
        _bitmap = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero)
            throw new InvalidOperationException("CreateDIBSection failed");
        _oldBitmap = SelectObject(_memDc, _bitmap);
        _bufW = w;
        _bufH = h;
        _managed = new byte[w * h * 4];
    }

    public bool TryCapture(int timeoutMs, out CapturedFrame frame)
    {
        frame = default;
        if (_bitmap == IntPtr.Zero) return false;

        if (!BitBlt(_memDc, 0, 0, _bufW, _bufH, _screenDc, Region.X, Region.Y,
                    SRCCOPY | CAPTUREBLT))
            return false;

        if (DrawCursor) DrawCursorInto(_memDc);

        // GDI has no change notification, so every frame is reported as new and the
        // caller decides whether it differs.
        Marshal.Copy(_bits, _managed, 0, _managed.Length);
        frame = new CapturedFrame(_managed, _bufW, _bufH, _bufW * 4, isNew: true);
        return true;
    }

    /// <summary>
    /// Composite the current cursor into the memory DC, at its position relative to
    /// the captured region. Silently does nothing when the cursor is hidden or
    /// outside the region.
    /// </summary>
    private void DrawCursorInto(IntPtr dc)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || ci.flags != CURSOR_SHOWING || ci.hCursor == IntPtr.Zero)
            return;

        // The cursor position is the hotspot, not the top-left of the image, so the
        // hotspot offset has to be subtracted or the drawing lands low and right.
        int hotX = 0, hotY = 0;
        if (GetIconInfo(ci.hCursor, out var ii))
        {
            hotX = ii.xHotspot;
            hotY = ii.yHotspot;
            // GetIconInfo hands back bitmap handles that the caller owns.
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }

        int x = ci.ptScreenPos.x - Region.X - hotX;
        int y = ci.ptScreenPos.y - Region.Y - hotY;
        // Cheap reject: fully outside the captured area.
        if (x > _bufW || y > _bufH || x < -256 || y < -256) return;

        DrawIconEx(dc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
    }

    private void ReleaseSurface()
    {
        if (_bitmap != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
            DeleteObject(_bitmap);
            _bitmap = IntPtr.Zero;
            _oldBitmap = IntPtr.Zero;
            _bits = IntPtr.Zero;
        }
        _bufW = _bufH = 0;
    }

    public void Dispose()
    {
        ReleaseSurface();
        if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }
        if (_screenDc != IntPtr.Zero) { ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
    }

    // ----------------------------------------------------------------- P/Invoke

    private const int BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const int SRCCOPY = 0x00CC0020;
    // CAPTUREBLT includes layered windows, which matters when the captured region
    // has an overlay on top of it.
    private const int CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter,
                   biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter,
                   biClrUsed, biClrImportant;
        // One palette entry, unused for 32bpp BI_RGB but the struct must be big
        // enough for CreateDIBSection to read it safely.
        public uint palette;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage,
                                                  out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h,
                                      IntPtr src, int srcX, int srcY, int rop);

    private const int CURSOR_SHOWING = 0x00000001;
    private const int DI_NORMAL = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon,
                                          int w, int h, int step, IntPtr brush, int flags);
}
