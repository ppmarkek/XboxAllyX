using System.Globalization;
using AllyFlow.App.Native;
using AllyFlow.App.Services;
using AllyFlow.Core.Adlx;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Sessions;
using AllyFlow.Metrics.Frames;
using AllyFlow.Metrics.PresentMon;
using Microsoft.UI.Xaml.Media;

namespace AllyFlow.App.ViewModels;

public sealed partial class GameCardViewModel
{
    private static readonly TimeSpan CheckDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AmdFpsInterval = TimeSpan.FromMilliseconds(500);
    private const int KeptCheckFiles = 5;

    private CancellationTokenSource? _probe;
    private string? _headline, _detail, _evidence;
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
        _ => "Запустите игру и нажмите «Проверить генерацию». Ally Flow свернётся: перейдите в игру и просто играйте 5 секунд. " +
             "Проверка не меняет настройки.",
    };
    public SolidColorBrush CheckColor => new(
        _confirmed || (_headline is null && AfmfState == FrameGenState.Working) ? Microsoft.UI.Colors.LightGreen :
        Checking ? Microsoft.UI.Colors.LightBlue :
        _headline is null && AfmfState == FrameGenState.Off ? Microsoft.UI.Colors.LightGray :
        Microsoft.UI.Colors.Gold);

    /// <summary>Numbers behind the last check result (frames, AMD counter, timings, saved file); empty before a check.</summary>
    public string CheckEvidence => _evidence ?? "";
    public bool HasCheckEvidence => !string.IsNullOrEmpty(_evidence);

    /// <summary>The check failed only for lack of administrator rights, and «Да» in a UAC prompt would fix it.</summary>
    public bool NeedsElevation => _needsElevation && !Checking;

    private void Report(string? title, string? detail, bool confirmed = false, bool needsElevation = false, string? evidence = null)
    {
        (_headline, _detail, _confirmed, _needsElevation, _evidence) = (title, detail, confirmed, needsElevation, evidence);
        foreach (var name in new[] { nameof(CheckLabel), nameof(CanCheck), nameof(CheckTitle), nameof(CheckDetails),
                     nameof(CheckColor), nameof(NeedsElevation), nameof(CanSwitchAfmf), nameof(CanSwitchLowFps), nameof(CheckEvidence),
                     nameof(HasCheckEvidence) })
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
            if (AppServices.PresentMon is not { } shared || shared.ResolveExecutable() is null)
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
            DateTimeOffset? gameStarted = StartTimeOf(process);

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
            Report("Проверяем кадры", "Играйте 5 секунд как обычно: идите вперёд, плавно поворачивайте камеру.");

            // A dedicated runner keeps the CSV, so the raw data of the last checks can be sent for diagnosis.
            PruneChecks();
            var runner = new PresentMonRunner(new PresentMonOptions { KeepCsv = true, WorkDirectory = AppPaths.ChecksDir });
            // Third source: the driver's own frame-type reports, recorded next to PresentMon into an .etl file.
            var (trace, traceError) = await FrameTypeTrace.StartAsync(
                Path.Combine(AppPaths.ChecksDir, $"frametypes-{Guid.NewGuid():N}.etl"), cts.Token);
            using var stopSampling = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var amdTask = AppServices.FluidMotion is AdlxFluidMotionController adlx
                ? SampleAmdFpsAsync(adlx, stopSampling.Token)
                : Task.FromResult(new List<int>());
            FrameCapture capture;
            string? etl = null;
            try
            {
                capture = await runner.CaptureAsync(pid, CheckDuration, cts.Token);
            }
            finally
            {
                stopSampling.Cancel();
                if (trace is not null) (etl, traceError) = await trace.StopAsync();
            }
            var amdFps = await amdTask;
            cts.Token.ThrowIfCancellationRequested();
            if (process.HasExited) { Report("Игра закрыта", "Проверка прервана."); return; }

            DriverFrameReport? driver = null;
            if (etl is { } etlFile)
            {
                var read = await Task.Run(() => (Frames: EtlFrameTypeReader.Read(etlFile, pid, out var readError), Error: readError));
                (driver, traceError) = (read.Frames, read.Error);
            }

            var probe = AfmfProbe.Analyze(capture, pid, amdFps, driver);
            var now = DateTimeOffset.Now;
            DateTimeOffset? afmfOn = AppServices.State.LastAfmfChange is { Origin: AfmfChangeOrigin.App, Enabled: true } c ? c.At : null;
            bool startedBeforeAfmf = gameStarted is { } gs && afmfOn is { } on && gs < on;
            string file = KeepCheckFile(runner.LastCsvPath, now, game.DisplayName);
            KeepCheckFile(etl, now, game.DisplayName);
            ReadTuning(); // the evidence names the AFMF 2.1 options the check ran with
            string evidence = Evidence(probe, amdFps.Count, gameStarted, afmfOn, file, traceError, TuningEvidence());
            ReportVerdict(probe, now, game.DisplayName, startedBeforeAfmf, gameStarted, evidence);
            AppServices.Journal.Info($"{game.DisplayName}: проверка AFMF — {CheckTitle}. {CheckDetails} {evidence}");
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
            Report(_headline, _detail, _confirmed, _needsElevation, _evidence);
            if (minimized && !cts.IsCancellationRequested) App.MainWindow?.ReturnFromCheck();
        }
    }

    private void ReportVerdict(AfmfProbe p, DateTimeOffset now, string game, bool startedBeforeAfmf, DateTimeOffset? gameStarted,
        string evidence)
    {
        string when = now.ToLocalTime().ToString("HH:mm:ss", Texts.Ru);
        string gameFps = Fps(p.GameFps);
        // Under 50 fps the frame rate is the likeliest reason for missing frames: it goes before the other causes.
        string? lowFps = LowFpsAdvice(p.GameFps, gameStarted);
        string reasons = lowFps is null
            ? Hints(p, startedBeforeAfmf)
            : lowFps + "\nДругие возможные причины:\n" + Hints(p, startedBeforeAfmf);
        switch (p.Verdict)
        {
            case AfmfVerdict.NoFrames:
                Report("Нет кадров игры", "Вернитесь в игровой процесс (не меню и не пауза) и повторите проверку.", evidence: evidence);
                return;

            case AfmfVerdict.Labelled:
                Confirm("✓ Генерация AFMF работает", $"{when} · {game} · за 5 с кадров AMD AFMF: {p.AfmfRows} из {p.Rows}.");
                return;

            case AfmfVerdict.DriverReported:
                Confirm("✓ Генерация AFMF работает",
                    $"{when} · {game} · драйвер AMD сообщил о {p.Driver!.Afmf} кадрах AFMF за 5 с" +
                    (p.Presents > 0 ? $", игра нарисовала {p.Presents}." : "."));
                return;

            case AfmfVerdict.Inserted:
                Confirm("✓ AFMF добавляет кадры",
                    (p.Driver is { Repeated: > 0 } d
                        ? $"{when} · драйвер AMD сообщил о {d.Repeated} повторённых кадрах за 5 с."
                        : $"{when} · драйвер выводил каждый кадр игры в среднем {Num(p.RowsPerPresent, "0.0")} раза.") +
                    " Новых промежуточных кадров нет: при быстром движении AFMF повторяет кадр. Проверьте ещё раз при плавном движении." +
                    (_tuning is { FastMotionResponse: AfmfFastMotionResponse.RepeatFrames }
                        ? " Чтобы вместо повторов были смешанные кадры, нажмите «Настроить AFMF для 25–30 к/с»."
                        : ""));
                return;

            case AfmfVerdict.CounterShowsMore:
                Confirm("✓ Генерация AFMF работает",
                    $"{when} · счётчик AMD: {Fps(p.AmdFps)} к/с на экране, игра рисует {gameFps} к/с.");
                return;

            case AfmfVerdict.DriverReportsNone:
                Report(lowFps is null ? "Генерация не работает" : "Генерации нет, у игры меньше 50 к/с",
                    $"{when} · драйвер AMD сообщил о {p.Driver!.FrameEvents} кадрах игры за 5 с, и ни один из них не создан AFMF. " +
                    "Настройка AFMF включена, но в этой игре он кадры не генерирует.\n" + reasons, evidence: evidence);
                return;

            case AfmfVerdict.CounterShowsSame:
                Report(lowFps is null ? "Похоже, генерация не работает" : "Похоже, генерации нет, у игры меньше 50 к/с",
                    $"{when} · счётчик AMD показывает {Fps(p.AmdFps)} к/с, столько же, сколько рисует игра ({gameFps} к/с). " +
                    "При работающем AFMF он примерно вдвое выше. Настройка AFMF включена, но в этой игре кадры, похоже, не генерируются.\n" +
                    reasons, evidence: evidence);
                return;

            default:
                Report("Не удалось подтвердить генерацию",
                    $"{when} · игра рисует {gameFps} к/с. " +
                    (p.Driver switch
                    {
                        { FrameEvents: 0 } => "Драйвер AMD не присылает отчёты о кадрах",
                        { } few => $"Драйвер AMD прислал слишком мало отчётов о кадрах ({few.FrameEvents})",
                        null => "Драйвер AMD не сообщил PresentMon, какие кадры сгенерированы",
                    }) +
                    (p.AmdSamples == 0 ? ", а счётчик FPS AMD для этой игры недоступен" : "") +
                    ". Это не значит, что AFMF не работает. Посмотрите, стало ли движение плавнее, или включите FPS в оверлее AMD: " +
                    "при работающем AFMF он примерно вдвое выше. Если генерация видна, нажмите «Отметить: AFMF работает».\n" +
                    "Если плавнее не стало:\n" + reasons, evidence: evidence);
                return;
        }

        void Confirm(string title, string detail)
        {
            _framesSeenAt = now;
            UpdateAfmf();
            Report(title, detail, confirmed: true, evidence: evidence);
        }
    }

    /// <summary>Why AFMF can be on in the driver and still generate nothing, most likely causes first.</summary>
    private static string Hints(AfmfProbe p, bool startedBeforeAfmf)
    {
        var lines = new List<string>();
        if (startedBeforeAfmf)
            lines.Add("Игра запущена раньше, чем включили AFMF. Перезапустите игру и проверьте снова.");
        if (p.OtherGeneratedRows > 0)
            lines.Add($"PresentMon видит кадры другой генерации ({p.OtherGeneratedRows}): похоже, включена генерация кадров в меню игры. Выключите её.");
        if (p.PresentMode?.StartsWith("Composed", StringComparison.OrdinalIgnoreCase) == true)
            lines.Add($"Игра выводится через рабочий стол ({p.PresentMode}). Включите полноэкранный режим в меню игры.");
        if (!startedBeforeAfmf)
            lines.Add("Если игру запустили до включения AFMF, перезапустите её.");
        lines.Add("Выключите оверлеи с FPS (монитор Armoury Crate SE, Xbox Game Bar и другие): по данным ASUS они мешают AFMF.");
        lines.Add("В AMD Software: Adrenalin откройте Игры → эта игра и включите AMD Fluid Motion Frames: у игры может быть свой профиль. " +
                  "В профиле игры в Armoury Crate SE AFMF тоже должен быть включён.");
        lines.Add("Игра должна быть на DirectX 11/12, Vulkan или OpenGL, VSync в игре выключен. Некоторые игры сами включают VSync " +
                  "или ограничивают FPS (например, Elden Ring), в них AFMF не работает.");
        return string.Join("\n", lines.Select(l => "• " + l));
    }

    private static string Evidence(AfmfProbe p, int amdAttempts, DateTimeOffset? gameStarted, DateTimeOffset? afmfOn, string file,
        string? traceError, string tuning)
    {
        var parts = new List<string>
        {
            $"строк PresentMon {p.Rows}, из них AMD AFMF {p.AfmfRows}" + (p.OtherGeneratedRows > 0 ? $", другой генерации {p.OtherGeneratedRows}" : ""),
            $"кадров игры {p.Presents} ({Fps(p.GameFps)} к/с), показов на кадр {Num(p.RowsPerPresent, "0.00")}",
            p.Driver is { } d
                ? $"отчёты драйвера: AFMF {d.Afmf}, обычных {d.Original}, повторов {d.Repeated}, других {d.Other} (событий в записи {d.TotalEvents})"
                : "отчёты драйвера: не записаны" + (traceError is null ? "" : $" ({traceError})"),
            p.AmdFps is { } amd ? $"счётчик AMD {Fps(amd)} к/с ({p.AmdSamples} из {amdAttempts} замеров)" : $"счётчик AMD: нет данных ({p.AmdSamples} из {amdAttempts})",
            "вывод: " + (p.PresentMode ?? "—") + (p.HasFrameTypeColumn ? "" : ", без FrameType"),
            tuning,
        };
        if (gameStarted is { } gs) parts.Add($"игра запущена в {gs.ToLocalTime().ToString("HH:mm:ss", Texts.Ru)}");
        if (afmfOn is { } on) parts.Add($"AFMF включён в {on.ToLocalTime().ToString("HH:mm:ss", Texts.Ru)}");
        if (file.Length > 0) parts.Add("файл " + file);
        return "Данные проверки: " + string.Join("; ", parts) + ".";
    }

    /// <summary>
    /// AMD driver FPS every 500 ms while PresentMon records. Empty when the driver reports none (game not full screen).
    /// The native call blocks, so it runs on the thread pool.
    /// </summary>
    private static async Task<List<int>> SampleAmdFpsAsync(AdlxFluidMotionController adlx, CancellationToken stop)
    {
        var values = new List<int>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                values.Add(await Task.Run(() => adlx.TryGetCurrentFps() ?? 0, stop).ConfigureAwait(false));
                await Task.Delay(AmdFpsInterval, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        return values;
    }

    /// <summary>Renames a kept check file to check-time-game.ext and keeps the newest files only. Returns the path or "".</summary>
    private static string KeepCheckFile(string? source, DateTimeOffset at, string game)
    {
        if (source is null || !File.Exists(source)) return "";
        try
        {
            string safe = string.Concat(game.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or ' ')).Trim();
            if (safe.Length > 40) safe = safe[..40];
            string target = Path.Combine(AppPaths.ChecksDir,
                $"check-{at.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}{(safe.Length > 0 ? "-" + safe : "")}" +
                Path.GetExtension(source));
            File.Move(source, target, overwrite: true);
            PruneChecks();
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return source;
        }
    }

    /// <summary>Keeps the newest check files of each kind; also removes files left by checks that failed half-way.</summary>
    private static void PruneChecks()
    {
        try
        {
            if (!Directory.Exists(AppPaths.ChecksDir)) return;
            var dir = new DirectoryInfo(AppPaths.ChecksDir);
            foreach (var pattern in new[] { "*.csv", "*.etl" })
                foreach (var old in dir.GetFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptCheckFiles))
                    old.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    private static DateTimeOffset? StartTimeOf(System.Diagnostics.Process process)
    {
        try { return new DateTimeOffset(process.StartTime); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null; // protected process (anti-cheat): the start time is not readable
        }
    }

    private static string Fps(double? v) => v is { } x ? x.ToString("0.#", Texts.Ru) : "—";
    private static string Num(double? v, string format) => v is { } x ? x.ToString(format, Texts.Ru) : "—";
}
