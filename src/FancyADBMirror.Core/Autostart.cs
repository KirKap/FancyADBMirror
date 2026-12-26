namespace FancyADBMirror.Core;

/// <summary>Хранилище пользовательских строк автозапуска (в приложении — HKCU\...\Run, в тестах — подставное).</summary>
public interface IAutostartStore
{
    string? GetValue(string name);
    void SetValue(string name, string value);
    void DeleteValue(string name);
}

public sealed record AutostartState(bool Registered, bool UpToDate, string? Value);

/// <summary>
/// Автозапуск текущего пользователя через одно собственное значение FancyADBMirror.
/// Чужие значения не читаются и не изменяются; отсутствие значения — нормальное выключенное состояние.
/// </summary>
public sealed class AutostartService
{
    public const string ValueName = "FancyADBMirror";
    public const string StartupArgument = "--autostart";

    private readonly IAutostartStore _store;

    public string ExecutablePath { get; }
    public string ExpectedCommand { get; }

    public AutostartService(IAutostartStore store, string executablePath)
    {
        _store = store;
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("Executable path is required.", nameof(executablePath));
        ExecutablePath = Path.GetFullPath(executablePath);
        ExpectedCommand = BuildCommand(ExecutablePath);
    }

    public static string BuildCommand(string executablePath) => $"\"{Path.GetFullPath(executablePath)}\" {StartupArgument}";

    public static bool IsAutostartRequest(IEnumerable<string>? args) =>
        args is not null && args.Any(a => string.Equals(a, StartupArgument, StringComparison.OrdinalIgnoreCase));

    public AutostartState Read()
    {
        var raw = _store.GetValue(ValueName);
        if (raw is null) return new AutostartState(false, false, null);
        var upToDate = string.Equals(raw.Trim(), ExpectedCommand, StringComparison.OrdinalIgnoreCase);
        return new AutostartState(true, upToDate, raw);
    }

    /// <summary>
    /// При следующем запуске обновляет устаревший путь, если автозапуск включён.
    /// Удалённое вручную значение не восстанавливается.
    /// </summary>
    public void ApplyOnStartup()
    {
        var state = Read();
        if (state.Registered && !state.UpToDate)
            _store.SetValue(ValueName, ExpectedCommand);
    }

    /// <summary>Включает (записывает актуальный путь) или выключает (удаляет только своё значение). Идемпотентно.</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled) _store.SetValue(ValueName, ExpectedCommand);
        else _store.DeleteValue(ValueName);
    }
}
