using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FancyADBMirror.Core;

public sealed class AppSettings
{
    public static readonly int[] AllowedSizes = { 720, 1080, 1440, 0 };
    public static readonly int[] AllowedFps = { 30, 60, 0 };
    public static readonly int[] AllowedBitRates = { 2, 4, 8, 16 };
    public static readonly string[] AllowedLanguages = { "ru", "en" };
    public static readonly string[] AllowedThemes = { "system", "light", "dark" };
    public static readonly string[] AllowedCloseActions = { "exit", "tray" };

    public string? AdbPath { get; set; }
    public string? ScrcpyPath { get; set; }
    public string? LastSerial { get; set; }
    /// <summary>Явный выбор языка: "ru" или "en". null — определить по языку Windows при запуске.</summary>
    public string? Language { get; set; }
    /// <summary>Тема: "system" (по умолчанию), "light" или "dark". В системном режиме следует теме Windows; высокая контрастность приоритетна.</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Действие крестика: "exit" — полностью выйти (по умолчанию), "tray" — скрыть в трей, сохраняя трансляцию и подключение.</summary>
    public string CloseAction { get; set; } = "exit";
    public int MaxSize { get; set; } = 1080;
    public int MaxFps { get; set; } = 60;
    public int BitRateMbps { get; set; } = 8;
    public bool ControlEnabled { get; set; } = true;
    /// <summary>Передавать звук телефона при показе экрана (scrcpy без --no-audio). По умолчанию выключен; поддерживается Android 11+.</summary>
    public bool AudioEnabled { get; set; }
    /// <summary>Геометрия окна терминала (DIP), отдельно от настроек scrcpy; null — поведение по умолчанию.</summary>
    public WindowPlacementSettings? TerminalPlacement { get; set; }
    /// <summary>Геометрия окна scrcpy (физические пиксели рабочего стола); null — без --window-*.</summary>
    public WindowPlacementSettings? ScrcpyPlacement { get; set; }

    public void Normalize()
    {
        if (!AllowedSizes.Contains(MaxSize)) MaxSize = 1080;
        if (!AllowedFps.Contains(MaxFps)) MaxFps = 60;
        if (!AllowedBitRates.Contains(BitRateMbps)) BitRateMbps = 8;
        AdbPath = Blank(AdbPath);
        ScrcpyPath = Blank(ScrcpyPath);
        LastSerial = Blank(LastSerial);
        Language = Blank(Language) is { } lang && AllowedLanguages.Contains(lang) ? lang : null;
        var theme = Blank(Theme)?.ToLowerInvariant();
        Theme = theme is not null && AllowedThemes.Contains(theme) ? theme : "system";
        var closeAction = Blank(CloseAction)?.ToLowerInvariant();
        CloseAction = closeAction is not null && AllowedCloseActions.Contains(closeAction) ? closeAction : "exit";
        TerminalPlacement = WindowGeometry.Sanitize(TerminalPlacement, 480, 320);
        ScrcpyPlacement = WindowGeometry.Sanitize(ScrcpyPlacement, 160, 160);
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    public bool SameVideoSettings(AppSettings other) =>
        MaxSize == other.MaxSize && MaxFps == other.MaxFps && BitRateMbps == other.BitRateMbps && ControlEnabled == other.ControlEnabled && AudioEnabled == other.AudioEnabled;

    public ScrcpyOptions ToScrcpyOptions(AdbDevice device) =>
        new(device.Serial, MaxSize, MaxFps, BitRateMbps, !ControlEnabled, $"FancyADBMirror — {device.DisplayName}", AudioEnabled);

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string PortablePath { get; }
    public string FallbackPath { get; }
    public string? LastSavePath { get; private set; }

    public SettingsStore(string portablePath, string fallbackPath)
    {
        PortablePath = portablePath;
        FallbackPath = fallbackPath;
    }

    public static SettingsStore ForApp(string appDir) => new(
        Path.Combine(appDir, "data", "settings.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FancyADBMirror", "settings.json"));

    public AppSettings Load()
    {
        foreach (var path in new[] { PortablePath, FallbackPath })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8));
                if (settings is null) continue;
                settings.Normalize();
                return settings;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                // повреждённый файл не должен мешать запуску
            }
        }
        return new AppSettings();
    }

    /// <summary>Пишет рядом с exe, при отсутствии прав — в %LOCALAPPDATA%\FancyADBMirror. Возвращает фактический путь.</summary>
    public string Save(AppSettings settings)
    {
        settings.Normalize();
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        try
        {
            WriteAtomic(PortablePath, json);
            LastSavePath = PortablePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteAtomic(FallbackPath, json);
            LastSavePath = FallbackPath;
        }
        return LastSavePath;
    }

    private static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
