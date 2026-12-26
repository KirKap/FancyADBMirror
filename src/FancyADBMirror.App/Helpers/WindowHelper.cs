using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>Размеры клиентской области с учётом DPI/рамки, тёмный заголовок, команда языка в системном меню.</summary>
public static class WindowHelper
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint MONITOR_DEFAULTTONULL = 0;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
    public const int LanguageCommandId = 0x2130;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AdjustWindowRectEx(ref RECT lpRect, int dwStyle, bool bMenu, int dwExStyle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AdjustWindowRectExForDpi(ref RECT lpRect, int dwStyle, bool bMenu, int dwExStyle, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, IntPtr uIDNewItem, string? lpNewItem);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void PrepareWindow(Window window)
    {
        window.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/fancyadbmirror.ico", UriKind.Absolute));
        window.UseLayoutRounding = true;
        window.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.SourceInitialized += (_, _) =>
        {
            ApplyTitleBar(window, ThemeManager.Current == AppTheme.Dark);
            if (window.IsLoaded || window.IsVisible) ApplyIcon(window);
        };
        window.Loaded += (_, _) => ApplyIcon(window);
        // Enter активирует кнопку/переключатель с фокусом (пробел WPF обрабатывает сам).
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter || e.Handled) return;
            if (System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase button) return;
            if (button is System.Windows.Controls.RadioButton radio)
            {
                e.Handled = true;
                radio.IsChecked = true;
            }
            else if (button is not System.Windows.Controls.RadioButton)
            {
                e.Handled = true;
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
        };
    }

    private static void ApplyIcon(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var small = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/fancyadbmirror.ico", UriKind.Absolute));
            window.Icon = small;
        }
        catch { }
    }

    /// <summary>Задаёт размер клиентской области в DIP, при необходимости ограничивая рабочей областью монитора.</summary>
    public static void SetClientSize(Window window, double widthDip, double heightDip, bool clampToWorkArea = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var (outerW, outerH) = OuterSizeDip(hwnd, widthDip, heightDip);
        if (clampToWorkArea)
        {
            var (workW, workH, _) = WorkAreaDip(hwnd);
            if (workW > 0 && workH > 0)
            {
                outerW = Math.Min(outerW, workW);
                outerH = Math.Min(outerH, workH);
            }
        }
        window.Width = outerW;
        window.Height = outerH;
    }

    public static void SetMinClientSize(Window window, double widthDip, double heightDip)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var (outerW, outerH) = OuterSizeDip(hwnd, widthDip, heightDip);
        window.MinWidth = outerW;
        window.MinHeight = outerH;
    }

    /// <summary>Проверяет, помещается ли клиентская область целиком в рабочую область монитора.</summary>
    public static double MaxClientHeightDip(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return 10000;
        var (_, workH, scale) = WorkAreaDip(hwnd);
        var (_, minOuterH) = OuterSizeDip(hwnd, 100, 100);
        var overhead = minOuterH - 100;
        return Math.Max(200, workH - overhead);
    }

    public static double MaxClientWidthDip(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return 10000;
        var (workW, _, _) = WorkAreaDip(hwnd);
        var (minOuterW, _) = OuterSizeDip(hwnd, 100, 100);
        return Math.Max(300, workW - (minOuterW - 100));
    }

    private static (double WidthDip, double HeightDip) OuterSizeDip(IntPtr hwnd, double widthDip, double heightDip)
    {
        var dpi = GetDpi(hwnd);
        var scale = dpi / 96.0;
        var style = GetWindowLong(hwnd, GWL_STYLE);
        var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        var rect = new RECT { left = 0, top = 0, right = (int)Math.Round(widthDip * scale), bottom = (int)Math.Round(heightDip * scale) };
        bool ok;
        try { ok = AdjustWindowRectExForDpi(ref rect, style, false, exStyle, dpi); }
        catch (EntryPointNotFoundException) { ok = AdjustWindowRectEx(ref rect, style, false, exStyle); }
        if (!ok) return (widthDip + 16, heightDip + 39);
        return ((rect.right - rect.left) / scale, (rect.bottom - rect.top) / scale);
    }

    private static (double WorkW, double WorkH, double Scale) WorkAreaDip(IntPtr hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return (0, 0, 1);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return (0, 0, 1);
        var scale = GetDpi(hwnd) / 96.0;
        return ((info.rcWork.right - info.rcWork.left) / scale, (info.rcWork.bottom - info.rcWork.top) / scale, scale);
    }

    private static uint GetDpi(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi >= 48) return dpi;
        }
        catch (EntryPointNotFoundException) { }
        return 96;
    }

    public static void ApplyTitleBar(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var value = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref value, sizeof(int));
        }
        catch { }
    }

    /// <summary>Окно пересекает рабочую область хотя бы одного активного монитора (например, после отключения монитора).</summary>
    public static bool IsWindowOnAnyMonitor(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try { return MonitorFromWindow(hwnd, MONITOR_DEFAULTTONULL) != IntPtr.Zero; }
        catch { return true; }
    }

    public static void ForceForeground(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9);
        if (GetForegroundWindow() == hwnd) return;

        // Обычный SetForegroundWindow может быть отклонён фоновым запуском из другого процесса;
        // кратковременно подключаемся к потоку текущего активного окна, чтобы вывести своё окно на передний план.
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var targetThread = GetWindowThreadProcessId(hwnd, out _);
        var currentThread = GetCurrentThreadId();
        var attachedForeground = foregroundThread != 0 && foregroundThread != currentThread && AttachThreadInput(currentThread, foregroundThread, true);
        var attachedTarget = targetThread != 0 && targetThread != currentThread && AttachThreadInput(currentThread, targetThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
            if (attachedForeground) AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    /// <summary>Двуязычная команда языка в системном меню окна (Alt+Пробел).</summary>
    public static void AttachLanguageSystemMenu(Window window, Action openMenu)
    {
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var menu = GetSystemMenu(hwnd, false);
            if (menu == IntPtr.Zero) return;
            AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, null);
            AppendMenu(menu, MF_STRING, (IntPtr)LanguageCommandId, Loc.T("language.systemMenu"));
            var source = HwndSource.FromHwnd(hwnd);
            source?.AddHook((IntPtr hwnd2, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == WM_SYSCOMMAND && ((long)wParam & 0xFFF0) == LanguageCommandId)
                {
                    handled = true;
                    window.Dispatcher.BeginInvoke(openMenu);
                }
                return IntPtr.Zero;
            });
        };
    }

    /// <summary>Кнопка в заголовке по замерам текста: используется для решения о переносе Wi-Fi на вторую строку.</summary>
    public static double MeasureText(string text, double fontSize, FontWeight weight, FontFamily? family = null)
    {
        var typeface = new Typeface(family ?? (FontFamily)Application.Current.FindResource("UiFont"), FontStyles.Normal, weight, FontStretches.Normal);
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.Black, 1.0);
        return ft.WidthIncludingTrailingWhitespace;
    }

    // ───────────────────────── восстановление места окна после трея ─────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    public sealed record PlacementSnapshot(
        WindowState State,
        Rect RestoreBoundsDip,
        Rect MonitorWorkDip,
        string MonitorDevice,
        uint Dpi,
        Point PhysicalCenter);

    /// <summary>Запоминает состояние, место, размер, монитор и DPI перед скрытием в трей.</summary>
    public static PlacementSnapshot CapturePlacement(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var dpi = hwnd != IntPtr.Zero ? GetDpi(hwnd) : 96;
        var scale = dpi / 96.0;
        var state = window.WindowState == WindowState.Minimized ? WindowState.Normal : window.WindowState;
        var restore = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.ActualWidth > 0 ? window.ActualWidth : window.Width, window.ActualHeight > 0 ? window.ActualHeight : window.Height)
            : window.RestoreBounds;
        var device = string.Empty;
        var workDip = Rect.Empty;
        var monitor = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
        if (monitor != IntPtr.Zero && TryGetMonitorInfoEx(monitor, out var info))
        {
            device = info.szDevice ?? string.Empty;
            workDip = new Rect(info.rcWork.left / scale, info.rcWork.top / scale, (info.rcWork.right - info.rcWork.left) / scale, (info.rcWork.bottom - info.rcWork.top) / scale);
        }
        var center = new Point(
            (int)Math.Round((restore.Left + restore.Width / 2) * scale),
            (int)Math.Round((restore.Top + restore.Height / 2) * scale));
        return new PlacementSnapshot(state, restore, workDip, device, dpi, center);
    }

    /// <summary>
    /// Пересчитывает область окна в DIP на целевом мониторе: прежний монитор, прежние позиция/размер;
    /// при смене DPI размер в DIP сохраняется; при отключённом мониторе — по центру ближайшей рабочей области.
    /// </summary>
    public static Rect ComputeRestoreDip(PlacementSnapshot snapshot, Window window)
    {
        var monitor = FindMonitorByDevice(snapshot.MonitorDevice);
        var sameMonitor = monitor != IntPtr.Zero;
        if (!sameMonitor)
        {
            var pt = new POINT { X = (int)Math.Round(snapshot.PhysicalCenter.X), Y = (int)Math.Round(snapshot.PhysicalCenter.Y) };
            monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        }
        if (monitor == IntPtr.Zero || !TryGetMonitorInfoEx(monitor, out var info)) return snapshot.RestoreBoundsDip;

        var dpi = GetMonitorDpi(monitor);
        var scale = dpi / 96.0;
        var work = new Rect(info.rcWork.left / scale, info.rcWork.top / scale, (info.rcWork.right - info.rcWork.left) / scale, (info.rcWork.bottom - info.rcWork.top) / scale);
        var width = Math.Min(snapshot.RestoreBoundsDip.Width, work.Width);
        var height = Math.Min(snapshot.RestoreBoundsDip.Height, work.Height);
        double left, top;
        if (sameMonitor && !snapshot.MonitorWorkDip.IsEmpty)
        {
            var relativeLeft = snapshot.RestoreBoundsDip.Left - snapshot.MonitorWorkDip.Left;
            var relativeTop = snapshot.RestoreBoundsDip.Top - snapshot.MonitorWorkDip.Top;
            left = work.Left + Math.Clamp(relativeLeft, 0, Math.Max(0, work.Width - width));
            top = work.Top + Math.Clamp(relativeTop, 0, Math.Max(0, work.Height - height));
        }
        else
        {
            left = work.Left + (work.Width - width) / 2;
            top = work.Top + (work.Height - height) / 2;
        }
        return new Rect(left, top, width, height);
    }

    private static bool TryGetMonitorInfoEx(IntPtr monitor, out MONITORINFOEX info)
    {
        info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = string.Empty };
        try { return GetMonitorInfo(monitor, ref info); }
        catch { return false; }
    }

    private static IntPtr FindMonitorByDevice(string device)
    {
        if (string.IsNullOrEmpty(device)) return IntPtr.Zero;
        var found = IntPtr.Zero;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                if (TryGetMonitorInfoEx(hMonitor, out var info) && string.Equals(info.szDevice, device, StringComparison.OrdinalIgnoreCase))
                {
                    found = hMonitor;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return found;
    }

    private static uint GetMonitorDpi(IntPtr monitor)
    {
        try
        {
            if (GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x >= 48) return x;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        try
        {
            var dpi = GetDpiForSystem();
            if (dpi >= 48) return dpi;
        }
        catch (EntryPointNotFoundException) { }
        return 96;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    /// <summary>Рабочие области всех активных мониторов в физических пикселях (для scrcpy --window-*).</summary>
    public static IReadOnlyList<MonitorArea> GetPhysicalMonitorAreas()
    {
        var list = new List<MonitorArea>();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                if (TryGetMonitorInfoEx(hMonitor, out var info))
                {
                    var w = info.rcWork;
                    list.Add(new MonitorArea(info.szDevice ?? string.Empty, new ScreenRect(w.left, w.top, w.right - w.left, w.bottom - w.top)));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return list;
    }

    /// <summary>Рабочие области мониторов в DIP с учётом DPI каждого монитора (для WPF-окон).</summary>
    public static IReadOnlyList<MonitorArea> GetDipMonitorAreas()
    {
        var list = new List<MonitorArea>();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                if (TryGetMonitorInfoEx(hMonitor, out var info))
                {
                    var scale = GetMonitorDpi(hMonitor) / 96.0;
                    if (scale <= 0) scale = 1;
                    var w = info.rcWork;
                    list.Add(new MonitorArea(info.szDevice ?? string.Empty, new ScreenRect(w.left / scale, w.top / scale, (w.right - w.left) / scale, (w.bottom - w.top) / scale)));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return list;
    }

    /// <summary>Имя устройства монитора, на котором сейчас находится окно (для сохранения геометрии терминала).</summary>
    public static string? GetMonitorDevice(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return null;
        try
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero && TryGetMonitorInfoEx(monitor, out var info)) return info.szDevice;
        }
        catch { }
        return null;
    }
}