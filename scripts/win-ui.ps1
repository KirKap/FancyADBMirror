Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class FadbmUi {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
    public static bool Activate(IntPtr h) {
        if (IsIconic(h)) ShowWindowAsync(h, 9);
        ShowWindowAsync(h, 5);
        IntPtr fg = GetForegroundWindow();
        uint fgPid; uint fgThread = GetWindowThreadProcessId(fg, out fgPid);
        uint targetPid; uint targetThread = GetWindowThreadProcessId(h, out targetPid);
        uint cur = GetCurrentThreadId();
        AttachThreadInput(cur, fgThread, true);
        AttachThreadInput(cur, targetThread, true);
        BringWindowToTop(h);
        SetForegroundWindow(h);
        AttachThreadInput(cur, targetThread, false);
        AttachThreadInput(cur, fgThread, false);
        System.Threading.Thread.Sleep(200);
        return GetForegroundWindow() == h;
    }
    public static uint ForegroundPid() { uint p; GetWindowThreadProcessId(GetForegroundWindow(), out p); return p; }
}
"@
function Activate-Main([int]$ProcessId) {
    $p = Get-Process -Id $ProcessId
    $ok = [FadbmUi]::Activate($p.MainWindowHandle)
    if (-not $ok) {
        try { $wsh = New-Object -ComObject WScript.Shell; $wsh.AppActivate($ProcessId) | Out-Null; Start-Sleep -Milliseconds 300 } catch { }
        $ok = [FadbmUi]::Activate($p.MainWindowHandle)
    }
    if (-not $ok) { throw "Cannot activate process $ProcessId" }
    Start-Sleep -Milliseconds 300
}
function Send-Keys([string]$keys) {
    $wsh = New-Object -ComObject WScript.Shell
    $wsh.SendKeys($keys)
    Start-Sleep -Milliseconds 450
}
function Get-UiaTopWindows([int]$ProcessId) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
}
function Get-UiaWindow([int]$ProcessId, [string]$nameLike) {
    foreach ($w in (Get-UiaTopWindows $ProcessId)) {
        if ($w.Current.Name -like "*$nameLike*") { return $w }
    }
    return $null
}
function Set-UiaValue([System.Windows.Automation.AutomationElement]$window, [string]$automationId, [string]$value) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))
    )
    $el = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $el) { throw "UIA edit '$automationId' not found" }
    $vp = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $vp.SetValue($value)
    Start-Sleep -Milliseconds 150
}
function Find-UiaById([System.Windows.Automation.AutomationElement]$window, [string]$automationId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}
function Get-UiaText([System.Windows.Automation.AutomationElement]$window, [string]$automationId) {
    $el = Find-UiaById $window $automationId
    if ($null -eq $el) { return "" }
    return $el.Current.Name
}

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class FadbmCap {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    public static List<IntPtr> TopWindows(uint pid) {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string Title(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, 512); return sb.ToString(); }
    public static string Class(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
}
"@
function Save-WindowShot([int]$ProcessId, [string]$OutFile, [string]$TitleLike = "", [switch]$FromScreen, [switch]$AllProcessWindows) {
    $target = [IntPtr]::Zero
    $wins = [FadbmCap]::TopWindows([uint32]$ProcessId)
    if ($AllProcessWindows) {
        # Объединяем видимые окна процесса в один снимок с экрана
        $minL = 99999; $minT = 99999; $maxR = -99999; $maxB = -99999
        foreach ($h in $wins) {
            $r = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect($h, [ref]$r) | Out-Null
            if ($r.Left -lt $minL) { $minL = $r.Left }; if ($r.Top -lt $minT) { $minT = $r.Top }
            if ($r.Right -gt $maxR) { $maxR = $r.Right }; if ($r.Bottom -gt $maxB) { $maxB = $r.Bottom }
        }
        $w = $maxR - $minL; $h2 = $maxB - $minT
        $bmp = New-Object System.Drawing.Bitmap($w, $h2)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($minL, $minT, 0, 0, (New-Object System.Drawing.Size($w, $h2)))
        $g.Dispose()
        $dir = Split-Path -Parent $OutFile; if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
        $bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
        return "captured-all $OutFile ${w}x${h2}"
    }
    foreach ($h in $wins) {
        $title = [FadbmCap]::Title($h); $cls = [FadbmCap]::Class($h)
        if ($cls -notmatch '^HwndWrapper') { continue }
        if ($TitleLike -and ($title -notlike "*$TitleLike*")) { continue }
        $target = $h; if ($TitleLike) { break }
    }
    if ($target -eq [IntPtr]::Zero) { throw "Window not found for PID $ProcessId" }
    $r = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect($target, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $h2 = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $h2)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    if ($FromScreen) {
        $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size($w, $h2)))
    } else {
        $hdc = $g.GetHdc(); [FadbmCap]::PrintWindow($target, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc)
    }
    $g.Dispose()
    $dir = Split-Path -Parent $OutFile; if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
    $bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return "captured $OutFile ${w}x${h2}"
}

function Get-AppHwnds([int]$ProcessId) {
    $list = @()
    foreach ($h in ([FadbmCap]::TopWindows([uint32]$ProcessId))) {
        if ([FadbmCap]::Class($h) -match '^HwndWrapper') { $list += [pscustomobject]@{ Hwnd = $h; Title = [FadbmCap]::Title($h); Main = ($h -eq (Get-Process -Id $ProcessId).MainWindowHandle) } }
    }
    return $list
}
function Save-HwndShot([long]$Hwnd, [string]$OutFile, [switch]$FromScreen) {
    $h = [IntPtr]$Hwnd
    $r = New-Object FadbmCap+RECT; [FadbmCap]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $h2 = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $h2)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    if ($FromScreen) { $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size($w, $h2))) }
    else { $hdc = $g.GetHdc(); [FadbmCap]::PrintWindow($h, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc) }
    $g.Dispose()
    $dir = Split-Path -Parent $OutFile; if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
    $bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    "captured $OutFile ${w}x${h2}"
}
