<#
Independent integration test for FancyADBMirror (fake adb.exe / scrcpy.exe, no phone).

It snapshots src/FancyADBMirror.Core, src/FancyADBMirror.App and the QA harness into an isolated
work folder under qa/.work, builds there (never in src/ or tests/), and runs the
integration harness against the freshly built fake tools.

Usage (from anywhere):
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-integration.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-integration.ps1 -RequireAppBuild
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-integration.ps1 -KeepWork
#>
[CmdletBinding()]
param(
    [string]$SourceRoot = '',
    [switch]$KeepWork,
    [switch]$RequireAppBuild
)

$ErrorActionPreference = 'Stop'
$QaRoot = $PSScriptRoot
if (-not $SourceRoot) { $SourceRoot = Split-Path -Parent $QaRoot }
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
$WorkRoot = Join-Path $QaRoot '.work'
$Work = Join-Path $WorkRoot ('run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$LogDir = Join-Path $Work 'logs'

function Copy-TreeFiltered([string]$Src, [string]$Dst) {
    New-Item -ItemType Directory -Path $Dst -Force | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $Src -Force) {
        if ($item.PSIsContainer) {
            if ($item.Name -in @('bin', 'obj', '.git')) { continue }
            Copy-TreeFiltered $item.FullName (Join-Path $Dst $item.Name)
        }
        else {
            Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $Dst $item.Name) -Force
        }
    }
}

function Get-DotnetWithSdk {
    $candidates = New-Object System.Collections.Generic.List[string]
    if ($env:QA_DOTNET) { $candidates.Add($env:QA_DOTNET) }
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($cmd) { $candidates.Add($cmd.Source) }
    if ($env:LOCALAPPDATA) { $candidates.Add((Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet10-sdk\dotnet.exe')) }
    $candidates.Add((Join-Path $SourceRoot 'packaging\.tools\dotnet\dotnet.exe'))
    if ($env:USERPROFILE) { $candidates.Add((Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')) }
    $candidates.Add('C:\Program Files\dotnet\dotnet.exe')
    $seen = @{}
    foreach ($cand in $candidates) {
        if (-not $cand) { continue }
        $full = [System.IO.Path]::GetFullPath($cand)
        if ($seen.ContainsKey($full.ToLowerInvariant())) { continue }
        $seen[$full.ToLowerInvariant()] = $true
        if (-not (Test-Path -LiteralPath $full)) { continue }
        $oldEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        $sdks = & $full --list-sdks 2>$null
        $code = $LASTEXITCODE
        $ErrorActionPreference = $oldEap
        if ($code -eq 0 -and $sdks) { return $full }
    }
    throw 'No .NET SDK found. Set QA_DOTNET to a dotnet.exe that has an installed SDK (10.0.x).'
}

function Invoke-DotnetBuild([string]$Project, [string]$LogName) {
    $log = Join-Path $LogDir $LogName
    $all = & $script:Dotnet build $Project -c Release -nologo -v:q -p:UseSharedCompilation=false 2>&1 | Out-String
    $code = $LASTEXITCODE
    Set-Content -LiteralPath $log -Value $all -Encoding UTF8
    return @{ Code = $code; Output = $all; Log = $log }
}

function Show-Errors([string]$Text, [int]$Max = 6) {
    $lines = $Text -split "`r?`n" | Where-Object { $_ -match ': error ' } | Select-Object -First $Max
    foreach ($line in $lines) { Write-Host ('  ' + $line.Trim()) }
}

function Get-UserSettingsState([string]$Path) {
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return 'absent' }
    try {
        $bytes = [System.IO.File]::ReadAllBytes($Path)
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try { $hash = [System.BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
        finally { $sha.Dispose() }
        return "$($bytes.Length):$hash"
    }
    catch { return 'unreadable' }
}

$userSettingsPath = $null
if ($env:LOCALAPPDATA) { $userSettingsPath = Join-Path $env:LOCALAPPDATA 'FancyADBMirror\settings.json' }
$userSettingsBefore = Get-UserSettingsState $userSettingsPath

New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$script:Dotnet = Get-DotnetWithSdk
$sdkVersion = (& $script:Dotnet --version 2>$null | Select-Object -First 1)
Write-Host "QA integration snapshot: $SourceRoot"
Write-Host "Work dir: $Work"
Write-Host "dotnet: $($script:Dotnet) (SDK $sdkVersion)"

$env:DOTNET_ROOT = Split-Path -Parent $script:Dotnet
$env:DOTNET_CLI_HOME = Join-Path $Work 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $Work 'nuget-packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'

$snapSrc = Join-Path $Work 'src'
Copy-TreeFiltered (Join-Path $SourceRoot 'src\FancyADBMirror.Core') (Join-Path $snapSrc 'FancyADBMirror.Core')
$appSource = Join-Path $SourceRoot 'src\FancyADBMirror.App'
if (Test-Path -LiteralPath $appSource) {
    Copy-TreeFiltered $appSource (Join-Path $snapSrc 'FancyADBMirror.App')
}
Copy-TreeFiltered (Join-Path $QaRoot 'FakeTool') (Join-Path $snapSrc 'FakeTool')
Copy-TreeFiltered (Join-Path $QaRoot 'Integration') (Join-Path $snapSrc 'Integration')

$failed = $false
$appOk = $false
$integrationOk = $false

$fakeRes = Invoke-DotnetBuild (Join-Path $snapSrc 'FakeTool\FakeTool.csproj') 'fake-build.log'
if ($fakeRes.Code -eq 0) { $fakeLabel = 'PASS' } else { $fakeLabel = 'FAIL' }; Write-Host "FAKE_TOOL_BUILD: $fakeLabel"
if ($fakeRes.Code -ne 0) { Show-Errors $fakeRes.Output; $failed = $true }

$integrationProject = Join-Path $snapSrc 'Integration\Integration.csproj'
$intBuild = Invoke-DotnetBuild $integrationProject 'integration-build.log'
if ($intBuild.Code -eq 0) { $intLabel = 'PASS' } else { $intLabel = 'FAIL' }; Write-Host "HARNESS_BUILD: $intLabel"
if ($intBuild.Code -ne 0) { Show-Errors $intBuild.Output; $failed = $true }

if (-not $failed) {
    $fakeBin = Join-Path $snapSrc 'FakeTool\bin\Release\net10.0'
    $dll = Join-Path $snapSrc 'Integration\bin\Release\net10.0\FancyADBMirror.Qa.Integration.dll'
    if (-not (Test-Path -LiteralPath $fakeBin) -or -not (Test-Path -LiteralPath $dll)) {
        Write-Host 'HARNESS_RUN: FAIL (build outputs missing)'
        $failed = $true
    }
    else {
        $runtime = Join-Path $Work 'runtime'
        & $script:Dotnet $dll --work $runtime --fake-bin $fakeBin
        $intCode = $LASTEXITCODE
        $integrationOk = ($intCode -eq 0)
        if ($integrationOk) { $runLabel = 'PASS' } else { $runLabel = 'FAIL' }; Write-Host "INTEGRATION: $runLabel (exit $intCode)"
        if (-not $integrationOk) { $failed = $true }
    }
}
else {
    Write-Host 'INTEGRATION: SKIPPED (build failed)'
}

$appProject = Join-Path $snapSrc 'FancyADBMirror.App\FancyADBMirror.App.csproj'
if (Test-Path -LiteralPath $appProject) {
    $appRes = Invoke-DotnetBuild $appProject 'app-build.log'
    $appOk = ($appRes.Code -eq 0)
    if ($appOk) { $appLabel = 'PASS' } else { $appLabel = 'FAIL' }; Write-Host "APP_BUILD_ISOLATED: $appLabel (UI launch test is not implemented; see README limitations)"
    if ($appOk) {
        $appOut = Join-Path $snapSrc 'FancyADBMirror.App\bin\Release'
        $appExe = Get-ChildItem -LiteralPath $appOut -Recurse -Filter 'FancyADBMirror.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($appExe) {
            Write-Host "APP_EXE_CHECK: PASS ($($appExe.Name))"
        }
        else {
            Write-Host 'APP_EXE_CHECK: FAIL (FancyADBMirror.exe not found in isolated build output)'
            $appOk = $false
            if ($RequireAppBuild) { $failed = $true }
        }
    }
    if (-not $appOk -and $appRes.Code -ne 0) {
        Show-Errors $appRes.Output
        if ($RequireAppBuild) { $failed = $true }
    }
}
else {
    Write-Host 'APP_BUILD_ISOLATED: SKIPPED (src/FancyADBMirror.App not found)'
    if ($RequireAppBuild) { $failed = $true }
}

$userSettingsAfter = Get-UserSettingsState $userSettingsPath
$userSettingsOk = ($userSettingsBefore -eq $userSettingsAfter)
if ($userSettingsOk) { $guardLabel = 'PASS (unchanged)' } else { $guardLabel = 'FAIL (changed)' }; Write-Host "USER_SETTINGS_GUARD: $guardLabel"
if (-not $userSettingsOk) { $failed = $true }

if ($failed -or $KeepWork) {
    Write-Host "WORK_DIR_KEPT: $Work"
}
else {
    Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $WorkRoot) {
        $rest = Get-ChildItem -LiteralPath $WorkRoot -Force -ErrorAction SilentlyContinue
        if (-not $rest) { Remove-Item -LiteralPath $WorkRoot -Force -ErrorAction SilentlyContinue }
    }
}

if ($failed) { exit 1 } else { exit 0 }
