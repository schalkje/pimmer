<#
.SYNOPSIS
  Publishes Pimmer to a fixed install folder and creates Start menu / desktop shortcuts.
.EXAMPLE
  .\scripts\publish.ps1
  .\scripts\publish.ps1 -SelfContained -NoDesktopShortcut
#>
param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Pimmer",
    [switch]$SelfContained,
    [switch]$NoDesktopShortcut
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $InstallDir 'Pimmer.exe'

$staging = Join-Path $env:TEMP "pimmer-publish-$(Get-Random)"
# Throws when a check fails, before anything below touches the installed app.
& (Join-Path $PSScriptRoot 'publish-checked.ps1') -OutDir $staging -SelfContained:$SelfContained

# The installed exe is locked while running.
Get-Process Pimmer -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $exe } |
    ForEach-Object { Write-Host "Stopping running Pimmer (PID $($_.Id))"; Stop-Process -Id $_.Id; $_.WaitForExit(5000) | Out-Null }

# Windows can hold the files for a moment after the app has stopped.
$giveUp = (Get-Date).AddSeconds(15)
while (Test-Path $InstallDir) {
    try { Remove-Item $InstallDir -Recurse -Force }
    catch { if ((Get-Date) -gt $giveUp) { throw }; Start-Sleep -Milliseconds 500 }
}
New-Item -ItemType Directory -Path (Split-Path $InstallDir) -Force | Out-Null
Move-Item $staging $InstallDir

$shell = New-Object -ComObject WScript.Shell
function New-Shortcut([string]$path) {
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'Pimmer - PIM manager'
    $lnk.Save()
    Write-Host "Shortcut: $path"
}

New-Shortcut (Join-Path ([Environment]::GetFolderPath('Programs')) 'Pimmer.lnk')
if (-not $NoDesktopShortcut) {
    New-Shortcut (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Pimmer.lnk')
}

Write-Host "Installed: $exe"
