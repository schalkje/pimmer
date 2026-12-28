<#
.SYNOPSIS
  Runs the tests of the release scripts in the PowerShell it is started with. Run it in both Windows PowerShell 5.1
  and PowerShell 7. It needs a connection to nuget.org.
.EXAMPLE
  .\tests\scripts\run.ps1
#>
$ErrorActionPreference = 'Stop'
# Windows comes with Pester 3.4.0, which can't run these tests.
$version = '6.3.0'
if (-not (Get-Module Pester -ListAvailable | Where-Object { $_.Version -eq $version })) {
    throw "Pester $version is not installed for this PowerShell. Install it with: Install-Module Pester -RequiredVersion $version -Scope CurrentUser -Force -SkipPublisherCheck"
}
Import-Module Pester -RequiredVersion $version

$config = New-PesterConfiguration
$config.Run.Path = Join-Path $PSScriptRoot 'ReleaseScripts.Tests.ps1'
$config.Run.Throw = $true
$config.Output.Verbosity = 'Detailed'
Write-Host "PowerShell $($PSVersionTable.PSVersion)"
Invoke-Pester -Configuration $config
