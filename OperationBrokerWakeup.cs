using System.Diagnostics;

namespace MultiExplorer;

/// <summary>Queue-scoped notification. Request files remain the durable source of work.</summary>
internal sealed class OperationBrokerWakeup : IDisposable
{
    private readonly EventWaitHandle _ready;
    private readonly EventWaitHandle _wake;
    private readonly RegisteredWaitHandle _registration;
    private bool _disposed;

    internal OperationBrokerWakeup(Action wake)
    {
        ArgumentNullException.ThrowIfNull(wake);
        string name = FileOperationStore.BrokerMutexName;
        _ready = new(false, EventResetMode.ManualReset, name + ".Ready");
        try
        {
            _ready.Reset();
            _wake = new(false, EventResetMode.AutoReset, name + ".Wake");
            _registration = ThreadPool.RegisterWaitForSingleObject(_wake,
                static (state, _) => ((Action)state!).Invoke(), wake, Timeout.Infinite, executeOnlyOnce: false);
            _ready.Set();
        }
        catch
        {
            _registration?.Unregister(null);
            _wake?.Dispose();
            _ready.Dispose();
            throw;
        }
    }

    internal void StopAccepting() => _ready.Reset();
    internal void StartAccepting() => _ready.Set();

    internal static bool TryNotify()
    {
        try
        {
            string name = FileOperationStore.BrokerMutexName;
            using EventWaitHandle ready = EventWaitHandle.OpenExisting(name + ".Ready");
            if (!ready.WaitOne(0)) return false;
            using EventWaitHandle wake = EventWaitHandle.OpenExisting(name + ".Wake");
            return wake.Set();
        }
        catch (Exception error) when (error is WaitHandleCannotBeOpenedException
            or UnauthorizedAccessException or IOException)
        {
            // Starting a broker and its periodic queue scan remain the fallback.
            Debug.WriteLine($"Could not wake an existing operation broker: {error.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ready.Reset();
        _registration.Unregister(null);
        _wake.Dispose();
        _ready.Dispose();
    }
}
