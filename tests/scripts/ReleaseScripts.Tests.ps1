# Tests scripts\publish-checked.ps1, build-installer.ps1 and publish.ps1 with real builds and the real nuget.org.
# Start them with run.ps1. Every case works in its own copy of the repository, in a new temp folder. All cases run
# first, a few at a time; the tests then look at what each one left behind.
# Keep this file ASCII: Windows PowerShell 5.1 would misread anything else.

BeforeAll {
    $ErrorActionPreference = 'Stop'
    $repo = Split-Path (Split-Path $PSScriptRoot)
    # GetFullPath, because %TEMP% can be a shortened name (RUNNER~1), and NuGet reports the full one.
    $work = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) "pimmer-test-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
    $shellExe = (Get-Process -Id $PID).Path
    $vulnerableVersion = '10.0.15' # of Microsoft.Extensions.Validation: GHSA-rqwp-67g9-2w53, high
    $app = 'src\Pimmer.App\Pimmer.App.csproj'
    $e = [char]0xE9 # e with an acute accent

    function Edit-Copy([string]$Path, [string]$Pattern, [string]$Replacement) {
        $text = [IO.File]::ReadAllText($Path)
        $count = [regex]::Matches($text, $Pattern).Count
        if ($count -ne 1) { throw "The tests need updating: '$Pattern' is $count times in $Path, not once." }
        [IO.File]::WriteAllText($Path, [regex]::Replace($text, $Pattern, $Replacement))
    }

    function New-Copy([string]$Path) {
        foreach ($file in $files) {
            $target = Join-Path $Path $file
            [IO.Directory]::CreateDirectory((Split-Path $target)) | Out-Null
            [IO.File]::Copy((Join-Path $repo $file), $target)
        }
        # publish.ps1 makes real shortcuts. No case should get that far; if one does, it stops here.
        Edit-Copy (Join-Path $Path 'scripts\publish.ps1') '(?m)^\$shell = New-Object -ComObject WScript\.Shell' "throw 'publish.ps1 reached the shortcuts'"
    }

    function Set-VulnerablePackage([string]$Path, [string]$Attributes = '') {
        Edit-Copy (Join-Path $Path $app) '(Include="Microsoft\.Extensions\.Validation") Version="[^"]+"' "`$1 Version=`"$vulnerableVersion`" $Attributes"
    }

    function Quote([string]$Text) { "'" + $Text.Replace("'", "''") + "'" }

    # Prepares a case: a copy of the repository in $Folder, and a script that runs $Command there and records how it ended.
    function New-Case([string]$Name, [string]$Command, [string]$Folder = 'repo', [switch]$Vulnerable, [string]$Attributes,
        [hashtable]$Environment = @{}, [string]$From, [scriptblock]$Prepare) {
        $dir = Join-Path $work $Name
        $case = [pscustomobject]@{
            Name = $Name; Dir = $dir; Repo = Join-Path $dir $Folder; Out = Join-Path $dir 'out'
            Script = Join-Path $dir 'case.ps1'; Log = Join-Path $dir 'log.txt'; Result = Join-Path $dir 'result.txt'
            Process = $null; Watch = $null; ExitCode = $null; Message = $null
        }
        New-Copy $case.Repo
        if ($Vulnerable) { Set-VulnerablePackage $case.Repo $Attributes }
        if ($Prepare) { & $Prepare $case }
        $from = if ($From) { Join-Path $dir $From } else { $case.Repo }

        $lines = @('$ErrorActionPreference = ''Stop''')
        $lines += $Environment.Keys | ForEach-Object { "`$env:$_ = $(Quote $Environment[$_].Replace('{dir}', $dir))" }
        $lines += "Set-Location -LiteralPath $(Quote $from)"
        $lines += "`$scripts = $(Quote (Join-Path $case.Repo 'scripts')); `$dir = $(Quote $dir)"
        $lines += "try { $Command; `$message = 'succeeded' } catch { `$message = `$_.Exception.Message }"
        $lines += "[IO.File]::WriteAllText($(Quote $case.Result), `$message)"
        $lines += 'if ($message -ne ''succeeded'') { exit 1 }; exit 0'
        # With a byte order mark, so that Windows PowerShell reads it as UTF-8.
        [IO.File]::WriteAllLines($case.Script, [string[]]$lines, (New-Object Text.UTF8Encoding $true))
        $cases[$Name] = $case
    }

    function Start-Case($Case) {
        $Case.Watch = [Diagnostics.Stopwatch]::StartNew()
        $Case.Process = Start-Process $shellExe -ArgumentList "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$($Case.Script)`"" `
            -PassThru -WindowStyle Hidden -RedirectStandardOutput $Case.Log -RedirectStandardError "$($Case.Log).err"
        $null = $Case.Process.Handle # without this, Windows PowerShell loses the exit code
    }

    function Invoke-Cases {
        $waiting = [Collections.Queue]::new(@($cases.Values))
        $running = @()
        while ($waiting.Count -or $running) {
            while ($waiting.Count -and $running.Count -lt 4) {
                $case = $waiting.Dequeue()
                Start-Case $case
                $running += $case
            }
            Start-Sleep -Milliseconds 200
            # Look at each process once: one that ends in between must not be missed.
            $ended = @($running | Where-Object { $_.Process.HasExited })
            $running = @($running | Where-Object { $_ -notin $ended })
            foreach ($case in $ended) {
                $case.Process.WaitForExit()
                $case.ExitCode = $case.Process.ExitCode
                $case.Message = if (Test-Path -LiteralPath $case.Result) { [IO.File]::ReadAllText($case.Result) } else { 'the case did not finish' }
                Write-Host "  $($case.Name): $([int]$case.Watch.Elapsed.TotalSeconds) s, exit code $($case.ExitCode)"
            }
        }
    }

    function Assert-Succeeded([string]$Name) {
        $case = $cases[$Name]
        $log = (Get-Content -LiteralPath $case.Log -Tail 30) -join "`n"
        $case.Message | Should -BeExactly 'succeeded' -Because "the build should pass; the end of its output:`n$log`n"
        $case.ExitCode | Should -Be 0
    }

    function Assert-Failed([string]$Name, [string]$Message) {
        $case = $cases[$Name]
        $case.Message | Should -BeLike "$Message*"
        $case.ExitCode | Should -Be 1
        $case.Out | Should -Not -Exist -Because 'a failed check leaves no build behind'
    }

    # Get-ChildItem, because Should -Exist reads square brackets in a path as a wildcard.
    function Get-Names([string]$Path) { @(Get-ChildItem -LiteralPath $Path -Recurse -File | ForEach-Object { $_.Name }) }

    $saved = @{}
    # So that no build process stays behind and holds on to the copies.
    $settings = @{ MSBUILDDISABLENODEREUSE = '1'; DOTNET_CLI_USE_MSBUILD_SERVER = '0'; UseSharedCompilation = 'false' }
    $settings.NUGET_HTTP_CACHE_PATH = Join-Path $work 'http'
    # A setting on this machine must not decide a case.
    foreach ($name in 'NoWarn', 'NuGetAudit', 'RestoreConfigFile', 'RestoreRootConfigDirectory') { $settings[$name] = $null }
    foreach ($name in $settings.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }

    $files = @(git -C $repo ls-files --cached --others --exclude-standard -- . ':!docs' ':!tests' ':!.github' |
        Where-Object { Test-Path -LiteralPath (Join-Path $repo $_) -PathType Leaf })
    if ($LASTEXITCODE -ne 0 -or -not $files) { throw 'git could not list the files of the repository.' }
    $cases = [ordered]@{}
    New-Item -ItemType Directory $work | Out-Null

    # Restore every package once, so that the cases need little from nuget.org. This also shows whether it can be
    # reached: the HTTP cache is new, so NuGet has to fetch the vulnerability data. (--no-http-cache still uses cached data.)
    $warm = Join-Path $work 'warm'
    New-Copy $warm
    function Restore-Warm([string]$Project, [string[]]$Options) {
        Push-Location -LiteralPath $warm
        try { $output = dotnet restore $Project --force @Options | Out-String } finally { Pop-Location }
        if ($output -match 'NU1900|NU1905|NU1301') { throw "nuget.org can't be reached, so the release scripts can't be tested. Check the connection and run the tests again.`n$output" }
        if ($LASTEXITCODE -ne 0) { throw "Restoring the packages for the tests failed.`n$output" }
    }
    $release = '-r', 'win-x64', '-p:SelfContained=true', '-p:PimmerReleaseBuild=true'
    Restore-Warm $app $release
    Restore-Warm 'tools\Pimmer.ReleaseCheck' @()
    Restore-Warm $app ($release + '-p:TargetLatestRuntimePatch=false')
    Set-VulnerablePackage $warm
    Restore-Warm $app ($release + '-p:NuGetAudit=false')

    # A NuGet config with no source that has vulnerability data, so that a restore that uses it finds nothing wrong.
    $otherConfig = {
        param($case)
        New-Item -ItemType Directory (Join-Path $case.Dir 'other\empty') | Out-Null
        [IO.File]::WriteAllText((Join-Path $case.Dir 'other\nuget.config'),
            '<configuration><packageSources><clear /><add key="empty" value="empty" /></packageSources><auditSources><clear /></auditSources></configuration>')
    }
    $accented = "r $e"
    $check = '& "$scripts\publish-checked.ps1" -OutDir "$dir\out"'

    # The slow ones first.
    New-Case 'accent' "$check -SelfContained" -Folder $accented
    # Without the latest patch, the build bundles .NET 10.0.0, which has known vulnerabilities.
    New-Case 'old-runtime' "$check -SelfContained" -Prepare {
        param($case)
        Edit-Copy (Join-Path $case.Repo $app) '<UseWPF>true</UseWPF>' '$0<TargetLatestRuntimePatch>false</TargetLatestRuntimePatch>'
    }

    # A stand-in for Inno Setup, first in PATH: it only writes down that it was called, and with what.
    $innoDir = Join-Path $work 'inno'
    New-Item -ItemType Directory $innoDir | Out-Null
    [IO.File]::WriteAllText("$innoDir\iscc.cs", 'class P { static void Main(string[] a) { System.IO.File.WriteAllLines(System.Environment.GetEnvironmentVariable("ISCC_LOG"), a); } }')
    $output = & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo "-out:$innoDir\ISCC.exe" "$innoDir\iscc.cs"
    if ($LASTEXITCODE -ne 0) { throw "The stand-in for Inno Setup did not build: $output" }
    $inno = @{ PATH = "$innoDir;$env:PATH"; ISCC_LOG = '{dir}\iscc.txt' }
    New-Case 'installer' '& "$scripts\build-installer.ps1" -Version 1.2.3' -Environment $inno
    New-Case 'installer-vulnerable' '& "$scripts\build-installer.ps1" -Version 1.2.3' -Vulnerable -Environment $inno

    New-Case 'brackets' $check -Folder 'r [x] y'
    New-Case 'elsewhere' '& "$scripts\publish-checked.ps1" -OutDir "$dir\out dir\"' -From 'elsewhere' -Prepare {
        param($case)
        New-Item -ItemType Directory (Join-Path $case.Dir 'elsewhere') | Out-Null
        [IO.File]::WriteAllText((Join-Path $case.Dir 'elsewhere\global.json'), '{ "sdk": { "version": "1.0.0", "rollForward": "disable" } }')
    }

    New-Case 'publish-vulnerable' '& "$scripts\publish.ps1" -InstallDir "$dir\installed" -NoDesktopShortcut' -Vulnerable -Environment @{ TEMP = '{dir}\temp'; TMP = '{dir}\temp' } -Prepare {
        param($case)
        foreach ($name in 'installed', 'temp') { New-Item -ItemType Directory (Join-Path $case.Dir $name) | Out-Null }
        [IO.File]::WriteAllText((Join-Path $case.Dir 'installed\Pimmer.exe'), 'the installed app')
    }

    New-Case 'plain' $check -Vulnerable
    New-Case 'nowarn-env' $check -Vulnerable -Environment @{ NoWarn = 'NU1903' }
    New-Case 'nowarn-package' $check -Vulnerable -Attributes 'NoWarn="NU1903"'
    New-Case 'audit-off' $check -Vulnerable -Environment @{ NuGetAudit = 'false' }
    New-Case 'config-file' $check -Vulnerable -Environment @{ RestoreConfigFile = '{dir}\other\nuget.config' } -Prepare $otherConfig
    New-Case 'config-root' $check -Vulnerable -Environment @{ RestoreRootConfigDirectory = '{dir}\other' } -Prepare $otherConfig
    New-Case 'accent-nowarn' $check -Folder $accented -Vulnerable -Attributes 'NoWarn="NU1903"'
    New-Case 'accent-config-root' $check -Folder $accented -Vulnerable -Environment @{ RestoreRootConfigDirectory = '{dir}\other' } -Prepare $otherConfig

    New-Case 'existing' $check -Prepare {
        param($case)
        New-Item -ItemType Directory $case.Out | Out-Null
        [IO.File]::WriteAllText((Join-Path $case.Out 'mine.txt'), 'my own file')
    }

    Invoke-Cases

    $vulnerable = 'Package check failed: dotnet restore ended with 1. A package has a known high or critical vulnerability.'
    $ignored = 'Package check failed: this build ignores NU1903.'
    $wrongConfig = "Package check failed: the restore did not use the repository's nuget.config"
}

AfterAll {
    foreach ($case in $cases.Values) {
        if ($case.Process -and -not $case.Process.HasExited) { taskkill /T /F /PID $case.Process.Id | Out-Null }
    }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}

Describe 'A vulnerable package fails publish-checked.ps1' {
    It 'in a plain build' { Assert-Failed 'plain' $vulnerable }
    It 'with NoWarn in the environment' { Assert-Failed 'nowarn-env' $ignored }
    It 'with NoWarn on the package' { Assert-Failed 'nowarn-package' $ignored }
    It 'with NuGetAudit=false in the environment' { Assert-Failed 'audit-off' $vulnerable }
    It 'with RestoreConfigFile in the environment' { Assert-Failed 'config-file' $vulnerable }
    It 'with RestoreRootConfigDirectory in the environment' { Assert-Failed 'config-root' $wrongConfig }
    It 'with NoWarn on the package, in a path with a space and an accent' { Assert-Failed 'accent-nowarn' $ignored }
    It 'with RestoreRootConfigDirectory, in a path with a space and an accent' { Assert-Failed 'accent-config-root' $wrongConfig }
}

Describe 'A vulnerable .NET runtime' {
    It 'fails a self-contained build' {
        Assert-Failed 'old-runtime' 'Runtime check failed: the bundled .NET runtime has a known high or critical vulnerability.'
    }
}

Describe 'An existing output folder' {
    It 'is refused and left unchanged' {
        $case = $cases['existing']
        $case.Message | Should -BeLike '*already exists. Delete it first*'
        $case.ExitCode | Should -Be 1
        Get-Names $case.Out | Should -Be 'mine.txt'
        [IO.File]::ReadAllText((Join-Path $case.Out 'mine.txt')) | Should -BeExactly 'my own file'
    }
}

Describe 'A normal build succeeds' {
    It 'self-contained, from a path with a space and an accent' {
        Assert-Succeeded 'accent'
        $names = Get-Names $cases['accent'].Out
        $names | Should -Contain 'Pimmer.exe'
        $names | Should -Contain 'coreclr.dll' -Because 'the .NET runtime is part of it'
    }
    It 'from a path with spaces and square brackets' {
        Assert-Succeeded 'brackets'
        Get-Names $cases['brackets'].Out | Should -Contain 'Pimmer.exe'
    }
    It 'from a folder that asks for another SDK, to a folder with a space and a trailing backslash' {
        Assert-Succeeded 'elsewhere'
        Get-Names (Join-Path $cases['elsewhere'].Dir 'out dir') | Should -Contain 'Pimmer.exe'
    }
}

Describe 'build-installer.ps1' {
    It 'calls Inno Setup after a good build' {
        Assert-Succeeded 'installer'
        $case = $cases['installer']
        [IO.File]::ReadAllLines((Join-Path $case.Dir 'iscc.txt')) | Should -Be '/DAppVersion=1.2.3', (Join-Path $case.Repo 'installer\Pimmer.iss')
        Get-Names (Join-Path $case.Repo 'artifacts\publish') | Should -Contain 'Pimmer.exe'
    }
    It 'makes no installer after a failed check' {
        Assert-Failed 'installer-vulnerable' $vulnerable
        $case = $cases['installer-vulnerable']
        Join-Path $case.Dir 'iscc.txt' | Should -Not -Exist
        Join-Path $case.Repo 'artifacts\publish' | Should -Not -Exist
    }
}

Describe 'Demo mode' {
    It 'is not in a release build' {
        Assert-Succeeded 'installer'
        $publish = Join-Path $cases['installer'].Repo 'artifacts\publish'
        # .NET stores type names as UTF-8 and string literals as UTF-16, so look for both.
        $text = foreach ($name in 'Pimmer.dll', 'Pimmer.Core.dll') {
            [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes((Join-Path $publish $name))).Replace("`0", '')
        }
        $text = $text -join ' '
        $text | Should -MatchExactly 'PimService' -Because 'this shows that the search finds a type'
        $text | Should -MatchExactly '--profile' -Because 'this shows that the search finds a string'
        $text | Should -Not -Match 'DemoTenant|DemoScreenshots|--demo'
    }
}

Describe 'publish.ps1' {
    It 'leaves the installed app unchanged after a failed check' {
        Assert-Failed 'publish-vulnerable' $vulnerable
        $installed = Join-Path $cases['publish-vulnerable'].Dir 'installed'
        Get-Names $installed | Should -Be 'Pimmer.exe'
        [IO.File]::ReadAllText((Join-Path $installed 'Pimmer.exe')) | Should -BeExactly 'the installed app'
    }
}
