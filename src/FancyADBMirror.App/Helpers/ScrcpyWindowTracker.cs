using System.Diagnostics;
using System.Runtime.InteropServices;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>
/// Наблюдает только top-level окно процесса scrcpy, запущенного этим экземпляром (по PID).
/// Чужие процессы не затрагиваются; сохраняются нормальные bounds (rcNormalPosition) и maximized.
/// </summary>
public static class ScrcpyWindowTracker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public POINT MinPosition;
        public POINT MaxPosition;
        public RECT NormalPosition;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const uint GW_OWNER = 4;
    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const int SW_SHOWMAXIMIZED = 3;
    private const int SW_SHOWMINIMIZED = 2;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_CLOSE = 0x0010;

    /// <summary>Ищет видимое top-level окно с заголовком, принадлежащее ровно указанному PID.</summary>
    public static IntPtr FindWindowForProcess(int pid)
    {
        if (!OperatingSystem.IsWindows() || pid <= 0) return IntPtr.Zero;
        var found = IntPtr.Zero;
        try
        {
            EnumWindows((hWnd, _) =>
            {
                GetWindowThreadProcessId(hWnd, out var owner);
                if (owner != (uint)pid) return true;
                if (!IsWindowVisible(hWnd) || GetWindow(hWnd, GW_OWNER) != IntPtr.Zero) return true;
                var style = GetWindowLong(hWnd, GWL_STYLE);
                if ((style & WS_CAPTION) != WS_CAPTION) return true;
                if (GetWindowTextLength(hWnd) == 0) return true;
                found = hWnd;
                return false;
            }, IntPtr.Zero);
        }
        catch { }
        return found;
    }

    /// <summary>Снимок нормальной геометрии и maximized-состояния окна scrcpy этого PID.</summary>
    public static bool TryCapture(int pid, out WindowPlacementSettings placement, out IntPtr hwnd)
    {
        placement = null!;
        hwnd = IntPtr.Zero;
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var h = FindWindowForProcess(pid);
            if (h == IntPtr.Zero || !IsWindow(h)) return false;
            GetWindowThreadProcessId(h, out var owner);
            if (owner != (uint)pid) return false;
            var wp = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (!GetWindowPlacement(h, ref wp)) return false;
            if (IsIconic(h) || wp.ShowCmd == SW_SHOWMINIMIZED) return false;
            var r = wp.NormalPosition;
            var width = r.Right - r.Left;
            var height = r.Bottom - r.Top;
            if (width <= 0 || height <= 0) return false;
            var maximized = wp.ShowCmd == SW_SHOWMAXIMIZED || IsZoomed(h);
            placement = new WindowPlacementSettings
            {
                Left = r.Left,
                Top = r.Top,
                Width = width,
                Height = height,
                Maximized = maximized,
            };
            hwnd = h;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void RequestClose(int pid)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var h = FindWindowForProcess(pid);
            if (h == IntPtr.Zero) return;
            GetWindowThreadProcessId(h, out var owner);
            if (owner != (uint)pid) return;
            PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    private static void MaximizeIfOwned(int pid, IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        try
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != (uint)pid) return;
            ShowWindow(hwnd, SW_SHOWMAXIMIZED);
        }
        catch { }
    }

    private static bool ProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static bool Same(WindowPlacementSettings a, WindowPlacementSettings b) =>
        a.Left == b.Left && a.Top == b.Top && a.Width == b.Width && a.Height == b.Height && a.Maximized == b.Maximized;

    /// <summary>
    /// Опрашивает окно процесса до его завершения/отмены; при изменении геометрии сообщает наблюдаемые bounds.
    /// При первом появлении окна восстанавливает maximized, если он был сохранён.
    /// </summary>
    public static async Task TrackAsync(int pid, bool restoreMaximized, Action<WindowPlacementSettings> onChanged, CancellationToken ct)
    {
        WindowPlacementSettings? last = null;
        var maximizeApplied = !restoreMaximized;
        try
        {
            while (!ct.IsCancellationRequested && ProcessAlive(pid))
            {
                if (TryCapture(pid, out var placement, out var hwnd))
                {
                    if (!maximizeApplied)
                    {
                        maximizeApplied = true;
                        MaximizeIfOwned(pid, hwnd);
                        placement = placement.Clone();
                        placement.Maximized = true;
                    }
                    if (last is null || !Same(last, placement))
                    {
                        last = placement.Clone();
                        try { onChanged(placement.Clone()); } catch { }
                    }
                }
                await Task.Delay(120, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }
}
