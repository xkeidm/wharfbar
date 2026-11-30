using System.Threading;

namespace WharfBeing.Services;

/// <summary>
/// One instance per user session. A second launch signals the running instance to show its window
/// and exits, so double-clicking the shortcut never records a second tracker.
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\WharfBeing.SingleInstance.v1";
    private const string ShowEventName = @"Local\WharfBeing.ShowWindow.v1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _showEvent;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle? showEvent)
    {
        _mutex = mutex;
        _showEvent = showEvent;
    }

    /// <summary>
    /// Returns null when another instance already runs (after asking it to show itself);
    /// otherwise an owned guard whose <paramref name="onShowRequested"/> runs on a background thread.
    /// </summary>
    internal static SingleInstanceGuard? TryAcquire(Action onShowRequested)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using EventWaitHandle handle = EventWaitHandle.OpenExisting(ShowEventName);
                handle.Set();
            }
            catch
            {
                // Older/mid-start instance without the event: nothing to signal.
            }

            mutex.Dispose();
            return null;
        }

        EventWaitHandle showEvent;
        try
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out _);
        }
        catch
        {
            return new SingleInstanceGuard(mutex, null);
        }

        var guard = new SingleInstanceGuard(mutex, showEvent);
        _ = Task.Run(() =>
        {
            while (!guard._disposed)
            {
                try
                {
                    if (showEvent.WaitOne(TimeSpan.FromMilliseconds(500)))
                    {
                        onShowRequested();
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    CrashLog.Write("single-instance", ex);
                }
            }
        });

        return guard;
    }

    private volatile bool _disposed;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _showEvent?.Dispose();
            _mutex.ReleaseMutex();
        }
        catch
        {
            // Already released on abnormal shutdown.
        }

        _mutex.Dispose();
    }
}
