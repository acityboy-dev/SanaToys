using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Resources;
using Microsoft.Win32;

namespace SanaToys.ClassicCodexIcon;

public sealed record ClassicCodexIconStatus(
    bool Enabled,
    int[] ProcessIds,
    int[] ClassicProcessIds,
    int PatchedWindows,
    bool TrayIconPatched,
    bool ChatGptTrayNamePatched,
    bool ClassicTrayNamePatched,
    string Message);

public sealed class ClassicCodexIconService : IDisposable
{
    const uint WmSetIcon = 0x0080;
    const int IconSmall = 0;
    const int IconBig = 1;
    const uint NimModify = 0x00000001;
    const uint NifIcon = 0x00000002;
    const uint NifTip = 0x00000004;
    const uint NifGuid = 0x00000020;
    const ushort VtEmpty = 0;
    const ushort VtLpwstr = 31;
    const string ClassicWindowAppId = "SanaToys.ClassicCodex.ChatGPT";
    static readonly Guid ProductionTrayGuid = new("e5768d8b-6936-4f45-b1ad-4c5fb414cb35");
    static readonly Guid AppUserModelFormat = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    readonly object _gate = new();
    IntPtr _classicSmall;
    IntPtr _classicBig;
    Icon? _classicSmallIcon;
    Icon? _classicBigIcon;
    Icon? _currentSmall;
    Icon? _currentBig;
    Icon? _currentTray;
    string? _currentResourceRoot;
    string? _taskbarIconPath;
    bool _disposed;

    public ClassicCodexIconStatus Apply(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed) return new(false, [], [], 0, false, false, false, "서비스가 종료되었습니다");
            Process[] processes = Process.GetProcessesByName("ChatGPT");
            Process[] classicProcesses = Process.GetProcessesByName("ChatGPT Classic");
            int[] allPids = processes.Select(process => process.Id).ToArray();
            int[] allClassicPids = classicProcesses.Select(process => process.Id).ToArray();
            int[] pids = MainProcessIds(processes, allPids);
            int[] classicPids = MainProcessIds(classicProcesses, allClassicPids);

            try
            {
                EnsureClassicIcons();
                EnsureCurrentIcons(processes);
                if (enabled) EnsureTaskbarIconFile();
                IntPtr small = enabled ? _classicSmall : _currentSmall?.Handle ?? IntPtr.Zero;
                IntPtr big = enabled ? _classicBig : _currentBig?.Handle ?? small;
                IntPtr tray = enabled ? _classicSmall : _currentTray?.Handle ?? small;

                var processSet = allPids.ToHashSet();
                int windows = 0;
                EnumWindows((window, _) =>
                {
                    GetWindowThreadProcessId(window, out uint processId);
                    if (!processSet.Contains((int)processId) || !IsWindowVisible(window)) return true;
                    string className = WindowClass(window);
                    if (!className.Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase)) return true;
                    SendMessage(window, WmSetIcon, new IntPtr(IconSmall), small);
                    SendMessage(window, WmSetIcon, new IntPtr(IconBig), big);
                    if (SetTaskbarIdentity(window, enabled)) windows++;
                    return true;
                }, IntPtr.Zero);

                string chatGptTrayName = enabled ? "Codex" : "ChatGPT";
                string classicTrayName = enabled ? "ChatGPT" : "ChatGPT Classic";
                bool currentTrayPatched = allPids.Length > 0 && SetProductionTray(tray, chatGptTrayName);
                bool classicTrayNamePatched = allClassicPids.Length > 0 &&
                    SetClassicTrayName(allClassicPids.ToHashSet(), classicTrayName);
                bool trayIconPatched = currentTrayPatched && tray != IntPtr.Zero;

                string message;
                if (allPids.Length == 0 && allClassicPids.Length == 0)
                    message = "ChatGPT 프로세스를 찾지 못했습니다";
                else if (enabled)
                    message = "클래식 아이콘과 트레이 표시명을 유지하고 있습니다";
                else
                    message = "아이콘과 트레이 표시명을 원래대로 복원했습니다";
                return new(enabled, pids, classicPids, windows, trayIconPatched,
                    currentTrayPatched, classicTrayNamePatched, message);
            }
            catch (Exception ex)
            {
                return new(enabled, pids, classicPids, 0, false, false, false,
                    "아이콘과 표시명을 적용하지 못했습니다: " + ex.Message);
            }
            finally
            {
                foreach (Process process in processes) process.Dispose();
                foreach (Process process in classicProcesses) process.Dispose();
            }
        }
    }

    static int[] MainProcessIds(Process[] processes, int[] allPids)
    {
        int[] result = processes.Where(process => process.MainWindowHandle != IntPtr.Zero)
            .Select(process => process.Id).Order().ToArray();
        return result.Length == 0 && allPids.Length > 0 ? [allPids.Min()] : result;
    }

    void EnsureClassicIcons()
    {
        if (_classicSmall != IntPtr.Zero && _classicBig != IntPtr.Zero) return;
        EnsureTaskbarIconFile();
        _classicSmallIcon = new Icon(_taskbarIconPath!, 32, 32);
        _classicBigIcon = new Icon(_taskbarIconPath!, 64, 64);
        _classicSmall = _classicSmallIcon.Handle;
        _classicBig = _classicBigIcon.Handle;
    }

    void EnsureTaskbarIconFile()
    {
        if (_taskbarIconPath is not null && File.Exists(_taskbarIconPath)) return;
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SanaToys");
        Directory.CreateDirectory(directory);
        _taskbarIconPath = Path.Combine(directory, "ClassicCodex-rgba-v2.ico");

        Uri uri = new("pack://application:,,,/SanaToys.ClassicCodexIcon;component/Assets/ClassicCodex.png", UriKind.Absolute);
        StreamResourceInfo resource = Application.GetResourceStream(uri)
            ?? throw new FileNotFoundException("클래식 Codex 아이콘 리소스를 찾지 못했습니다.");
        using Stream stream = resource.Stream;
        using var source = new Bitmap(stream);
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96];
        var frames = new List<byte[]>(sizes.Length);
        foreach (int size in sizes)
        {
            using Bitmap frame = Resize(source, size);
            using var png = new MemoryStream();
            frame.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            frames.Add(png.ToArray());
        }
        WritePngIcon(_taskbarIconPath, sizes, frames);
    }

    static void WritePngIcon(string path, int[] sizes, List<byte[]> frames)
    {
        using FileStream stream = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Count);
        int offset = 6 + frames.Count * 16;
        for (int index = 0; index < frames.Count; index++)
        {
            writer.Write((byte)sizes[index]);
            writer.Write((byte)sizes[index]);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)frames[index].Length);
            writer.Write((uint)offset);
            offset += frames[index].Length;
        }
        foreach (byte[] frame in frames) writer.Write(frame);
    }

    static Bitmap Resize(Bitmap source, int size)
    {
        var target = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(target);
        graphics.Clear(Color.Transparent);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        graphics.DrawImage(source, 0, 0, size, size);
        return target;
    }

    void EnsureCurrentIcons(IEnumerable<Process> processes)
    {
        string? appDirectory = processes.Select(process =>
        {
            try { return Path.GetDirectoryName(process.MainModule?.FileName); }
            catch { return null; }
        }).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (appDirectory is null || string.Equals(appDirectory, _currentResourceRoot, StringComparison.OrdinalIgnoreCase)) return;

        _currentSmall?.Dispose();
        _currentBig?.Dispose();
        _currentTray?.Dispose();
        _currentSmall = null;
        _currentBig = null;
        _currentTray = null;
        _currentResourceRoot = appDirectory;

        string resources = Path.Combine(appDirectory, "resources");
        string appIcon = Path.Combine(resources, "icon-chatgpt.ico");
        if (File.Exists(appIcon))
        {
            _currentSmall = new Icon(appIcon, 32, 32);
            _currentBig = new Icon(appIcon, 64, 64);
        }
        string trayName = UsesDarkSystemTheme() ? "chatgpt-tray-dark.ico" : "chatgpt-tray-light.ico";
        string trayIcon = Path.Combine(resources, trayName);
        if (File.Exists(trayIcon)) _currentTray = new Icon(trayIcon, 32, 32);
    }

    static bool UsesDarkSystemTheme()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int value && value == 0;
    }

    static string WindowClass(IntPtr window)
    {
        var buffer = new StringBuilder(128);
        GetClassName(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    bool SetTaskbarIdentity(IntPtr window, bool enabled)
    {
        Guid interfaceId = typeof(IPropertyStore).GUID;
        int result = SHGetPropertyStoreForWindow(window, ref interfaceId, out IPropertyStore? store);
        if (result < 0 || store is null) return false;
        try
        {
            var appIdKey = new PropertyKey(AppUserModelFormat, 5);
            var iconKey = new PropertyKey(AppUserModelFormat, 3);
            var displayNameKey = new PropertyKey(AppUserModelFormat, 4);
            if (enabled)
            {
                SetString(store, ref appIdKey, ClassicWindowAppId);
                SetString(store, ref iconKey, _taskbarIconPath);
                SetString(store, ref displayNameKey, "ChatGPT");
                store.Commit();
                return true;
            }

            string? currentAppId = ReadString(store, ref appIdKey);
            if (!string.Equals(currentAppId, ClassicWindowAppId, StringComparison.Ordinal)) return true;
            SetString(store, ref appIdKey, null);
            SetString(store, ref iconKey, null);
            SetString(store, ref displayNameKey, null);
            store.Commit();
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    static string? ReadString(IPropertyStore store, ref PropertyKey key)
    {
        store.GetValue(ref key, out PropVariant value);
        try
        {
            return value.ValueType == VtLpwstr && value.Pointer != IntPtr.Zero
                ? Marshal.PtrToStringUni(value.Pointer)
                : null;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    static void SetString(IPropertyStore store, ref PropertyKey key, string? text)
    {
        var value = new PropVariant { ValueType = text is null ? VtEmpty : VtLpwstr };
        if (text is not null) value.Pointer = Marshal.StringToCoTaskMemUni(text);
        try
        {
            store.SetValue(ref key, ref value);
        }
        finally
        {
            if (value.Pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(value.Pointer);
        }
    }

    static bool SetProductionTray(IntPtr icon, string tooltip)
    {
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            uFlags = NifTip | NifGuid | (icon != IntPtr.Zero ? NifIcon : 0),
            hIcon = icon,
            guidItem = ProductionTrayGuid,
            szTip = tooltip,
            szInfo = "",
            szInfoTitle = "",
        };
        return Shell_NotifyIcon(NimModify, ref data);
    }

    static bool SetClassicTrayName(HashSet<int> processIds, string tooltip)
    {
        bool modified = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint processId);
            if (!processIds.Contains((int)processId)) return true;
            string className = WindowClass(window);
            if (!className.Equals("Electron_NotifyIconHostWindow", StringComparison.OrdinalIgnoreCase)) return true;

            for (uint id = 0; id <= 8; id++)
            {
                var data = new NotifyIconData
                {
                    cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                    hWnd = window,
                    uID = id,
                    uFlags = NifTip,
                    szTip = tooltip,
                    szInfo = "",
                    szInfoTitle = "",
                };
                if (Shell_NotifyIcon(NimModify, ref data)) modified = true;
            }
            return true;
        }, IntPtr.Zero);
        return modified;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _classicSmallIcon?.Dispose();
            _classicBigIcon?.Dispose();
            _classicSmall = IntPtr.Zero;
            _classicBig = IntPtr.Zero;
            _currentSmall?.Dispose();
            _currentBig?.Dispose();
            _currentTray?.Dispose();
        }
    }

    delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
        public PropertyKey(Guid formatId, uint propertyId)
        {
            FormatId = formatId;
            PropertyId = propertyId;
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort ValueType;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint propertyCount);
        void GetAt(uint propertyIndex, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(
        IntPtr window, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? propertyStore);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
}
