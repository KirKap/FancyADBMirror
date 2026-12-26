using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

public enum ToolKind
{
    Adb,
    Scrcpy,
}

public enum ToolError
{
    None,
    ManualFileMissing,
    ManualNotRunnable,
}

/// <summary>Результат поиска инструмента. ManualInvalid=true — ошибочный ручной путь, его нужно пометить у поля.</summary>
public sealed record ToolInfo(
    ToolKind Kind,
    string ExeName,
    string? Path,
    string? Version,
    string? Source,
    ToolError Error)
{
    public bool NotFound => Path is null;
    public bool Manual => Source == "manual";
    public bool ManualInvalid => Error != ToolError.None;
}

public static class ToolLocator
{
    public const string ManagedFolderName = "FancyADBMirror";
    public const string DefaultAdbUrl = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";
    public const string DefaultScrcpyReleaseApiUrl = "https://api.github.com/repos/Genymobile/scrcpy/releases/latest";

    public static string ExeName(ToolKind kind) => kind == ToolKind.Adb ? "adb.exe" : "scrcpy.exe";

    /// <summary>Стандартная пользовательская папка автоустановки: %LOCALAPPDATA%\FancyADBMirror\tools.</summary>
    public static string GetLocalToolsRoot(string? localToolsRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(localToolsRoot)) return Path.GetFullPath(localToolsRoot);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ManagedFolderName, "tools");
    }

    /// <summary>Папка установленного компонента внутри пользовательской папки инструментов.</summary>
    public static string ManagedToolDirectory(ToolKind kind, string? localToolsRoot = null) =>
        Path.Combine(GetLocalToolsRoot(localToolsRoot), kind == ToolKind.Adb ? "platform-tools" : "scrcpy");

    public static IReadOnlyList<string> AutoCandidates(ToolKind kind, string appDir, string? pathEnv = null, string? localToolsRoot = null)
    {
        var name = ExeName(kind);
        var rel = kind == ToolKind.Adb
            ? new[] { name, @"tools\" + name, @"tools\platform-tools\" + name, @"tools\scrcpy\" + name, @"platform-tools\" + name, @"scrcpy\" + name }
            : new[] { name, @"tools\" + name, @"tools\scrcpy\" + name, @"scrcpy\" + name };
        var list = new List<string>();
        foreach (var r in rel)
        {
            try { list.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(appDir, r))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }

        // Стандартная папка, куда приложение устанавливает инструменты без прав администратора.
        try
        {
            var managedRoot = GetLocalToolsRoot(localToolsRoot);
            var managed = kind == ToolKind.Adb
                ? new[] { System.IO.Path.Combine(managedRoot, "platform-tools", name), System.IO.Path.Combine(managedRoot, name) }
                : new[] { System.IO.Path.Combine(managedRoot, "scrcpy", name) };
            foreach (var candidate in managed) list.Add(System.IO.Path.GetFullPath(candidate));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException) { }

        pathEnv ??= Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var raw in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = raw.Trim('"').Trim();
            if (dir.Length == 0) continue;
            try { list.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, name))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Запускает инструмент с аргументом версии и проверяет, что это действительно adb или scrcpy.</summary>
    public static async Task<string?> GetVersionAsync(ToolKind kind, string path, CancellationToken ct = default)
    {
        var args = kind == ToolKind.Adb ? new[] { "version" } : new[] { "--version" };
        var r = await ProcessRunner.RunAsync(path, args, null, TimeSpan.FromSeconds(6), ct).ConfigureAwait(false);
        if (r.StartFailed || r.TimedOut || r.Canceled || r.ExitCode != 0) return null;
        if (kind == ToolKind.Adb)
        {
            // «Android Debug Bridge version 1.0.41» → «ADB 1.0.41»; случайный exe с кодом 0 не принимается.
            var m = Regex.Match(r.StdOut, @"^[ \t]*Android Debug Bridge version[ \t]+(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            return m.Success ? $"ADB {m.Groups[1].Value}" : null;
        }
        // «scrcpy 5.2 <https://github.com/Genymobile/scrcpy>» → «scrcpy 5.2».
        var sm = Regex.Match(r.StdOut, @"^[ \t]*scrcpy[ \t]+(\d+(?:\.\d+)+)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        return sm.Success ? $"scrcpy {sm.Groups[1].Value}" : null;
    }

    public static async Task<ToolInfo> ResolveAsync(ToolKind kind, string? configuredPath, string appDir, string? localToolsRoot = null, CancellationToken ct = default)
    {
        var name = ExeName(kind);
        configuredPath = configuredPath?.Trim();
        if (!string.IsNullOrEmpty(configuredPath))
        {
            if (!File.Exists(configuredPath))
                return new ToolInfo(kind, name, null, null, "manual", ToolError.ManualFileMissing);
            var manualVersion = await GetVersionAsync(kind, configuredPath, ct).ConfigureAwait(false);
            if (manualVersion is null)
                return new ToolInfo(kind, name, null, null, "manual", ToolError.ManualNotRunnable);
            return new ToolInfo(kind, name, configuredPath, manualVersion, "manual", ToolError.None);
        }

        foreach (var candidate in AutoCandidates(kind, appDir, null, localToolsRoot))
        {
            if (!File.Exists(candidate)) continue;
            var version = await GetVersionAsync(kind, candidate, ct).ConfigureAwait(false);
            if (version is null) continue;
            return new ToolInfo(kind, name, candidate, version, "auto", ToolError.None);
        }
        return new ToolInfo(kind, name, null, null, null, ToolError.None);
    }
}
