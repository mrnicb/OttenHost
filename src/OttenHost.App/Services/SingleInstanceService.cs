namespace OttenHost.Services;

/// <summary>
/// Enforces single-instance execution via a named Mutex and wakes the primary window via EventWaitHandle.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\OttenHost_SingleInstance_Mutex";
    private const string WakeEventName = @"Local\OttenHost_SingleInstance_WakeEvent";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _wakeEvent;
    private readonly ManualResetEventSlim _shutdownEvent = new(false);
    private Thread? _listenerThread;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }

    public SingleInstanceService()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        _wakeEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, WakeEventName);
        IsPrimaryInstance = createdNew;
    }

    public void SignalPrimaryInstance()
    {
        try
        {
            _wakeEvent.Set();
        }
        catch
        {
            // Ignore if primary instance exited concurrently
        }
    }

    public void StartListening(Action onSecondInstanceActivated)
    {
        if (!IsPrimaryInstance || _listenerThread is not null)
            return;

        _listenerThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, _shutdownEvent.WaitHandle };
            while (!_disposed)
            {
                try
                {
                    var signaled = WaitHandle.WaitAny(handles);
                    if (signaled == 0)
                        onSecondInstanceActivated();
                    else
                        break;
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "OttenHost.SingleInstanceListener"
        };

        _listenerThread.Start();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _shutdownEvent.Set();
        try { _wakeEvent.Set(); } catch { }
        try { _listenerThread?.Join(500); } catch { }

        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }

        _mutex.Dispose();
        _wakeEvent.Dispose();
        _shutdownEvent.Dispose();
    }
}
