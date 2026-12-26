using System.Globalization;

namespace FancyADBMirror.Core;

/// <summary>Статус заряда Android (значения BatteryManager). Unknown — статус отсутствует или не распознан.</summary>
public enum BatteryStatus
{
    Unknown = 0,
    Charging = 2,
    Discharging = 3,
    NotCharging = 4,
    Full = 5,
}

/// <summary>Независимые уровень (0–100, только достоверный) и статус. LevelPercent=null — уровень неизвестен, не ноль.</summary>
public sealed record BatteryInfo(int? LevelPercent, BatteryStatus Status)
{
    public static readonly BatteryInfo Unavailable = new(null, BatteryStatus.Unknown);

    public bool IsAvailable => LevelPercent is not null || Status != BatteryStatus.Unknown;

    public bool IsLow => LevelPercent is int level && level <= 15;
}

public static class BatteryParser
{
    public static BatteryInfo Parse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return BatteryInfo.Unavailable;
        int? level = null;
        int? scale = null;
        var status = BatteryStatus.Unknown;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "level":
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lv)) level = lv;
                    break;
                case "scale":
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sc)) scale = sc;
                    break;
                case "status":
                    status = value switch
                    {
                        "2" => BatteryStatus.Charging,
                        "3" => BatteryStatus.Discharging,
                        "4" => BatteryStatus.NotCharging,
                        "5" => BatteryStatus.Full,
                        _ => BatteryStatus.Unknown,
                    };
                    break;
            }
        }

        int? percent = null;
        if (level is int l && scale is int s && s > 0 && l >= 0 && l <= s)
        {
            var computed = (int)Math.Round(l * 100.0 / s, MidpointRounding.AwayFromZero);
            percent = Math.Clamp(computed, 0, 100);
        }
        return new BatteryInfo(percent, status);
    }
}
