using System.Runtime.InteropServices;

namespace US88.Core.Capture;

/// <summary>
/// Draws the mouse cursor into a managed BGRA buffer.
///
/// Desktop Duplication deliberately leaves the cursor out of the frame -- it arrives
/// separately as a position plus a shape, so a duplicated frame shows no pointer at
/// all. GDI's BitBlt has the same property; the GDI source works around it by calling
/// DrawIconEx on its memory DC, which it has because it captures through one. The DXGI
/// source has no DC, only a byte array, so the cursor has to be composited into that.
///
/// Rather than reimplement cursor blending (colour, masked and monochrome shapes each
/// blend differently), this borrows the same DrawIconEx: it copies the few hundred
/// pixels under the cursor into a small DIB, lets Windows draw onto them, and copies
/// the result back. Giving DrawIconEx the real background matters -- XOR cursors, such
/// as the text I-beam over a dark window, invert what is underneath them.
/// </summary>
public sealed class CursorOverlay : IDisposable
{
    private IntPtr _dc;
    private IntPtr _dib;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private int _dibW, _dibH;

    /// <summary>
    /// Composite the cursor onto <paramref name="buffer"/>, which holds
    /// <paramref name="width"/> x <paramref name="height"/> BGRA pixels representing the
    /// desktop rectangle whose top-left is (<paramref name="originX"/>,
    /// <paramref name="originY"/>).
    /// </summary>
    public unsafe void Draw(byte[] buffer, int width, int height, int originX, int originY)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || ci.flags != CURSOR_SHOWING || ci.hCursor == IntPtr.Zero)
            return;

        if (!GetIconInfo(ci.hCursor, out var ii)) return;

        int cw, ch;
        try
        {
            // A monochrome cursor packs the AND and XOR masks into one bitmap, so its
            // height is twice the cursor's; a colour cursor has hbmColor at true size.
            IntPtr sizeSource = ii.hbmColor != IntPtr.Zero ? ii.hbmColor : ii.hbmMask;
            if (sizeSource == IntPtr.Zero) return;
            var bm = new BITMAP();
            if (GetObject(sizeSource, Marshal.SizeOf<BITMAP>(), ref bm) == 0) return;
            cw = bm.bmWidth;
            ch = ii.hbmColor != IntPtr.Zero ? bm.bmHeight : bm.bmHeight / 2;
        }
        finally
        {
            // GetIconInfo hands back bitmap handles that the caller owns.
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        if (cw <= 0 || ch <= 0 || cw > 512 || ch > 512) return;

        // ptScreenPos is the hotspot, not the top-left, so the hotspot comes off or the
        // drawing lands low and right of the real pointer.
        int x = ci.ptScreenPos.x - originX - ii.xHotspot;
        int y = ci.ptScreenPos.y - originY - ii.yHotspot;

        // Intersection with the buffer; nothing to do when the pointer is elsewhere.
        int left = Math.Max(x, 0), top = Math.Max(y, 0);
        int right = Math.Min(x + cw, width), bottom = Math.Min(y + ch, height);
        if (left >= right || top >= bottom) return;

        if (!EnsureDib(cw, ch)) return;

        int copyW = right - left, copyH = bottom - top;
        int srcX = left - x, srcY = top - y;         // where the visible part sits in the DIB

        fixed (byte* bufBase = buffer)
        {
            var dib = (byte*)_bits;

            // Background in. Anything outside the buffer stays whatever the DIB held;
            // it is outside the copy-back rectangle, so it never reaches the frame.
            for (int row = 0; row < copyH; row++)
            {
                Buffer.MemoryCopy(bufBase + ((long)(top + row) * width + left) * 4,
                                  dib + ((long)(srcY + row) * cw + srcX) * 4,
                                  (long)copyW * 4, (long)copyW * 4);
            }

            DrawIconEx(_dc, 0, 0, ci.hCursor, cw, ch, 0, IntPtr.Zero, DI_NORMAL);
            GdiFlush();

            // Result out. Alpha is left at opaque: DrawIconEx does not maintain it on a
            // plain DIB, and a zero alpha here would make the cursor vanish downstream.
            for (int row = 0; row < copyH; row++)
            {
                uint* dst = (uint*)(bufBase + ((long)(top + row) * width + left) * 4);
                uint* src = (uint*)(dib + ((long)(srcY + row) * cw + srcX) * 4);
                for (int col = 0; col < copyW; col++) dst[col] = src[col] | 0xFF000000u;
            }
        }
    }

    private bool EnsureDib(int w, int h)
    {
        if (_dib != IntPtr.Zero && _dibW == w && _dibH == h) return true;
        Release();

        _dc = CreateCompatibleDC(IntPtr.Zero);
        if (_dc == IntPtr.Zero) return false;

        var bmi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,          // top-down, matching the capture buffers
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB,
        };
        _dib = CreateDIBSection(_dc, ref bmi, DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) { Release(); return false; }

        _oldBitmap = SelectObject(_dc, _dib);
        _dibW = w;
        _dibH = h;
        return true;
    }

    private void Release()
    {
        if (_dc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) SelectObject(_dc, _oldBitmap);
            DeleteDC(_dc);
        }
        if (_dib != IntPtr.Zero) DeleteObject(_dib);
        _dc = _dib = _oldBitmap = _bits = IntPtr.Zero;
        _dibW = _dibH = 0;
    }

    public void Dispose() => Release();

    private const int CURSOR_SHOWING = 1;
    private const int DI_NORMAL = 3;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
        public uint colour0;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO ci);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h,
                                          uint step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bmi, uint usage,
                                                  out IntPtr bits, IntPtr section, uint offset);
}
