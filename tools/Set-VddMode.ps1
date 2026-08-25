<#
.SYNOPSIS
    Lists and applies display modes on the Virtual Display Driver, including the ones
    Windows' Settings app refuses to show.

.DESCRIPTION
    The Settings resolution dropdown hides any mode with a side of 600 pixels or less
    -- 800x600 is Windows' documented minimum, and anything under it is filtered out of
    the list even though the driver offers it and the OS accepts it. That covers every
    mode this project actually wants: 480x1920 (the panel's native size), 1920x480,
    960x360, 360x960, 960x240, 240x960.

    The modes are not missing. vdd_settings.xml is read correctly and the modes are
    present in the OS mode list -- EnumDisplaySettingsEx returns them with and without
    EDS_RAWMODE, and ChangeDisplaySettingsEx with CDS_TEST accepts them. Only the
    Settings UI hides them, so this script sets them directly.

.PARAMETER Width
    Mode width. With -Height, applies that mode.

.PARAMETER Height
    Mode height.

.PARAMETER Hz
    Refresh rate. Defaults to 30, which is what the US88 panel runs at.

.PARAMETER Device
    Display device name. Defaults to the Virtual Display Driver adapter, found by
    walking EnumDisplayDevices, so it survives the DISPLAYnn number changing.

.PARAMETER Test
    Ask whether the mode would be accepted (CDS_TEST) without applying it.

.PARAMETER Confirm15
    After applying, wait 15 seconds for a keypress and revert if none arrives. Use it
    when a mode might leave the display unusable. Interactive only.

.EXAMPLE
    .\Set-VddMode.ps1
    Lists every mode the VDD offers and marks which ones Settings hides.

.EXAMPLE
    .\Set-VddMode.ps1 -Width 480 -Height 1920
    Sets the panel's native mode at 30 Hz.

.EXAMPLE
    .\Set-VddMode.ps1 -Width 480 -Height 1920 -Test
    Checks acceptance without changing anything.
#>
[CmdletBinding(DefaultParameterSetName = 'List')]
param(
    [Parameter(ParameterSetName = 'Set', Mandatory = $true)][int]$Width,
    [Parameter(ParameterSetName = 'Set', Mandatory = $true)][int]$Height,
    [Parameter(ParameterSetName = 'Set')][int]$Hz = 30,
    [Parameter(ParameterSetName = 'Set')][switch]$Test,
    [Parameter(ParameterSetName = 'Set')][switch]$Confirm15,
    [string]$Device
)

$ErrorActionPreference = 'Stop'

$code = @'
using System;
using System.Runtime.InteropServices;
public class VddApi {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Ansi)]
  public struct DEVMODE {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string dmDeviceName;
    public ushort dmSpecVersion; public ushort dmDriverVersion; public ushort dmSize;
    public ushort dmDriverExtra; public uint dmFields;
    public int dmPositionX; public int dmPositionY; public uint dmDisplayOrientation; public uint dmDisplayFixedOutput;
    public short dmColor; public short dmDuplex; public short dmYResolution; public short dmTTOption;
    public short dmCollate; [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string dmFormName;
    public ushort dmLogPixels; public uint dmBitsPerPel; public uint dmPelsWidth; public uint dmPelsHeight;
    public uint dmDisplayFlags; public uint dmDisplayFrequency;
    public uint dmICMMethod; public uint dmICMIntent; public uint dmMediaType; public uint dmDitherType;
    public uint dmReserved1; public uint dmReserved2; public uint dmPanningWidth; public uint dmPanningHeight;
  }
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
  public struct DISPLAY_DEVICE {
    public uint cb;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)]  public string DeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string DeviceString;
    public uint StateFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string DeviceID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string DeviceKey;
  }
  [DllImport("user32.dll", CharSet=CharSet.Ansi)]
  public static extern bool EnumDisplaySettingsEx(string dev, int mode, ref DEVMODE dm, uint flags);
  [DllImport("user32.dll", CharSet=CharSet.Ansi)]
  public static extern int ChangeDisplaySettingsEx(string dev, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr lParam);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)]
  public static extern bool EnumDisplayDevices(string dev, uint num, ref DISPLAY_DEVICE dd, uint flags);
}
'@
if (-not ('VddApi' -as [type])) { Add-Type -TypeDefinition $code }

# ChangeDisplaySettingsEx flags and DEVMODE field bits.
$CDS_TEST      = 0x02
$CDS_UPDATEREGISTRY = 0x01
$DM_BITSPERPEL = 0x40000
$DM_PELSWIDTH  = 0x80000
$DM_PELSHEIGHT = 0x100000
$DM_DISPLAYFREQUENCY = 0x400000

$DISP = @{ 0 = 'DISP_CHANGE_SUCCESSFUL'; -1 = 'DISP_CHANGE_RESTART'; -2 = 'DISP_CHANGE_FAILED'
           -3 = 'DISP_CHANGE_BADMODE';   -4 = 'DISP_CHANGE_NOTUPDATED'; -5 = 'DISP_CHANGE_BADFLAGS'
           -6 = 'DISP_CHANGE_BADPARAM';  -7 = 'DISP_CHANGE_BADDUALVIEW' }

function New-DevMode {
    $dm = New-Object VddApi+DEVMODE
    $dm.dmSize = [uint16][System.Runtime.InteropServices.Marshal]::SizeOf($dm)
    return $dm
}

function Find-VddDevice {
    # EnumDisplayDevices needs a real NULL, not the empty string PowerShell would pass.
    $i = 0
    while ($true) {
        $dd = New-Object VddApi+DISPLAY_DEVICE
        $dd.cb = [uint32][System.Runtime.InteropServices.Marshal]::SizeOf($dd)
        if (-not [VddApi]::EnumDisplayDevices([NullString]::Value, $i, [ref]$dd, 0)) { break }
        if ($dd.DeviceString -match 'Virtual Display Driver') { return $dd.DeviceName }
        $i++
    }
    throw "Virtual Display Driver 어댑터를 찾지 못했습니다. -Device 로 직접 지정하세요."
}

function Get-Modes([string]$dev, [uint32]$flags) {
    $dm = New-DevMode
    $out = New-Object System.Collections.Generic.List[object]
    $i = 0
    while ([VddApi]::EnumDisplaySettingsEx($dev, $i, [ref]$dm, $flags)) {
        $out.Add([pscustomobject]@{ W = [int]$dm.dmPelsWidth; H = [int]$dm.dmPelsHeight
                                    Hz = [int]$dm.dmDisplayFrequency; Bpp = [int]$dm.dmBitsPerPel })
        $i++
    }
    return $out
}

function Get-Current([string]$dev) {
    $dm = New-DevMode
    [void][VddApi]::EnumDisplaySettingsEx($dev, -1, [ref]$dm, 0)
    return $dm
}

if (-not $Device) { $Device = Find-VddDevice }

$cur = Get-Current $Device
Write-Host "장치   : $Device (Virtual Display Driver)"
Write-Host ("현재   : {0}x{1} @ {2}Hz {3}bpp, 위치 ({4},{5})" -f `
    $cur.dmPelsWidth, $cur.dmPelsHeight, $cur.dmDisplayFrequency, $cur.dmBitsPerPel,
    $cur.dmPositionX, $cur.dmPositionY)
Write-Host ""

if ($PSCmdlet.ParameterSetName -eq 'List') {
    $modes = Get-Modes $Device 0
    Write-Host "해상도            재생률                     설정 UI"
    Write-Host "----------------  -------------------------  --------"
    $modes | Group-Object { '{0}x{1}' -f $_.W, $_.H } | Sort-Object { [int](($_.Name -split 'x')[0]) } | ForEach-Object {
        $first = $_.Group[0]
        $rates = ($_.Group.Hz | Sort-Object -Unique) -join ','
        # Settings hides anything with a side at or below 600; 800x600 is the documented
        # minimum and the list is filtered below it. The mode in use is always listed,
        # hidden or not, which is why 800x600 shows up there today.
        $isCurrent = ($first.W -eq $cur.dmPelsWidth) -and ($first.H -eq $cur.dmPelsHeight)
        $mark = if ($isCurrent) { '보임 (현재 모드)' } elseif (($first.W -le 600) -or ($first.H -le 600)) { '숨김' } else { '보임' }
        Write-Host ("{0,-16}  {1,-25}  {2}" -f $_.Name, $rates, $mark)
    }
    Write-Host ""
    Write-Host "적용: .\Set-VddMode.ps1 -Width 480 -Height 1920"
    return
}

# --- Set ---
$want = Get-Modes $Device 0 | Where-Object { $_.W -eq $Width -and $_.H -eq $Height -and $_.Hz -eq $Hz }
if (-not $want) {
    Write-Warning ("{0}x{1}@{2}Hz 는 드라이버 모드 목록에 없습니다. vdd_settings.xml 에 추가하고 드라이버를 재시작하세요." -f $Width, $Height, $Hz)
    Write-Host "사용 가능한 모드를 보려면 인수 없이 실행하세요."
    exit 1
}

# Start from the current mode so fields we do not set stay valid.
$dm = Get-Current $Device
$dm.dmPelsWidth  = [uint32]$Width
$dm.dmPelsHeight = [uint32]$Height
$dm.dmDisplayFrequency = [uint32]$Hz
$dm.dmBitsPerPel = 32
$dm.dmFields = $DM_PELSWIDTH -bor $DM_PELSHEIGHT -bor $DM_DISPLAYFREQUENCY -bor $DM_BITSPERPEL

$flags = if ($Test) { $CDS_TEST } else { $CDS_UPDATEREGISTRY }
$r = [VddApi]::ChangeDisplaySettingsEx($Device, [ref]$dm, [IntPtr]::Zero, $flags, [IntPtr]::Zero)
$label = if ($DISP.ContainsKey($r)) { $DISP[$r] } else { "code $r" }

if ($Test) {
    Write-Host ("테스트 {0}x{1}@{2}Hz -> {3} (변경 없음)" -f $Width, $Height, $Hz, $label)
    exit ([int]($r -ne 0))
}

if ($r -ne 0) {
    Write-Host ("적용 실패: {0}x{1}@{2}Hz -> {3}" -f $Width, $Height, $Hz, $label)
    exit 1
}

$now = Get-Current $Device
Write-Host ("적용됨 : {0}x{1} @ {2}Hz  ({3})" -f $now.dmPelsWidth, $now.dmPelsHeight, $now.dmDisplayFrequency, $label)

if ($Confirm15) {
    Write-Host ""
    Write-Host "15초 안에 아무 키나 누르면 유지합니다. 누르지 않으면 이전 모드로 되돌립니다."
    $deadline = (Get-Date).AddSeconds(15)
    $kept = $false
    while ((Get-Date) -lt $deadline) {
        if ($Host.UI.RawUI.KeyAvailable) { [void]$Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown'); $kept = $true; break }
        Start-Sleep -Milliseconds 200
    }
    if ($kept) {
        Write-Host "유지합니다."
    } else {
        $back = New-DevMode
        $back.dmPelsWidth = $cur.dmPelsWidth
        $back.dmPelsHeight = $cur.dmPelsHeight
        $back.dmDisplayFrequency = $cur.dmDisplayFrequency
        $back.dmBitsPerPel = $cur.dmBitsPerPel
        $back.dmFields = $DM_PELSWIDTH -bor $DM_PELSHEIGHT -bor $DM_DISPLAYFREQUENCY -bor $DM_BITSPERPEL
        [void][VddApi]::ChangeDisplaySettingsEx($Device, [ref]$back, [IntPtr]::Zero, $CDS_UPDATEREGISTRY, [IntPtr]::Zero)
        Write-Host ("되돌렸습니다: {0}x{1} @ {2}Hz" -f $cur.dmPelsWidth, $cur.dmPelsHeight, $cur.dmDisplayFrequency)
    }
}
