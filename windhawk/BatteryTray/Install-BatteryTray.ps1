<#
.SYNOPSIS
  Publish BatteryTray (the headless battery collector Battery Island reads) and register its
  logon task.

.DESCRIPTION
  BatteryTray polls Razer / Sony INZONE wireless devices over HID and writes
  C:\ProgramData\BatteryTray\status.txt, which the Battery Island Windhawk mod displays.
  This script:
    1. stops a running collector (it locks the published dll),
    2. runs "dotnet publish -c Release" into -InstallDir (needs the .NET 9 SDK),
    3. registers the scheduled task "BatteryTray" (at logon + 10 s, current user, no time limit),
    4. starts it.
  Run from an elevated PowerShell. Keep this file ASCII-only.

.EXAMPLE
  .\Install-BatteryTray.ps1
.EXAMPLE
  .\Install-BatteryTray.ps1 -InstallDir D:\BatteryTray\app
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramData 'BatteryTray\app'),
    [string]$TaskName = 'BatteryTray'
)

$ErrorActionPreference = 'Stop'

$principalCheck = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principalCheck.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an elevated PowerShell (registering a logon task needs it).'
}

if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
}
Get-Process -Name BatteryTray -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force -Path $InstallDir, (Join-Path $env:ProgramData 'BatteryTray') | Out-Null
& dotnet publish (Join-Path $PSScriptRoot 'BatteryTray.csproj') -c Release -o $InstallDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

$exe = Join-Path $InstallDir 'BatteryTray.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Publish produced no $exe" }

# The fully qualified name is required: a bare user name makes Register-ScheduledTask fail
# with "The parameter is incorrect".
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $exe
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$trigger.Delay = 'PT10S'
$taskPrincipal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $taskPrincipal `
    -Settings $settings -Force `
    -Description 'Headless battery collector for Razer / Sony INZONE devices; writes C:\ProgramData\BatteryTray\status.txt for Battery Island.' | Out-Null

Start-ScheduledTask -TaskName $TaskName
Write-Host "BatteryTray installed to $InstallDir and started (task '$TaskName')."
