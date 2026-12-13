namespace AllyFlow.Core.Sessions;

/// <summary>
/// Polls the game process of <see cref="SessionManager.ActiveSession"/> on a thread-pool timer (default every 2 s) and
/// raises <see cref="GameExited"/> once per session when <see cref="SessionManager.IsSessionGameRunning"/> says the game
/// is gone. Uses the same identity check as crash recovery (PID, start time, image name, boot time). Independent of
/// the UI thread, so it also works while the window is minimized. The handler runs on a thread-pool thread and should
/// call <see cref="SessionManager.EndSession"/> (directly or via the UI thread).
/// </summary>
public sealed class SessionExitWatcher : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(2);

    private readonly SessionManager _manager;
    private readonly Timer? _timer;
    private readonly Lock _lock = new();
    private (int Pid, string GameKey, DateTimeOffset Started)? _reported;
    private int _polling;
    private bool _disposed;

    /// <param name="interval">Poll period; <see cref="DefaultInterval"/> if null.</param>
    /// <param name="startTimer">False for tests: call <see cref="Poll"/> manually.</param>
    public SessionExitWatcher(SessionManager manager, TimeSpan? interval = null, bool startTimer = true)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        if (startTimer)
        {
            TimeSpan period = interval ?? DefaultInterval;
            _timer = new Timer(_ => Poll(), null, period, period);
        }
    }

    /// <summary>The journal of the session whose game exited.</summary>
    public event EventHandler<SessionJournal>? GameExited;

    /// <summary>Checks once. Returns true if <see cref="GameExited"/> was raised by this call.</summary>
    public bool Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1) return false; // previous tick still running
        try
        {
            SessionJournal? j = _manager.ActiveSession;
            lock (_lock)
            {
                if (_disposed) return false;
                if (j is null)
                {
                    _reported = null;
                    return false;
                }
                var key = (j.ProcessId, j.GameKey, j.StartedAt ?? j.Timestamp);
                if (_reported == key) return false; // already reported; EndSession failed or is pending
                if (_manager.IsSessionGameRunning(j)) return false;
                _reported = key;
            }
            GameExited?.Invoke(this, j);
            return true;
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _timer?.Dispose();
    }
}
