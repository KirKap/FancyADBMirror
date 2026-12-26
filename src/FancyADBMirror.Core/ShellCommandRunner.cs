using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

public enum ShellOutcome
{
    Completed,
    Canceled,
    StartFailed,
    TransportError,
}

/// <summary>Результат вызова: код завершения только реальный; при отмене/ошибке транспорта/старта код не выдумывается.</summary>
public sealed record ShellCommandResult(ShellOutcome Outcome, int? ExitCode, TimeSpan Duration, string? ErrorDetail = null);

public sealed record ShellOutputChunk(bool IsError, string Text);

/// <summary>
/// Один вызов Android Shell строго через «adb -s &lt;serial&gt; shell &lt;command&gt;» без host-shell.
/// Процесс запускается напрямую через ArgumentList, потоковый вывод идёт по мере поступления,
/// отмена завершает только собственный процесс ADB (не scrcpy и не adb server).
/// </summary>
public static class ShellCommandRunner
{
    private static readonly Regex TransportPattern = new(
        @"^(?:adb:\s*(?:device\b.*\b(?:not found|offline|unauthorized)\b|error:|cannot\b|protocol fault|no devices|closed\b)|error:\s*(?:device\b|no devices|closed\b|cannot\b|protocol fault)|cannot connect to daemon)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<string> BuildArguments(string serial, string command)
    {
        if (!InputValidator.TryValidateSerial(serial, out _))
            throw new ArgumentException("Invalid ADB serial", nameof(serial));
        if (!ShellCommand.TryNormalize(command, out var normalized))
            throw new ArgumentException("Command must be a non-empty single line", nameof(command));
        return new[] { "-s", serial, "shell", normalized };
    }

    public static bool LooksLikeTransportError(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return false;
        foreach (var raw in stderr.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (TransportPattern.IsMatch(line)) return true;
        }
        return false;
    }

    public static async Task<ShellCommandResult> RunAsync(
        string adbPath,
        string serial,
        string command,
        Action<ShellOutputChunk>? onOutput = null,
        CancellationToken ct = default)
    {
        IReadOnlyList<string> args;
        try
        {
            args = BuildArguments(serial, command);
        }
        catch (ArgumentException ex)
        {
            return new ShellCommandResult(ShellOutcome.StartFailed, null, TimeSpan.Zero, ex.Message);
        }

        if (ct.IsCancellationRequested)
            return new ShellCommandResult(ShellOutcome.Canceled, null, TimeSpan.Zero);

        var psi = new ProcessStartInfo
        {
            FileName = adbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var dir = Path.GetDirectoryName(adbPath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        var sw = Stopwatch.StartNew();
        try
        {
            if (!process.Start())
                return new ShellCommandResult(ShellOutcome.StartFailed, null, TimeSpan.Zero, "ADB did not start");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return new ShellCommandResult(ShellOutcome.StartFailed, null, TimeSpan.Zero, ex.Message);
        }

        var stderrHead = new StringBuilder();
        var stderrGate = new object();
        using var registration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { }
        });

        Task PumpAsync(StreamReader reader, bool isError)
        {
            return Task.Run(async () =>
            {
                var buf = new char[4096];
                try
                {
                    while (true)
                    {
                        var n = await reader.ReadAsync(buf.AsMemory(0, buf.Length), CancellationToken.None).ConfigureAwait(false);
                        if (n <= 0) break;
                        var text = new string(buf, 0, n);
                        if (isError)
                        {
                            lock (stderrGate)
                            {
                                if (stderrHead.Length < 8192)
                                    stderrHead.Append(text, 0, Math.Min(text.Length, 8192 - stderrHead.Length));
                            }
                        }
                        try { onOutput?.Invoke(new ShellOutputChunk(isError, text)); }
                        catch { }
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
            });
        }

        var outTask = PumpAsync(process.StandardOutput, false);
        var errTask = PumpAsync(process.StandardError, true);

        var canceled = false;
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }

        try { await Task.WhenAll(outTask, errTask).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        sw.Stop();

        if (canceled || ct.IsCancellationRequested)
            return new ShellCommandResult(ShellOutcome.Canceled, null, sw.Elapsed);

        var exitCode = -1;
        try { if (process.HasExited) exitCode = process.ExitCode; } catch { }

        string stderrText;
        lock (stderrGate) stderrText = stderrHead.ToString();
        if (exitCode != 0 && LooksLikeTransportError(stderrText))
        {
            var detail = FirstLine(stderrText);
            return new ShellCommandResult(ShellOutcome.TransportError, null, sw.Elapsed, detail);
        }

        return new ShellCommandResult(ShellOutcome.Completed, exitCode, sw.Elapsed);
    }

    private static string? FirstLine(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            return line.Length > 220 ? line[..220] : line;
        }
        return null;
    }
}
