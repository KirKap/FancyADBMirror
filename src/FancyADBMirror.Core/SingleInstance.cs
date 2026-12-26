namespace FancyADBMirror.Core;

/// <summary>Один экземпляр приложения: второй запуск только активирует окно первого и завершается.</summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly CancellationTokenSource _cts = new();
    private readonly bool _owned;
    private Thread? _thread;

    public bool IsFirstInstance => _owned;
    public event Action? Activated;

    public SingleInstanceGuard(string name = @"Local\FancyADBMirror.SingleInstance")
    {
        _mutex = new Mutex(true, name + ".Mutex", out _owned);
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate", out _);
        if (!_owned) return;

        _thread = new Thread(ListenLoop) { IsBackground = true, Name = "FancyADBMirror.SingleInstance" };
        _thread.Start();
    }

    private void ListenLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            bool signaled;
            try { signaled = _activate.WaitOne(500); }
            catch (Exception ex) when (ex is ObjectDisposedException or AbandonedMutexException) { break; }
            if (_cts.IsCancellationRequested) break;
            if (!signaled) continue;
            try { Activated?.Invoke(); } catch { }
        }
    }

    /// <summary>Сообщает уже запущенному экземпляру, что нужно показать окно.</summary>
    public static void SignalExisting(string name = @"Local\FancyADBMirror.SingleInstance")
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(name + ".Activate");
            handle.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_owned)
        {
            try { _activate.Set(); } catch { }
            try { _thread?.Join(1000); } catch { }
            try { _mutex.ReleaseMutex(); } catch (Exception ex) when (ex is ApplicationException or ObjectDisposedException) { }
        }
        _activate.Dispose();
        _mutex.Dispose();
        _cts.Dispose();
    }
}
