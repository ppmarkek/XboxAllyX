using System.Collections.ObjectModel;
using AllyFlow.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllyFlow.App.ViewModels;

public sealed class JournalViewModel : ObservableObject
{
    private string _status = "";

    public JournalViewModel()
    {
        AppServices.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.ActiveSession) or nameof(AppState.ActiveSessionName)) RaiseSession();
        };
    }

    public ObservableCollection<JournalEntry> Entries => AppServices.Journal.Entries;
    public string JournalPath => "Файл журнала: " + AppServices.Journal.FilePath;

    public bool HasSession => AppServices.State.ActiveSession is not null;

    public string SessionText
    {
        get
        {
            var s = AppServices.State.ActiveSession;
            if (s is null) return "Активной сессии нет. AFMF, переключённый кнопкой «Включить AFMF» или «Выключить AFMF», остаётся как есть: его ничто не откатывает.";
            return $"{AppServices.State.ActiveSessionName} (PID {s.ProcessId})\n" +
                   $"AFMF в сессии: {OnOff(s.AppliedAfmfEnabled)} · исходно: {OnOff(s.OriginalAfmfEnabled)}\n" +
                   $"Сессия начата {s.StartedAt.ToLocalTime():dd.MM HH:mm:ss}";
        }
    }

    private static string OnOff(bool v) => v ? "включён" : "выключен";

    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public void Restore()
    {
        var r = AppServices.Actions.EndSession();
        Status = "Восстановление: " + Texts.RestoreResult(r) + ".";
    }

    public void Emergency()
    {
        AppServices.Actions.EmergencyDisable("кнопка в приложении");
        Status = "AFMF выключен, сессия завершена.";
    }

    public void Recover()
    {
        AppServices.Actions.RecoverUnfinishedSession();
        Status = "Проверка незавершённой сессии выполнена, результат в журнале.";
    }

    public void RaiseSession()
    {
        OnPropertyChanged(nameof(HasSession));
        OnPropertyChanged(nameof(SessionText));
    }
}
