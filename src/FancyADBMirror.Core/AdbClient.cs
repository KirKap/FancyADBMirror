using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

/// <summary>
/// Асинхронная обёртка над adb. Код сопряжения передаётся только через stdin и никогда не попадает
/// в аргументы, сообщения или диагностику. Результаты не содержат текстов интерфейса — только коды и технические детали.
/// </summary>
public sealed class AdbClient
{
    public string AdbPath { get; }
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromSeconds(8);
    public TimeSpan PairTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(12);
    public TimeSpan DisconnectTimeout { get; init; } = TimeSpan.FromSeconds(8);
    public TimeSpan BatteryTimeout { get; init; } = TimeSpan.FromSeconds(4);

    public AdbClient(string adbPath) => AdbPath = adbPath;

    public async Task<AdbQuery> ListDevicesAsync(CancellationToken ct = default)
    {
        var r = await ProcessRunner.RunAsync(AdbPath, new[] { "devices", "-l" }, null, ListTimeout, ct).ConfigureAwait(false);
        var raw = StripAnsi(r.Combined);
        if (r.Canceled) return new AdbQuery(false, Array.Empty<AdbDevice>(), AdbListError.Canceled, null, raw);
        if (r.StartFailed) return new AdbQuery(false, Array.Empty<AdbDevice>(), AdbListError.StartFailed, r.StdErr, raw);
        if (r.TimedOut) return new AdbQuery(false, Array.Empty<AdbDevice>(), AdbListError.Timeout, null, raw);
        if (r.ExitCode != 0)
            return new AdbQuery(false, Array.Empty<AdbDevice>(), AdbListError.ProcessFailed, FirstError(r.StdErr, r.StdOut), raw);
        if (!Regex.IsMatch(r.StdOut, @"List of devices attached", RegexOptions.IgnoreCase))
            return new AdbQuery(false, Array.Empty<AdbDevice>(), AdbListError.Unexpected, FirstError(r.StdErr, r.StdOut), raw);
        return new AdbQuery(true, ParseDevices(r.StdOut), AdbListError.None, null, raw);
    }

    /// <summary>Асинхронно читает заряд: adb -s serial shell dumpsys battery. Только свой процесс, без shell-склейки.</summary>
    public async Task<BatteryInfo> GetBatteryAsync(string serial, CancellationToken ct = default)
    {
        if (!InputValidator.TryValidateSerial(serial, out _)) return BatteryInfo.Unavailable;
        var r = await ProcessRunner.RunAsync(AdbPath, new[] { "-s", serial, "shell", "dumpsys", "battery" }, null, BatteryTimeout, ct).ConfigureAwait(false);
        if (r.Canceled || r.StartFailed || r.TimedOut || r.ExitCode != 0) return BatteryInfo.Unavailable;
        return BatteryParser.Parse(r.StdOut);
    }

    public static IReadOnlyList<AdbDevice> ParseDevices(string? output)
    {
        var list = new List<AdbDevice>();
        if (string.IsNullOrEmpty(output)) return list;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim('\r', ' ', '\t');
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith('*') || line.StartsWith("adb server", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var serial = parts[0];
            var stateTok = parts[1];
            DeviceState state;
            var attrStart = 2;
            if (stateTok == "no" && parts.Length > 2 && parts[2].StartsWith("permissions", StringComparison.OrdinalIgnoreCase))
            {
                state = DeviceState.NoPermissions;
                attrStart = 3;
            }
            else
            {
                state = stateTok switch
                {
                    "device" => DeviceState.Online,
                    "offline" => DeviceState.Offline,
                    "unauthorized" => DeviceState.Unauthorized,
                    "authorizing" => DeviceState.Authorizing,
                    "recovery" => DeviceState.Recovery,
                    "sideload" => DeviceState.Sideload,
                    "bootloader" => DeviceState.Bootloader,
                    "connecting" => DeviceState.Connecting,
                    _ => DeviceState.Unknown,
                };
            }

            string? model = null, product = null, device = null, transport = null, usb = null;
            for (var i = attrStart; i < parts.Length; i++)
            {
                var kv = parts[i];
                var c = kv.IndexOf(':');
                if (c <= 0) continue;
                var k = kv[..c];
                var v = kv[(c + 1)..];
                switch (k)
                {
                    case "model": model = v; break;
                    case "product": product = v; break;
                    case "device": device = v; break;
                    case "transport_id": transport = v; break;
                    case "usb": usb = v; break;
                }
            }
            var rawState = stateTok == "no" ? "no permissions" : stateTok;
            list.Add(new AdbDevice(serial, state, rawState, model, product, device, transport, usb));
        }
        return list;
    }

    public async Task<OperationResult> PairAsync(string host, string port, string code, CancellationToken ct = default)
    {
        if (!InputValidator.IsValidHost(host)) return new OperationResult(OperationOutcome.InvalidHost);
        if (!InputValidator.IsValidPort(port, out _)) return new OperationResult(OperationOutcome.InvalidPort);
        if (!InputValidator.IsValidPairingCode(code)) return new OperationResult(OperationOutcome.InvalidCode);

        var address = $"{host}:{port}";
        var r = await ProcessRunner.RunAsync(AdbPath, new[] { "pair", address }, code + "\n", PairTimeout, ct).ConfigureAwait(false);
        var text = Sanitize(StripAnsi(r.Combined), code);
        if (r.Canceled) return new OperationResult(OperationOutcome.Canceled);
        if (r.StartFailed) return new OperationResult(OperationOutcome.StartFailed, r.StdErr);
        if (r.TimedOut) return new OperationResult(OperationOutcome.Timeout, Clean(text));
        if (Regex.IsMatch(text, @"Successfully paired", RegexOptions.IgnoreCase))
            return new OperationResult(OperationOutcome.Success);
        return new OperationResult(OperationOutcome.Rejected, Clean(text));
    }

    public async Task<OperationResult> ConnectAsync(string host, string port, CancellationToken ct = default)
    {
        if (!InputValidator.IsValidHost(host)) return new OperationResult(OperationOutcome.InvalidHost);
        if (!InputValidator.IsValidPort(port, out _)) return new OperationResult(OperationOutcome.InvalidPort);

        var address = $"{host}:{port}";
        var r = await ProcessRunner.RunAsync(AdbPath, new[] { "connect", address }, null, ConnectTimeout, ct).ConfigureAwait(false);
        var text = StripAnsi(r.Combined);
        if (r.Canceled) return new OperationResult(OperationOutcome.Canceled);
        if (r.StartFailed) return new OperationResult(OperationOutcome.StartFailed, r.StdErr);
        if (r.TimedOut) return new OperationResult(OperationOutcome.Timeout, Clean(text));

        var ok = r.ExitCode == 0
                 && Regex.IsMatch(text, @"(?i)\b(already\s+)?connected to\b")
                 && !Regex.IsMatch(text, @"(?i)\b(failed|cannot|can't|unable|error|refused|timed out|authenticate)\b");
        return ok
            ? new OperationResult(OperationOutcome.Success, Clean(text))
            : new OperationResult(OperationOutcome.Rejected, Clean(text));
    }

    /// <summary>Отключает только указанный адрес. Никогда не вызывает «adb disconnect» без адреса и не трогает сервер.</summary>
    public async Task<OperationResult> DisconnectAsync(string host, string port, CancellationToken ct = default)
    {
        if (!InputValidator.IsValidHost(host)) return new OperationResult(OperationOutcome.InvalidHost);
        if (!InputValidator.IsValidPort(port, out _)) return new OperationResult(OperationOutcome.InvalidPort);

        var address = $"{host}:{port}";
        var r = await ProcessRunner.RunAsync(AdbPath, new[] { "disconnect", address }, null, DisconnectTimeout, ct).ConfigureAwait(false);
        var text = StripAnsi(r.Combined);
        if (r.Canceled) return new OperationResult(OperationOutcome.Canceled);
        if (r.StartFailed) return new OperationResult(OperationOutcome.StartFailed, r.StdErr);
        if (r.TimedOut) return new OperationResult(OperationOutcome.Timeout, Clean(text));
        if (r.ExitCode == 0 && Regex.IsMatch(text, @"(?i)\bdisconnected\b") && !Regex.IsMatch(text, @"(?i)\berror\b"))
            return new OperationResult(OperationOutcome.Success, Clean(text));
        return new OperationResult(OperationOutcome.Rejected, Clean(text));
    }

    /// <summary>Убирает код из любого текста, который может попасть в интерфейс или диагностику.</summary>
    public static string Sanitize(string text, string secret)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(secret)) return text;
        return text.Replace(secret, "••••••", StringComparison.Ordinal);
    }

    public static string StripAnsi(string text) => Regex.Replace(text, @"\x1B\[[0-9;?]*[ -/]*[@-~]", string.Empty);

    private static string? FirstError(string stderr, string stdout)
    {
        foreach (var source in new[] { stderr, stdout })
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            var line = source.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            if (line is not null) return line;
        }
        return null;
    }

    private static string? Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return null;
        var joined = string.Join("\n", lines);
        return joined.Length > 2000 ? joined[..2000] + "…" : joined;
    }
}
