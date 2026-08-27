using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DesktopPet.Windowing;

/// <summary>A click-through per-pixel-alpha bubble kept beside the native pet.</summary>
public sealed class NativeSpeechBubbleWindow : IDisposable
{
    private const string WindowClass = "DesktopPet.SpeechBubble.v1";
    private static readonly NativeMethods.WndProc WindowProc = (window, message, wParam, lParam)
        => NativeMethods.DefWindowProc(window, message, wParam, lParam);
    private IntPtr hwnd;
    private IntPtr bitmapHandle;
    private int bitmapWidth;
    private int bitmapHeight;
    private long shownAtTicks;
    private bool disposed;

    public bool IsVisible => bitmapHandle != IntPtr.Zero;

    public void Show(string text)
    {
        EnsureWindow();
        ReplaceBitmap(Render(text));
        shownAtTicks = Environment.TickCount64;
    }

    public void Update(int petX, int petY, int petWidth, int petHeight)
    {
        if (!IsVisible || hwnd == IntPtr.Zero) return;
        var age = (Environment.TickCount64 - shownAtTicks) / 1000f;
        if (age >= 12)
        {
            Hide();
            return;
        }
        var opacity = age < 10.8f ? (byte)255 : (byte)Math.Clamp((12 - age) / 1.2f * 255, 0, 255);
        var center = new NativeMethods.POINT { X = petX + petWidth / 2, Y = petY + petHeight / 2 };
        var monitor = NativeMethods.MonitorFromPoint(center, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        NativeMethods.GetMonitorInfo(monitor, ref monitorInfo);
        var rightX = petX + petWidth - 18;
        var x = rightX + bitmapWidth <= monitorInfo.rcWork.Right
            ? rightX
            : petX - bitmapWidth + 18;
        var y = Math.Clamp(petY + Math.Max(8, petHeight / 8), monitorInfo.rcWork.Top, monitorInfo.rcWork.Bottom - bitmapHeight);
        Present(x, y, opacity);
    }

    public void Hide()
    {
        if (hwnd != IntPtr.Zero) NativeMethods.ShowWindow(hwnd, 0);
        if (bitmapHandle != IntPtr.Zero)
        {
            DeleteObject(bitmapHandle);
            bitmapHandle = IntPtr.Zero;
        }
    }

    private void EnsureWindow()
    {
        if (hwnd != IntPtr.Zero) return;
        var instance = NativeMethods.GetModuleHandle(null);
        var windowClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            lpfnWndProc = WindowProc,
            hInstance = instance,
            hCursor = NativeMethods.LoadCursor(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = WindowClass
        };
        var atom = NativeMethods.RegisterClassEx(ref windowClass);
        if (atom == 0 && Marshal.GetLastWin32Error() != 1410) throw new Win32Exception();
        hwnd = NativeMethods.CreateWindowEx(
            NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_NOACTIVATE |
            WsExLayered | WsExTransparent,
            WindowClass, string.Empty, NativeMethods.WS_POPUP, 0, 0, 1, 1,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new Win32Exception();
    }

    private static Bitmap Render(string text)
    {
        const int width = 360;
        using var font = new Font("Segoe UI", 14, FontStyle.Regular, GraphicsUnit.Pixel);
        using var measure = new Bitmap(1, 1);
        using var measureGraphics = Graphics.FromImage(measure);
        var measured = measureGraphics.MeasureString(text, font, width - 44);
        var height = Math.Clamp((int)Math.Ceiling(measured.Height) + 50, 88, 260);
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var path = RoundedRectangle(new RectangleF(8, 8, width - 16, height - 28), 18);
        using var shadow = new SolidBrush(Color.FromArgb(64, 0, 0, 0));
        using var fill = new SolidBrush(Color.FromArgb(244, 248, 251, 255));
        using var outline = new Pen(Color.FromArgb(235, 65, 196, 236), 2);
        graphics.TranslateTransform(2, 3);
        graphics.FillPath(shadow, path);
        graphics.ResetTransform();
        graphics.FillPath(fill, path);
        graphics.DrawPath(outline, path);
        var tail = new[] { new PointF(30, height - 22), new PointF(17, height - 3), new PointF(61, height - 22) };
        graphics.FillPolygon(fill, tail);
        graphics.DrawPolygon(outline, tail);
        using var textBrush = new SolidBrush(Color.FromArgb(255, 28, 32, 38));
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisWord };
        graphics.DrawString(text, font, textBrush, new RectangleF(24, 20, width - 48, height - 48), format);
        return bitmap;
    }

    private static GraphicsPath RoundedRectangle(RectangleF rectangle, float radius)
    {
        var diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void ReplaceBitmap(Bitmap bitmap)
    {
        if (bitmapHandle != IntPtr.Zero) DeleteObject(bitmapHandle);
        bitmapWidth = bitmap.Width;
        bitmapHeight = bitmap.Height;
        bitmapHandle = bitmap.GetHbitmap(Color.FromArgb(0));
        bitmap.Dispose();
    }

    private void Present(int x, int y, byte opacity)
    {
        var screenDc = GetDC(IntPtr.Zero);
        var memoryDc = CreateCompatibleDC(screenDc);
        var previous = SelectObject(memoryDc, bitmapHandle);
        try
        {
            var destination = new PointNative(x, y);
            var size = new SizeNative(bitmapWidth, bitmapHeight);
            var source = new PointNative(0, 0);
            var blend = new BlendFunction(0, 0, opacity, 1);
            UpdateLayeredWindow(hwnd, screenDc, ref destination, ref size, memoryDc, ref source, 0, ref blend, 2);
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        }
        finally
        {
            SelectObject(memoryDc, previous);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Hide();
        if (hwnd != IntPtr.Zero) NativeMethods.DestroyWindow(hwnd);
        hwnd = IntPtr.Zero;
    }

    private const uint WsExTransparent = 0x00000020;
    private const uint WsExLayered = 0x00080000;

    [StructLayout(LayoutKind.Sequential)] private struct PointNative(int x, int y) { public int X = x; public int Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct SizeNative(int width, int height) { public int Width = width; public int Height = height; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BlendFunction(byte operation, byte flags, byte alpha, byte format)
    { public byte BlendOp = operation; public byte BlendFlags = flags; public byte SourceConstantAlpha = alpha; public byte AlphaFormat = format; }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destinationDc,
        ref PointNative destination, ref SizeNative size, IntPtr sourceDc, ref PointNative source, uint colorKey,
        ref BlendFunction blend, uint flags);
}
