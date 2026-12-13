using System.Runtime.InteropServices;
using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Power;

public sealed record PowerSourceChangedEventArgs(PowerSource Previous, PowerSource Current, bool DuringGameSession);

/// <summary>
/// Tracks AC/battery via GetSystemPowerStatus polling (no extra dependencies, no window needed).
/// Per PLAN.md the app never switches profile mid-game: a change during a game session only sets
/// <see cref="NextLaunchSuggestion"/> so the UI can offer the other profile next time the game starts.
/// </summary>
public sealed partial class PowerSourceMonitor : IDisposable
{
    private readonly Func<PowerSource> _read;
    private readonly ITimer? _timer;
    private readonly Lock _lock = new();
    private PowerSource _current;
    private bool _inGame;
    private bool _disposed;

    /// <param name="pollInterval">Default 5 s. Use <see cref="Timeout.InfiniteTimeSpan"/> to disable polling (call <see cref="Poll"/> yourself).</param>
    /// <param name="reader">Override for tests; defaults to GetSystemPowerStatus.</param>
    public PowerSourceMonitor(TimeSpan? pollInterval = null, Func<PowerSource>? reader = null, TimeProvider? timeProvider = null)
    {
        _read = reader ?? ReadSystemPowerSource;
        _current = _read();
        TimeSpan interval = pollInterval ?? TimeSpan.FromSeconds(5);
        if (interval != Timeout.InfiniteTimeSpan)
            _timer = (timeProvider ?? TimeProvider.System).CreateTimer(_ => Poll(), null, interval, interval);
    }

    public PowerSource Current
    {
        get { lock (_lock) return _current; }
    }

    /// <summary>Power source the UI should suggest for the next launch, set when power changed during a game.</summary>
    public PowerSource? NextLaunchSuggestion { get; private set; }

    public event EventHandler<PowerSourceChangedEventArgs>? PowerSourceChanged;

    /// <summary>Call when a managed game starts. Power changes are then deferred to <see cref="NextLaunchSuggestion"/>.</summary>
    public void BeginGameSession()
    {
        lock (_lock) _inGame = true;
    }

    public void EndGameSession()
    {
        lock (_lock) _inGame = false;
    }

    public void AcknowledgeSuggestion() => NextLaunchSuggestion = null;

    /// <summary>Reads the power state once and raises <see cref="PowerSourceChanged"/> if it changed.</summary>
    public void Poll()
    {
        PowerSourceChangedEventArgs? args = null;
        lock (_lock)
        {
            if (_disposed) return;
            PowerSource now;
            try { now = _read(); }
            catch { return; }
            if (now == _current) return;
            args = new PowerSourceChangedEventArgs(_current, now, _inGame);
            _current = now;
            if (_inGame) NextLaunchSuggestion = now;
            else if (NextLaunchSuggestion is not null && NextLaunchSuggestion != now) NextLaunchSuggestion = null;
        }
        PowerSourceChanged?.Invoke(this, args);
    }

    /// <summary>Unknown status (255) or no system battery counts as AC.</summary>
    public static PowerSource ReadSystemPowerSource()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemPowerStatus(out SystemPowerStatus s)) return PowerSource.AC;
        return FromStatus(s.ACLineStatus, s.BatteryFlag);
    }

    internal static PowerSource FromStatus(byte acLineStatus, byte batteryFlag)
    {
        const byte NoSystemBattery = 128;
        if (acLineStatus == 0 && (batteryFlag & NoSystemBattery) == 0) return PowerSource.Battery;
        return PowerSource.AC;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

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
