using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;

namespace AllyFlow.App.DevServices;

/// <summary>Simplified session manager following the ISessionManager contract, without a disk journal.</summary>
public sealed class DevSessionManager : ISessionManager
{
    private sealed record Session(string GameKey, int ProcessId, int GpuIndex, bool Original, bool Applied, DateTimeOffset StartedAt);

    private readonly IFluidMotionController _fmc;
    private readonly JournalService _journal;
    private readonly object _gate = new();
    private Session? _session;

    public DevSessionManager(IFluidMotionController fmc, JournalService journal)
    {
        _fmc = fmc;
        _journal = journal;
    }

    public void RecoverUnfinishedSession()
    {
        // In-memory only: nothing survives a crash.
        _journal.Info("Заглушка сессий: незавершённых сессий нет (данные не хранятся на диске).");
    }

    public SessionApplyResult Apply(GameProfile profile, int gameProcessId)
    {
        lock (_gate)
        {
            if (_session is not null && _session.ProcessId != gameProcessId)
                return SessionApplyResult.AnotherSessionActive;
            if (!_fmc.IsAvailable) return SessionApplyResult.Unavailable;
            var gpu = _fmc.SelectTargetGpu();
            if (gpu is null || !_fmc.IsAfmfSupported(gpu.Index)) return SessionApplyResult.Unavailable;
            var current = _fmc.IsAfmfEnabled(gpu.Index);
            if (current is null) return SessionApplyResult.Unavailable;

            // Two generators are never on together: None and InGame both mean AFMF off.
            bool desired = profile.Mode == GenerationMode.Afmf;
            bool original = _session?.Original ?? current.Value;
            var started = _session?.StartedAt ?? DateTimeOffset.Now;

            if (current.Value == desired)
            {
                _session = new Session(profile.Game.Key, gameProcessId, gpu.Index, original, desired, started);
                return SessionApplyResult.AlreadyInDesiredState;
            }
            if (!_fmc.TrySetAfmfEnabled(gpu.Index, desired)) return SessionApplyResult.VerifyFailed;
            _session = new Session(profile.Game.Key, gameProcessId, gpu.Index, original, desired, started);
            return SessionApplyResult.Applied;
        }
    }

    public SessionRestoreResult EndSession()
    {
        lock (_gate)
        {
            var s = _session;
            if (s is null) return SessionRestoreResult.NothingToRestore;
            _session = null;
            var current = _fmc.IsAfmfEnabled(s.GpuIndex);
            if (current is null) return SessionRestoreResult.Failed;
            if (current.Value != s.Applied) return SessionRestoreResult.SkippedUserChanged;
            if (current.Value == s.Original) return SessionRestoreResult.NothingToRestore;
            return _fmc.TrySetAfmfEnabled(s.GpuIndex, s.Original)
                ? SessionRestoreResult.Restored
                : SessionRestoreResult.Failed;
        }
    }

    public ActiveSessionInfo? GetActiveSession()
    {
        lock (_gate)
        {
            var s = _session;
            return s is null ? null : new ActiveSessionInfo(s.GameKey, s.ProcessId, s.Applied, s.Original, s.StartedAt);
        }
    }

    public void EmergencyDisable()
    {
        lock (_gate)
        {
            var gpu = _fmc.SelectTargetGpu();
            if (gpu is not null && _fmc.IsAfmfSupported(gpu.Index)) _fmc.TrySetAfmfEnabled(gpu.Index, false);
            _session = null;
        }
    }
}
