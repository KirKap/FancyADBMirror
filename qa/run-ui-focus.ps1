<#
Isolated UI focus-ring check for FancyADBMirror (real exe + UI Automation).

Builds a fresh copy of src/FancyADBMirror.Core + src/FancyADBMirror.App under
qa/.work, puts fake adb.exe/scrcpy.exe next to the built exe, launches the real
app with a portable settings file and an isolated PATH, then:
  1. clicks RefreshButton with a real mouse click and checks that no focus ring
     (#006B64) is painted around it after the pointer leaves;
  2. presses Tab and checks that keyboard focus moves and a focus ring is painted
     around the newly focused control;
  3. checks mouse, Tab and mouse again on the settings combo boxes.

Usage:
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-ui-focus.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-ui-focus.ps1 -KeepWork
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
$Work = Join-Path $WorkRoot ('ui-focus-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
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
Write-Host "UI focus snapshot: $SourceRoot"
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

$appProject = Join-Path $snapSrc 'FancyADBMirror.App\FancyADBMirror.App.csproj'
$appRes = Invoke-DotnetBuild $appProject 'app-build.log'
if ($appRes.Code -eq 0) { $appLabel = 'PASS' } else { $appLabel = 'FAIL' }
Write-Host "APP_BUILD_ISOLATED: $appLabel"
if ($appRes.Code -ne 0) {
    ($appRes.Output -split "`r?`n" | Where-Object { $_ -match ': error ' } | Select-Object -First 6) | ForEach-Object { Write-Host ('  ' + $_.Trim()) }
    $failed = $true
}

$appOut = Join-Path $snapSrc 'FancyADBMirror.App\bin\Release'
$appExe = $null
if (-not $failed) {
    $appExe = Get-ChildItem -LiteralPath $appOut -Recurse -Filter 'FancyADBMirror.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $appExe) { Write-Host 'APP_EXE: FAIL (FancyADBMirror.exe not found)'; $failed = $true }
    else { Write-Host "APP_EXE: PASS ($($appExe.FullName))" }
}

if (-not $failed) {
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

    $existing = Get-Process -Name 'FancyADBMirror' -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host 'UI_FOCUS: SKIPPED (another FancyADBMirror process is already running; single-instance guard would block isolated launch)'
        $failed = $true
    }
    else {
        $uiScript = Join-Path $Work 'ui-focus.ps1'
        $uiCode = @'
param([string]$Exe, [string]$WorkDir, [string]$StatePath, [string]$LogPath, [string]$CleanPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class QaNative {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

function Capture-Window([IntPtr]$Hwnd, [string]$Path) {
    $r = New-Object QaNative+RECT
    [void][QaNative]::GetWindowRect($Hwnd, [ref]$r)
    $w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [QaNative]::PrintWindow($Hwnd, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $g.Dispose()
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    return @{ Bitmap = $bmp; Rect = $r; Ok = $ok }
}

function Count-FocusPixels([System.Drawing.Bitmap]$Bmp, [System.Drawing.Rectangle]$ScreenRect, [QaNative+RECT]$WinRect, [int]$Pad = 10) {
    $x0 = [Math]::Max(0, $ScreenRect.Left - $WinRect.Left - $Pad)
    $y0 = [Math]::Max(0, $ScreenRect.Top - $WinRect.Top - $Pad)
    $x1 = [Math]::Min($Bmp.Width - 1, $ScreenRect.Right - $WinRect.Left + $Pad)
    $y1 = [Math]::Min($Bmp.Height - 1, $ScreenRect.Bottom - $WinRect.Top + $Pad)
    $count = 0
    for ($y = $y0; $y -le $y1; $y++) {
        for ($x = $x0; $x -le $x1; $x++) {
            $c = $Bmp.GetPixel($x, $y)
            $lightRing = ([Math]::Abs($c.R - 0) -le 28 -and [Math]::Abs($c.G - 107) -le 28 -and [Math]::Abs($c.B - 100) -le 28)
            $darkRing = ([Math]::Abs($c.R - 113) -le 28 -and [Math]::Abs($c.G - 222) -le 28 -and [Math]::Abs($c.B - 208) -le 28)
            if ($lightRing -or $darkRing) { $count++ }
        }
    }
    return $count
}

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $Exe
$psi.WorkingDirectory = Split-Path -Parent $Exe
$psi.UseShellExecute = $false
$psi.EnvironmentVariables['FANCYADBMIRROR_QA_STATE'] = $StatePath
$psi.EnvironmentVariables['FANCYADBMIRROR_QA_LOG'] = $LogPath
$psi.EnvironmentVariables['PATH'] = $CleanPath
$proc = [System.Diagnostics.Process]::Start($psi)
$origPos = New-Object QaNative+POINT
[void][QaNative]::GetCursorPos([ref]$origPos)
$passed = 0; $failed = 0
function Check([bool]$cond, [string]$name) {
    if ($cond) { $script:passed++; Write-Host "  ok   $name" }
    else { $script:failed++; Write-Host "  FAIL $name" }
}
try {
    $hwnd = [IntPtr]::Zero
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $proc.Refresh()
        if ($proc.HasExited) { break }
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $hwnd = $proc.MainWindowHandle; break }
        Start-Sleep -Milliseconds 150
    }
    if ($hwnd -eq [IntPtr]::Zero) { throw 'main window did not appear' }
    [void][QaNative]::ShowWindow($hwnd, 9)
    [void][QaNative]::SetForegroundWindow($hwnd)
    Start-Sleep -Milliseconds 1800

    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
    $win = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    if (-not $win) { throw 'UIA main window not found' }
    $btnCond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'RefreshButton')),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $refresh = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
    if (-not $refresh) { throw 'RefreshButton not found via UIA' }
    $rb = $refresh.Current.BoundingRectangle
    Write-Host "  RefreshButton rect: $([int]$rb.Left),$([int]$rb.Top) $([int]$rb.Width)x$([int]$rb.Height)"

    # Move pointer away, capture baseline.
    [void][QaNative]::SetCursorPos(5, 5)
    Start-Sleep -Milliseconds 250
    $baseShot = Capture-Window $hwnd (Join-Path $WorkDir 'ui-before-click.png')
    $baseCount = Count-FocusPixels $baseShot.Bitmap ([System.Drawing.Rectangle]::new([int]$rb.Left, [int]$rb.Top, [int]$rb.Width, [int]$rb.Height)) $baseShot.Rect
    Write-Host "  baseline focus pixels around RefreshButton: $baseCount"
    $baseShot.Bitmap.Dispose()

    # Real mouse click on RefreshButton, then move pointer away.
    [void][QaNative]::SetForegroundWindow($hwnd)
    $cx = [int]($rb.Left + $rb.Width / 2); $cy = [int]($rb.Top + $rb.Height / 2)
    [void][QaNative]::SetCursorPos($cx, $cy)
    Start-Sleep -Milliseconds 80
    [QaNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 50
    [QaNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 80
    [void][QaNative]::SetCursorPos(5, 5)
    Start-Sleep -Milliseconds 450
    $clickShot = Capture-Window $hwnd (Join-Path $WorkDir 'ui-after-mouse-click.png')
    $clickCount = Count-FocusPixels $clickShot.Bitmap ([System.Drawing.Rectangle]::new([int]$rb.Left, [int]$rb.Top, [int]$rb.Width, [int]$rb.Height)) $clickShot.Rect
    Write-Host "  focus pixels around RefreshButton after mouse click: $clickCount"
    $clickDelta = $clickCount - $baseCount
    Check ($clickDelta -le 40) "no noticeable focus ring after mouse click (pixels=$clickCount, baseline=$baseCount, delta=$clickDelta)"
    $clickShot.Bitmap.Dispose()

    # Press Tab and inspect focused element + ring.
    [void][QaNative]::SetForegroundWindow($hwnd)
    if ([System.Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $proc.Id) { throw 'Main window lost focus' }
    [QaNative]::keybd_event(0x09, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 60
    [QaNative]::keybd_event(0x09, 0, 2, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 350
    $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
    $fid = if ($focused) { $focused.Current.AutomationId } else { '' }
    $fname = if ($focused) { $focused.Current.Name } else { '' }
    $frect = if ($focused) { $focused.Current.BoundingRectangle } else { [System.Windows.Rect]::Empty }
    Write-Host "  focused after Tab: id='$fid' name='$fname' rect=$([int]$frect.Left),$([int]$frect.Top) $([int]$frect.Width)x$([int]$frect.Height)"
    $tabShot = Capture-Window $hwnd (Join-Path $WorkDir 'ui-after-tab.png')
    $tabCount = 0
    if ($frect.Width -gt 0 -and $frect.Height -gt 0) {
        $tabCount = Count-FocusPixels $tabShot.Bitmap ([System.Drawing.Rectangle]::new([int]$frect.Left, [int]$frect.Top, [int]$frect.Width, [int]$frect.Height)) $tabShot.Rect
    }
    Write-Host "  focus pixels around focused control after Tab: $tabCount"
    Check ($fid -ne '' -and $fid -ne 'RefreshButton') "Tab moves keyboard focus to another control (id='$fid')"
    Check ($tabCount -gt 40) "focus ring is visible on keyboard Tab focus (pixels=$tabCount)"
    $tabShot.Bitmap.Dispose()

    function Find-Control($parent, $id) {
        $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    }
    function Click-Combo($combo) {
        $r = $combo.Current.BoundingRectangle
        [void][QaNative]::SetCursorPos([int]($r.Left + 20), [int]($r.Top + 15))
        Start-Sleep -Milliseconds 100
        [QaNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [QaNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 300
    }
    function Get-ComboPixels($combo, $name) {
        $r = $combo.Current.BoundingRectangle
        $shot = Capture-Window $settingsHandle (Join-Path $WorkDir "$name.png")
        $rect = [System.Drawing.Rectangle]::new($r.Left, $r.Top, $r.Width, $r.Height)
        $count = Count-FocusPixels $shot.Bitmap $rect $shot.Rect 5
        $shot.Bitmap.Dispose()
        Write-Host "  $name focus pixels: $count"
        return $count
    }
    (Find-Control $win 'SettingsButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 800
    foreach ($dialog in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $pidCond)) {
        $size = Find-Control $dialog 'SizeCombo'
        if ($size) { break }
    }
    if (-not $size) { throw 'SizeCombo not found' }
    $dialog = $size
    while (-not $dialog.Current.NativeWindowHandle) {
        $dialog = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($dialog)
    }
    $settingsHandle = [IntPtr]$dialog.Current.NativeWindowHandle
    [void][QaNative]::SetForegroundWindow($settingsHandle)
    Click-Combo $size
    Click-Combo $size
    Check ($size.Current.HasKeyboardFocus -and (Get-ComboPixels $size 'size-click') -lt 40) 'Mouse focus hides SizeCombo ring'
    if ([System.Windows.Automation.AutomationElement]::FocusedElement.Current.ProcessId -ne $proc.Id) { throw 'Settings lost focus' }
    [QaNative]::keybd_event(9, 0, 0, [UIntPtr]::Zero)
    [QaNative]::keybd_event(9, 0, 2, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 350
    $fps = Find-Control $dialog 'FpsCombo'
    Check ($fps.Current.HasKeyboardFocus -and (Get-ComboPixels $fps 'fps-tab') -gt 40) 'Tab shows FpsCombo ring'
    Click-Combo $fps
    Click-Combo $fps
    Check ($fps.Current.HasKeyboardFocus -and (Get-ComboPixels $fps 'fps-click') -lt 40) 'Mouse hides ring after Tab'
    $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
}
catch {
    Write-Host "  FAIL UI automation exception: $($_.Exception.Message)"
    $failed++
}
finally {
    [void][QaNative]::SetCursorPos($origPos.X, $origPos.Y)
    try { if (-not $proc.HasExited) { [void]$proc.CloseMainWindow(); if (-not $proc.WaitForExit(2500)) { $proc.Kill() } } } catch { try { $proc.Kill() } catch {} }
}
Write-Host "UI focus checks: passed=$passed, failed=$failed"
if ($failed -gt 0) { exit 1 } else { exit 0 }
'@
        [System.IO.File]::WriteAllText($uiScript, $uiCode, (New-Object System.Text.UTF8Encoding($false)))
        $uiOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uiScript -Exe $appExe.FullName -WorkDir $Work -StatePath $statePath -LogPath $logPath -CleanPath $cleanSystem32 2>&1 | Out-String
        $uiCodeExit = $LASTEXITCODE
        Write-Host $uiOut.TrimEnd()
        if ($uiCodeExit -ne 0) { $failed = $true }
        Write-Host "UI_FOCUS: $(if ($uiCodeExit -eq 0) { 'PASS' } else { 'FAIL' }) (exit $uiCodeExit)"
    }
}

$userSettingsAfter = Get-UserSettingsState $userSettingsPath
$userSettingsOk = ($userSettingsBefore -eq $userSettingsAfter)
Write-Host "USER_SETTINGS_GUARD: $(if ($userSettingsOk) { 'PASS (unchanged)' } else { 'FAIL (changed)' })"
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
