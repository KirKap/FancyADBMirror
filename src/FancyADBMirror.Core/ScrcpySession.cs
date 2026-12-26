using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace FancyADBMirror.Core;

public enum SessionState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Failed,
}

public enum SessionEnd
{
    None,
    StopRequested,
    WindowClosed,
    StartFailed,
    Unauthorized,
    DeviceNotFound,
    Offline,
    NetworkFailed,
    PortInUse,
    ScrcpyError,
    ExitCode,
    StopTimeout,
}

/// <summary>Состояние сеанса без текстов интерфейса: причину окончания UI переводит сам.</summary>
public sealed record SessionStatus(SessionState State, SessionEnd Reason, int? ExitCode = null, string? Raw = null)
{
    public bool Unexpected => Reason is not (SessionEnd.None or SessionEnd.StopRequested or SessionEnd.WindowClosed);
}

public static class ScrcpyErrorMapper
{
    public static (SessionEnd Kind, string? Raw) Map(int exitCode, IReadOnlyList<string> errorLines, IReadOnlyList<string> outputLines)
    {
        var all = string.Join("\n", errorLines.Concat(outputLines));
        if (Regex.IsMatch(all, @"unauthorized", RegexOptions.IgnoreCase))
            return (SessionEnd.Unauthorized, null);
        if (Regex.IsMatch(all, @"Could not find any ADB device|no devices|device .*not found|not found", RegexOptions.IgnoreCase))
            return (SessionEnd.DeviceNotFound, null);
        if (Regex.IsMatch(all, @"\boffline\b", RegexOptions.IgnoreCase))
            return (SessionEnd.Offline, null);
        if (Regex.IsMatch(all, @"Connection refused|failed to connect|cannot connect|Unable to connect|No route to host|timed out", RegexOptions.IgnoreCase))
            return (SessionEnd.NetworkFailed, null);
        if (Regex.IsMatch(all, @"Address already in use|port .*already", RegexOptions.IgnoreCase))
            return (SessionEnd.PortInUse, null);

        var err = errorLines.LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase));
        if (err is not null)
        {
            var i = err.IndexOf("ERROR:", StringComparison.OrdinalIgnoreCase);
            var text = err[(i + 6)..].Trim();
            if (text.Length > 0) return (SessionEnd.ScrcpyError, text.Length > 160 ? "…" + text[^160..] : text);
        }
        var tail = errorLines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        return tail is not null
            ? (SessionEnd.ExitCode, tail.Length > 160 ? "…" + tail[^160..] : tail)
            : (SessionEnd.ExitCode, null);
    }
}

/// <summary>
/// Один сеанс scrcpy: запускает только свой процесс, останавливает только его дерево и никогда не трогает чужие процессы.
/// </summary>
public sealed class ScrcpySession : IDisposable
{
    private sealed class Run
    {
        public required Process Process;
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<string> ErrorLines = new();
        public readonly List<string> OutputLines = new();
        public readonly StringBuilder ErrorText = new();
        public readonly StringBuilder OutputText = new();
        public bool StopRequested;
        public bool Finalizing;
        public bool Finalized;
    }

    private readonly object _gate = new();
    private readonly object _raiseGate = new();
    private readonly object _detailGate = new();
    private Run? _run;
    private SessionStatus _status = new(SessionState.Stopped, SessionEnd.None);
    private int _statusSeq;
    private string? _lastErrorDetail;

    /// <summary>Сколько ждать, прежде чем считать, что окно scrcpy открылось успешно.</summary>
    public TimeSpan StartupGrace { get; set; } = TimeSpan.FromMilliseconds(900);

    public SessionStatus Status
    {
        get { lock (_gate) return _status; }
    }

    public int? ProcessId
    {
        get { lock (_gate) return _run?.Process.Id; }
    }

    public bool IsActive
    {
        get { lock (_gate) return _run is not null; }
    }

    public string? LastErrorDetail
    {
        get { lock (_detailGate) return _lastErrorDetail; }
        private set { lock (_detailGate) _lastErrorDetail = value; }
    }

    public event Action<SessionStatus>? StatusChanged;
    public event Action<string>? OutputLine;

    public async Task<bool> StartAsync(string scrcpyPath, ScrcpyOptions options, string? adbPath = null)
    {
        if (!InputValidator.TryValidateSerial(options.Serial, out var serialError))
            throw new ArgumentException(serialError, nameof(options));

        var psi = new ProcessStartInfo
        {
            FileName = scrcpyPath,
            WorkingDirectory = Path.GetDirectoryName(scrcpyPath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in ScrcpyArguments.Build(options)) psi.ArgumentList.Add(a);
        if (!string.IsNullOrWhiteSpace(adbPath)) psi.Environment["ADB"] = adbPath;

        Run? run = null;
        Exception? startError = null;
        lock (_gate)
        {
            if (_run is not null) throw new InvalidOperationException("Session is already running.");
            LastErrorDetail = null;
            try
            {
                var proc = Process.Start(psi);
                if (proc is null) startError = new InvalidOperationException("Process was not created.");
                else
                {
                    run = new Run { Process = proc };
                    _run = run;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                startError = ex;
            }
        }

        if (run is null)
        {
            LastErrorDetail = startError?.Message;
            SetFinalStatus(run: null, new SessionStatus(SessionState.Failed, SessionEnd.StartFailed, Raw: startError?.Message));
            return false;
        }

        SetRunStatus(run, new SessionStatus(SessionState.Starting, SessionEnd.None));

        var procRef = run.Process;
        var readers = new List<Task>
        {
            Task.Run(() => PumpAsync(run, procRef.StandardOutput, isError: false)),
            Task.Run(() => PumpAsync(run, procRef.StandardError, isError: true)),
        };
        _ = Task.Run(() => MonitorAsync(run, readers));

        var exitTask = procRef.WaitForExitAsync();
        var grace = StartupGrace > TimeSpan.Zero ? Task.Delay(StartupGrace) : Task.CompletedTask;
        var first = await Task.WhenAny(exitTask, grace).ConfigureAwait(false);
        if (first == exitTask)
        {
            await run.Finished.Task.ConfigureAwait(false);
            return false;
        }

        if (!SetRunStatus(run, new SessionStatus(SessionState.Running, SessionEnd.None)))
        {
            await run.Finished.Task.ConfigureAwait(false);
            return false;
        }
        return true;
    }

    /// <summary>Останавливает только процесс, запущенный этим экземпляром. Повторный вызов безопасен.</summary>
    public async Task StopAsync()
    {
        Run? run;
        lock (_gate)
        {
            run = _run;
            if (run is null) return;
            run.StopRequested = true;
        }

        if (!SetRunStatus(run, new SessionStatus(SessionState.Stopping, SessionEnd.StopRequested)))
        {
            await run.Finished.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            if (!run.Process.HasExited) run.Process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // процесс уже завершился сам
        }

        try
        {
            await run.Finished.Task.WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            SetFinalStatus(run, new SessionStatus(SessionState.Failed, SessionEnd.StopTimeout));
        }
    }

    private async Task PumpAsync(Run run, StreamReader reader, bool isError)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                lock (_gate)
                {
                    if (isError)
                    {
                        run.ErrorLines.Add(line);
                        if (run.ErrorText.Length < 16000) run.ErrorText.AppendLine(line);
                    }
                    else
                    {
                        run.OutputLines.Add(line);
                        if (run.OutputText.Length < 4000) run.OutputText.AppendLine(line);
                    }
                }
                try { OutputLine?.Invoke(line); } catch { }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task MonitorAsync(Run run, List<Task> readers)
    {
        try { await run.Process.WaitForExitAsync().ConfigureAwait(false); } catch { }
        try { await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }

        var exitCode = -1;
        try { exitCode = run.Process.ExitCode; } catch { }

        bool wasStopped;
        lock (_gate)
        {
            run.Finalizing = true;
            wasStopped = run.StopRequested;
        }

        SessionStatus final;
        if (wasStopped)
        {
            final = new SessionStatus(SessionState.Stopped, SessionEnd.StopRequested, exitCode);
        }
        else if (exitCode == 0)
        {
            final = new SessionStatus(SessionState.Stopped, SessionEnd.WindowClosed, 0);
        }
        else
        {
            string[] errors, outputs;
            string outputText, errorText;
            lock (_gate)
            {
                errors = run.ErrorLines.ToArray();
                outputs = run.OutputLines.ToArray();
                outputText = run.OutputText.ToString().Trim();
                errorText = run.ErrorText.ToString().Trim();
            }
            var (kind, raw) = ScrcpyErrorMapper.Map(exitCode, errors, outputs);
            var parts = new List<string>();
            if (errorText.Length > 0) parts.Add(errorText);
            if (outputText.Length > 0) parts.Add(outputText);
            parts.Add($"exit code: {exitCode}");
            var detail = string.Join("\n\n", parts);
            LastErrorDetail = detail.Length > 6000 ? detail[..6000] + "\n…" : detail;
            final = new SessionStatus(SessionState.Failed, kind, exitCode, raw);
        }

        SetFinalStatus(run, final);
        run.Finished.TrySetResult();
    }

    private bool SetRunStatus(Run run, SessionStatus status)
    {
        int seq;
        lock (_gate)
        {
            if (run.Finalized || run.Finalizing || !ReferenceEquals(_run, run)) return false;
            _status = status;
            seq = ++_statusSeq;
        }
        Raise(status, seq);
        return true;
    }

    private void SetFinalStatus(Run? run, SessionStatus status)
    {
        int seq;
        lock (_gate)
        {
            var current = _run;
            if (current is not null)
            {
                current.Finalizing = true;
                current.Finalized = true;
                if (ReferenceEquals(_run, current)) _run = null;
            }
            _status = status;
            seq = ++_statusSeq;
        }
        Raise(status, seq);
    }

    private void Raise(SessionStatus status, int seq)
    {
        lock (_raiseGate)
        {
            if (seq != Volatile.Read(ref _statusSeq)) return;
            try { StatusChanged?.Invoke(status); } catch { }
        }
    }

    /// <summary>Аварийная остановка только своего процесса при закрытии приложения.</summary>
    public void Dispose()
    {
        Run? run;
        lock (_gate)
        {
            run = _run;
            if (run is not null) run.StopRequested = true;
        }
        if (run is null) return;
        try
        {
            if (!run.Process.HasExited) run.Process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }
}
