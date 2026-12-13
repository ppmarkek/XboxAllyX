using System.Text.Json;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Storage;

namespace AllyFlow.Core.Sessions;

public sealed class SessionManagerOptions
{
    public static string DefaultJournalPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyFlow", "session-journal.json");

    public string JournalPath { get; init; } = DefaultJournalPath;
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    public IProcessProbe ProcessProbe { get; init; } = SystemProcessProbe.Instance;
}

/// <summary>Outcome of <see cref="SessionManager.RecoverUnfinishedSession"/>.</summary>
public enum RecoveryResult
{
    NotRun,
    NoJournal,
    /// <summary>The journaled game is still running (app restarted mid-game); session adopted, nothing changed.</summary>
    AdoptedRunningSession,
    Restored,
    SkippedUserChanged,
    /// <summary>Journal recorded no change (original == planned).</summary>
    NothingToRestore,
    /// <summary>Could not read/write AFMF. Journal is kept so a later start can retry.</summary>
    Failed,
    /// <summary>Journal file was unreadable; it was moved aside and ignored.</summary>
    CorruptJournalDiscarded,
}

/// <summary>Driver differs from the one a profile was tested with, or from the one in a crash journal.</summary>
public sealed record DiagnosticsSuggestion(string? GameKey, string? PreviousDriverVersion, string CurrentDriverVersion);

/// <summary>
/// PLAN.md stage 3. Lifecycle per game session:
/// <list type="number">
/// <item>Apply: refuse if a different managed game is still running; read current value; write journal
///   {original, planned, GPU, game, pid, driver, time} to disk with flush; set; verify by re-read.</item>
/// <item>EndSession: restore original only if the current value still equals what we applied, otherwise keep
///   the user's (or Armoury Crate's) value.</item>
/// <item>RecoverUnfinishedSession (app start): if a journal exists and its game is dead, same restore rule.</item>
/// </list>
/// The journal also serves as the cross-game lock: while it exists and its game runs, no other game may change the
/// global setting. Thread-safe. <see cref="Apply"/> throws <see cref="IOException"/> if the journal cannot be written;
/// in that case nothing is changed.
/// </summary>
public sealed class SessionManager : ISessionManager
{
    private readonly IFluidMotionController _controller;
    private readonly SessionManagerOptions _options;
    private readonly Lock _lock = new();
    private SessionJournal? _active;

    public SessionManager(IFluidMotionController controller, SessionManagerOptions? options = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _options = options ?? new SessionManagerOptions();
    }

    public string JournalPath => _options.JournalPath;

    /// <summary>The session currently managed (journal on disk), if any.</summary>
    public SessionJournal? ActiveSession
    {
        get { lock (_lock) return _active; }
    }

    public RecoveryResult LastRecoveryResult { get; private set; } = RecoveryResult.NotRun;

    /// <summary>Path of the last corrupt journal moved aside, if any.</summary>
    public string? LastCorruptJournalBackup { get; private set; }

    /// <summary>Set when the driver changed since a profile test or since a crashed session. UI should suggest diagnostics.</summary>
    public DiagnosticsSuggestion? PendingDiagnosticsSuggestion { get; private set; }
    public bool DiagnosticsRecommended => PendingDiagnosticsSuggestion is not null;
    public event EventHandler<DiagnosticsSuggestion>? DiagnosticsSuggested;

    public void ClearDiagnosticsRecommendation() => PendingDiagnosticsSuggestion = null;

    public static bool DriverChangedSinceTest(GameProfile profile, GpuInfo gpu) =>
        !string.IsNullOrWhiteSpace(profile.DriverVersionAtTest) &&
        !string.Equals(profile.DriverVersionAtTest.Trim(), gpu.DriverVersion.Trim(), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ ISessionManager

    public void RecoverUnfinishedSession()
    {
        DiagnosticsSuggestion? suggestion = null;
        lock (_lock)
        {
            SessionJournal? j = LoadJournal(out bool corrupt);
            if (j is null)
            {
                _active = null;
                LastRecoveryResult = corrupt ? RecoveryResult.CorruptJournalDiscarded : RecoveryResult.NoJournal;
                return;
            }

            suggestion = CheckJournalDriver(j);

            if (_options.ProcessProbe.IsAlive(j.ProcessId, j.ProcessStartTime))
            {
                _active = j;
                LastRecoveryResult = RecoveryResult.AdoptedRunningSession;
            }
            else
            {
                SessionRestoreResult r = RestoreCore(j);
                if (r != SessionRestoreResult.Failed) Close();
                else _active = j;
                LastRecoveryResult = r switch
                {
                    SessionRestoreResult.Restored => RecoveryResult.Restored,
                    SessionRestoreResult.SkippedUserChanged => RecoveryResult.SkippedUserChanged,
                    SessionRestoreResult.NothingToRestore => RecoveryResult.NothingToRestore,
                    _ => RecoveryResult.Failed,
                };
            }
        }
        RaiseSuggestion(suggestion);
    }

    public SessionApplyResult Apply(GameProfile profile, int gameProcessId)
    {
        ArgumentNullException.ThrowIfNull(profile);
        DiagnosticsSuggestion? suggestion = null;
        SessionApplyResult result;
        lock (_lock)
        {
            result = ApplyCore(profile, gameProcessId, ref suggestion);
        }
        RaiseSuggestion(suggestion);
        return result;
    }

    public SessionRestoreResult EndSession()
    {
        lock (_lock)
        {
            SessionJournal? j = _active ?? LoadJournal(out _);
            if (j is null) return SessionRestoreResult.NothingToRestore;
            SessionRestoreResult r = RestoreCore(j);
            if (r == SessionRestoreResult.Failed) _active = j; // keep journal: recovery retries on next start
            else Close();
            return r;
        }
    }

    public void EmergencyDisable() => TryEmergencyDisable();

    public ActiveSessionInfo? GetActiveSession()
    {
        lock (_lock)
        {
            SessionJournal? j = _active;
            return j is null
                ? null
                : new ActiveSessionInfo(j.GameKey, j.ProcessId, j.PlannedValue, j.OriginalValue, j.StartedAt ?? j.Timestamp);
        }
    }

    /// <summary>Turns AFMF off on the session GPU (and the target GPU) and ends the session. False if the write failed.</summary>
    public bool TryEmergencyDisable()
    {
        lock (_lock)
        {
            SessionJournal? j = _active ?? LoadJournal(out _);
            if (!_controller.IsAvailable) return false;

            var targets = new List<GpuInfo>();
            if (j is not null && ResolveGpu(j) is { } sessionGpu) targets.Add(sessionGpu);
            if (_controller.SelectTargetGpu() is { } target && targets.All(t => t.Index != target.Index)) targets.Add(target);

            bool ok = targets.Count > 0;
            foreach (var g in targets)
            {
                if (!_controller.IsAfmfSupported(g.Index)) continue;
                if (_controller.IsAfmfEnabled(g.Index) == false) continue;
                ok &= _controller.TrySetAfmfEnabled(g.Index, false);
            }

            if (ok) Close();
            return ok;
        }
    }

    // ------------------------------------------------------------------ core

    private SessionApplyResult ApplyCore(GameProfile profile, int pid, ref DiagnosticsSuggestion? suggestion)
    {
        bool? carriedOriginal = null;
        DateTimeOffset? carriedStart = null;
        DateTimeOffset? carriedSessionStart = null;

        SessionJournal? existing = _active ?? LoadJournal(out _);
        if (existing is not null)
        {
            bool sameSession = existing.ProcessId == pid &&
                               string.Equals(existing.GameKey, profile.Game.Key, StringComparison.OrdinalIgnoreCase);
            if (sameSession)
            {
                // Re-apply within the same game session: keep the user's original value.
                carriedOriginal = existing.OriginalValue;
                carriedStart = existing.ProcessStartTime;
                carriedSessionStart = existing.StartedAt ?? existing.Timestamp;
            }
            else if (_options.ProcessProbe.IsAlive(existing.ProcessId, existing.ProcessStartTime))
            {
                return SessionApplyResult.AnotherSessionActive;
            }
            else
            {
                // Stale session (game exited without EndSession). Close it with the normal restore rule first.
                SessionRestoreResult r = RestoreCore(existing);
                if (r == SessionRestoreResult.Failed)
                {
                    _active = existing;
                    return _controller.IsAvailable ? SessionApplyResult.VerifyFailed : SessionApplyResult.Unavailable;
                }
                Close();
            }
        }

        if (!_controller.IsAvailable) return SessionApplyResult.Unavailable;
        GpuInfo? gpu = existing is not null && carriedOriginal is not null
            ? ResolveGpu(existing) ?? _controller.SelectTargetGpu()
            : _controller.SelectTargetGpu();
        if (gpu is null) return SessionApplyResult.Unavailable;

        if (DriverChangedSinceTest(profile, gpu))
        {
            suggestion = new DiagnosticsSuggestion(profile.Game.Key, profile.DriverVersionAtTest, gpu.DriverVersion);
        }

        // InGame generation and None both mean AFMF off: never run two generators at once.
        bool planned = profile.Mode == GenerationMode.Afmf;

        if (!_controller.IsAfmfSupported(gpu.Index))
        {
            return planned ? SessionApplyResult.Unavailable : SessionApplyResult.AlreadyInDesiredState;
        }

        bool? current = _controller.IsAfmfEnabled(gpu.Index);
        if (current is null) return SessionApplyResult.Unavailable;

        bool original = carriedOriginal ?? current.Value;
        DateTimeOffset now = _options.TimeProvider.GetUtcNow();
        var journal = new SessionJournal
        {
            OriginalValue = original,
            PlannedValue = planned,
            GpuIndex = gpu.Index,
            GpuUniqueId = gpu.UniqueId,
            GpuName = gpu.Name,
            GpuDeviceId = gpu.DeviceId,
            DriverVersion = gpu.DriverVersion,
            GameKey = profile.Game.Key,
            ProcessId = pid,
            ProcessStartTime = carriedStart ?? _options.ProcessProbe.GetStartTime(pid),
            Timestamp = now,
            StartedAt = carriedSessionStart ?? now,
        };

        // Journal first (throws on I/O failure, before anything is changed).
        WriteJournal(journal);
        _active = journal;

        if (current.Value == planned) return SessionApplyResult.AlreadyInDesiredState;

        bool written = _controller.TrySetAfmfEnabled(gpu.Index, planned);
        bool? reread = _controller.IsAfmfEnabled(gpu.Index);
        if (written && reread == planned) return SessionApplyResult.Applied;

        // Verify failed. Make the journal describe what is actually set now.
        if (reread == original)
        {
            Close(); // state equals the user's original: nothing to restore later
        }
        else if (reread is bool actual && actual != journal.PlannedValue)
        {
            var fixedUp = journal with { PlannedValue = actual };
            WriteJournal(fixedUp);
            _active = fixedUp;
        }
        // reread == null: unknown state, keep journal so EndSession/recovery can act once readable.
        return SessionApplyResult.VerifyFailed;
    }

    /// <summary>The restore rule: put the original back only if the current value is still the one we applied.</summary>
    private SessionRestoreResult RestoreCore(SessionJournal j)
    {
        if (j.OriginalValue == j.PlannedValue) return SessionRestoreResult.NothingToRestore;
        if (!_controller.IsAvailable) return SessionRestoreResult.Failed;
        GpuInfo? gpu = ResolveGpu(j);
        if (gpu is null) return SessionRestoreResult.Failed;
        bool? current = _controller.IsAfmfEnabled(gpu.Index);
        if (current is null) return SessionRestoreResult.Failed;
        if (current.Value != j.PlannedValue) return SessionRestoreResult.SkippedUserChanged;
        return _controller.TrySetAfmfEnabled(gpu.Index, j.OriginalValue)
            ? SessionRestoreResult.Restored
            : SessionRestoreResult.Failed;
    }

    /// <summary>Finds the journaled adapter again (indices may change after sleep / re-enumeration).</summary>
    private GpuInfo? ResolveGpu(SessionJournal j)
    {
        IReadOnlyList<GpuInfo> gpus = _controller.GetGpus();
        if (j.GpuUniqueId is int uid)
        {
            var byId = gpus.FirstOrDefault(g => g.UniqueId == uid);
            if (byId is not null) return byId;
        }
        return gpus.FirstOrDefault(g => g.Index == j.GpuIndex && SameModel(g, j))
               ?? gpus.FirstOrDefault(g => SameModel(g, j));
    }

    private static bool SameModel(GpuInfo g, SessionJournal j) =>
        string.Equals(g.DeviceId, j.GpuDeviceId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(g.Name, j.GpuName, StringComparison.Ordinal);

    private DiagnosticsSuggestion? CheckJournalDriver(SessionJournal j)
    {
        if (!_controller.IsAvailable) return null;
        GpuInfo? gpu = ResolveGpu(j);
        if (gpu is null || string.IsNullOrWhiteSpace(j.DriverVersion)) return null;
        return string.Equals(gpu.DriverVersion.Trim(), j.DriverVersion.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null
            : new DiagnosticsSuggestion(j.GameKey, j.DriverVersion, gpu.DriverVersion);
    }

    private void RaiseSuggestion(DiagnosticsSuggestion? s)
    {
        if (s is null) return;
        PendingDiagnosticsSuggestion = s;
        DiagnosticsSuggested?.Invoke(this, s);
    }

    // ------------------------------------------------------------------ journal I/O

    private SessionJournal? LoadJournal(out bool corrupt)
    {
        corrupt = false;
        if (!File.Exists(JournalPath)) return null;
        try
        {
            var j = JsonSerializer.Deserialize(File.ReadAllBytes(JournalPath), AllyFlowJsonContext.Default.SessionJournal);
            if (j is not null && !string.IsNullOrEmpty(j.GameKey)) return j;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException) { }

        corrupt = true;
        LastCorruptJournalBackup = AtomicFile.BackupCorrupt(JournalPath, _options.TimeProvider.GetUtcNow());
        return null;
    }

    private void WriteJournal(SessionJournal j) =>
        AtomicFile.WriteAllBytes(JournalPath, JsonSerializer.SerializeToUtf8Bytes(j, AllyFlowJsonContext.Default.SessionJournal));

    private void Close()
    {
        _active = null;
        try
        {
            if (File.Exists(JournalPath)) File.Delete(JournalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leftover journal: next start re-applies the restore rule (restores only if value == planned).
        }
    }
}
