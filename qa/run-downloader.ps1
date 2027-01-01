<#
Isolated downloader integration test for FancyADBMirror (local HTTP 127.0.0.1 only).

Builds a fresh copy of src/FancyADBMirror.Core + qa/FakeTool + qa/Downloader under
qa/.work, then runs the harness with fake ZIP archives served by a local HTTP server.
No external network, no real user settings/tools are touched.

Usage:
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-downloader.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-downloader.ps1 -KeepWork
#>
[CmdletBinding()]
param(
    [string]$SourceRoot = '',
    [switch]$KeepWork
)

$ErrorActionPreference = 'Stop'
$QaRoot = $PSScriptRoot
if (-not $SourceRoot) { $SourceRoot = Split-Path -Parent $QaRoot }
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
$WorkRoot = Join-Path $QaRoot '.work'
$Work = Join-Path $WorkRoot ('downloader-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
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

function Get-TreeState([string]$Root) {
    if (-not (Test-Path -LiteralPath $Root)) { return 'absent' }
    try {
        $lines = Get-ChildItem -LiteralPath $Root -Recurse -File -Force -ErrorAction Stop | Sort-Object FullName | ForEach-Object {
            $rel = $_.FullName.Substring((Resolve-Path -LiteralPath $Root).Path.Length + 1)
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            "$rel=$($_.Length):$hash"
        }
        return ($lines -join "`n")
    }
    catch { return 'unreadable' }
}

$realManagedRoot = $null
if ($env:LOCALAPPDATA) { $realManagedRoot = Join-Path $env:LOCALAPPDATA 'FancyADBMirror' }
$realBefore = Get-TreeState $realManagedRoot

New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$script:Dotnet = Get-DotnetWithSdk
Write-Host "Downloader snapshot: $SourceRoot"
Write-Host "Work dir: $Work"
Write-Host "dotnet: $($script:Dotnet)"

$env:DOTNET_ROOT = Split-Path -Parent $script:Dotnet
$env:DOTNET_CLI_HOME = Join-Path $Work 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $Work 'nuget-packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'

$snapSrc = Join-Path $Work 'src'
Copy-TreeFiltered (Join-Path $SourceRoot 'src\FancyADBMirror.Core') (Join-Path $snapSrc 'FancyADBMirror.Core')
Copy-TreeFiltered (Join-Path $QaRoot 'FakeTool') (Join-Path $snapSrc 'FakeTool')
Copy-TreeFiltered (Join-Path $QaRoot 'Downloader') (Join-Path $snapSrc 'Downloader')

$failed = $false
$fakeRes = Invoke-DotnetBuild (Join-Path $snapSrc 'FakeTool\FakeTool.csproj') 'fake-build.log'
if ($fakeRes.Code -eq 0) { $fakeLabel = 'PASS' } else { $fakeLabel = 'FAIL' }
Write-Host "FAKE_TOOL_BUILD: $fakeLabel"
if ($fakeRes.Code -ne 0) {
    ($fakeRes.Output -split "`r?`n" | Where-Object { $_ -match ': error ' } | Select-Object -First 6) | ForEach-Object { Write-Host ('  ' + $_.Trim()) }
    $failed = $true
}

$dlRes = Invoke-DotnetBuild (Join-Path $snapSrc 'Downloader\Downloader.csproj') 'downloader-build.log'
if ($dlRes.Code -eq 0) { $dlLabel = 'PASS' } else { $dlLabel = 'FAIL' }
Write-Host "DOWNLOADER_HARNESS_BUILD: $dlLabel"
if ($dlRes.Code -ne 0) {
    ($dlRes.Output -split "`r?`n" | Where-Object { $_ -match ': error ' } | Select-Object -First 8) | ForEach-Object { Write-Host ('  ' + $_.Trim()) }
    $failed = $true
}

if (-not $failed) {
    $fakeBin = Join-Path $snapSrc 'FakeTool\bin\Release\net10.0'
    $dll = Join-Path $snapSrc 'Downloader\bin\Release\net10.0\FancyADBMirror.Qa.Downloader.dll'
    if (-not (Test-Path -LiteralPath $fakeBin) -or -not (Test-Path -LiteralPath $dll)) {
        Write-Host 'DOWNLOADER_RUN: FAIL (build outputs missing)'
        $failed = $true
    }
    else {
        & $script:Dotnet $dll --work (Join-Path $Work 'runtime') --fake-bin $fakeBin
        $dlCode = $LASTEXITCODE
        if ($dlCode -eq 0) { $runLabel = 'PASS' } else { $runLabel = 'FAIL' }
        Write-Host "DOWNLOADER_TESTS: $runLabel (exit $dlCode)"
        if ($dlCode -ne 0) { $failed = $true }
    }
}
else {
    Write-Host 'DOWNLOADER_TESTS: SKIPPED (build failed)'
}

$realAfter = Get-TreeState $realManagedRoot
$realOk = ($realBefore -eq $realAfter)
if ($realOk) { $guardLabel = 'PASS (unchanged)' } else { $guardLabel = 'FAIL (changed)' }
Write-Host "REAL_USER_DATA_GUARD: $guardLabel"
if (-not $realOk) { $failed = $true }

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
