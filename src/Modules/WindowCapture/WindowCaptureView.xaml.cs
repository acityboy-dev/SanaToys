using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using MediaBrush = System.Windows.Media.Brush;

namespace SanaToys.WindowCapture;

public partial class WindowCaptureView : UserControl
{
    public event Action<string, string, bool>? NotificationRequested;

    const int HotkeyId = 0x5343;
    const int WmHotkey = 0x0312;
    const uint ModControl = 0x0002, ModShift = 0x0004, ModNoRepeat = 0x4000;
    const uint VkF10 = 0x79;
    const int WhMouseLl = 14;
    const int WmLButtonDown = 0x0201, WmRButtonDown = 0x0204;

    HwndSource? _source;
    IntPtr _hostHandle;
    bool _registered;
    bool _selecting;
    IntPtr _mouseHook;
    HookProc? _mouseProc;
    int _mouseInputClaimed;
    CaptureOverlay? _overlay;
    readonly DispatcherTimer _targetTimer;

    public WindowCaptureView()
    {
        InitializeComponent();
        _targetTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(40),
        };
        _targetTimer.Tick += (_, _) => _overlay?.RefreshTarget();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is null) return;
        _hostHandle = new WindowInteropHelper(owner).Handle;
        _source = HwndSource.FromHwnd(_hostHandle);
        _source?.AddHook(OnWindowMessage);
        if (HotkeyEnabledBox.IsChecked == true) RegisterCaptureHotkey();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelSelection(updateStatus: false);
        UnregisterCaptureHotkey();
        _source?.RemoveHook(OnWindowMessage);
        _source = null;
        _hostHandle = IntPtr.Zero;
    }

    IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            if (_selecting) CancelSelection(updateStatus: true);
            else BeginSelection();
        }
        return IntPtr.Zero;
    }

    void OnHotkeyEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (HotkeyEnabledBox.IsChecked == true) RegisterCaptureHotkey();
        else
        {
            CancelSelection(updateStatus: true);
            UnregisterCaptureHotkey();
            RegistrationText.Text = "전역 단축키가 꺼져 있습니다 · 버튼으로는 계속 사용할 수 있습니다";
        }
    }

    void RegisterCaptureHotkey()
    {
        if (_registered || _hostHandle == IntPtr.Zero) return;
        _registered = RegisterHotKey(_hostHandle, HotkeyId,
            ModControl | ModShift | ModNoRepeat, VkF10);
        RegistrationText.Text = _registered
            ? "어느 앱에서든 단축키를 사용할 수 있습니다"
            : "단축키를 등록하지 못했습니다 · 다른 앱에서 사용 중일 수 있습니다";
        RegistrationText.Foreground = (MediaBrush)FindResource(_registered ? "B.TextFaint" : "B.Warn");
    }

    void UnregisterCaptureHotkey()
    {
        if (!_registered || _hostHandle == IntPtr.Zero) return;
        UnregisterHotKey(_hostHandle, HotkeyId);
        _registered = false;
    }

    void OnSelectWindow(object sender, RoutedEventArgs e) => BeginSelection();

    void BeginSelection()
    {
        if (_selecting) return;
        _selecting = true;
        Interlocked.Exchange(ref _mouseInputClaimed, 0);
        _overlay = new CaptureOverlay();
        _overlay.Show();
        _overlay.RefreshTarget();

        _mouseProc = MouseHookCallback;
        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, GetModuleHandle(null), 0);
        if (_mouseHook == IntPtr.Zero)
        {
            CancelSelection(updateStatus: false);
            SetState("선택 모드 시작 실패", "전역 마우스 입력을 감지할 수 없습니다", "B.Bad");
            return;
        }

        _targetTimer.Start();
        SelectWindowButton.IsEnabled = false;
        SetState("창을 선택하세요", "왼쪽 클릭: 캡처 · 오른쪽 클릭/단축키: 취소", "B.Accent");
    }

    IntPtr MouseHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _selecting)
        {
            int message = wParam.ToInt32();
            if (message == WmLButtonDown && Interlocked.Exchange(ref _mouseInputClaimed, 1) == 0)
            {
                Dispatcher.BeginInvoke(CaptureSelectedWindow);
                return new IntPtr(1); // selection clicks never reach the target application
            }
            if (message == WmRButtonDown && Interlocked.Exchange(ref _mouseInputClaimed, 1) == 0)
            {
                Dispatcher.BeginInvoke(() => CancelSelection(updateStatus: true));
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    async void CaptureSelectedWindow()
    {
        IntPtr target = _overlay?.TargetWindow ?? IntPtr.Zero;
        string title = target == IntPtr.Zero ? "" : WindowTitle(target);
        CancelSelection(updateStatus: false);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(60);

        if (target == IntPtr.Zero || !IsWindow(target))
        {
            SetState("캡처할 수 없음", "선택한 위치에서 창을 찾지 못했습니다", "B.Bad");
            return;
        }

        SetState("캡처 중", string.IsNullOrWhiteSpace(title) ? "선택한 창을 읽는 중입니다" : title, "B.Accent");
        try
        {
            BitmapSource image = CaptureWindow(target);
            await SetClipboardImageAsync(image);
            string displayTitle = string.IsNullOrWhiteSpace(title) ? "제목 없는 창" : title;
            SetState("클립보드에 복사됨", $"{displayTitle} · {image.PixelWidth} × {image.PixelHeight}", "B.Ok");
            NotificationRequested?.Invoke("Window Capture",
                $"{displayTitle} 창을 클립보드에 복사했습니다 ({image.PixelWidth} × {image.PixelHeight}).", false);
        }
        catch (Exception ex)
        {
            SetState("캡처 실패", ex.Message, "B.Bad");
            NotificationRequested?.Invoke("Window Capture", "창을 캡처하지 못했습니다: " + ex.Message, true);
        }
    }

    void CancelSelection(bool updateStatus)
    {
        if (!_selecting && _overlay is null && _mouseHook == IntPtr.Zero) return;
        _selecting = false;
        _targetTimer.Stop();
        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _mouseProc = null;
        _overlay?.Close();
        _overlay = null;
        SelectWindowButton.IsEnabled = true;
        Interlocked.Exchange(ref _mouseInputClaimed, 0);
        if (updateStatus) SetState("대기 중", "창 선택을 취소했습니다", "B.TextFaint");
    }

    void SetState(string title, string detail, string brushKey)
    {
        StateText.Text = title;
        StateDetailText.Text = detail;
        StateDot.Fill = (MediaBrush)FindResource(brushKey);
    }

    static BitmapSource CaptureWindow(IntPtr hwnd)
    {
        if (!TryGetWindowBounds(hwnd, out NativeRect visibleRect) ||
            !GetWindowRect(hwnd, out NativeRect windowRect) ||
            visibleRect.Width <= 0 || visibleRect.Height <= 0 ||
            windowRect.Width <= 0 || windowRect.Height <= 0)
            throw new InvalidOperationException("창 영역을 확인할 수 없습니다.");
        if (visibleRect.Width > 16384 || visibleRect.Height > 16384 ||
            windowRect.Width > 16384 || windowRect.Height > 16384)
            throw new InvalidOperationException("창 영역이 너무 큽니다.");

        // PrintWindow paints relative to GetWindowRect, which includes the invisible
        // resize border on modern Windows. DWM's extended frame bounds describe the
        // pixels users actually see. Render the full HWND, then crop by that delta.
        using var fullBitmap = new Bitmap(windowRect.Width, windowRect.Height,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(fullBitmap);
        IntPtr hdc = graphics.GetHdc();
        bool rendered;
        try { rendered = PrintWindow(hwnd, hdc, 2); }
        finally { graphics.ReleaseHdc(hdc); }

        // Some classic/GPU applications reject PrintWindow. For the selected topmost
        // visible window, screen copy is a useful fallback and still excludes our overlay.
        Bitmap output;
        if (rendered)
        {
            int cropX = Math.Clamp(visibleRect.Left - windowRect.Left, 0, Math.Max(0, fullBitmap.Width - 1));
            int cropY = Math.Clamp(visibleRect.Top - windowRect.Top, 0, Math.Max(0, fullBitmap.Height - 1));
            int cropWidth = Math.Min(visibleRect.Width, fullBitmap.Width - cropX);
            int cropHeight = Math.Min(visibleRect.Height, fullBitmap.Height - cropY);
            output = fullBitmap.Clone(new DrawingRectangle(cropX, cropY, cropWidth, cropHeight),
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }
        else
        {
            output = new Bitmap(visibleRect.Width, visibleRect.Height,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using Graphics screen = Graphics.FromImage(output);
            screen.CopyFromScreen(visibleRect.Left, visibleRect.Top, 0, 0,
                new System.Drawing.Size(visibleRect.Width, visibleRect.Height), CopyPixelOperation.SourceCopy);
        }

        using (output)
        {
            IntPtr hBitmap = output.GetHbitmap();
            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DeleteObject(hBitmap); }
        }
    }

    static async Task SetClipboardImageAsync(BitmapSource image)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
                return;
            }
            catch (COMException) when (attempt < 4)
            {
                await Task.Delay(80 * (attempt + 1));
            }
        }
    }

    sealed class CaptureOverlay : Window
    {
        readonly TextBlock _title;
        IntPtr _handle;
        public IntPtr TargetWindow { get; private set; }

        public CaptureOverlay()
        {
            Width = Height = 1;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            _title = new TextBlock
            {
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 500,
            };
            Content = new Border
            {
                CornerRadius = new CornerRadius(11),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(91, 140, 255)),
                BorderThickness = new Thickness(3),
                Background = System.Windows.Media.Brushes.Transparent,
                Child = new Grid
                {
                    Children =
                    {
                        new Border
                        {
                            HorizontalAlignment = HorizontalAlignment.Left,
                            VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(10, 10, 0, 0),
                            CornerRadius = new CornerRadius(7),
                            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(235, 13, 17, 23)),
                            Padding = new Thickness(10, 6, 10, 6),
                            Child = _title,
                        }
                    }
                }
            };
            SourceInitialized += (_, _) =>
            {
                _handle = new WindowInteropHelper(this).Handle;
                nint style = GetWindowLongPtr(_handle, -20);
                SetWindowLongPtr(_handle, -20, style | 0x20 | 0x80 | 0x08000000);
            };
        }

        public void RefreshTarget()
        {
            if (_handle == IntPtr.Zero || !GetCursorPos(out NativePoint point)) return;
            IntPtr target = FindTopLevelWindow(point, _handle);
            if (target == IntPtr.Zero || !TryGetWindowBounds(target, out NativeRect rect))
            {
                TargetWindow = IntPtr.Zero;
                Opacity = 0;
                return;
            }
            TargetWindow = target;
            Opacity = 1;
            _title.Text = WindowTitle(target);
            SetWindowPos(_handle, new IntPtr(-1), rect.Left, rect.Top,
                rect.Width, rect.Height, 0x0010 | 0x0040);
        }
    }

    static IntPtr FindTopLevelWindow(NativePoint point, IntPtr excluded)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == excluded || !IsWindowVisible(hwnd)) return true;
            if (!TryGetWindowBounds(hwnd, out NativeRect rect) || rect.Width < 32 || rect.Height < 32)
                return true;
            if (point.X < rect.Left || point.X >= rect.Right || point.Y < rect.Top || point.Y >= rect.Bottom)
                return true;
            int cloaked = 0;
            DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int));
            if (cloaked != 0) return true;
            string className = WindowClass(hwnd);
            if (className is "Progman" or "WorkerW") return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    static bool TryGetWindowBounds(IntPtr hwnd, out NativeRect rect)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out rect, Marshal.SizeOf<NativeRect>()) == 0 && rect.Width > 0)
            return true;
        return GetWindowRect(hwnd, out rect) && rect.Width > 0;
    }

    static string WindowTitle(IntPtr hwnd)
    {
        var text = new StringBuilder(512);
        GetWindowText(hwnd, text, text.Capacity);
        string title = text.ToString().Trim();
        return string.IsNullOrWhiteSpace(title) ? WindowClass(hwnd) : title;
    }

    static string WindowClass(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
}
