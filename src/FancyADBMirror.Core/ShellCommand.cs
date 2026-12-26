using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

/// <summary>Проверка и нормализация команды Android Shell; команда никогда не является host-shell строкой.</summary>
public static class ShellCommand
{
    public static readonly IReadOnlyList<string> Examples = new[]
    {
        "getprop ro.build.version.release",
        "wm size",
        "df -h /data",
    };

    /// <summary>Однострочная непустая команда без переводов строк; внешние пробелы удаляются, внутренние сохраняются.</summary>
    public static bool TryNormalize(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(raw)) return false;
        foreach (var ch in raw)
        {
            if (ch is '\r' or '\n' or '\0') return false;
            if (char.IsControl(ch) && ch != '\t') return false;
        }
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return false;
        normalized = trimmed;
        return true;
    }

    /// <summary>Эвристика вероятного секрета: не обещает распознавание всех секретов, используется для предупреждения и истории.</summary>
    public static bool LooksSensitive(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        return Regex.IsMatch(command,
            @"(?i)(\bpassword\b|\bpasswd\b|\bpasscode\b|\bpassphrase\b|\btoken\b|\bsecret\b|\bapi[_-]?key\b|\bapikey\b|\bcredentials?\b|\bauthorization\b|\bbearer\b|\bprivate[_-]?key\b|\bkeystore\b|\bsigning\b|\binput\s+text\b|\bwifi\s+password\b|\bpin\b)");
    }
}
