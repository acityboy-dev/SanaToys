using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SanaToys.OpenRgbKnob;

public enum MediaKnobCommand { Mute, VolumeDown, VolumeUp }

internal sealed class MediaKeyHook : IDisposable
{
    const int WhKeyboardLl = 13;
    const int WmKeyDown = 0x0100;
    const int WmSysKeyDown = 0x0104;
    const uint WmQuit = 0x0012;
    const uint VkVolumeMute = 0xAD;
    const uint VkVolumeDown = 0xAE;
    const uint VkVolumeUp = 0xAF;

    readonly HookProc _proc;
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new(false);
    IntPtr _hook;
    Exception? _startupError;
    int _enabled;
    int _threadId;
    int _disposed;

    public event Action<MediaKnobCommand>? CommandReceived;
    public bool Enabled
    {
        get => Volatile.Read(ref _enabled) != 0;
        set => Volatile.Write(ref _enabled, value ? 1 : 0);
    }

    public MediaKeyHook()
    {
        _proc = OnHook;
        _thread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "SanaToys Media Key Hook",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
        if (_startupError is not null) throw new InvalidOperationException("미디어 키 훅을 시작하지 못했습니다.", _startupError);
    }

    void HookThreadMain()
    {
        try
        {
            Volatile.Write(ref _threadId, unchecked((int)GetCurrentThreadId()));
            _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                _startupError = new Win32Exception(Marshal.GetLastWin32Error());
                return;
            }

            _ready.Set();
            while (GetMessage(out Message message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            _startupError ??= ex;
        }
        finally
        {
            _ready.Set();
            IntPtr hook = Interlocked.Exchange(ref _hook, IntPtr.Zero);
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }
    }

    IntPtr OnHook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && Enabled && ((int)message == WmKeyDown || (int)message == WmSysKeyDown))
        {
            uint key = (uint)Marshal.ReadInt32(data);
            MediaKnobCommand? command = key switch
            {
                VkVolumeMute => MediaKnobCommand.Mute,
                VkVolumeDown => MediaKnobCommand.VolumeDown,
                VkVolumeUp => MediaKnobCommand.VolumeUp,
                _ => null,
            };
            if (command is { } value)
            {
                try { CommandReceived?.Invoke(value); }
                catch { }
                return (IntPtr)1;
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Enabled = false;
        int threadId = Volatile.Read(ref _threadId);
        if (threadId != 0) PostThreadMessage(unchecked((uint)threadId), WmQuit, IntPtr.Zero, IntPtr.Zero);
        if (Thread.CurrentThread.ManagedThreadId != _thread.ManagedThreadId) _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct Message
    {
        public IntPtr Window;
        public uint Id;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Cursor;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
