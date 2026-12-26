using System.Globalization;
using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

/// <summary>Строгая проверка адресов, портов, кода сопряжения и серийных номеров до передачи в процессы.</summary>
public static partial class InputValidator
{
    public const string HostError = "Проверьте IP-адрес";
    public const string PortError = "Введите порт от 1 до 65535";
    public const string CodeError = "Введите 6 цифр";

    [GeneratedRegex(@"\A[0-9]{6}\z")]
    private static partial Regex CodeRegex();

    [GeneratedRegex(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z")]
    private static partial Regex HostLabelRegex();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._:\-]{0,127}\z")]
    private static partial Regex SerialRegex();

    public static bool IsValidHost(string? input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 253) return false;
        if (input[0] == '-' || input[^1] == '-') return false;
        var labels = input.Split('.');
        var numeric = labels.All(l => l.Length > 0 && l.All(char.IsAsciiDigit));
        if (numeric)
        {
            if (labels.Length != 4) return false;
            foreach (var l in labels)
            {
                if (l.Length > 3) return false;
                if (l.Length > 1 && l[0] == '0') return false;
                if (!byte.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return false;
            }
            return true;
        }
        // «192.168.1» и подобный мусор из цифр и точек не считаем именем хоста
        if (input.All(c => char.IsAsciiDigit(c) || c == '.')) return false;
        return labels.All(l => l.Length is > 0 and <= 63 && HostLabelRegex().IsMatch(l));
    }

    public static bool IsValidPort(string? input, out int port)
    {
        port = 0;
        if (string.IsNullOrEmpty(input) || input.Length > 5 || !input.All(char.IsAsciiDigit)) return false;
        if (input.Length > 1 && input[0] == '0') return false;
        return int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
    }

    public static bool IsValidPairingCode(string? code) => code is not null && CodeRegex().IsMatch(code);

    /// <summary>Делит вставленный текст вида «адрес:порт» на части; порт может быть невалидным — его проверит форма.</summary>
    public static bool TrySplitHostPort(string? text, out string host, out string port)
    {
        host = string.Empty;
        port = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        var idx = t.IndexOf(':');
        if (idx <= 0 || idx != t.LastIndexOf(':')) return false;
        var h = t[..idx].Trim();
        var p = t[(idx + 1)..].Trim();
        if (!IsValidHost(h)) return false;
        if (p.Length == 0 || p.Length > 5 || !p.All(char.IsAsciiDigit)) return false;
        host = h;
        port = p;
        return true;
    }

    public static bool TryValidateSerial(string? serial, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrEmpty(serial) || !SerialRegex().IsMatch(serial))
        {
            error = "Недопустимый идентификатор устройства.";
            return false;
        }
        return true;
    }
}
