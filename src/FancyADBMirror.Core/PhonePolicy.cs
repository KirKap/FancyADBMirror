namespace FancyADBMirror.Core;

public enum PhoneView
{
    Empty,
    Locked,
    Conflict,
}

public sealed record PhoneDecision(PhoneView View, AdbDevice? Active);

/// <summary>
/// Правило одного телефона: блокировка с момента обнаружения, пока текущий телефон виден в ADB.
/// Несколько устройств без известного текущего — конфликт без произвольного выбора.
/// </summary>
public static class PhonePolicy
{
    /// <summary>В списке выбора доступны только готовые (Online) устройства.</summary>
    public static bool IsSelectable(AdbDevice device) => device.IsReady;

    public static PhoneDecision Decide(IReadOnlyList<AdbDevice> devices, string? currentSerial)
    {
        if (devices.Count == 0) return new PhoneDecision(PhoneView.Empty, null);
        if (!string.IsNullOrEmpty(currentSerial))
        {
            var current = devices.FirstOrDefault(d => string.Equals(d.Serial, currentSerial, StringComparison.Ordinal));
            if (current is not null) return new PhoneDecision(PhoneView.Locked, current);
        }
        if (devices.Count == 1) return new PhoneDecision(PhoneView.Locked, devices[0]);
        return new PhoneDecision(PhoneView.Conflict, null);
    }
}
