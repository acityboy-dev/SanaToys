using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SanaToys.OpenRgbKnob;

public enum MediaKnobCommand { Mute, VolumeDown, VolumeUp }

internal sealed class MediaKeyHook : IDisposable
{
    const int WhKeyboardLl = 13;
    const int WmKeyDown = 0x0100;
    const int WmSysKeyDown = 0x0104;
    const uint VkVolumeMute = 0xAD;
    const uint VkVolumeDown = 0xAE;
    const uint VkVolumeUp = 0xAF;
    readonly HookProc _proc;
    IntPtr _hook;

    public event Action<MediaKnobCommand>? CommandReceived;
    public bool Enabled { get; set; }

    public MediaKeyHook()
    {
        _proc = OnHook;
        using var process = Process.GetCurrentProcess();
        using var module = process.MainModule!;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(module.ModuleName), 0);
        if (_hook == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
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
                CommandReceived?.Invoke(value);
                return (IntPtr)1;
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
