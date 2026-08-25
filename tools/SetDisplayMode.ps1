<#
    SetDisplayMode.ps1 -- set a display mode through the CCD API.

    Windows 11 keeps its display layout in the CCD database and re-applies it whenever
    the topology is re-evaluated (opening the Settings display page is enough), so a
    mode set with the legacy ChangeDisplaySettingsEx does not survive -- even with
    CDS_UPDATEREGISTRY. That is exactly what happened to the 480x1920 VDD mode.
    SetDisplayConfig with SDC_SAVE_TO_DATABASE writes it where Windows reads it back.

    The Settings UI hides modes with a side below 640, but that filter lives only in the
    UI: the driver exposes the mode and the API accepts it.

    Usage:
        .\SetDisplayMode.ps1 -List
        .\SetDisplayMode.ps1 -Device '\\.\DISPLAY22' -Width 480 -Height 1920
#>
[CmdletBinding()]
param(
    [string] $Device,
    [int]    $Width,
    [int]    $Height,
    [switch] $List
)

$ErrorActionPreference = 'Stop'

$cs = @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static unsafe class Ccd
{
    [StructLayout(LayoutKind.Sequential)]
    public struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_TARGET_INFO
    {
        public LUID adapterId; public uint id; public uint modeInfoIdx;
        public uint outputTechnology, rotation, scaling;
        public RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_INFO { public PATH_SOURCE_INFO sourceInfo; public PATH_TARGET_INFO targetInfo; public uint flags; }

    // The mode union stays raw bytes: only the source-mode view is ever written, and
    // target / desktop-image entries must survive the round trip untouched.
    [StructLayout(LayoutKind.Sequential)]
    public struct MODE_INFO { public uint infoType; public uint id; public LUID adapterId; public fixed byte union[48]; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SOURCE_MODE { public uint width, height, pixelFormat; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVICE_INFO_HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SOURCE_DEVICE_NAME
    {
        public DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [DllImport("user32.dll")]
    public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")]
    public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, PATH_INFO* paths,
                                                ref uint numModes, MODE_INFO* modes, IntPtr topologyId);
    [DllImport("user32.dll")]
    public static extern int SetDisplayConfig(uint numPaths, PATH_INFO* paths, uint numModes, MODE_INFO* modes, uint flags);
    [DllImport("user32.dll")]
    public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME info);

    public const uint QDC_ONLY_ACTIVE_PATHS = 0x02;
    public const uint DEVICE_INFO_GET_SOURCE_NAME = 1;

    public const uint SDC_VALIDATE = 0x040;
    public const uint SDC_APPLY = 0x080;
    public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x020;
    public const uint SDC_SAVE_TO_DATABASE = 0x200;
    public const uint SDC_ALLOW_CHANGES = 0x400;

    public static string SourceName(LUID adapterId, uint id)
    {
        var info = new SOURCE_DEVICE_NAME();
        info.header.type = DEVICE_INFO_GET_SOURCE_NAME;
        info.header.size = (uint)Marshal.SizeOf(typeof(SOURCE_DEVICE_NAME));
        info.header.adapterId = adapterId;
        info.header.id = id;
        return DisplayConfigGetDeviceInfo(ref info) == 0 ? info.viewGdiDeviceName : null;
    }

    /// <summary>Every active source, with the mode entry that drives it.</summary>
    public static string List()
    {
        uint np, nm;
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0)
            return "GetDisplayConfigBufferSizes failed";
        var paths = new PATH_INFO[np];
        var modes = new MODE_INFO[nm];
        fixed (PATH_INFO* pp = paths) fixed (MODE_INFO* mp = modes)
        {
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, pp, ref nm, mp, IntPtr.Zero) != 0)
                return "QueryDisplayConfig failed";

            var sb = new StringBuilder();
            for (int i = 0; i < np; i++)
            {
                var s = paths[i].sourceInfo;
                string name = SourceName(s.adapterId, s.id);
                if (name == null) name = "(unnamed)";
                string mode = "(no source mode)";
                if (s.modeInfoIdx < nm)
                {
                    var sm = *(SOURCE_MODE*)mp[s.modeInfoIdx].union;
                    mode = sm.width + "x" + sm.height + " at (" + sm.x + "," + sm.y + ")";
                }
                sb.AppendLine(string.Format("  {0,-16} {1,-26} rot={2} modeIdx={3}",
                    name, mode, paths[i].targetInfo.rotation, s.modeInfoIdx));
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Rewrite one source mode and persist it. Width/height are in the display's own
    /// unrotated space, matching what QueryDisplayConfig reports.
    /// </summary>
    public static string Apply(string device, uint w, uint h)
    {
        uint np, nm;
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0)
            return "GetDisplayConfigBufferSizes failed";
        var paths = new PATH_INFO[np];
        var modes = new MODE_INFO[nm];
        fixed (PATH_INFO* pp = paths) fixed (MODE_INFO* mp = modes)
        {
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, pp, ref nm, mp, IntPtr.Zero) != 0)
                return "QueryDisplayConfig failed";

            int hit = -1;
            for (int i = 0; i < np; i++)
            {
                string name = SourceName(paths[i].sourceInfo.adapterId, paths[i].sourceInfo.id);
                if (string.Equals(name, device, StringComparison.OrdinalIgnoreCase)) { hit = i; break; }
            }
            if (hit < 0) return "device not found among active paths: " + device;

            uint idx = pp[hit].sourceInfo.modeInfoIdx;
            if (idx >= nm) return "source has no mode entry";

            var src = (SOURCE_MODE*)mp[idx].union;
            string before = src->width + "x" + src->height;
            src->width = w;
            src->height = h;

            // Let Windows choose the matching target (signal) mode instead of keeping a
            // stale one that no longer fits the new source size.
            pp[hit].targetInfo.modeInfoIdx = 0xffffffff;

            uint baseFlags = SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES;
            int rc = SetDisplayConfig(np, pp, nm, mp, baseFlags | SDC_VALIDATE);
            if (rc != 0) return "validate failed (still " + before + "): win32 " + rc;

            rc = SetDisplayConfig(np, pp, nm, mp, baseFlags | SDC_APPLY | SDC_SAVE_TO_DATABASE);
            if (rc != 0) return "apply failed (still " + before + "): win32 " + rc;

            return "OK: " + before + " -> " + w + "x" + h;
        }
    }
}
'@

if (-not ('Ccd' -as [type])) {
    # Windows PowerShell 5.1 has no -CompilerOptions; /unsafe has to go in through
    # CompilerParameters, and GenerateInMemory is off by default there.
    $cp = New-Object System.CodeDom.Compiler.CompilerParameters
    $cp.CompilerOptions = '/unsafe'
    $cp.GenerateInMemory = $true
    $null = $cp.ReferencedAssemblies.Add('System.dll')
    Add-Type -TypeDefinition $cs -CompilerParameters $cp
}

if ($List -or -not $Device) {
    Write-Host "활성 디스플레이:"
    [Ccd]::List()
    if (-not $Device) { return }
}

if ($Width -le 0 -or $Height -le 0) { throw "-Width 와 -Height 를 함께 지정하세요." }

Write-Host ("적용: {0} -> {1}x{2}" -f $Device, $Width, $Height)
[Ccd]::Apply($Device, $Width, $Height)
