using AllyFlow.Core.Contracts;

namespace AllyFlow.App.Services;

/// <summary>Session operations shared by pages, the hotkey and the gamepad panic combo.</summary>
public sealed class SessionActions
{
    private readonly AppState _state;
    private readonly JournalService _journal;

    public SessionActions(AppState state, JournalService journal)
    {
        _state = state;
        _journal = journal;
    }

    public void RecoverUnfinishedSession()
    {
        try
        {
            AppServices.Sessions.RecoverUnfinishedSession();
            _journal.Info("Проверка незавершённой сессии выполнена.");
        }
        catch (Exception ex)
        {
            _journal.Error($"Проверка незавершённой сессии не удалась: {ex.Message}");
        }
    }

    public SessionApplyResult Apply(GameEntry game, GameProfile profile, int processId)
    {
        SessionApplyResult result;
        try
        {
            result = AppServices.Sessions.Apply(profile, processId);
        }
        catch (Exception ex)
        {
            _journal.Error($"Не удалось применить профиль {game.DisplayName}: {ex.Message}");
            return SessionApplyResult.VerifyFailed;
        }

        _journal.Info($"Применение «{Texts.Mode(profile.Mode)}» для {game.DisplayName} (PID {processId}): {Texts.ApplyResult(result)}.");
        if (result is SessionApplyResult.Applied or SessionApplyResult.AlreadyInDesiredState)
        {
            _state.ActiveSession = new ActiveSessionInfo(game.Id, profile.Mode, profile.Power, processId,
                _state.ActiveSession?.StartedAt ?? DateTimeOffset.Now, result);
        }
        return result;
    }

    public SessionRestoreResult EndSession()
    {
        SessionRestoreResult result;
        try
        {
            result = AppServices.Sessions.EndSession();
        }
        catch (Exception ex)
        {
            _journal.Error($"Восстановление не удалось: {ex.Message}");
            return SessionRestoreResult.Failed;
        }

        if (result == SessionRestoreResult.Failed) _journal.Error("Восстановление: " + Texts.RestoreResult(result) + ".");
        else _journal.Info("Восстановление: " + Texts.RestoreResult(result) + ".");
        if (result != SessionRestoreResult.Failed) _state.ActiveSession = null;
        return result;
    }

    public void EmergencyDisable(string trigger)
    {
        try
        {
            AppServices.Sessions.EmergencyDisable();
            _state.ActiveSession = null;
            _journal.Warn($"Аварийное выключение AFMF ({trigger}).");
        }
        catch (Exception ex)
        {
            _journal.Error($"Аварийное выключение не удалось ({trigger}): {ex.Message}");
        }
    }

    public void EndSessionOnExit()
    {
        if (_state.ActiveSession is null) return;
        EndSession();
    }
}
