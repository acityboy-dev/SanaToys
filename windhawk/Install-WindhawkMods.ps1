<#
.SYNOPSIS
  Build and install the local Windhawk mods in this folder, and replay their settings.

.DESCRIPTION
  For each mod:
    1. compiles mods\<mod>.wh.cpp with Windhawk's bundled clang,
    2. copies the source to ModsSource and the dll to Engine\Mods\64,
    3. writes the mod's registry key and replays settings\<mod>.json exactly - values not
       in the JSON are removed,
    4. disables the upstream mod a fork replaces.
  Requires Windhawk to be installed and an elevated shell (steps 2-4 write HKLM / ProgramData).

  -SettingsOnly  skip the build; only replay the JSON settings (applied live by Windhawk).
  -BuildOnly     only compile into -OutDir; touches nothing else, needs no elevation.
  -IncludeLocalStorage  also replay the mod's LocalStorage (the island's dragged position and
                 the monitor it was dragged on). Machine-specific: only for restoring the
                 PC the snapshot came from.
  -DockMargin    empty space (in XAML units) left and right of the taskbar dock bar; the bar is
                 screen width minus twice this. The snapshot was taken on a 3440-wide screen
                 with 450 (bar = 2540). By default it is scaled to this PC's primary screen
                 width so the bar keeps the same proportion: 2560 wide -> 335 (bar = 1890).
                 Pass a number to choose the bar length yourself.
  -RestartWindhawk  run "windhawk.exe -restart -tray-only" afterwards so new dlls load.
                 This reloads every mod (the taskbar flickers); without it, toggle the mod in
                 the Windhawk UI or sign out/in.

  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).

.EXAMPLE
  .\Install-WindhawkMods.ps1 -RestartWindhawk
.EXAMPLE
  .\Install-WindhawkMods.ps1 -Mod local@windows-11-taskbar-styler-fork -SettingsOnly
#>
[CmdletBinding()]
param(
    [string[]]$Mod,
    [switch]$SettingsOnly,
    [switch]$BuildOnly,
    [switch]$RestartWindhawk,
    [switch]$IncludeLocalStorage,
    [int]$DockMargin = -1,
    [string]$OutDir = (Join-Path $env:TEMP 'sanatoys-windhawk-build'),
    [string]$WindhawkDir = (Join-Path $env:ProgramFiles 'Windhawk'),
    [string]$WindhawkData = (Join-Path $env:ProgramData 'Windhawk'),
    [string]$RegistryRoot = 'HKLM:\SOFTWARE\Windhawk\Engine'
)

$ErrorActionPreference = 'Stop'

# Link flags are spelled out here because the @compilerOptions headers are incomplete
# (the styler fork's header lacks d2d1/dwrite/dxguid/uuid/dwmapi/user32).
$Mods = [ordered]@{
    'local@battery-island3' = @{
        Libs     = '-lole32 -ldwmapi -ld2d1 -ldwrite -lmsimg32 -lgdi32 -luser32 -lgdiplus -lshell32 -lruntimeobject -luuid -ldxguid -lwindowsapp -lwindowscodecs -lshlwapi -lksuser -lwinmm'
        Replaces = $null
    }
    'local@windows-11-taskbar-styler-fork' = @{
        Libs     = '-lcomctl32 -lgdi32 -lole32 -loleaut32 -lruntimeobject -lversion -ld2d1 -ldwrite -ldxguid -luuid -ldwmapi -luser32 -Wl,--export-all-symbols'
        Replaces = 'windows-11-taskbar-styler'
    }
}

if (-not $Mod) { $Mod = @($Mods.Keys) }
foreach ($id in $Mod) { if (-not $Mods.Contains($id)) { throw "Unknown mod '$id'. Known: $($Mods.Keys -join ', ')" } }

function Test-Admin {
    $p = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-ModVersion([string]$source) {
    foreach ($line in (Get-Content -LiteralPath $source -TotalCount 40)) {
        if ($line -match '^//\s*@version\s+(\S+)') { return $Matches[1] }
    }
    throw "No @version header in $source"
}

function Build-Mod([string]$id) {
    $source = Join-Path $PSScriptRoot "mods\$id.wh.cpp"
    $version = Get-ModVersion $source
    $clang = Join-Path $WindhawkDir 'Compiler\bin\clang++.exe'
    $inc = Join-Path $WindhawkDir 'Compiler\include'
    $lib = Get-ChildItem (Join-Path $WindhawkDir 'Engine\*\64\windhawk.lib') |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not (Test-Path -LiteralPath $clang)) { throw "Windhawk compiler not found: $clang" }
    if (-not $lib) { throw "windhawk.lib not found under $WindhawkDir\Engine" }

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $dllName = '{0}_{1}_{2}.dll' -f $id, $version, (Get-Random -Minimum 100000 -Maximum 999999)
    $dll = Join-Path $OutDir $dllName

    # Passed as one string so the L"..." defines keep their quotes on the way to clang.
    $argLine = '-std=c++23 -O2 -shared -DUNICODE -D_UNICODE -DWINVER=0x0A00 -D_WIN32_WINNT=0x0A00 ' +
        '-D_WIN32_IE=0x0A00 -DNTDDI_VERSION=0x0A000008 -D__USE_MINGW_ANSI_STDIO=0 -DWH_MOD ' +
        ('-DWH_MOD_ID=L\"{0}\" -DWH_MOD_VERSION=L\"{1}\" ' -f $id, $version) +
        ('-I "{0}" -include windhawk_api.h -target x86_64-w64-mingw32 "{1}" "{2}" -o "{3}" ' -f $inc, $source, $lib.FullName, $dll) +
        $Mods[$id].Libs

    Write-Host "Building $id $version ..."
    $log = Join-Path $OutDir "$id.build.log"
    $p = Start-Process -FilePath $clang -ArgumentList $argLine -NoNewWindow -Wait -PassThru `
        -RedirectStandardError $log -RedirectStandardOutput "$log.out"
    if ($p.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $dll)) {
        Get-Content -LiteralPath $log | Select-Object -Last 40 | Write-Host
        throw "Build failed for $id (exit $($p.ExitCode)); full log: $log"
    }
    return [pscustomobject]@{ Id = $id; Version = $version; Source = $source; Dll = $dll; DllName = $dllName }
}

function Write-Values([string]$path, $values) {
    if (-not (Test-Path -LiteralPath $path)) { New-Item -Path $path -Force | Out-Null }
    $key = Get-Item -LiteralPath $path
    $wanted = @{}
    foreach ($v in $values) { $wanted[$v.name] = $true }
    foreach ($name in $key.GetValueNames()) {
        if (-not $wanted.ContainsKey($name)) { Remove-ItemProperty -LiteralPath $path -Name $name }
    }
    foreach ($v in $values) {
        if ($v.kind -eq 'DWord') {
            New-ItemProperty -LiteralPath $path -Name $v.name -PropertyType DWord -Value ([int]$v.value) -Force | Out-Null
        } else {
            New-ItemProperty -LiteralPath $path -Name $v.name -PropertyType String -Value ([string]$v.value) -Force | Out-Null
        }
    }
}

# The dock bar length is the theme constant DockMargin (450, tuned for a 3440-wide screen).
# A user styleConstant of the same name overrides the theme's, so the bar is resized through
# settings alone - the mod source stays untouched.
$ReferenceWidth = 3440
$ReferenceDockMargin = 450

function Get-DockMargin {
    if ($DockMargin -ge 0) { return $DockMargin }
    Add-Type -AssemblyName System.Windows.Forms
    # Not DPI-aware on purpose: this yields the width in scaled units, which is what XAML uses.
    $width = [Windows.Forms.Screen]::PrimaryScreen.Bounds.Width
    return [int][Math]::Round($ReferenceDockMargin * $width / $ReferenceWidth)
}

function Set-StyleConstant($settings, [string]$name, [string]$value) {
    $prefix = 'styleConstants['
    $others = @($settings | Where-Object { -not $_.name.StartsWith($prefix) })
    $consts = @($settings | Where-Object { $_.name.StartsWith($prefix) } |
        Sort-Object { [int]($_.name.Substring($prefix.Length).TrimEnd(']')) } |
        ForEach-Object { [string]$_.value } |
        Where-Object { $_ -ne '' -and -not $_.StartsWith("$name=") })
    $consts += "$name=$value"
    $consts += ''   # Windhawk arrays end with an empty entry
    $result = $others
    for ($i = 0; $i -lt $consts.Count; $i++) {
        $result += [pscustomobject]@{ name = "$prefix$i]"; kind = 'String'; value = $consts[$i] }
    }
    return ,$result
}

function Set-ModValue([string]$path, [string]$name, [string]$type, $value) {
    New-ItemProperty -LiteralPath $path -Name $name -PropertyType $type -Value $value -Force | Out-Null
}

function Install-Settings([string]$id, $built) {
    $file = Join-Path $PSScriptRoot "settings\$id.json"
    $doc = [IO.File]::ReadAllText($file, [Text.Encoding]::UTF8) | ConvertFrom-Json
    $modPath = Join-Path $RegistryRoot "Mods\$id"
    $fresh = -not (Test-Path -LiteralPath $modPath)
    if ($fresh -and -not $built) { throw "$id is not installed yet; run without -SettingsOnly first." }
    if ($fresh) { New-Item -Path $modPath -Force | Out-Null }

    if ($built) {
        Set-ModValue $modPath 'LibraryFileName' String $built.DllName
        Set-ModValue $modPath 'Version' String $built.Version
        Set-ModValue $modPath 'Disabled' DWord 0
    }
    # A tool mod's host is only spawned when Include is set - never leave it empty.
    Set-ModValue $modPath 'Include' String $doc.include
    Set-ModValue $modPath 'Exclude' String $doc.exclude
    Set-ModValue $modPath 'Architecture' String $doc.architecture
    Set-ModValue $modPath 'LoggingEnabled' DWord ([int]$doc.loggingEnabled)

    $settings = @($doc.settings)
    if ($id -eq 'local@windows-11-taskbar-styler-fork') {
        $margin = Get-DockMargin
        if ($margin -ne $ReferenceDockMargin) {
            $settings = Set-StyleConstant $settings 'DockMargin' "$margin"
            Write-Host "Dock bar: DockMargin=$margin (snapshot value $ReferenceDockMargin)"
        }
    }
    Write-Values (Join-Path $modPath 'Settings') $settings
    if ($IncludeLocalStorage -and @($doc.localStorage).Count -gt 0) {
        Write-Values (Join-Path $RegistryRoot "ModsWritable\$id\LocalStorage") @($doc.localStorage)
    }
    # Windhawk notices settings edits through this timestamp.
    $now = [int][DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    Set-ModValue $modPath 'SettingsChangeTime' DWord $now
    Write-Host ("{0}: {1} settings applied" -f $id, $settings.Count)
}

# ---------------------------------------------------------------------------------------------

if ($BuildOnly) {
    foreach ($id in $Mod) { $b = Build-Mod $id; Write-Host "  -> $($b.Dll)" }
    return
}

if (-not (Test-Admin)) { throw 'Run this from an elevated PowerShell (it writes HKLM and ProgramData).' }

foreach ($id in $Mod) {
    $built = $null
    if (-not $SettingsOnly) {
        $built = Build-Mod $id
        $srcDir = Join-Path $WindhawkData 'ModsSource'
        $dllDir = Join-Path $WindhawkData 'Engine\Mods\64'
        # The island logs to and reads its data from this folder; it must exist.
        New-Item -ItemType Directory -Force -Path $srcDir, $dllDir, (Join-Path $env:ProgramData 'BatteryTray') | Out-Null
        Copy-Item -LiteralPath $built.Source -Destination (Join-Path $srcDir "$id.wh.cpp") -Force
        Copy-Item -LiteralPath $built.Dll -Destination (Join-Path $dllDir $built.DllName) -Force
    }
    Install-Settings $id $built

    $upstream = $Mods[$id].Replaces
    if ($built -and $upstream) {
        $upPath = Join-Path $RegistryRoot "Mods\$upstream"
        if (Test-Path -LiteralPath $upPath) {
            Set-ModValue $upPath 'Disabled' DWord 1
            Write-Host "$upstream disabled (replaced by $id)"
        }
    }
}

if ($RestartWindhawk) {
    Start-Process -FilePath (Join-Path $WindhawkDir 'windhawk.exe') -ArgumentList '-restart', '-tray-only'
    Write-Host 'Windhawk restarted.'
} elseif (-not $SettingsOnly) {
    Write-Host 'New dlls load on the next Windhawk restart (rerun with -RestartWindhawk, or toggle the mods in the UI).'
}
