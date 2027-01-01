<#
Isolated UI launch checks for FancyADBMirror autostart:
  - normal launch shows the main window;
  - --autostart starts hidden (no visible window) with tray icon host window;
  - single instance: second normal launch exits and shows the first window;
  - --autostart while a normal instance is running exits without hiding it;
  - real HKCU Run value and real %LOCALAPPDATA%\FancyADBMirror are untouched.

The script refuses to run UI launches if a real HKCU Run value FancyADBMirror
already exists (so ApplyOnStartup cannot rewrite the user's real value).

Usage:
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-autostart-ui.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-autostart-ui.ps1 -KeepWork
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
$Work = Join-Path $WorkRoot ('autostart-ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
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

function Get-RealRunValue {
    try {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run', $false)
        if (-not $key) { return $null }
        try { return $key.GetValue('FancyADBMirror', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
        finally { $key.Dispose() }
    }
    catch { return $null }
}

function Get-TreeState([string]$Root) {
    if (-not (Test-Path -LiteralPath $Root)) { return 'absent' }
    try {
        $base = (Resolve-Path -LiteralPath $Root).Path
        $lines = Get-ChildItem -LiteralPath $Root -Recurse -File -Force -ErrorAction Stop | Sort-Object FullName | ForEach-Object {
            $rel = $_.FullName.Substring($base.Length + 1)
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            "$rel=$($_.Length):$hash"
        }
        return ($lines -join "`n")
    }
    catch { return 'unreadable' }
}

$realRunBefore = Get-RealRunValue
$realManagedRoot = $null
if ($env:LOCALAPPDATA) { $realManagedRoot = Join-Path $env:LOCALAPPDATA 'FancyADBMirror' }
$realManagedBefore = Get-TreeState $realManagedRoot

New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$script:Dotnet = Get-DotnetWithSdk
Write-Host "Autostart UI snapshot: $SourceRoot"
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
Copy-TreeFiltered (Join-Path $SourceRoot 'src\FancyADBMirror.App') (Join-Path $snapSrc 'FancyADBMirror.App')
Copy-TreeFiltered (Join-Path $QaRoot 'FakeTool') (Join-Path $snapSrc 'FakeTool')

$failed = $false
$fakeRes = Invoke-DotnetBuild (Join-Path $snapSrc 'FakeTool\FakeTool.csproj') 'fake-build.log'
if ($fakeRes.Code -eq 0) { $fakeLabel = 'PASS' } else { $fakeLabel = 'FAIL' }
Write-Host "FAKE_TOOL_BUILD: $fakeLabel"
if ($fakeRes.Code -ne 0) { $failed = $true }

$appRes = Invoke-DotnetBuild (Join-Path $snapSrc 'FancyADBMirror.App\FancyADBMirror.App.csproj') 'app-build.log'
if ($appRes.Code -eq 0) { $appLabel = 'PASS' } else { $appLabel = 'FAIL' }
Write-Host "APP_BUILD_ISOLATED: $appLabel"
if ($appRes.Code -ne 0) {
    ($appRes.Output -split "`r?`n" | Where-Object { $_ -match ': error ' } | Select-Object -First 6) | ForEach-Object { Write-Host ('  ' + $_.Trim()) }
    $failed = $true
}

$appExe = $null
if (-not $failed) {
    $appExe = Get-ChildItem -LiteralPath (Join-Path $snapSrc 'FancyADBMirror.App\bin\Release') -Recurse -Filter 'FancyADBMirror.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $appExe) { Write-Host 'APP_EXE: FAIL'; $failed = $true }
    else { Write-Host "APP_EXE: PASS ($($appExe.FullName))" }
}

if (-not $failed) {
    if ($realRunBefore) {
        Write-Host 'AUTOSTART_UI: SKIPPED (real HKCU Run value FancyADBMirror already exists; refusing to launch app that could rewrite it)'
        $failed = $true
    }
    elseif (Get-Process -Name 'FancyADBMirror' -ErrorAction SilentlyContinue) {
        Write-Host 'AUTOSTART_UI: SKIPPED (another FancyADBMirror process is already running)'
        $failed = $true
    }
    else {
        $appDir = $appExe.DirectoryName
        $fakeBin = Join-Path $snapSrc 'FakeTool\bin\Release\net10.0'
        foreach ($file in Get-ChildItem -LiteralPath $fakeBin -File) {
            $name = $file.Name
            if ($name -eq 'FakeTool.exe' -or $name.EndsWith('.pdb')) { continue }
            Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $appDir $name) -Force
        }
        Copy-Item -LiteralPath (Join-Path $fakeBin 'FakeTool.exe') -Destination (Join-Path $appDir 'adb.exe') -Force
        Copy-Item -LiteralPath (Join-Path $fakeBin 'FakeTool.exe') -Destination (Join-Path $appDir 'scrcpy.exe') -Force
        $dataDir = Join-Path $appDir 'data'
        New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
        $portableSettings = '{"AdbPath":null,"ScrcpyPath":null,"Language":"en","MaxSize":1080,"MaxFps":60,"BitRateMbps":8,"ControlEnabled":true}'
        [System.IO.File]::WriteAllText((Join-Path $dataDir 'settings.json'), $portableSettings, (New-Object System.Text.UTF8Encoding($false)))
        $cleanSystem32 = Join-Path $Work 'clean-system32'
        New-Item -ItemType Directory -Path $cleanSystem32 -Force | Out-Null
        $statePath = Join-Path $Work 'state.json'
        $logPath = Join-Path $Work 'invoke.jsonl'
        [System.IO.File]::WriteAllText($statePath, '{"Devices":[],"ScrcpyMode":"run"}', (New-Object System.Text.UTF8Encoding($false)))

        $uiScript = Join-Path $Work 'ui-autostart.ps1'
        $uiCode = @'
param([string]$Exe, [string]$WorkDir, [string]$StatePath, [string]$LogPath, [string]$CleanPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class QaWin {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    public static List<string> WindowClasses(uint targetPid, out int visibleCount) {
        var list = new List<string>();
        int visible = 0;
        EnumWindows((h, l) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == targetPid) {
                var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity);
                list.Add(sb.ToString());
                if (IsWindowVisible(h)) visible++;
            }
            return true;
        }, IntPtr.Zero);
        visibleCount = visible;
        return list;
    }
}
"@

$passed = 0; $failed = 0
function Check([bool]$cond, [string]$name) {
    if ($cond) { $script:passed++; Write-Host "  ok   $name" }
    else { $script:failed++; Write-Host "  FAIL $name" }
}
function Start-App([string]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.Arguments = $Arguments
    $psi.WorkingDirectory = Split-Path -Parent $Exe
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables['FANCYADBMIRROR_QA_STATE'] = $StatePath
    $psi.EnvironmentVariables['FANCYADBMIRROR_QA_LOG'] = $LogPath
    $psi.EnvironmentVariables['PATH'] = $CleanPath
    return [System.Diagnostics.Process]::Start($psi)
}
function Wait-Window([System.Diagnostics.Process]$p, [int]$TimeoutMs) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $TimeoutMs) {
        $p.Refresh()
        if ($p.HasExited) { return $false }
        if ($p.MainWindowHandle -ne [IntPtr]::Zero) { return $true }
        Start-Sleep -Milliseconds 150
    }
    return $false
}
function Wait-Exit([System.Diagnostics.Process]$p, [int]$TimeoutMs) {
    try { return $p.WaitForExit($TimeoutMs) } catch { return $true }
}
function Close-App([System.Diagnostics.Process]$p) {
    try {
        if (-not $p.HasExited) {
            [void]$p.CloseMainWindow()
            if (-not $p.WaitForExit(3000)) { $p.Kill() }
        }
    } catch { try { $p.Kill() } catch {} }
}
function Has-UiaWindow([int]$ProcessId) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
    return ($null -ne $win)
}

$procs = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
try {
    Write-Host '== normal launch shows window =='
    $p1 = Start-App ''
    $procs.Add($p1)
    $visible1 = Wait-Window $p1 20000
    Check ($visible1 -and -not $p1.HasExited) 'normal launch: main window appears'
    Check (Has-UiaWindow $p1.Id) 'normal launch: UIA finds main window'
    Start-Sleep -Milliseconds 800

    Write-Host '== single instance: second normal launch exits and keeps first =='
    $p2 = Start-App ''
    $procs.Add($p2)
    $exited2 = Wait-Exit $p2 8000
    Check ($exited2 -and $p2.HasExited) 'second normal launch exits quickly'
    $p1.Refresh()
    Check (-not $p1.HasExited -and $p1.MainWindowHandle -ne [IntPtr]::Zero) 'first normal instance stays alive and visible'
    Close-App $p1
    Start-Sleep -Milliseconds 500

    Write-Host '== --autostart starts hidden with tray host =='
    $p3 = Start-App '--autostart'
    $procs.Add($p3)
    Start-Sleep -Milliseconds 3500
    $p3.Refresh()
    Check (-not $p3.HasExited) '--autostart: process stays alive'
    Check ($p3.MainWindowHandle -eq [IntPtr]::Zero) '--autostart: no visible main window handle'
    Check (-not (Has-UiaWindow $p3.Id)) '--autostart: UIA finds no visible top-level window'
    $visibleCount = 0
    $classes = [QaWin]::WindowClasses([uint32]$p3.Id, [ref]$visibleCount)
    $trayHost = @($classes | Where-Object { $_ -like 'WindowsForms*' }).Count -gt 0
    Check ($visibleCount -eq 0) "--autostart: no visible top-level windows (visible=$visibleCount)"
    Check $trayHost "--autostart: tray host window exists (classes=$($classes -join ','))"
    $logText = if (Test-Path $LogPath) { Get-Content -Raw $LogPath } else { '' }
    Check ($logText -match '"tool":"adb"' -and $logText -match 'devices') '--autostart: runtime started hidden (fake adb devices polled)'

    Write-Host '== single instance: normal launch while hidden autostart instance runs =='
    $p4 = Start-App ''
    $procs.Add($p4)
    $exited4 = Wait-Exit $p4 8000
    Check ($exited4 -and $p4.HasExited) 'normal second launch while hidden exits quickly'
    $shown = Wait-Window $p3 6000
    $p3.Refresh()
    Check ($shown -and -not $p3.HasExited) 'hidden autostart instance shows its window on normal second launch'
    Close-App $p3
    Start-Sleep -Milliseconds 500

    Write-Host '== --autostart while normal instance is running =='
    $p5 = Start-App ''
    $procs.Add($p5)
    $visible5 = Wait-Window $p5 20000
    Check $visible5 'normal instance for autostart conflict: window appears'
    Start-Sleep -Milliseconds 600
    $p6 = Start-App '--autostart'
    $procs.Add($p6)
    $exited6 = Wait-Exit $p6 8000
    Check ($exited6 -and $p6.HasExited) '--autostart second launch exits quickly when already running'
    $p5.Refresh()
    Check (-not $p5.HasExited -and $p5.MainWindowHandle -ne [IntPtr]::Zero) 'existing normal window stays visible after --autostart second launch'
    Close-App $p5
}
catch {
    Write-Host "  FAIL UI automation exception: $($_.Exception.Message)"
    $failed++
}
finally {
    foreach ($p in $procs) {
        try { if (-not $p.HasExited) { $p.Kill() } } catch {}
    }
    Start-Sleep -Milliseconds 400
}
Write-Host "Autostart UI checks: passed=$passed, failed=$failed"
if ($failed -gt 0) { exit 1 } else { exit 0 }
'@
        [System.IO.File]::WriteAllText($uiScript, $uiCode, (New-Object System.Text.UTF8Encoding($false)))
        $uiOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uiScript -Exe $appExe.FullName -WorkDir $Work -StatePath $statePath -LogPath $logPath -CleanPath $cleanSystem32 2>&1 | Out-String
        $uiCodeExit = $LASTEXITCODE
        Write-Host $uiOut.TrimEnd()
        if ($uiCodeExit -eq 0) { $uiLabel = 'PASS' } else { $uiLabel = 'FAIL' }
        Write-Host "AUTOSTART_UI: $uiLabel (exit $uiCodeExit)"
        if ($uiCodeExit -ne 0) { $failed = $true }
    }
}

$realRunAfter = Get-RealRunValue
$runOk = ($realRunBefore -eq $realRunAfter)
if ($runOk) { $runLabel = 'PASS (unchanged)' } else { $runLabel = 'FAIL (changed)' }
Write-Host "REAL_HKCU_RUN_GUARD: $runLabel"
if (-not $runOk) { $failed = $true }

$realManagedAfter = Get-TreeState $realManagedRoot
$managedOk = ($realManagedBefore -eq $realManagedAfter)
if ($managedOk) { $managedLabel = 'PASS (unchanged)' } else { $managedLabel = 'FAIL (changed)' }
Write-Host "REAL_USER_DATA_GUARD: $managedLabel"
if (-not $managedOk) { $failed = $true }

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
