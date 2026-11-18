<#
.SYNOPSIS
  Snapshot the live Windhawk settings of the mods kept in this folder into settings\<mod>.json.

.DESCRIPTION
  Windhawk stores per-mod settings in HKLM\SOFTWARE\Windhawk\Engine\Mods\<mod>\Settings (flat
  value names such as "controlStyles[1].styles[0]") and mod-private state in
  ...\ModsWritable\<mod>\LocalStorage. This script reads both and writes one JSON file per mod,
  which Install-WindhawkMods.ps1 replays. Reading HKLM needs no elevation.

  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).

.EXAMPLE
  .\Export-ModSettings.ps1
#>
[CmdletBinding()]
param(
    [string[]]$Mod = @('local@battery-island3', 'local@windows-11-taskbar-styler-fork'),
    [string]$RegistryRoot = 'HKLM:\SOFTWARE\Windhawk\Engine',
    [string]$OutDir = (Join-Path $PSScriptRoot 'settings')
)

$ErrorActionPreference = 'Stop'

function Read-Values([string]$path, [switch]$skipOther) {
    $list = @()
    if (-not (Test-Path -LiteralPath $path)) { return ,$list }
    $key = Get-Item -LiteralPath $path
    foreach ($name in ($key.GetValueNames() | Sort-Object)) {
        $kind = $key.GetValueKind($name)
        if ($kind -eq 'DWord') {
            $list += [ordered]@{ name = $name; kind = 'DWord'; value = [int]$key.GetValue($name) }
        } elseif ($kind -eq 'String') {
            $list += [ordered]@{ name = $name; kind = 'String'; value = [string]$key.GetValue($name) }
        } elseif ($skipOther) {
            # e.g. the styler's binary statsTimerLastTime - bookkeeping, not configuration
            continue
        } else {
            throw "Unsupported value kind '$kind' for '$name' under $path"
        }
    }
    return ,$list
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

foreach ($id in $Mod) {
    $modPath = Join-Path $RegistryRoot "Mods\$id"
    if (-not (Test-Path -LiteralPath $modPath)) { throw "Mod is not installed: $modPath" }
    $k = Get-Item -LiteralPath $modPath

    $doc = [ordered]@{
        id             = $id
        version        = [string]$k.GetValue('Version')
        include        = [string]$k.GetValue('Include')
        exclude        = [string]$k.GetValue('Exclude')
        architecture   = [string]$k.GetValue('Architecture')
        loggingEnabled = [int]$k.GetValue('LoggingEnabled', 0)
        settings       = Read-Values (Join-Path $modPath 'Settings')
        localStorage   = Read-Values (Join-Path $RegistryRoot "ModsWritable\$id\LocalStorage") -skipOther
    }

    $json = $doc | ConvertTo-Json -Depth 5
    # PS 5.1 escapes markup characters; undo that so XAML values stay readable in diffs.
    $u = [string][char]92 + 'u00'
    $json = $json.Replace($u + '3c', '<').Replace($u + '3e', '>').Replace($u + '27', "'").Replace($u + '26', '&')

    $file = Join-Path $OutDir "$id.json"
    [IO.File]::WriteAllText($file, $json + "`r`n", (New-Object Text.UTF8Encoding($false)))
    "{0}: {1} settings, {2} local-storage values -> {3}" -f $id, $doc.settings.Count, $doc.localStorage.Count, $file
}
