using System.Runtime.InteropServices;

namespace US88.Core.Capture;

/// <summary>One display output, as Windows reports it.</summary>
public sealed record MonitorInfo(
    /// <summary>GDI device name, e.g. "\\.\DISPLAY21". Stable key for settings.</summary>
    string DeviceName,
    /// <summary>Adapter name, e.g. "Virtual Display Driver".</summary>
    string AdapterName,
    /// <summary>Monitor name as reported by the monitor child device.</summary>
    string MonitorName,
    int X, int Y, int Width, int Height,
    int RefreshHz,
    bool IsPrimary,
    bool IsVirtual)
{
    /// <summary>Desktop-coordinate bounds of this output.</summary>
    public CaptureRegion Bounds => new(X, Y, Width, Height);

    /// <summary>Label for the settings UI.</summary>
    public string Display =>
        $"{DeviceName}  {Width}x{Height} @{RefreshHz}Hz" +
        (IsPrimary ? "  [주 모니터]" : "") +
        (IsVirtual ? "  [가상]" : "") +
        $"  — {AdapterName}";

    public override string ToString() => Display;
}

/// <summary>
/// Enumerates display outputs with EnumDisplayDevices/EnumDisplaySettings.
///
/// Deliberately does not use DXGI for enumeration: the GDI device name
/// ("\\.\DISPLAY21") is what a saved setting should key on, it survives driver
/// reloads better than a DXGI output index, and enumeration must work even when
/// Desktop Duplication is unavailable.
/// </summary>
public static class MonitorEnumerator
{
    /// <summary>
    /// Adapter-name fragments that mark a virtual display. Used to pick a sensible
    /// default and to label the UI; never to exclude anything.
    /// </summary>
    private static readonly string[] VirtualAdapterHints =
    [
        "virtual display driver",   // VDD by MTT -- the one this project targets
        "virtual display",
        "parsec",
        "idd",
        "usbmmidd",
        "spacedesk",
    ];

    public static List<MonitorInfo> Enumerate(bool activeOnly = true)
    {
        var list = new List<MonitorInfo>();
        for (uint i = 0; ; i++)
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, i, ref dd, 0)) break;

            bool active = (dd.StateFlags & DISPLAY_DEVICE_ACTIVE) != 0;
            if (activeOnly && !active) continue;

            var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
            EnumDisplaySettings(dd.DeviceName, ENUM_CURRENT_SETTINGS, ref dm);

            var mon = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            EnumDisplayDevices(dd.DeviceName, 0, ref mon, 0);

            var adapter = dd.DeviceString ?? "";
            bool isVirtual = VirtualAdapterHints.Any(
                h => adapter.Contains(h, StringComparison.OrdinalIgnoreCase));

            list.Add(new MonitorInfo(
                dd.DeviceName, adapter, mon.DeviceString ?? "",
                dm.dmPositionX, dm.dmPositionY,
                (int)dm.dmPelsWidth, (int)dm.dmPelsHeight,
                (int)dm.dmDisplayFrequency,
                (dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0,
                isVirtual));
        }
        return list;
    }

    /// <summary>
    /// Default capture source: the active virtual display if there is one,
    /// otherwise the primary monitor. The project's intended setup feeds the panel
    /// from a virtual display, so that is what we prefer out of the box.
    /// </summary>
    public static MonitorInfo? PickDefault(IEnumerable<MonitorInfo>? monitors = null)
    {
        var all = (monitors ?? Enumerate()).ToList();
        return all.FirstOrDefault(m => m.IsVirtual && m.Width > 0)
               ?? all.FirstOrDefault(m => m.IsPrimary)
               ?? all.FirstOrDefault();
    }

    /// <summary>Find a monitor by its saved device name, or null if it is gone.</summary>
    public static MonitorInfo? Find(string deviceName,
                                    IEnumerable<MonitorInfo>? monitors = null) =>
        (monitors ?? Enumerate())
            .FirstOrDefault(m => string.Equals(m.DeviceName, deviceName,
                                               StringComparison.OrdinalIgnoreCase));

    // ----------------------------------------------------------------- P/Invoke

    private const int DISPLAY_DEVICE_ACTIVE = 0x1;
    private const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;
    private const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType;
        public uint dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint devNum,
                                                  ref DISPLAY_DEVICE info, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum,
                                                    ref DEVMODE devMode);
}
