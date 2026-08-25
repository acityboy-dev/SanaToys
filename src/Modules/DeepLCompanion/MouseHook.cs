using System.Runtime.InteropServices;

namespace DeepLCompanion;

/// <summary>전역 저수준 마우스 훅 (WH_MOUSE_LL). 주입된(injected) 이벤트는 무시한다.</summary>
public sealed class MouseHook : IDisposable
{
    public delegate void MouseEventHandlerEx(int msg, Point pt, ref bool handled);
    public event MouseEventHandlerEx? MouseEvent;

    public const int WM_MOUSEMOVE = 0x0200;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_RBUTTONUP = 0x0205;

    const int WH_MOUSE_LL = 14;
    const uint LLMHF_INJECTED = 0x1;

    IntPtr _hook;
    readonly LowLevelMouseProc _proc; // GC 방지용으로 필드에 유지

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    public MouseHook()
    {
        _proc = HookProc;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "마우스 훅 설치 실패");
    }

    IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            // SendInput 등으로 우리가 주입한 이벤트는 다시 처리하지 않는다
            if ((info.flags & LLMHF_INJECTED) == 0)
            {
                bool handled = false;
                try { MouseEvent?.Invoke((int)wParam, new Point(info.pt.x, info.pt.y), ref handled); }
                catch { /* 훅 안에서는 절대 예외를 내보내지 않음 */ }
                if (handled) return (IntPtr)1; // 이벤트 삼키기
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
