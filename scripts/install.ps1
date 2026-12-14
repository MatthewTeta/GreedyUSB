<#
.SYNOPSIS
    Installs (or upgrades) the GreedyUSB service and tray app. Run elevated after scripts\build.ps1.
#>
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [string]$SourceDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'publish'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'GreedyUSB')
)

$ErrorActionPreference = 'Stop'
$serviceName = 'GreedyUSB'
$serviceExe = Join-Path $InstallDir 'Service\GreedyUSB.Service.exe'
$trayExe = Join-Path $InstallDir 'Tray\GreedyUSB.Tray.exe'

foreach ($dir in 'Service', 'Tray') {
    if (-not (Test-Path (Join-Path $SourceDir $dir))) { throw "Missing $SourceDir\$dir - run scripts\build.ps1 first." }
}

# Stop running instances so files can be replaced.
Get-Process GreedyUSB.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
$existing = Get-Service $serviceName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne 'Stopped') {
    Stop-Service $serviceName -Force
    (Get-Service $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}

New-Item -ItemType Directory -Force $InstallDir | Out-Null
foreach ($dir in 'Service', 'Tray') {
    $target = Join-Path $InstallDir $dir
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    Copy-Item (Join-Path $SourceDir $dir) $target -Recurse
}

if (-not $existing) {
    New-Service -Name $serviceName -BinaryPathName "`"$serviceExe`"" -DisplayName 'GreedyUSB' `
        -Description 'Automatically backs up USB flash drives when they are connected.' -StartupType Automatic | Out-Null
}
else {
    sc.exe config $serviceName binPath= "`"$serviceExe`"" start= auto | Out-Null
}
# Restart on crash: 5s, 5s, then 60s; reset failure count after a day.
sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/5000/restart/60000 | Out-Null
Start-Service $serviceName

# Tray app for every user at logon.
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'GreedyUSBTray' -Value "`"$trayExe`""

# Start the tray for the current (non-elevated) user via Explorer so it doesn't run elevated.
Start-Process explorer.exe -ArgumentList "`"$trayExe`""

Write-Host "GreedyUSB installed to $InstallDir. Config: $env:ProgramData\GreedyUSB\config.json" -ForegroundColor Green
