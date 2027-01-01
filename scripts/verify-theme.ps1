param([string]$OutDir = (Join-Path $env:TEMP 'fadbm-theme-verify'))
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'win-ui.ps1')
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class FadbmOff {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

New-Item -ItemType Directory -Force $OutDir | Out-Null

function Start-UiaInvokeJob([int]$ProcessId, [string]$AutomationId) {
    Start-Job -ArgumentList $ProcessId, $AutomationId -ScriptBlock {
        param($pidApp, $id)
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $pidApp)
        $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $pidCond)
        foreach ($w in $wins) {
            $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
            $el = $w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
            if ($el) {
                $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                return
            }
        }
    } | Out-Null
}

function Get-DialogHwnd([int]$ProcessId) {
    $c = Get-AppHwnds $ProcessId | Where-Object { -not $_.Main -and $_.Title.Length -gt 0 } | Select-Object -First 1
    if ($c) { return $c.Hwnd }
    return 0
}

function Save-CropFromWindow([long]$Hwnd, [int]$ClientX, [int]$ClientY, [int]$Width, [int]$Height, [string]$OutFile) {
    $tmp = [IO.Path]::ChangeExtension($OutFile, '.full.png')
    Save-HwndShot $Hwnd $tmp | Out-Null
    $r = New-Object FadbmOff+RECT; [FadbmOff]::GetWindowRect($Hwnd, [ref]$r) | Out-Null
    $pt = New-Object FadbmOff+POINT; $pt.X = 0; $pt.Y = 0
    [FadbmOff]::ClientToScreen($Hwnd, [ref]$pt) | Out-Null
    $offX = $pt.X - $r.Left; $offY = $pt.Y - $r.Top
    $bmp = [System.Drawing.Bitmap]::FromFile($tmp)
    $rect = New-Object System.Drawing.Rectangle(($offX + $ClientX), ($offY + $ClientY), $Width, $Height)
    $crop = $bmp.Clone($rect, $bmp.PixelFormat)
    $bmp.Dispose()
    $crop.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $crop.Dispose()
    Remove-Item $tmp -ErrorAction SilentlyContinue
    Write-Output "cropped $OutFile"
}

function Get-PopupHwnd([int]$ProcessId, [long]$ExcludeA, [long]$ExcludeB) {
    foreach ($h in [FadbmCap]::TopWindows([uint32]$ProcessId)) {
        if ($h -eq [IntPtr]$ExcludeA -or $h -eq [IntPtr]$ExcludeB) { continue }
        if ([FadbmCap]::Class($h) -match '^HwndWrapper') { return [long]$h }
    }
    return 0
}

function Run-Scenario([string]$Tag, [string]$Language, [string]$Theme) {
    $sb = Join-Path $env:TEMP "fadbm-theme-$Tag"
    Remove-Item $sb -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $sb | Out-Null
    Copy-Item (Join-Path $PSScriptRoot '..\src\FancyADBMirror.App\bin\Release\net10.0-windows\*') $sb -Recurse
    $fake = Join-Path $sb 'fake'; New-Item -ItemType Directory $fake | Out-Null
    $testOut = Join-Path $PSScriptRoot '..\tests\FancyADBMirror.Core.Tests\bin\Release\net10.0'
    Copy-Item (Join-Path $testOut '*') $fake -Recurse
    Copy-Item (Join-Path $testOut 'FancyADBMirror.Core.Tests.exe') (Join-Path $fake 'adb.exe')
    Copy-Item (Join-Path $testOut 'FancyADBMirror.Core.Tests.exe') (Join-Path $fake 'scrcpy.exe')
    New-Item -ItemType Directory (Join-Path $sb 'data') | Out-Null
    $settings = @{ AdbPath = (Join-Path $fake 'adb.exe'); ScrcpyPath = (Join-Path $fake 'scrcpy.exe'); Language = $Language; Theme = $Theme; CloseAction = 'exit'; MaxSize = 1080; MaxFps = 60; BitRateMbps = 8; ControlEnabled = $true } | ConvertTo-Json
    Set-Content (Join-Path $sb 'data\settings.json') $settings -Encoding UTF8
    $env:FANCYADBMIRROR_FAKE_SCENARIO = 'usb-only'
    $env:FANCYADBMIRROR_FAKE_BATTERY = 'level: 100;scale: 100;status: 3'
    $env:FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO = 'run'
    $p = Start-Process -FilePath (Join-Path $sb 'FancyADBMirror.exe') -PassThru
    # Как только появилось окно, сразу уводим его за пределы экрана, чтобы не мешать работе пользователя.
    $deadline = (Get-Date).AddSeconds(8)
    while ((Get-Date) -lt $deadline) { $p.Refresh(); if ($p.MainWindowHandle -ne 0) { break }; Start-Sleep -Milliseconds 60 }
    [FadbmOff]::SetWindowPos($p.MainWindowHandle, [IntPtr]::Zero, -3200, 80, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010) | Out-Null
    Start-Sleep -Milliseconds 2500

    $job = Start-UiaInvokeJob $p.Id 'SettingsButton'
    $dlgHwnd = 0
    for ($i = 0; $i -lt 40 -and $dlgHwnd -eq 0; $i++) { Start-Sleep -Milliseconds 250; $dlgHwnd = Get-DialogHwnd $p.Id }
    if ($dlgHwnd -eq 0) { throw "Settings dialog not found for $Tag" }
    Start-Sleep -Milliseconds 700
    $dlg = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$dlgHwnd)

    # Тёмная тема: закрытое поле без фокуса и с фокусом (кроп клиента 64,382 188x66).
    $prefix = if ($Language -eq 'en') { 'theme-field-dark-en' } else { 'theme-field-dark-ru' }
    Save-HwndShot $dlgHwnd (Join-Path $OutDir "$Tag-dark-dialog-start.png") | Out-Null
    Save-CropFromWindow $dlgHwnd 60 378 196 70 (Join-Path $OutDir "$prefix-unfocused.png")
    $picker = Find-UiaById $dlg 'ThemePicker'
    $picker.SetFocus(); Start-Sleep -Milliseconds 400
    Save-CropFromWindow $dlgHwnd 60 378 196 70 (Join-Path $OutDir "$prefix-focused.png")

    # Меню темы: открытие через TogglePattern, снимок попапа, выбор Dark.
    $tp = $picker.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $tp.Toggle(); Start-Sleep -Milliseconds 600
    $popupHwnd = Get-PopupHwnd $p.Id $p.MainWindowHandle $dlgHwnd
    if ($popupHwnd -ne 0) {
        Save-HwndShot $popupHwnd (Join-Path $OutDir "$Tag-theme-menu-dark.png") | Out-Null
        $pop = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$popupHwnd)
        $dark = Find-UiaById $pop 'ThemeItem_dark'
        if (-not $dark) { $dark = Find-UiaById $dlg 'ThemeItem_dark' }
    } else {
        $dark = $null
    }
    if ($popupHwnd -eq 0) { Write-Output "no popup hwnd for $Tag theme menu" }
    # Закрываем меню выбором Light затем Dark (проверка смены темы на лету).
    $darkItem = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)),
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ThemeItem_light')))))
    if ($darkItem) { $darkItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 800 }
    Save-CropFromWindow $dlgHwnd 60 378 196 70 (Join-Path $OutDir "$prefix-after-light.png")
    $picker = Find-UiaById $dlg 'ThemePicker'
    $picker.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 600
    $darkItem = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)),
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ThemeItem_dark')))))
    if ($darkItem) { $darkItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 800 }
    Save-CropFromWindow $dlgHwnd 60 378 196 70 (Join-Path $OutDir "$prefix-after-dark.png")
    Save-HwndShot $dlgHwnd (Join-Path $OutDir "$Tag-dark-dialog.png") | Out-Null

    # Общий ComboBox в тёмной теме: раскрываем и снимаем попап.
    $sizeCombo = Find-UiaById $dlg 'SizeCombo'
    try {
        $sizeCombo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 600
        $comboPopup = Get-PopupHwnd $p.Id $p.MainWindowHandle $dlgHwnd
        if ($comboPopup -ne 0) { Save-HwndShot $comboPopup (Join-Path $OutDir "$Tag-combo-size-dark.png") | Out-Null }
        $sizeCombo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
        Start-Sleep -Milliseconds 300
    } catch { Write-Output "combo expand failed: $($_.Exception.Message)" }

    # Повторное открытие: закрываем и открываем параметры снова, поле должно остаться читаемым.
    $cancel = Find-UiaById $dlg 'CancelButton'
    $cancel.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 900
    $job2 = Start-UiaInvokeJob $p.Id 'SettingsButton'
    $dlgHwnd2 = 0
    for ($i = 0; $i -lt 40 -and $dlgHwnd2 -eq 0; $i++) { Start-Sleep -Milliseconds 250; $dlgHwnd2 = Get-DialogHwnd $p.Id }
    Start-Sleep -Milliseconds 700
    if ($dlgHwnd2 -ne 0) {
        Save-CropFromWindow $dlgHwnd2 60 378 196 70 (Join-Path $OutDir "$prefix-reopened.png")
        $dlg2 = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$dlgHwnd2)
        (Find-UiaById $dlg2 'CancelButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 600
    }
    $s = Get-Content (Join-Path $sb 'data\settings.json') -Raw | ConvertFrom-Json
    Write-Output "[$Tag] persisted Theme=$($s.Theme) Language=$($s.Language)"
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Get-Job -ErrorAction SilentlyContinue | Remove-Job -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

Run-Scenario 'ru-dark' 'ru' 'dark'
Run-Scenario 'en-dark' 'en' 'dark'
Write-Output "DONE $OutDir"
