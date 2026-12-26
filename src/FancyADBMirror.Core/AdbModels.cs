namespace FancyADBMirror.Core;

public enum DeviceState
{
    Online,
    Offline,
    Unauthorized,
    Authorizing,
    NoPermissions,
    Recovery,
    Sideload,
    Bootloader,
    Connecting,
    Unknown,
}

public enum AdbTransportKind
{
    Usb,
    Wifi,
}

/// <summary>Единое определение транспорта ADB по serial и атрибутам devices -l.</summary>
public static class AdbTransport
{
    public const string TlsConnectService = "._adb-tls-connect._tcp";
    public const string AdbTcpService = "._adb._tcp";

    /// <summary>mDNS-имя беспроводной отладки (ADR-0001): …._adb-tls-connect._tcp или …._adb._tcp.</summary>
    public static bool IsMdns(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return false;
        var value = serial.Trim();
        if (value.EndsWith('.')) value = value[..^1];
        return value.EndsWith(TlsConnectService, StringComparison.OrdinalIgnoreCase)
            || value.EndsWith(AdbTcpService, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ручное сетевое подключение host:port; только для него работает adb disconnect host:port.</summary>
    public static bool IsManualHostPort(string? serial) =>
        InputValidator.TrySplitHostPort(serial, out _, out var port) && InputValidator.IsValidPort(port, out _);

    public static AdbTransportKind Classify(string? serial, bool hasUsbAttribute = false)
    {
        if (IsManualHostPort(serial) || IsMdns(serial)) return AdbTransportKind.Wifi;
        // usb:-атрибут из devices -l подтверждает USB; обычный/эмуляторный serial без сетевых признаков тоже USB.
        return AdbTransportKind.Usb;
    }

    public static bool IsNetwork(string? serial, bool hasUsbAttribute = false) => Classify(serial, hasUsbAttribute) == AdbTransportKind.Wifi;
}

public sealed record AdbDevice(
    string Serial,
    DeviceState State,
    string RawState,
    string? Model,
    string? Product,
    string? Device,
    string? TransportId,
    string? Usb = null)
{
    public bool IsReady => State == DeviceState.Online;

    public bool HasUsbAttribute => !string.IsNullOrWhiteSpace(Usb);

    public AdbTransportKind Transport => AdbTransport.Classify(Serial, HasUsbAttribute);

    /// <summary>Wi-Fi-транспорт: ручной host:port или mDNS-имя беспроводной отладки.</summary>
    public bool IsNetwork => Transport == AdbTransportKind.Wifi;

    public bool IsMdns => AdbTransport.IsMdns(Serial);

    /// <summary>Явный host:port, для которого можно выполнить adb disconnect host:port.</summary>
    public bool IsManualHostPort => AdbTransport.IsManualHostPort(Serial);

    public bool CanDisconnectNetwork => IsManualHostPort;

    public string DisplayName => string.IsNullOrWhiteSpace(Model) ? Serial : Model!.Replace('_', ' ');
}

public enum AdbListError
{
    None,
    Canceled,
    StartFailed,
    Timeout,
    ProcessFailed,
    Unexpected,
}

public sealed record AdbQuery(bool Ok, IReadOnlyList<AdbDevice> Devices, AdbListError ErrorKind, string? ErrorDetail, string Raw);

public enum OperationOutcome
{
    Success,
    InvalidHost,
    InvalidPort,
    InvalidCode,
    Canceled,
    StartFailed,
    Timeout,
    Rejected,
}

public sealed record OperationResult(OperationOutcome Outcome, string? Detail = null)
{
    public bool Success => Outcome == OperationOutcome.Success;
}
