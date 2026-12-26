namespace FancyADBMirror.Core;

public sealed record ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + Width / 2.0;
    public double CenterY => Top + Height / 2.0;

    public bool IsValid =>
        double.IsFinite(Left) && double.IsFinite(Top) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        Width > 0 && Height > 0;

    public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

    public double IntersectionArea(ScreenRect other)
    {
        if (!IsValid || !other.IsValid) return 0;
        var l = Math.Max(Left, other.Left);
        var t = Math.Max(Top, other.Top);
        var r = Math.Min(Right, other.Right);
        var b = Math.Min(Bottom, other.Bottom);
        return r > l && b > t ? (r - l) * (b - t) : 0;
    }
}

public sealed record MonitorArea(string Device, ScreenRect WorkArea);

/// <summary>Геометрия окна для settings.json: без serial, команд и результатов; старые файлы без полей совместимы.</summary>
public sealed class WindowPlacementSettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
    public string? MonitorDevice { get; set; }

    public WindowPlacementSettings Clone() => (WindowPlacementSettings)MemberwiseClone();
}

public static class WindowGeometry
{
    public const double MaxCoordinate = 100000;
    public const double MaxWindowSize = 100000;

    /// <summary>Проверяет конечность значений и применяет минимумы; полностью некорректная запись отбрасывается.</summary>
    public static WindowPlacementSettings? Sanitize(WindowPlacementSettings? raw, double minWidth, double minHeight)
    {
        if (raw is null) return null;
        if (raw.Left is not { } left || raw.Top is not { } top || raw.Width is not { } width || raw.Height is not { } height) return null;
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height)) return null;
        if (width <= 0 || height <= 0) return null;
        if (double.IsNaN(minWidth) || double.IsNaN(minHeight) || minWidth <= 0 || minHeight <= 0) return null;
        if (Math.Abs(left) > MaxCoordinate || Math.Abs(top) > MaxCoordinate) return null;
        return new WindowPlacementSettings
        {
            Left = left,
            Top = top,
            Width = Math.Clamp(width, minWidth, MaxWindowSize),
            Height = Math.Clamp(height, minHeight, MaxWindowSize),
            Maximized = raw.Maximized,
            MonitorDevice = string.IsNullOrWhiteSpace(raw.MonitorDevice) ? null : raw.MonitorDevice.Trim(),
        };
    }

    /// <summary>
    /// Восстанавливает геометрию в рабочей области подключённого монитора:
    /// сохраняет позицию на прежнем мониторе, иначе центрирует на ближайшем/основном;
    /// размеры ограничиваются минимумом и рабочей областью, окно целиком остаётся видимым.
    /// </summary>
    public static bool TryResolve(
        WindowPlacementSettings? raw,
        IReadOnlyList<MonitorArea>? monitors,
        double minWidth,
        double minHeight,
        out WindowPlacementSettings resolved)
    {
        resolved = new WindowPlacementSettings();
        var sanitized = Sanitize(raw, minWidth, minHeight);
        if (sanitized is null || monitors is null || monitors.Count == 0) return false;
        var valid = monitors.Where(m => m is not null && m.WorkArea is not null && m.WorkArea.IsValid && !string.IsNullOrWhiteSpace(m.Device)).ToList();
        if (valid.Count == 0) return false;

        var left = sanitized.Left!.Value;
        var top = sanitized.Top!.Value;
        var width = sanitized.Width!.Value;
        var height = sanitized.Height!.Value;
        var center = new ScreenRect(left, top, width, height);
        var cx = center.CenterX;
        var cy = center.CenterY;

        MonitorArea? target = null;
        var mustRecenter = false;

        if (!string.IsNullOrEmpty(sanitized.MonitorDevice))
        {
            target = valid.FirstOrDefault(m => string.Equals(m.Device, sanitized.MonitorDevice, StringComparison.OrdinalIgnoreCase));
            if (target is null) mustRecenter = true;
        }

        if (target is null)
        {
            var containing = valid.FirstOrDefault(m => m.WorkArea.Contains(cx, cy));
            if (containing is not null && (mustRecenter || string.IsNullOrEmpty(sanitized.MonitorDevice)))
            {
                target = containing;
            }
            else
            {
                MonitorArea? best = null;
                var bestArea = 0.0;
                foreach (var m in valid)
                {
                    var area = m.WorkArea.IntersectionArea(center);
                    if (area > bestArea) { bestArea = area; best = m; }
                }
                if (best is not null)
                {
                    target = best;
                    // Частично видимое окно прижимаем к рабочей области, полностью невидимое — центрируем.
                }
                else
                {
                    target = valid.OrderBy(m => DistanceSquared(cx, cy, m.WorkArea)).First();
                    mustRecenter = true;
                }
            }
        }

        var work = target.WorkArea;
        var w = Math.Min(Math.Max(width, minWidth), work.Width);
        var h = Math.Min(Math.Max(height, minHeight), work.Height);
        if (w <= 0 || h <= 0) return false;

        double newLeft, newTop;
        if (mustRecenter)
        {
            newLeft = work.Left + (work.Width - w) / 2.0;
            newTop = work.Top + (work.Height - h) / 2.0;
        }
        else
        {
            newLeft = Math.Clamp(left, work.Left, work.Right - w);
            newTop = Math.Clamp(top, work.Top, work.Bottom - h);
        }

        resolved = new WindowPlacementSettings
        {
            Left = Math.Round(newLeft, 2),
            Top = Math.Round(newTop, 2),
            Width = Math.Round(w, 2),
            Height = Math.Round(h, 2),
            Maximized = sanitized.Maximized,
            MonitorDevice = target.Device,
        };
        return true;
    }

    private static double DistanceSquared(double x, double y, ScreenRect r)
    {
        var dx = x < r.Left ? r.Left - x : x > r.Right ? x - r.Right : 0;
        var dy = y < r.Top ? r.Top - y : y > r.Bottom ? y - r.Bottom : 0;
        return dx * dx + dy * dy;
    }
}
