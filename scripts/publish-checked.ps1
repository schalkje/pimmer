<#
.SYNOPSIS
  Publishes Pimmer to a new folder, and fails unless its vulnerability check ran and found nothing. Used by
  build-installer.ps1 and publish.ps1; docs\design.md, section 11, describes the rules.
.EXAMPLE
  .\scripts\publish-checked.ps1 -OutDir artifacts\publish -SelfContained
#>
param(
    [Parameter(Mandatory)][string]$OutDir,
    [switch]$SelfContained,
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\Pimmer.App\Pimmer.App.csproj'
$rid = 'win-x64'

$retry = 'NuGet could not get the vulnerability data, so nothing was checked. Check the connection to nuget.org and run the script again.'
$accept = 'If there is no fix yet, accept the advisory in Directory.Build.props, as docs\design.md, section 11, describes.'

# These settings are explicit, because an environment variable such as NuGetAudit=false would turn the check off, and
# RestoreConfigFile would replace nuget.config, which says where the vulnerability data comes from.
$properties = @('-p:PimmerReleaseBuild=true', "-p:SelfContained=$($SelfContained.IsPresent)",
    '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low', '-p:RestoreConfigFile=')
if ($Version) { $properties += "-p:Version=$Version" }

# dotnet looks for global.json from the current folder, so run it from the repository.
# Windows PowerShell passes a path with a space and a trailing backslash on wrongly, so take the backslash off.
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir).TrimEnd('\', '/')
# Only ever delete a folder that this script made itself.
if (Test-Path -LiteralPath $OutDir) { throw "$OutDir already exists. Delete it first, or give a new folder." }
Push-Location -LiteralPath $root
try {
    # --force: a restore that is up to date does not check the packages again.
    dotnet restore $project --force -r $rid @properties | Tee-Object -Variable restoreOutput | Out-Host
    if ($LASTEXITCODE -ne 0) {
        $why = switch -Regex ("$restoreOutput") {
            'error NU190[34]' { "A package has a known high or critical vulnerability. Update it. $accept" }
            'error NU190[05]' { $retry }
        }
        throw "Package check failed: dotnet restore ended with $LASTEXITCODE. $($why -join ' ')"
    }

    # Settings such as NoWarn, in an environment variable or on one package, can still silence the check. So look at
    # what the restore of each project really used.
    $codes = 'NU1900', 'NU1903', 'NU1904', 'NU1905'
    $appFolder = Split-Path $project
    $libraries = (Get-Content -LiteralPath (Join-Path $appFolder 'obj\project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json).libraries
    $folders = @($appFolder) + @($libraries.PSObject.Properties.Value | Where-Object { $_.type -eq 'project' } |
        ForEach-Object { Join-Path $appFolder (Split-Path $_.msbuildProject) })
    $ignored = $folders | ForEach-Object {
        $used = (Get-Content -LiteralPath (Join-Path $_ 'obj\project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json).project
        if ((Join-Path $root 'nuget.config') -notin $used.restore.configFilePaths) {
            throw "Package check failed: the restore did not use the repository's nuget.config, so the packages may not be checked. Look for an environment variable such as RestoreRootConfigDirectory, remove it and run the script again."
        }
        $rules = $used.restore.warningProperties
        $onPackages = $used.frameworks.PSObject.Properties.Value | ForEach-Object { $_.dependencies.PSObject.Properties.Value.noWarn }
        $codes | Where-Object { $_ -in $rules.noWarn -or $_ -in $rules.warnNotAsError -or $_ -notin $rules.warnAsError -or $_ -in $onPackages }
    } | Select-Object -Unique
    if ($ignored) {
        throw "Package check failed: this build ignores $($ignored -join ', '). Take them out of NoWarn and WarningsNotAsErrors, in the projects and in environment variables, and run the script again."
    }

    try {
        dotnet publish $project -c Release -r $rid --no-restore @properties -o $OutDir -nologo -v q | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

        if ($SelfContained) {
            $items = dotnet msbuild $project -getItem:NuGetAuditSuppress -p:Configuration=Release "-p:RuntimeIdentifier=$rid" @properties
            if ($LASTEXITCODE -ne 0) { throw "Reading the accepted advisories failed ($LASTEXITCODE): $items" }
            $accepted = @((($items -join "`n") | ConvertFrom-Json).Items.NuGetAuditSuppress | Where-Object { $_ } |
                ForEach-Object { '--accept'; $_.Identity })

            # Built apart from the run, because a failed build also ends 'dotnet run' with 1, the tool's code for "vulnerable".
            $tool = Join-Path $root 'tools\Pimmer.ReleaseCheck'
            dotnet build $tool -nologo -v q | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Runtime check failed: the check tool did not build ($LASTEXITCODE), so the bundled .NET runtime was not checked. See the message above." }

            dotnet run --no-build --project $tool -- (Join-Path $OutDir 'Pimmer.runtimeconfig.json') --rid $rid @accepted | Out-Host
            switch ($LASTEXITCODE) {
                0 { }
                1 { throw "Runtime check failed: the bundled .NET runtime has a known high or critical vulnerability. The .NET SDK decides its version, and this build used SDK $(dotnet --version). Update that SDK and run the script again. $accept" }
                default { throw "Runtime check failed: it could not run ($LASTEXITCODE), so the bundled .NET runtime was not checked. See the message above, check the connection to nuget.org and run the script again." }
            }
        }
    }
    catch {
        # Leave no unchecked build behind.
        if (Test-Path -LiteralPath $OutDir) { Remove-Item -LiteralPath $OutDir -Recurse -Force }
        throw
    }
}
finally {
    Pop-Location
}
