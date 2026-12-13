using AllyFlow.Core.Contracts;
using AllyFlow.Core.Sessions;

namespace AllyFlow.App.Services;

/// <summary>
/// Session operations shared by pages, the hotkey and the gamepad panic combo.
/// Holds <see cref="AfmfWriterLock"/> while the session manager owns a session, and keeps
/// <see cref="AppState.ActiveSession"/> in sync with the manager after every call.
/// </summary>
public sealed class SessionActions
{
    public const string WriterBusyMessage =
        "AFMF сейчас меняет другая программа: идёт проверка allyflow-diag или запущен второй экземпляр Ally Flow " +
        "(занят системный замок Local\\AllyFlow.AfmfWriter). Дождитесь окончания проверки и повторите.";

    private readonly AppState _state;
    private readonly JournalService _journal;
    private readonly AfmfWriterLock _writer;

    public SessionActions(AppState state, JournalService journal, AfmfWriterLock writer)
    {
        _state = state;
        _journal = journal;
        _writer = writer;
    }

    /// <summary>Russian reason of the last failed <see cref="Apply"/> that the result enum cannot express; null otherwise.</summary>
    public string? LastApplyError { get; private set; }

    public void RecoverUnfinishedSession()
    {
        // Recovery may write AFMF, so it needs the writer lock too. If the lock is busy the journal stays on disk
        // and the user can retry from the journal page.
        if (!_writer.TryAcquire())
        {
            _journal.Warn("Проверка незавершённой сессии отложена: " + WriterBusyMessage);
            _state.ShowNotice(NoticeLevel.Warning, "Проверка сессии отложена", WriterBusyMessage);
            return;
        }
        try
        {
            AppServices.Sessions.RecoverUnfinishedSession();
            _journal.Info("Проверка незавершённой сессии: " + RecoveryText() + ".");
        }
        catch (Exception ex)
        {
            _journal.Error($"Проверка незавершённой сессии не удалась: {ex.Message}");
        }
        finally
        {
            Sync();
        }
    }

    public SessionApplyResult Apply(GameEntry game, GameProfile profile, int processId)
    {
        LastApplyError = null;
        _state.ConsumeNextLaunchSuggestion(game.DisplayName);

        if (!_writer.TryAcquire())
        {
            Fail(game, WriterBusyMessage);
            return SessionApplyResult.AnotherSessionActive;
        }

        SessionApplyResult result;
        try
        {
            result = AppServices.Sessions.Apply(profile, processId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // SessionManager writes the journal before touching AFMF, so nothing was changed.
            Fail(game, "Не удалось записать журнал сессии на диск, поэтому настройки AFMF не изменены. " +
                       $"Проверьте свободное место и права на папку {AppPaths.DataDir}. Подробности: {ex.Message}");
            Sync();
            return SessionApplyResult.VerifyFailed;
        }
        catch (Exception ex)
        {
            Fail(game, "Не удалось применить профиль: " + ex.Message);
            Sync();
            return SessionApplyResult.VerifyFailed;
        }

        _journal.Info($"Применение «{Texts.Mode(profile.Mode)}» для {game.DisplayName} (PID {processId}): {Texts.ApplyResult(result)}.");
        Sync();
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
            Sync();
            return SessionRestoreResult.Failed;
        }

        if (result == SessionRestoreResult.Failed) _journal.Error("Восстановление: " + Texts.RestoreResult(result) + ".");
        else _journal.Info("Восстановление: " + Texts.RestoreResult(result) + ".");
        Sync();
        return result;
    }

    /// <summary>Panic action. Never blocked by the writer lock: turning AFMF off must always be possible.</summary>
    public void EmergencyDisable(string trigger)
    {
        try
        {
            AppServices.Sessions.EmergencyDisable();
            _journal.Warn($"Аварийное выключение AFMF ({trigger}).");
        }
        catch (Exception ex)
        {
            _journal.Error($"Аварийное выключение не удалось ({trigger}): {ex.Message}");
        }
        Sync();
    }

    public void EndSessionOnExit()
    {
        if (AppServices.Sessions.GetActiveSession() is not null) EndSession();
        _writer.Release();
    }

    /// <summary>Updates UI state from the manager and holds the writer lock exactly while a session exists.</summary>
    private void Sync()
    {
        _state.RefreshSession();
        if (_state.ActiveSession is not null)
        {
            if (!_writer.TryAcquire())
                _journal.Warn("Сессия активна, но системный замок AFMF занят другой программой.");
        }
        else
        {
            _writer.Release();
        }
    }

    private void Fail(GameEntry game, string message)
    {
        LastApplyError = message;
        _journal.Error($"{game.DisplayName}: {message}");
        _state.ShowNotice(NoticeLevel.Error, "Профиль не применён", message);
    }

    private static string RecoveryText()
    {
        if (AppServices.Sessions is not SessionManager sm) return "выполнена";
        return sm.LastRecoveryResult switch
        {
            RecoveryResult.NoJournal => "незавершённых сессий нет",
            RecoveryResult.AdoptedRunningSession => "игра прошлой сессии ещё запущена, сессия продолжена",
            RecoveryResult.Restored => "исходная настройка AFMF возвращена после сбоя",
            RecoveryResult.SkippedUserChanged => "после сбоя настройку изменили вручную, оставляем как есть",
            RecoveryResult.NothingToRestore => "восстанавливать нечего",
            RecoveryResult.Failed => "не удалось прочитать или вернуть AFMF, повторим при следующем запуске",
            RecoveryResult.CorruptJournalDiscarded => $"журнал сессии повреждён и отложен в сторону ({sm.LastCorruptJournalBackup})",
            _ => "выполнена",
        };
    }
}
