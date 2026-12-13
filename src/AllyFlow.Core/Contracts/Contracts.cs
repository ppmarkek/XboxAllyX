// SHARED CONTRACTS. Owned by the coordinator. Workers may read but not change these types
// without asking the coordinator first. Implementations live elsewhere.
namespace AllyFlow.Core.Contracts;

/// <summary>What the app believes about AFMF on the target GPU (PLAN.md, stage 1).</summary>
public enum FrameGenState
{
    /// <summary>ADLX missing, no AMD GPU, or driver does not expose AFMF.</summary>
    Unavailable,
    Off,
    /// <summary>Setting is on, but there is no reliable telemetry that frames are generated.</summary>
    OnUnconfirmed,
    /// <summary>Confirmed by telemetry or by a dated manual check.</summary>
    Working,
}

public enum GenerationMode
{
    None,
    /// <summary>AMD Fluid Motion Frames via driver.</summary>
    Afmf,
    /// <summary>Game's own FSR / other frame generation, enabled in the game menu by the user.</summary>
    InGame,
}

public enum PowerSource { Battery, AC }

public sealed record GpuInfo(
    int Index,
    string Name,
    string VendorId,
    string DeviceId,
    string DriverVersion,
    string AdrenalinVersion,
    bool IsIntegrated,
    /// <summary>ADLX UniqueId. Stable across re-enumeration (sleep/resume), unlike <see cref="Index"/>.</summary>
    int UniqueId);

/// <summary>Thin wrapper over the native ADLX C API (native/include/allyflow_native.h).</summary>
public interface IFluidMotionController : IDisposable
{
    /// <summary>False when ADLX could not be initialized. All other calls then report Unavailable.</summary>
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    IReadOnlyList<GpuInfo> GetGpus();
    /// <summary>Picks the integrated Radeon if present, else the first AMD GPU, else null.</summary>
    GpuInfo? SelectTargetGpu();
    bool IsAfmfSupported(int gpuIndex);
    /// <summary>Returns null when the state cannot be read.</summary>
    bool? IsAfmfEnabled(int gpuIndex);
    /// <summary>Writes then re-reads. Returns true only if the re-read matches <paramref name="enabled"/>.</summary>
    bool TrySetAfmfEnabled(int gpuIndex, bool enabled);
}

/// <summary>Source of one value, so the UI can say where a number came from (PLAN.md, stage 2).</summary>
public enum MetricSource { PresentMon, Adlx, Windows, Manual, None }

public sealed record MetricValue<T>(T? Value, MetricSource Source) where T : struct
{
    public static MetricValue<T> Missing { get; } = new(null, MetricSource.None);
}

/// <summary>Summary of a measurement interval for one process.</summary>
public sealed record RunSummary(
    string ProcessName,
    int ProcessId,
    DateTimeOffset StartedAt,
    TimeSpan Duration,
    PowerSource Power,
    GenerationMode Mode,
    MetricValue<double> SourceFps,
    MetricValue<double> FrameTimeMedianMs,
    MetricValue<double> FrameTimeP99Ms,
    /// <summary>Never computed as SourceFps*2. Missing unless a reliable counter exists.</summary>
    MetricValue<double> DisplayedFps,
    MetricValue<double> GpuUsagePercent,
    MetricValue<double> GpuTemperatureC,
    MetricValue<double> ChipPowerW,
    MetricValue<double> SystemPowerW,
    /// <summary>Human-readable reasons why values are Missing (or otherwise caveated). Never null; may be empty.</summary>
    IReadOnlyList<string> Notes);

public interface IFrameMetricsSampler
{
    /// <summary>Records frames of the given process for the given time and returns a summary.</summary>
    Task<RunSummary> MeasureAsync(int processId, TimeSpan duration, GenerationMode mode, PowerSource power,
        CancellationToken ct = default);
}

/// <summary>Ghosting score 0..3 from PLAN.md stage 5.</summary>
public sealed record QualityRating(int Ghosting, int Responsiveness, string? Note, DateTimeOffset RatedAt);

public sealed record GameId(
    /// <summary>Full path to exe, or Xbox/MSIX AUMID when the path is not accessible.</summary>
    string Key,
    string DisplayName);

public sealed record GameProfile(
    GameId Game,
    PowerSource Power,
    GenerationMode Mode,
    IReadOnlyList<string> InGameRecommendations,
    string? DriverVersionAtTest,
    IReadOnlyList<RunSummary> Runs,
    QualityRating? Rating,
    /// <summary>Date of the last manual confirmation that AFMF works in this game, if any.</summary>
    DateTimeOffset? AfmfManuallyConfirmedAt);

public interface IProfileStore
{
    IReadOnlyList<GameProfile> LoadAll();
    GameProfile? Find(string gameKey, PowerSource power);
    void Save(GameProfile profile);
    void Delete(string gameKey, PowerSource power);
}

/// <summary>Applies a profile around a game session and restores the user's original setting (PLAN.md, stage 3).</summary>
public interface ISessionManager
{
    /// <summary>Call on app start. Restores state left by a crashed session, if any.</summary>
    void RecoverUnfinishedSession();
    /// <summary>Journals original+planned value to disk, applies, verifies. Refuses if another managed game runs.</summary>
    SessionApplyResult Apply(GameProfile profile, int gameProcessId);
    /// <summary>Restores the original value only if the current value still equals what the app applied.</summary>
    SessionRestoreResult EndSession();
    /// <summary>Panic button: turn AFMF off now and end the session.</summary>
    void EmergencyDisable();
    /// <summary>
    /// The session the manager currently owns (journaled on disk), or null. After an app restart this reflects the
    /// session adopted by <see cref="RecoverUnfinishedSession"/>.
    /// </summary>
    ActiveSessionInfo? GetActiveSession();
}

/// <summary>Read-only view of the managed session.</summary>
/// <param name="AppliedAfmfEnabled">AFMF value the app set (or found already set) for this game.</param>
/// <param name="OriginalAfmfEnabled">The user's value before the session; restored on end if still unchanged.</param>
public sealed record ActiveSessionInfo(
    string GameKey,
    int ProcessId,
    bool AppliedAfmfEnabled,
    bool OriginalAfmfEnabled,
    DateTimeOffset StartedAt);

public enum SessionApplyResult { Applied, AlreadyInDesiredState, Unavailable, VerifyFailed, AnotherSessionActive }
public enum SessionRestoreResult { Restored, SkippedUserChanged, NothingToRestore, Failed }
