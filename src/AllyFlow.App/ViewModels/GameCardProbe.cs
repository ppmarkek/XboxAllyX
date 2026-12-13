using AllyFlow.App.Native;
using AllyFlow.App.Services;
using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.Frames;
using AllyFlow.Metrics.PresentMon;
using Microsoft.UI.Xaml.Media;

namespace AllyFlow.App.ViewModels;

public sealed partial class GameCardViewModel
{
    private CancellationTokenSource? _probe;
    private string? _headline, _detail;
    private bool _confirmed;
    public bool Checking => _probe is not null;
    public bool CanCheck => !Checking;
    public string CheckLabel => Checking ? "Проверяем…" : "Проверить генерацию";
    public string CheckTitle => _headline ?? AfmfState switch
    {
        FrameGenState.Off => "AFMF выключен в драйвере",
        FrameGenState.Unavailable => "Нет связи с AFMF",
        _ => "Генерация ещё не проверена"
    };
    public string CheckDetails => _detail ??
        "Ally Flow свернётся. Перейдите в игру и двигайте камерой 5 секунд. Проверка не меняет настройки.";
    public SolidColorBrush CheckColor => new(_confirmed ? Microsoft.UI.Colors.LightGreen :
        Checking ? Microsoft.UI.Colors.LightBlue : Microsoft.UI.Colors.Gold);

    private void Report(string? title, string? detail, bool confirmed = false)
    {
        (_headline, _detail, _confirmed) = (title, detail, confirmed);
        foreach (var name in new[] { nameof(CheckLabel), nameof(CanCheck), nameof(CheckTitle),
                     nameof(CheckDetails), nameof(CheckColor) }) OnPropertyChanged(name);
    }

    public void ClearProbe()
    {
        _probe?.Cancel();
        Report(null, null);
    }

    private static bool InGame(int pid)
    {
        Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out var current);
        return current == pid;
    }

    public async Task CheckGenerationAsync()
    {
        if (Checking || Game is not { } game) return;
        bool minimized = false;
        using var cts = new CancellationTokenSource();
        try
        {
            RefreshDriver();
            if (AppServices.Compare.IsRunning)
            {
                Report("Уже идёт замер", "Повторите проверку, когда замер закончится.");
                return;
            }
            var target = WindowProcessEnumerator.FindRunning(game.Key);
            if (target is null)
            {
                Report("Игра не найдена", $"Запустите «{game.DisplayName}» и проверьте, что выбрано окно игры, а не лаунчер.");
                return;
            }
            if (AppServices.PresentMon is not { } runner || runner.ResolveExecutable() is null)
            {
                Report("Проверка недоступна", "Нет PresentMon. Проверьте статус AFMF в оверлее AMD.");
                return;
            }
            if (!PresentMonRunner.HasCaptureRights(out _))
            {
                Report("Нет доступа к кадрам", "Проверьте AFMF в оверлее AMD. Для автоматической проверки PresentMon нужны права группы «Пользователи журналов производительности» или запуск от администратора.");
                return;
            }
            var pid = target.ProcessId;
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            if (process.HasExited) { Report("Игра закрыта", "Запустите игру повторно."); return; }
            _probe = cts;
            Report("Ожидаем игру", game.DisplayName);
            AppServices.State.RequestMinimize();
            minimized = true;
            for (int i = 0; i < 60 && !InGame(pid) && !process.HasExited; i++)
                await Task.Delay(200, cts.Token);
            if (!InGame(pid) || process.HasExited)
            {
                Report("Игра не на переднем плане", "Повторите проверку и откройте игру в течение 12 секунд.");
                return;
            }
            Report("Проверяем кадры", "Двигайте камерой в игре 5 секунд.");
            var capture = await runner.CaptureAsync(pid, TimeSpan.FromSeconds(5), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (process.HasExited) { Report("Игра закрыта", "Проверка прервана."); return; }
            var result = AfmfProbe.Read(capture, pid);
            var when = DateTime.Now.ToString("HH:mm:ss");
            if (result.Generated > 0)
                Report("✓ Генерация AFMF работала", $"{when} · {game.DisplayName} · за 5 с обнаружено кадров AMD AFMF: {result.Generated}.", true);
            else if (result.Total == 0)
                Report("Нет кадров игры", "Вернитесь в игровой процесс и повторите проверку.");
            else
                Report("Генерация не подтверждена", $"{when} · " +
                    (result.HasLabels ? "Кадров с меткой AMD AFMF нет." : "Драйвер не передал типы кадров.") +
                    " Проверьте AFMF в оверлее AMD. Встроенная генерация игры проверяется отдельно.");
            AppServices.Journal.Info($"{game.DisplayName}: {CheckTitle}. {CheckDetails}");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                AppServices.Journal.Error(ex.ToString());
                Report("Проверка не завершена", ex is PresentMonException e ? Texts.CaptureError(e) : "Проверьте журнал и повторите попытку.");
            }
        }
        finally
        {
            _probe = null;
            Report(_headline, _detail, _confirmed);
            if (minimized && !cts.IsCancellationRequested) App.MainWindow?.ReturnFromCheck();
        }
    }
}
