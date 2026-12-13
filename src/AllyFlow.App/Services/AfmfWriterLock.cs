namespace AllyFlow.App.Services;

/// <summary>
/// Named mutex <c>Local\AllyFlow.AfmfWriter</c>, held for the whole time a session is applied. allyflow-diag takes the
/// same mutex for its toggle test, so the two never change AFMF at the same time.
/// A Win32 mutex belongs to the thread that acquired it, so a dedicated background thread owns it; callers may
/// acquire and release from any thread. If the app crashes the mutex is abandoned and the next owner gets it.
/// </summary>
public sealed class AfmfWriterLock : IDisposable
{
    public const string MutexName = @"Local\AllyFlow.AfmfWriter";

    private readonly object _gate = new();
    private Thread? _owner;
    private ManualResetEventSlim? _release;

    public bool IsHeld
    {
        get { lock (_gate) return _owner is not null; }
    }

    /// <summary>True if this process holds the mutex after the call. Does not wait if another process holds it.</summary>
    public bool TryAcquire()
    {
        lock (_gate)
        {
            if (_owner is not null) return true;

            var acquired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                Mutex? mutex = null;
                bool owned = false;
                try
                {
                    mutex = new Mutex(false, MutexName);
                    try { owned = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { owned = true; } // previous owner died: we own it now
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
                {
                    owned = false;
                }

                acquired.TrySetResult(owned);
                if (owned)
                {
                    release.Wait();
                    try { mutex!.ReleaseMutex(); } catch (ApplicationException) { }
                }
                mutex?.Dispose();
            })
            {
                IsBackground = true,
                Name = "AllyFlow.AfmfWriterLock",
            };
            thread.Start();

            if (!acquired.Task.Wait(TimeSpan.FromSeconds(5)) || !acquired.Task.Result)
            {
                release.Set(); // if the thread acquires late, it releases at once (not disposed: the thread may still wait on it)
                return false;
            }
            _owner = thread;
            _release = release;
            return true;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            if (_owner is null) return;
            _release!.Set();
            _owner.Join(TimeSpan.FromSeconds(2));
            _owner = null;
            _release = null;
        }
    }

    public void Dispose() => Release();
}
