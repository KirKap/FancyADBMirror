using System.Diagnostics;
using System.Text;

namespace FancyADBMirror.Core;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut, bool Canceled, bool StartFailed = false)
{
    public string Combined => string.Join("\n", new[] { StdOut, StdErr }
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .Select(s => s.Trim()));
}

/// <summary>Запуск внешних процессов без shell: только ArgumentList, только свой процесс.</summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? standardInput,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = standardInput is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var dir = Path.GetDirectoryName(fileName);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new ProcessResult(-1, string.Empty, ex.Message, false, false, StartFailed: true);
        }

        var outTask = process.StandardOutput.ReadToEndAsync();
        var errTask = process.StandardError.ReadToEndAsync();
        Task? inputTask = null;
        if (standardInput is not null)
        {
            inputTask = Task.Run(async () =>
            {
                try
                {
                    await process.StandardInput.WriteAsync(standardInput).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync().ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // процесс уже завершился и закрыл stdin — это не ошибка запуска
                }
            });
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var timedOut = false;
        var canceled = false;
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = ct.IsCancellationRequested;
            timedOut = !canceled;
            try { process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }

        if (inputTask is not null)
        {
            try { await inputTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }

        var stdout = await ReadSafeAsync(outTask).ConfigureAwait(false);
        var stderr = await ReadSafeAsync(errTask).ConfigureAwait(false);
        var exitCode = -1;
        try { if (process.HasExited) exitCode = process.ExitCode; } catch { }
        return new ProcessResult(exitCode, stdout, stderr, timedOut, canceled);
    }

    private static async Task<string> ReadSafeAsync(Task<string> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch { return string.Empty; }
    }
}
