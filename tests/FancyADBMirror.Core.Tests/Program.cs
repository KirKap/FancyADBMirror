using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace FancyADBMirror.Core.Tests;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? string.Empty);
        if (name.Equals("wrongtool", StringComparison.OrdinalIgnoreCase))
        {
            // Посторонняя программа, которая завершается с кодом 0, но не является adb/scrcpy.
            Console.WriteLine("Microsoft Windows [Version 10.0.26100]");
            return 0;
        }
        if (name.Equals("adb", StringComparison.OrdinalIgnoreCase) || name.Equals("scrcpy", StringComparison.OrdinalIgnoreCase))
            return await FakeTool.RunAsync(name.ToLowerInvariant(), args);
        return await TestsRunner.RunAsync();
    }
}

internal static class Check
{
    public static int Passed;
    public static readonly List<string> Failures = new();

    public static void True(bool condition, string name)
    {
        if (condition) { Passed++; return; }
        Failures.Add(name);
        Console.WriteLine("  FAIL: " + name);
    }

    public static void False(bool condition, string name) => True(!condition, name);

    public static void Equal<T>(T expected, T actual, string name)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual)) { Passed++; return; }
        Failures.Add($"{name}: expected «{expected}», got «{actual}»");
        Console.WriteLine($"  FAIL: {name}: expected «{expected}», got «{actual}»");
    }

    public static void Contains(string needle, string? haystack, string name)
    {
        if (haystack is not null && haystack.Contains(needle, StringComparison.Ordinal)) { Passed++; return; }
        Failures.Add($"{name}: «{needle}» not found in «{haystack}»");
        Console.WriteLine($"  FAIL: {name}: «{needle}» not found in «{haystack}»");
    }

    public static void NotContains(string needle, string? haystack, string name)
    {
        if (haystack is null || !haystack.Contains(needle, StringComparison.Ordinal)) { Passed++; return; }
        Failures.Add($"{name}: «{needle}» unexpectedly found");
        Console.WriteLine($"  FAIL: {name}: «{needle}» unexpectedly found");
    }
}

/// <summary>Временная установка переменных среды с восстановлением.</summary>
internal sealed class EnvScope : IDisposable
{
    private readonly List<(string Name, string? Old)> _saved = new();

    public EnvScope Set(string name, string? value)
    {
        _saved.Add((name, Environment.GetEnvironmentVariable(name)));
        Environment.SetEnvironmentVariable(name, value);
        return this;
    }

    public void Dispose()
    {
        foreach (var (name, old) in _saved) Environment.SetEnvironmentVariable(name, old);
    }
}

internal static class FakeEnv
{
    public static string FakeBinDir { get; private set; } = string.Empty;
    public static string AdbPath => Path.Combine(FakeBinDir, "adb.exe");
    public static string ScrcpyPath => Path.Combine(FakeBinDir, "scrcpy.exe");
    public static string WorkDir { get; private set; } = string.Empty;

    public static void Setup()
    {
        WorkDir = Path.Combine(Path.GetTempPath(), "fancyadbmirror-tests-" + Guid.NewGuid().ToString("N"));
        FakeBinDir = Path.Combine(WorkDir, "fakebin");
        Directory.CreateDirectory(FakeBinDir);
        var baseDir = AppContext.BaseDirectory;
        foreach (var file in Directory.GetFiles(baseDir))
        {
            var ext = Path.GetExtension(file);
            if (ext is ".dll" or ".json") File.Copy(file, Path.Combine(FakeBinDir, Path.GetFileName(file)), true);
        }
        var currentExe = Environment.ProcessPath!;
        File.Copy(currentExe, AdbPath, true);
        File.Copy(currentExe, ScrcpyPath, true);
    }

    public static EnvScope Scope() => new EnvScope()
        .Set("FANCYADBMIRROR_FAKE_SCENARIO", null)
        .Set("FANCYADBMIRROR_FAKE_STATE", null)
        .Set("FANCYADBMIRROR_FAKE_STDIN_OUT", null)
        .Set("FANCYADBMIRROR_FAKE_ARGS_OUT", null)
        .Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", null)
        .Set("FANCYADBMIRROR_FAKE_BATTERY", null)
        .Set("FANCYADBMIRROR_FAKE_SHELL", null)
        .Set("FANCYADBMIRROR_FAKE_SHELL_DELAY_MS", null)
        .Set("FANCYADBMIRROR_FAKE_SHELL_LINES", null)
        .Set("FANCYADBMIRROR_FAKE_SHELL_BYTES", null);

    public static string ReadArgsFile(string path)
    {
        var text = File.ReadAllText(path);
        return text;
    }

    public static List<JsonElement> ReadArgs(string path) =>
        File.ReadAllLines(path).Where(l => l.Trim().Length > 0).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
}
