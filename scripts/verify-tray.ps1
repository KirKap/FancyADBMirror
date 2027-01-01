$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'win-ui.ps1')
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class TrayMouse {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  public static void Click(int x, int y, bool right, int count = 1) {
    SetCursorPos(x, y); System.Threading.Thread.Sleep(150);
    for (int i = 0; i < count; i++) {
      if (right) { mouse_event(8, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(16, 0, 0, 0, UIntPtr.Zero); }
      else { mouse_event(2, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(40); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
      System.Threading.Thread.Sleep(45);
    }
  }
}
"@
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Get-Process FancyADBMirror, scrcpy -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$sb = Join-Path $env:TEMP 'fadbm-tray-verify'
Remove-Item $sb -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $sb | Out-Null
Copy-Item (Join-Path $PSScriptRoot '..\src\FancyADBMirror.App\bin\Release\net10.0-windows\*') $sb -Recurse
$fake = Join-Path $sb 'fake'; New-Item -ItemType Directory $fake | Out-Null
$testOut = Join-Path $PSScriptRoot '..\tests\FancyADBMirror.Core.Tests\bin\Release\net10.0'
Copy-Item (Join-Path $testOut '*') $fake -Recurse
Copy-Item (Join-Path $testOut 'FancyADBMirror.Core.Tests.exe') (Join-Path $fake 'adb.exe')
Copy-Item (Join-Path $testOut 'FancyADBMirror.Core.Tests.exe') (Join-Path $fake 'scrcpy.exe')
New-Item -ItemType Directory (Join-Path $sb 'data') | Out-Null
Set-Content (Join-Path $sb 'data\settings.json') (@{ AdbPath = (Join-Path $fake 'adb.exe'); ScrcpyPath = (Join-Path $fake 'scrcpy.exe'); Language = 'ru'; Theme = 'dark'; CloseAction = 'tray'; MaxSize = 1080; MaxFps = 60; BitRateMbps = 8; ControlEnabled = $true } | ConvertTo-Json) -Encoding UTF8
$env:FANCYADBMIRROR_FAKE_SCENARIO = 'usb-only'
$env:FANCYADBMIRROR_FAKE_BATTERY = 'level: 80;scale: 100;status: 4'
$env:FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO = 'run'

$p = Start-Process -FilePath (Join-Path $sb 'FancyADBMirror.exe') -PassThru
$deadline = (Get-Date).AddSeconds(8)
while ((Get-Date) -lt $deadline) { $p.Refresh(); if ($p.MainWindowHandle -ne 0) { break }; Start-Sleep -Milliseconds 60 }
$mainHwnd = $p.MainWindowHandle
[TrayMouse]::SetWindowPos($mainHwnd, [IntPtr]::Zero, 140, 90, 0, 0, 0x15) | Out-Null
Start-Sleep -Milliseconds 1800
$r0 = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect($mainHwnd, [ref]$r0) | Out-Null
$rect0 = "$($r0.Left),$($r0.Top) $($r0.Right-$r0.Left)x$($r0.Bottom-$r0.Top)"

function Hide-Main { [TrayMouse]::PostMessage($mainHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; Start-Sleep -Milliseconds 800 }
function Titled { return ,@(Get-AppHwnds $p.Id | Where-Object { $_.Title.Length -gt 0 }) }
function Open-Icon {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'FancyADBMirror')),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $icon = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $icon) {
        $tray = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, 'Shell_TrayWnd')))
        $ov = $null
        foreach ($b in $tray.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))) {
            if ($b.Current.AutomationId -eq 'SystemTrayIcon' -and ($b.Current.Name -match 'hidden|скрыт')) { $ov = $b; break }
        }
        if (-not $ov) { throw 'Кнопка переполнения трея не найдена' }
        $or = $ov.Current.BoundingRectangle
        [TrayMouse]::Click([int]($or.X + $or.Width / 2), [int]($or.Y + $or.Height / 2), $false)
        Start-Sleep -Milliseconds 900
        $icon = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    }
    if (-not $icon) { throw 'Значок FancyADBMirror не найден' }
    return $icon
}
function RightClickMenu {
    $icon = Open-Icon
    $ir = $icon.Current.BoundingRectangle
    [TrayMouse]::Click([int]($ir.X + $ir.Width / 2), [int]($ir.Y + $ir.Height / 2), $true)
    Start-Sleep -Milliseconds 900
    $h = 0
    foreach ($w in [FadbmCap]::TopWindows([uint32]$p.Id)) { if ([FadbmCap]::Class($w) -match 'WindowsForms') { $h = [long]$w } }
    if ($h -eq 0) { throw 'Меню трея не открылось' }
    $r = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect([IntPtr]$h, [ref]$r) | Out-Null
    return @{ Hwnd = $h; Left = $r.Left; Top = $r.Top; Width = $r.Right - $r.Left; Height = $r.Bottom - $r.Top }
}
function OnlyDialog([string]$titlePart) {
    foreach ($a in (Titled)) { if ($a.Title -like "*$titlePart*") { return $a } }
    return $null
}

# Показ запускаем через UIA, окно остаётся на экране в тестовой песочнице.
$top = Get-UiaTopWindows $p.Id | Select-Object -First 1
(Find-UiaById $top 'MainActionButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep -Seconds 2
$sc = Get-Process scrcpy -ErrorAction SilentlyContinue | Select-Object -First 1
Write-Output "0) show started: scrcpy=$($sc.Id) mainRect=$rect0"

Hide-Main
Write-Output "1) X in tray mode: titledVisible=$((Titled).Count) alive=$(-not $p.HasExited) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"

$icon = Open-Icon; $ir = $icon.Current.BoundingRectangle
[TrayMouse]::Click([int]($ir.X + $ir.Width / 2), [int]($ir.Y + $ir.Height / 2), $false)
Start-Sleep -Milliseconds 800
Write-Output "2) single left click: titledVisible=$((Titled).Count) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"

$icon = Open-Icon; $ir = $icon.Current.BoundingRectangle
[TrayMouse]::Click([int]($ir.X + $ir.Width / 2), [int]($ir.Y + $ir.Height / 2), $false, 2)
Start-Sleep -Milliseconds 1200
$p.Refresh()
$r1 = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect($p.MainWindowHandle, [ref]$r1) | Out-Null
$rect1 = "$($r1.Left),$($r1.Top) $($r1.Right-$r1.Left)x$($r1.Bottom-$r1.Top)"
Write-Output "3) double left click: visible=$($p.MainWindowHandle -ne 0) sameRect=$($rect0 -eq $rect1) foreground=$([FadbmUi]::ForegroundPid() -eq $p.Id) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"

Hide-Main
$m = RightClickMenu
$menuUia = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$m.Hwnd)
$menuItems = @()
foreach ($e in $menuUia.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) { if ($e.Current.Name) { $menuItems += "$($e.Current.ControlType.ProgrammaticName -replace 'ControlType\.',''):$($e.Current.Name)" } }
Write-Output "4) right-click menu: $($m.Width)x$($m.Height) at $($m.Left),$($m.Top) mainHidden=$((Titled).Count -eq 0) items=($($menuItems -join ' | '))"
Save-HwndShot $m.Hwnd (Join-Path $env:TEMP 'fadbm-theme-verify\tray-menu-ru-1x.png') | Out-Null

[TrayMouse]::Click($m.Left + 60, $m.Top + 36, $false)
Start-Sleep -Milliseconds 1300
$dlg = Titled | Select-Object -First 1
Write-Output "5) menu Settings: dialogOpen=$($dlg -ne $null) title='$($dlg.Title)' mainHidden=$((Titled).Count -eq 1) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"
if ($dlg) {
    $el = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$dlg.Hwnd)
    (Find-UiaById $el 'CancelButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 900
}
Write-Output "6) settings closed by Cancel: titledVisible=$((Titled).Count) mainHwndVisible=$((Get-Process -Id $p.Id).MainWindowHandle -ne 0) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"

$m = RightClickMenu
[TrayMouse]::Click($m.Left + 60, $m.Top + 13, $false)
Start-Sleep -Milliseconds 1100
$p.Refresh()
$r2 = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect($p.MainWindowHandle, [ref]$r2) | Out-Null
$rect2 = "$($r2.Left),$($r2.Top) $($r2.Right-$r2.Left)x$($r2.Bottom-$r2.Top)"
Write-Output "7) menu Open window: visible=$($p.MainWindowHandle -ne 0) sameRect=$($rect0 -eq $rect2) foreground=$([FadbmUi]::ForegroundPid() -eq $p.Id) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"

Hide-Main
$m = RightClickMenu
[TrayMouse]::Click($m.Left + 60, $m.Top + 67, $false)
Start-Sleep -Milliseconds 1300
$confirm = Titled | Select-Object -First 1
Write-Output "8) menu Exit while showing: confirmShown=$($confirm -ne $null) title='$($confirm.Title)'"
if ($confirm) {
    $el = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$confirm.Hwnd)
    (Find-UiaById $el 'CancelButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 900
}
Write-Output "9) exit canceled: alive=$(-not $p.HasExited) titledVisible=$((Titled).Count) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"

$m = RightClickMenu
[TrayMouse]::Click($m.Left + 60, $m.Top + 67, $false)
Start-Sleep -Milliseconds 1300
$confirm = Titled | Select-Object -First 1
if ($confirm) {
    $el = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$confirm.Hwnd)
    (Find-UiaById $el 'OkButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 2200
}
$p.Refresh()
Write-Output "10) exit confirmed: appExited=$($p.HasExited) scrcpyAlive=$([bool](Get-Process -Id $sc.Id -ErrorAction SilentlyContinue))"
Get-Process FancyADBMirror, scrcpy -ErrorAction SilentlyContinue | Stop-Process -Force
