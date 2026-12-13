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
    /// <summary>Could not read/write AFMF or read the journal file. Journal is kept so a later start can retry.</summary>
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
///   {original, planned, GPU, game, pid, process identity, boot time, driver, time} to disk with flush; set; verify
///   by re-read. A failed verify never deletes the journal: the write may still land later.</item>
/// <item>EndSession: restore original only if the current value still equals what we applied, otherwise keep
///   the user's (or Armoury Crate's) value.</item>
/// <item>RecoverUnfinishedSession (app start): if a journal exists and its game is dead, same restore rule.</item>
/// </list>
/// The journal also serves as the cross-game lock: while it exists and its game runs, no other game may change the
/// global setting. Whether the game runs is decided by <see cref="ProcessLiveness"/>. Thread-safe.
/// <see cref="Apply"/> throws <see cref="IOException"/> if the journal cannot be written; in that case nothing is
/// changed. If an existing journal file cannot be read (locked, no access), every operation refuses and keeps it;
/// see <see cref="LastJournalError"/>.
/// </summary>
public sealed class SessionManager : ISessionManager
{
    private readonly IFluidMotionController _controller;
    private readonly SessionManagerOptions _options;
    private readonly Lock _lock = new();
    private SessionJournal? _active;

    private enum JournalLoad { None, Ok, Corrupt, Unreadable }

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

    /// <summary>
    /// Message of the last I/O error while reading the journal file (the operation was refused and the file kept), or
    /// null if the last read succeeded.
    /// </summary>
    public string? LastJournalError { get; private set; }

    /// <summary>Set when the driver changed since a profile test or since a crashed session. UI should suggest diagnostics.</summary>
    public DiagnosticsSuggestion? PendingDiagnosticsSuggestion { get; private set; }
    public bool DiagnosticsRecommended => PendingDiagnosticsSuggestion is not null;
    public event EventHandler<DiagnosticsSuggestion>? DiagnosticsSuggested;

    public void ClearDiagnosticsRecommendation() => PendingDiagnosticsSuggestion = null;

    public static bool DriverChangedSinceTest(GameProfile profile, GpuInfo gpu) =>
        !string.IsNullOrWhiteSpace(profile.DriverVersionAtTest) &&
        !string.Equals(profile.DriverVersionAtTest.Trim(), gpu.DriverVersion.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the game of <paramref name="journal"/> is still the process running under its PID.</summary>
    public bool IsSessionGameRunning(SessionJournal journal) => ProcessLiveness.IsAlive(journal, _options.ProcessProbe);

    // ------------------------------------------------------------------ ISessionManager

    public void RecoverUnfinishedSession()
    {
        DiagnosticsSuggestion? suggestion = null;
        lock (_lock)
        {
            SessionJournal? j = LoadJournal(out JournalLoad load);
            if (j is null)
            {
                _active = null;
                LastRecoveryResult = load switch
                {
                    JournalLoad.Corrupt => RecoveryResult.CorruptJournalDiscarded,
                    JournalLoad.Unreadable => RecoveryResult.Failed,
                    _ => RecoveryResult.NoJournal,
                };
                return;
            }

            suggestion = CheckJournalDriver(j);

            if (IsSessionGameRunning(j))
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
            JournalLoad load = JournalLoad.Ok;
            SessionJournal? j = _active ?? LoadJournal(out load);
            if (load == JournalLoad.Unreadable) return SessionRestoreResult.Failed; // keep the file, retry later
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

    /// <summary>
    /// Turns AFMF off on the session GPU (and the target GPU) and ends the session. False if the write failed.
    /// If the journal file exists but cannot be read, AFMF is still turned off on the target GPU, but the journal is kept.
    /// </summary>
    public bool TryEmergencyDisable()
    {
        lock (_lock)
        {
            JournalLoad load = JournalLoad.Ok;
            SessionJournal? j = _active ?? LoadJournal(out load);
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

            if (ok && load != JournalLoad.Unreadable) Close();
            return ok;
        }
    }

    // ------------------------------------------------------------------ core

    private SessionApplyResult ApplyCore(GameProfile profile, int pid, ref DiagnosticsSuggestion? suggestion)
    {
        SessionJournal? carried = null; // set when this Apply continues the existing session of the same game process

        JournalLoad load = JournalLoad.Ok;
        SessionJournal? existing = _active ?? LoadJournal(out load);
        if (load == JournalLoad.Unreadable)
        {
            // Cannot tell whether another session owns AFMF or what its original value was. Refuse and keep the file.
            return SessionApplyResult.VerifyFailed;
        }

        if (existing is not null)
        {
            bool alive = IsSessionGameRunning(existing);
            bool sameSession = alive && existing.ProcessId == pid &&
                               string.Equals(existing.GameKey, profile.Game.Key, StringComparison.OrdinalIgnoreCase);
            if (sameSession)
            {
                // Re-apply within the same game session (same PID, game and process identity): keep the user's original.
                carried = existing;
            }
            else if (alive)
            {
                return SessionApplyResult.AnotherSessionActive;
            }
            else
            {
                // Stale session (game exited without EndSession, or the PID now belongs to a new process).
                // Close it with the normal restore rule first.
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
        GpuInfo? gpu = carried is not null
            ? ResolveGpu(carried) ?? _controller.SelectTargetGpu()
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

        bool original = carried?.OriginalValue ?? current.Value;
        DateTimeOffset now = _options.TimeProvider.GetUtcNow();
        ProcessObservation? seen = _options.ProcessProbe.Observe(pid);
        var journal = new SessionJournal
        {
            Version = SessionJournal.CurrentVersion,
            OriginalValue = original,
            PlannedValue = planned,
            GpuIndex = gpu.Index,
            GpuUniqueId = gpu.UniqueId,
            GpuName = gpu.Name,
            GpuDeviceId = gpu.DeviceId,
            DriverVersion = gpu.DriverVersion,
            GameKey = profile.Game.Key,
            ProcessId = pid,
            ProcessStartTime = carried?.ProcessStartTime ?? seen?.StartTime,
            ProcessImageName = carried?.ProcessImageName ?? seen?.ImageName,
            BootTime = _options.ProcessProbe.GetBootTime(),
            Timestamp = now,
            StartedAt = carried is not null ? carried.StartedAt ?? carried.Timestamp : now,
        };

        // Journal first (throws on I/O failure, before anything is changed).
        WriteJournal(journal);
        _active = journal;

        if (current.Value == planned) return SessionApplyResult.AlreadyInDesiredState;

        bool written = _controller.TrySetAfmfEnabled(gpu.Index, planned);
        bool? reread = _controller.IsAfmfEnabled(gpu.Index);
        if (written && reread == planned) return SessionApplyResult.Applied;

        // Verify failed. The read-back may be stale, or the write may land later even though the driver reported an
        // error, so the journal is NEVER deleted here. It must make the restore rule put the original back whenever the
        // value ends up different from it: planned = !original. If the value stays at the original, the later restore
        // yields SkippedUserChanged and closes the journal without writing.
        // planned == original only for a re-apply that tried to move back to the original; then the value we set
        // earlier (!original) may still be in place.
        if (journal.PlannedValue == journal.OriginalValue)
        {
            var fixedUp = journal with { PlannedValue = !journal.OriginalValue };
            _active = fixedUp;
            try { WriteJournal(fixedUp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In-memory state is correct for EndSession in this run. The file says "nothing to restore", which only
                // matters if the app also crashes before EndSession.
            }
        }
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

    private SessionJournal? LoadJournal(out JournalLoad load)
    {
        load = JournalLoad.None;
        LastJournalError = null;
        if (!File.Exists(JournalPath)) return null;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(JournalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked by another program or no access. Never treat as "no journal" and never move it aside.
            load = JournalLoad.Unreadable;
            LastJournalError = ex.Message;
            return null;
        }
        try
        {
            var j = JsonSerializer.Deserialize(bytes, AllyFlowJsonContext.Default.SessionJournal);
            if (j is not null && !string.IsNullOrEmpty(j.GameKey))
            {
                load = JournalLoad.Ok;
                return j;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException) { }

        load = JournalLoad.Corrupt;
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

