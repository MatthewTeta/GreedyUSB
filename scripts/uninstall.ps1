<#
.SYNOPSIS
    Removes the GreedyUSB service and tray app. Backups and config are left in place
    unless -RemoveData is given (backups are never deleted).
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'GreedyUSB'),
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'
$serviceName = 'GreedyUSB'

Get-Process GreedyUSB.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'GreedyUSBTray' -ErrorAction SilentlyContinue

if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $serviceName | Out-Null
}

if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }

if ($RemoveData) {
    $data = Join-Path $env:ProgramData 'GreedyUSB'
    if (Test-Path $data) { Remove-Item $data -Recurse -Force }
    Write-Host "Removed $data (config, state, logs). Backup folder was not touched."
}

Write-Host 'GreedyUSB uninstalled.' -ForegroundColor Green
