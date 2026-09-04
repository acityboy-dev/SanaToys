<#
.SYNOPSIS
Enables, inspects, or disables Windows Internet Connection Sharing for StackChan USB networking.
.EXAMPLE
.\PC-인터넷-공유.ps1 -Action Enable -InternetAdapter "Ethernet"
.EXAMPLE
.\PC-인터넷-공유.ps1 -Action Enable -InternetAdapter "이더넷"
.NOTES
Run as administrator. InternetAdapter must name the connected adapter on this PC.
The default StackChanMac identifies the current custom firmware's USB host adapter.
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [ValidateSet('Status', 'Enable', 'Disable')][string]$Action = 'Status',
    [string]$InternetAdapter = 'Ethernet',
    [string]$StackChanMac = '7E-4F-AD-AF-C4-C1'
)
$ErrorActionPreference = 'Stop'
$usb = @(Get-NetAdapter | Where-Object { $_.MacAddress -eq $StackChanMac })
if ($usb.Count -ne 1) { throw 'StackChan USB network adapter not found uniquely. Install/test the custom firmware first.' }
$source = Get-NetAdapter -Name $InternetAdapter
if ($source.InterfaceGuid -eq $usb[0].InterfaceGuid) { throw 'Internet source and StackChan adapter must differ.' }
if ($Action -eq 'Enable' -and $source.Status -ne 'Up') { throw 'The selected PC internet adapter is disconnected.' }
$manager = New-Object -ComObject HNetCfg.HNetShare
$connections = @($manager.EnumEveryConnection() | ForEach-Object {
    $properties = $manager.NetConnectionProps($_)
    [pscustomobject]@{
        Name = $properties.Name
        Guid = [guid]$properties.Guid
        Config = $manager.INetSharingConfigurationForINetConnection($_)
    }
})
$public = $connections | Where-Object { $_.Guid -eq [guid]$source.InterfaceGuid }
$private = $connections | Where-Object { $_.Guid -eq [guid]$usb[0].InterfaceGuid }
if (!$public -or !$private) { throw 'Windows Internet Connection Sharing could not resolve the selected adapters.' }
if ($Action -eq 'Status') {
    $connections | Select-Object Name, @{n='Shared';e={$_.Config.SharingEnabled}}, @{n='Role';e={if ($_.Config.SharingEnabled) {$_.Config.SharingConnectionType} else {'-'}}}
    return
}
$statePath = Join-Path $PSScriptRoot 'pc-sharing-state.json'
if ($Action -eq 'Enable') {
    $other = @($connections | Where-Object { $_.Config.SharingEnabled -and $_.Guid -notin @($public.Guid,$private.Guid) })
    if ($other.Count) { throw 'Another adapter already uses Internet Connection Sharing. Existing sharing was left unchanged.' }
    if ($public.Config.SharingEnabled -or $private.Config.SharingEnabled) {
        if ($public.Config.SharingEnabled -and $private.Config.SharingEnabled -and
            $public.Config.SharingConnectionType -eq 0 -and $private.Config.SharingConnectionType -eq 1) {
            Write-Output 'This adapter pair is already shared.'
            return
        }
        throw 'Selected adapters already have a different sharing configuration; no changes were made.'
    }
    if (Test-Path -LiteralPath $statePath) { throw 'A previous sharing record exists. Inspect or disable it before enabling a new pair.' }
    @{PublicGuid=$public.Guid; PrivateGuid=$private.Guid} | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
    try {
        $public.Config.EnableSharing(0)
        $private.Config.EnableSharing(1)
        if (!$public.Config.SharingEnabled -or !$private.Config.SharingEnabled) { throw 'Sharing verification failed.' }
        Write-Output 'PC internet sharing enabled. Wait for StackChan to obtain its USB DHCP address.'
    } catch {
        $originalError = $_
        if ($private.Config.SharingEnabled) { $private.Config.DisableSharing() }
        if ($public.Config.SharingEnabled) { $public.Config.DisableSharing() }
        Remove-Item -LiteralPath $statePath
        throw $originalError
    }
} else {
    if (!(Test-Path -LiteralPath $statePath)) { throw 'No sharing record from this script exists; existing sharing was left unchanged.' }
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ([guid]$state.PublicGuid -ne $public.Guid -or [guid]$state.PrivateGuid -ne $private.Guid) {
        throw 'Adapter identity differs from the saved sharing record; no changes were made.'
    }
    if (($public.Config.SharingEnabled -and $public.Config.SharingConnectionType -ne 0) -or
        ($private.Config.SharingEnabled -and $private.Config.SharingConnectionType -ne 1) -or
        @($connections | Where-Object { $_.Config.SharingEnabled -and $_.Guid -notin @($public.Guid,$private.Guid) }).Count) {
        throw 'Sharing configuration changed since this script enabled it; no changes were made.'
    }
    if ($private.Config.SharingEnabled) { $private.Config.DisableSharing() }
    if ($public.Config.SharingEnabled) { $public.Config.DisableSharing() }
    Remove-Item -LiteralPath $statePath
    Write-Output 'The sharing created by this script has been disabled.'
}
