using AllyFlow.Core.Adlx;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Sessions;
using Microsoft.UI.Dispatching;

namespace AllyFlow.App.Services;

/// <summary>
/// AFMF operations shared by pages, the hotkey and the gamepad panic combo: the permanent manual switch
/// (<see cref="SetAfmf"/>) and temporary sessions with restore (comparison runs).
/// Holds <see cref="AfmfWriterLock"/> while the session manager owns a session (and for the moment of a manual switch),
/// and keeps <see cref="AppState.ActiveSession"/> and <see cref="AppState.Afmf"/> in sync after every call.
/// Ends the session automatically when the game process exits (<see cref="SessionExitWatcher"/>, 2 s poll on a
/// thread-pool timer, so it works while the window is minimized; the end itself runs on the UI thread).
/// </summary>
public sealed class SessionActions
{
    public const string WriterBusyMessage =
        "AFMF сейчас меняет другая программа: идёт проверка allyflow-diag или запущен второй экземпляр Ally Flow " +
        "(занят системный замок Local\\AllyFlow.AfmfWriter). Дождитесь окончания проверки и повторите.";

    private readonly AppState _state;
    private readonly JournalService _journal;
    private readonly AfmfWriterLock _writer;
    private readonly DispatcherQueue? _ui;
    private readonly SessionExitWatcher? _exitWatcher;

    /// <summary>Must be created on the UI thread: game-exit handling is marshalled back to it.</summary>
    public SessionActions(AppState state, JournalService journal, AfmfWriterLock writer)
    {
        _state = state;
        _journal = journal;
        _writer = writer;
        _ui = DispatcherQueue.GetForCurrentThread();

        // Dev stubs keep sessions in memory only and have no process identity to check; nothing to watch there.
        if (AppServices.Sessions is SessionManager sm)
        {
            _exitWatcher = new SessionExitWatcher(sm);
            _exitWatcher.GameExited += (_, j) => OnUi(() => OnGameExited(j));
        }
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
            Sync("восстановление после сбоя");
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

        if (result == SessionApplyResult.VerifyFailed && JournalReadError() is { } readError)
        {
            Fail(game, readError);
            Sync();
            return result;
        }

        _journal.Info($"Применение «{Texts.Mode(profile.Mode)}» для {game.DisplayName} (PID {processId}): {Texts.ApplyResult(result)}.");
        Sync($"режим «{Texts.Mode(profile.Mode)}» для {game.DisplayName}");
        return result;
    }

    /// <summary>
    /// Manual switch («Включить AFMF» / «Выключить AFMF»). Permanent: no session journal and no running game needed, and
    /// nothing restores it on game exit or app exit. An active temporary session (a comparison run) is ended first with
    /// the usual restore rule, so its later restore can never undo this choice. The value is verified by reading it back.
    /// </summary>
    public AfmfSwitchResult SetAfmf(bool enabled, string trigger)
    {
        bool? initial = FrameGenStatus.ReadDriver().Enabled;
        if (!_writer.TryAcquire())
        {
            _journal.Warn($"AFMF не переключён ({trigger}): {WriterBusyMessage}");
            return new AfmfSwitchResult(AfmfSwitchOutcome.Busy, enabled, initial, initial, null);
        }

        AfmfSwitchResult result;
        try
        {
            if (AppServices.Sessions.GetActiveSession() is not null)
            {
                SessionRestoreResult end = AppServices.Sessions.EndSession();
                _journal.Info($"Временная сессия завершена перед ручным переключением AFMF: {Texts.RestoreResult(end)}.");
            }
            result = AfmfSwitch.Set(AppServices.FluidMotion, enabled);
            // The session restore may already have put the requested value in place.
            if (result.Outcome == AfmfSwitchOutcome.AlreadySet && initial is { } was && was != enabled)
                result = result with { Outcome = AfmfSwitchOutcome.Changed, Before = was };
        }
        catch (Exception ex)
        {
            _journal.Error($"Переключение AFMF не удалось ({trigger}): {ex.Message}");
            result = new AfmfSwitchResult(AfmfSwitchOutcome.VerifyFailed, enabled, initial, null, null);
        }
        finally
        {
            Sync(trigger, initial); // releases the writer lock: no session remains
        }

        string wanted = enabled ? "включён" : "выключен";
        switch (result.Outcome)
        {
            case AfmfSwitchOutcome.Changed:
                _journal.Info($"AFMF {wanted} вручную ({trigger}). Драйвер подтвердил значение, оно останется до следующего переключения.");
                break;
            case AfmfSwitchOutcome.AlreadySet:
                _journal.Info($"AFMF уже был {wanted} ({trigger}).");
                break;
            default:
                _journal.Error($"AFMF не {wanted} ({trigger}): {Texts.SwitchResult(result, DateTimeOffset.Now, _state.Afmf.Problem)}");
                break;
        }
        return result;
    }

    /// <summary>
    /// «Настроить AFMF для 25–30 к/с» (<paramref name="lowFps"/> true) and its restore. Writes the AFMF 2.1 options, which
    /// are system-wide and permanent like the AFMF switch, under the writer lock, and verifies them by reading back. The
    /// values found before the first change are kept in the settings, so the restore puts them back even after a restart
    /// of Ally Flow; without them it puts back AMD's defaults. The algorithm option is never written.
    /// </summary>
    public AfmfTuningResult SetLowFpsTuning(bool lowFps, string trigger)
    {
        AfmfTuning? saved = AppServices.Settings.Current.AfmfTuningBeforeLowFps;
        AfmfTuning desired = lowFps ? AfmfTuning.LowFps : (saved ?? AfmfTuning.Defaults) with { Algorithm = null };
        if (AppServices.FluidMotion is not IAfmfTuner tuner)
            return new AfmfTuningResult(AfmfTuningOutcome.NotSupported, null, null, null, desired);
        if (!_writer.TryAcquire())
        {
            _journal.Warn($"Настройки AFMF 2.1 не изменены ({trigger}): {WriterBusyMessage}");
            return new AfmfTuningResult(AfmfTuningOutcome.Busy, null, null, null, desired);
        }

        AfmfTuningResult r;
        try
        {
            r = AfmfTuningSwitch.Apply(tuner, desired);
        }
        catch (Exception ex)
        {
            _journal.Error($"Настройки AFMF 2.1 не изменены ({trigger}): {ex.Message}");
            r = new AfmfTuningResult(AfmfTuningOutcome.Failed, null, null, null, desired);
        }
        finally
        {
            Sync(); // releases the writer lock unless a comparison session holds it
        }

        // Keep what stood before the first change; forget it once it is back in place.
        if (lowFps && r.Outcome == AfmfTuningOutcome.Changed && saved is null && r.Before is { } before)
            SaveTuningBackup(before with { Algorithm = null, AlgorithmSupported = false });
        else if (!lowFps && r.Succeeded && saved is not null)
            SaveTuningBackup(null);

        string missing = Texts.MissingOptions(r);
        string note = missing.Length > 0 ? $" Нет в драйвере: {missing}." : "";
        switch (r.Outcome)
        {
            case AfmfTuningOutcome.Changed when lowFps:
                _journal.Info($"AFMF 2.1 настроен для 25–30 к/с ({trigger}): {Texts.Tuning(r.After!, true)}. " +
                              $"Было: {Texts.Tuning(r.Before!, true)}.{note}");
                break;
            case AfmfTuningOutcome.Changed:
                _journal.Info($"Настройки AFMF 2.1 возвращены ({trigger}, {(saved is null ? "значения AMD по умолчанию" : "значения до Ally Flow")}): " +
                              $"{Texts.Tuning(r.After!, true)}.");
                break;
            case AfmfTuningOutcome.AlreadySet:
                _journal.Info($"Настройки AFMF 2.1 уже стояли ({trigger}): {Texts.Tuning(r.Before!, true)}.{note}");
                break;
            case AfmfTuningOutcome.NotSupported:
                _journal.Warn($"Настройки AFMF 2.1 недоступны ({trigger}): драйвер не даёт их менять (нет IADLX3DAMDFluidMotionFrames1 " +
                              "или ни одной из настроек).");
                break;
            case AfmfTuningOutcome.Failed:
                _journal.Error($"Драйвер не подтвердил настройки AFMF 2.1 ({trigger}). Просили: {Texts.Tuning(desired)}; сейчас: " +
                               (r.After is { } now ? Texts.Tuning(now, true) : "не читается") + ".");
                break;
        }
        return r;
    }

    private static void SaveTuningBackup(AfmfTuning? value)
    {
        var s = AppServices.Settings.Current.Clone();
        s.AfmfTuningBeforeLowFps = value;
        AppServices.Settings.Save(s);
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

        if (result == SessionRestoreResult.Failed && JournalReadError() is { } readError)
            _journal.Error("Восстановление: " + readError);
        else if (result == SessionRestoreResult.Failed) _journal.Error("Восстановление: " + Texts.RestoreResult(result) + ".");
        else _journal.Info("Восстановление: " + Texts.RestoreResult(result) + ".");
        Sync("возврат исходной настройки после сессии");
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
        Sync("быстрое отключение: " + trigger);
    }

    public void EndSessionOnExit()
    {
        _exitWatcher?.Dispose();
        if (AppServices.Sessions.GetActiveSession() is not null) EndSession();
        _writer.Release();
    }

    /// <summary>UI thread. The watched game exited: end its session if it is still the active one.</summary>
    private void OnGameExited(SessionJournal exited)
    {
        ActiveSessionInfo? s = AppServices.Sessions.GetActiveSession();
        if (s is null || s.ProcessId != exited.ProcessId ||
            !string.Equals(s.GameKey, exited.GameKey, StringComparison.OrdinalIgnoreCase))
        {
            Sync(); // already ended or replaced by another Apply
            return;
        }

        string name = _state.FindGame(exited.GameKey)?.DisplayName ?? exited.GameKey;
        _journal.Info($"Игра {name} (PID {exited.ProcessId}) завершилась. Сессия завершается автоматически.");
        SessionRestoreResult r = EndSession();
        if (r == SessionRestoreResult.Failed)
            _journal.Warn($"Сессию {name} не удалось завершить: журнал сессии сохранён, восстановление повторится " +
                          "при следующем применении профиля, при выходе из Ally Flow или при следующем запуске.");
    }

    private void OnUi(Action a)
    {
        if (_ui is null || _ui.HasThreadAccess) a();
        else _ui.TryEnqueue(() => a());
    }

    /// <summary>Russian message if the last journal read failed (file locked or no access), else null.</summary>
    private static string? JournalReadError()
    {
        if (AppServices.Sessions is not SessionManager { LastJournalError: { } err } sm) return null;
        return $"Файл журнала сессии не читается ({sm.JournalPath}): {err}. Журнал сохранён, AFMF не трогали. " +
               "Закройте программу, которая держит файл (антивирус, синхронизация), и повторите.";
    }

    /// <summary>
    /// Updates UI state from the manager and holds the writer lock exactly while a session exists.
    /// With <paramref name="afmfTrigger"/> it also re-reads AFMF and credits a change to that app action.
    /// </summary>
    private void Sync(string? afmfTrigger = null, bool? afmfBefore = null)
    {
        _state.RefreshSession();
        if (afmfTrigger is not null) _state.NoteAfmfAction(afmfTrigger, afmfBefore);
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
            RecoveryResult.Failed when sm.LastJournalError is { } err =>
                $"файл журнала сессии не читается ({err}), журнал сохранён, повторим при следующем запуске",
            RecoveryResult.Failed => "не удалось прочитать или вернуть AFMF, повторим при следующем запуске",
            RecoveryResult.CorruptJournalDiscarded => $"журнал сессии повреждён и отложен в сторону ({sm.LastCorruptJournalBackup})",
            _ => "выполнена",
        };
    }
}
