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
    private bool _needsElevation;
    public bool Checking => _probe is not null;
    public bool CanCheck => !Checking;
    public string CheckLabel => Checking ? "Проверяем…" : "Проверить генерацию";
    public string CheckTitle => _headline ?? AfmfState switch
    {
        FrameGenState.Off => "Генерация выключена",
        FrameGenState.Unavailable => "Нет связи с AFMF",
        FrameGenState.Working => "✓ Генерация AFMF работает",
        _ => "Генерация ещё не проверена"
    };
    public string CheckDetails => _detail ?? AfmfState switch
    {
        FrameGenState.Off => "Включите AFMF кнопкой выше, запустите игру и нажмите «Проверить генерацию».",
        FrameGenState.Unavailable => "Ally Flow не может прочитать AFMF из драйвера. Статус генерации видно в оверлее AMD (Alt+R).",
        _ => "Запустите игру и нажмите «Проверить генерацию». Ally Flow свернётся: перейдите в игру и двигайте камерой " +
             "5 секунд. Проверка не меняет настройки.",
    };
    public SolidColorBrush CheckColor => new(
        _confirmed || (_headline is null && AfmfState == FrameGenState.Working) ? Microsoft.UI.Colors.LightGreen :
        Checking ? Microsoft.UI.Colors.LightBlue :
        _headline is null && AfmfState == FrameGenState.Off ? Microsoft.UI.Colors.LightGray :
        Microsoft.UI.Colors.Gold);

    /// <summary>The check failed only for lack of administrator rights, and «Да» in a UAC prompt would fix it.</summary>
    public bool NeedsElevation => _needsElevation && !Checking;

    private void Report(string? title, string? detail, bool confirmed = false, bool needsElevation = false)
    {
        (_headline, _detail, _confirmed, _needsElevation) = (title, detail, confirmed, needsElevation);
        foreach (var name in new[] { nameof(CheckLabel), nameof(CanCheck), nameof(CheckTitle),
                     nameof(CheckDetails), nameof(CheckColor), nameof(NeedsElevation), nameof(CanSwitchAfmf) })
            OnPropertyChanged(name);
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

    /// <summary>Restarts Ally Flow with administrator rights and reopens this game's card. Windows asks first.</summary>
    public void RestartElevated()
    {
        var r = Elevation.RestartElevated(Game?.Key, out string? error);
        if (r == Elevation.RelaunchResult.Declined)
            Report("Права не получены", "В запросе Windows выбрано «Нет». Без прав администратора PresentMon не видит кадры.",
                needsElevation: true);
        else if (r == Elevation.RelaunchResult.Failed)
            Report("Не удалось перезапустить", "Перезапустите Ally Flow вручную и выберите «Да» в запросе Windows. " + error,
                needsElevation: true);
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
            if (AppServices.State.Afmf.Enabled == false)
            {
                Report("AFMF выключен в драйвере", "Сначала нажмите «Включить AFMF», затем проверьте генерацию.");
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
                Report("Проверка недоступна", "Нет PresentMon. Проверьте статус AFMF в оверлее AMD (Alt+R).");
                return;
            }
            if (!PresentMonRunner.HasCaptureRights(out _))
            {
                if (Elevation.CanElevate)
                    Report("Нужны права администратора",
                        "PresentMon видит кадры игры только с правами администратора. Нажмите «Перезапустить с правами администратора» " +
                        "и выберите «Да» в запросе Windows: карточка этой игры откроется снова.", needsElevation: true);
                else
                    Report("Нет доступа к кадрам", Texts.CaptureRightsMissing);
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
            var now = DateTimeOffset.Now;
            var when = now.ToLocalTime().ToString("HH:mm:ss");
            if (result.Generated > 0)
            {
                _framesSeenAt = now;
                UpdateAfmf();
                Report("✓ Генерация AFMF работает",
                    $"{when} · {game.DisplayName} · за 5 с кадров AMD AFMF: {result.Generated} из {result.Total}.", true);
            }
            else if (result.Total == 0)
                Report("Нет кадров игры", "Вернитесь в игровой процесс (не меню паузы) и повторите проверку.");
            else if (!result.HasLabels)
                Report("Генерация не подтверждена",
                    $"{when} · Драйвер не передал типы кадров. Проверьте статус AFMF в оверлее AMD (Alt+R).");
            else
                Report("Генерация не работает", $"{when} · Кадров AMD AFMF нет, хотя AFMF включён в драйвере. " + NoFramesHints);
            AppServices.Journal.Info($"{game.DisplayName}: {CheckTitle}. {CheckDetails}");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                AppServices.Journal.Error(ex.ToString());
                Report("Проверка не завершена", ex is PresentMonException e ? Texts.CaptureError(e) : "Проверьте журнал и повторите попытку.",
                    needsElevation: ex is PresentMonException { Kind: PresentMonErrorKind.AccessDenied } && Elevation.CanElevate);
            }
        }
        finally
        {
            _probe = null;
            Report(_headline, _detail, _confirmed, _needsElevation);
            if (minimized && !cts.IsCancellationRequested) App.MainWindow?.ReturnFromCheck();
        }
    }

    /// <summary>Why AFMF can be on in the driver and still generate nothing.</summary>
    private const string NoFramesHints =
        "Проверьте: игра на весь экран (полноэкранный или безрамочный режим); VSync в игре выключен; выключены оверлеи с FPS " +
        "(Xbox Game Bar, монитор Armoury Crate SE); в игре выключена её собственная генерация кадров; игра на DirectX 11/12, " +
        "Vulkan или OpenGL. Если игру запустили до включения AFMF, перезапустите её. Профиль игры в Armoury Crate SE " +
        "или в AMD Software может выключать AFMF для этой игры.";
}
