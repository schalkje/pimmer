<#
.SYNOPSIS
  Builds Pimmer, starts it in demo mode with made-up roles, saves screenshots of an activation and closes it again.
  It needs no tenant and does not touch your own Pimmer data. Leave the window open while it runs, about half a minute.
.EXAMPLE
  .\scripts\demo-screenshots.ps1 -OutDir artifacts\screenshots
#>
param([string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $OutDir) { $OutDir = Join-Path $root 'artifacts\screenshots' }
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir).TrimEnd('\', '/')

# Remove only what an earlier run left, so that an old image never passes for a new one.
$names = '1-all-roles.png', '2-activating.png', '3-waiting.png', '4-active.png', '5-failed.png',
    '6-new-role.png', '7-used-role.png', '8-changed-message.png'
$paths = $names | ForEach-Object { Join-Path $OutDir $_ }
$errorFile = Join-Path $OutDir 'error.txt'
@($paths) + $errorFile | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Remove-Item -LiteralPath $_ }

# From the repository, because dotnet looks for global.json from the current folder. Demo mode is only in debug builds.
Push-Location -LiteralPath $root
try { dotnet run --project (Join-Path $root 'src\Pimmer.App') -c Debug -- --demo --screenshots $OutDir | Out-Host } finally { Pop-Location }
if ($LASTEXITCODE -ne 0) {
    $why = if (Test-Path -LiteralPath $errorFile) { Get-Content -LiteralPath $errorFile -Raw -Encoding UTF8 } else { 'Pimmer did not start or did not finish.' }
    throw "No complete set of screenshots ($LASTEXITCODE): $why"
}
$missing = $paths | Where-Object { -not (Test-Path -LiteralPath $_) }
if ($missing) { throw "These screenshots are missing: $($missing -join ', ')" }
$paths
