using AllyFlow.App.DevServices;
using AllyFlow.App.ViewModels;
using AllyFlow.Core.Adlx;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Power;
using AllyFlow.Core.Profiles;
using AllyFlow.Core.Sessions;
using AllyFlow.Metrics;
using AllyFlow.Metrics.PresentMon;
using AllyFlow.Metrics.Sensors;
using Microsoft.UI.Dispatching;

namespace AllyFlow.App.Services;

/// <summary>
/// Composition root of the app. Pages and view models depend only on the contracts from AllyFlow.Core.Contracts.
/// Real Core/Metrics services by default; in-memory stubs from DevServices only with ALLYFLOW_DEV_SERVICES=1.
/// </summary>
public static class AppServices
{
    public const string DevServicesEnvVar = "ALLYFLOW_DEV_SERVICES";

    public static IFluidMotionController FluidMotion { get; private set; } = null!;
    public static IProfileStore Profiles { get; private set; } = null!;
    public static ISessionManager Sessions { get; private set; } = null!;
    public static IFrameMetricsSampler Metrics { get; private set; } = null!;
    public static PowerSourceMonitor Power { get; private set; } = null!;
    public static AfmfWriterLock WriterLock { get; private set; } = null!;

    /// <summary>PresentMon runner when real services are used; null with dev stubs.</summary>
    public static PresentMonRunner? PresentMon { get; private set; }

    /// <summary>True while the in-memory stubs from DevServices are wired in. Shows a banner in the UI.</summary>
    public static bool UsesDevServices { get; private set; }

    public static JournalService Journal { get; private set; } = null!;
    public static SettingsService Settings { get; private set; } = null!;
    public static AppState State { get; private set; } = null!;
    public static SessionActions Actions { get; private set; } = null!;

    public static LibraryViewModel Library { get; private set; } = null!;
    public static GameCardViewModel GameCard { get; private set; } = null!;
    public static CompareViewModel Compare { get; private set; } = null!;
    public static JournalViewModel JournalPage { get; private set; } = null!;
    public static SettingsViewModel SettingsPage { get; private set; } = null!;

    public static void Initialize(DispatcherQueue uiQueue)
    {
        Journal = new JournalService(uiQueue, AppPaths.JournalFile);
        Settings = new SettingsService(AppPaths.SettingsFile, Journal);
        WriterLock = new AfmfWriterLock();
        Power = new PowerSourceMonitor();

        // ================= SWAP REAL IMPLEMENTATIONS HERE =================
        UsesDevServices = Environment.GetEnvironmentVariable(DevServicesEnvVar) == "1";
        if (UsesDevServices) WireDevServices();
        else WireRealServices();
        // ===================================================================

        State = new AppState(Profiles, Sessions, Power, Journal);
        State.ReloadGames();
        State.RefreshAfmf(); // baseline for telling app changes from outside ones
        Journal.Info(FrameGenStatus.JournalLine(State.Afmf));
        Actions = new SessionActions(State, Journal, WriterLock);

        Power.PowerSourceChanged += (_, e) => OnUi(uiQueue, () => State.OnPowerSourceChanged(e));
        if (Sessions is SessionManager sm)
            sm.DiagnosticsSuggested += (_, s) => OnUi(uiQueue, () => ShowDiagnosticsSuggestion(s));
        if (Profiles is JsonProfileStore js && js.LastCorruptBackupPath is { } backup)
            State.ShowNotice(NoticeLevel.Warning, "Файл профилей повреждён",
                $"Профили не удалось прочитать. Файл отложен в сторону: {backup}. Библиотека начата заново.");

        Library = new LibraryViewModel();
        GameCard = new GameCardViewModel();
        Compare = new CompareViewModel(uiQueue);
        JournalPage = new JournalViewModel();
        SettingsPage = new SettingsViewModel();
    }

    private static void WireRealServices()
    {
        var adlx = new AdlxFluidMotionController();
        FluidMotion = adlx;
        Profiles = new JsonProfileStore(); // %LOCALAPPDATA%\AllyFlow\profiles.json
        Sessions = new SessionManager(adlx); // %LOCALAPPDATA%\AllyFlow\session-journal.json

        PresentMon = new PresentMonRunner();
        var gpuSensors = new DelegateGpuSensorProvider(() => ReadGpuSensors(adlx), isAvailable: adlx.IsAvailable);
        Metrics = new FrameMetricsSampler(PresentMon, gpuSensors, new WindowsBatteryPowerProvider(),
            new SamplerOptions { Exporter = new RunExporter() });

        if (adlx.IsAvailable)
            Journal.Info($"AMD ADLX подключён (версия {adlx.AdlxVersion ?? "неизвестна"}).");
        else
            Journal.Warn("AMD ADLX недоступен: " + adlx.UnavailableReason);
    }

    private static void WireDevServices()
    {
        // Set ALLYFLOW_DEV_NO_ADLX=1 to simulate a machine without ADLX/AFMF.
        FluidMotion = new DevFluidMotionController(
            simulateUnavailable: Environment.GetEnvironmentVariable("ALLYFLOW_DEV_NO_ADLX") == "1");
        Profiles = new InMemoryProfileStore();
        Sessions = new DevSessionManager(FluidMotion, Journal);
        Metrics = new DevFrameMetricsSampler();
        PresentMon = null;
        Journal.Warn($"Режим разработки ({DevServicesEnvVar}=1): подключены тестовые службы, драйвер AMD не используется.");
    }

    private static GpuSensorReading? ReadGpuSensors(AdlxFluidMotionController adlx)
    {
        if (adlx.SelectTargetGpu() is not { } gpu) return null;
        if (adlx.TryGetGpuMetrics(gpu.Index) is not { } m) return null;
        return new GpuSensorReading(
            m.HasUsage != 0 ? m.UsagePercent : null,
            m.HasTemperature != 0 ? m.TemperatureC : null,
            m.HasPower != 0 ? m.PowerW : null);
    }

    /// <summary>
    /// Russian reason why frame capture cannot run on this PC right now (PresentMon missing or no ETW rights),
    /// or null if it can. Measurements then fall back to a manual rating.
    /// </summary>
    public static string? MeasurementUnavailableReason()
    {
        if (PresentMon is null) return null; // dev stub sampler always "measures"
        if (PresentMon.ResolveExecutable() is null)
            return $"PresentMon не найден ({PresentMonOptions.PinnedFileName}). Выполните build.ps1 или " +
                   "src\\AllyFlow.Metrics\\tools\\fetch-presentmon.ps1 и пересоберите приложение, " +
                   "либо укажите путь к exe в переменной ALLYFLOW_PRESENTMON.";
        if (!PresentMonRunner.HasCaptureRights(out _))
            return Texts.CaptureRightsMissing;
        return null;
    }

    /// <summary>True when frames cannot be captured only because of rights, and a restart with rights would fix it.</summary>
    public static bool CaptureNeedsElevation() =>
        PresentMon is not null && PresentMon.ResolveExecutable() is not null &&
        !PresentMonRunner.HasCaptureRights(out _) && Elevation.CanElevate;

    /// <summary>Journals whether frame capture has the rights it needs; tells the user once when they declined the prompt.</summary>
    public static void ReportRights()
    {
        if (Elevation.StartupNote is { } note) Journal.Warn(note);
        if (UsesDevServices) return;
        if (Elevation.IsElevated)
            Journal.Info("Ally Flow запущен с правами администратора: проверка генерации и замер FPS доступны.");
        else if (PresentMonRunner.HasCaptureRights(out _))
            Journal.Info("Ally Flow запущен без прав администратора; захват кадров разрешён группой «Пользователи журналов производительности».");
        else
            Journal.Warn("Ally Flow запущен без прав администратора: проверка генерации и замер FPS недоступны. " +
                         "Перезапустить с правами можно в «Настройки → Права администратора».");

        if (Elevation.DeclinedAtStartup)
            State.ShowNotice(NoticeLevel.Info, "Без прав администратора",
                "AFMF включается и выключается как обычно. Проверка генерации и замер FPS работают только с правами " +
                "администратора: перезапустите Ally Flow и выберите «Да» в запросе Windows.");
    }

    private static void ShowDiagnosticsSuggestion(DiagnosticsSuggestion s)
    {
        string game = s.GameKey is null ? "" : $" для «{State.FindGame(s.GameKey)?.DisplayName ?? s.GameKey}»";
        string msg = $"Драйвер AMD изменился: был {s.PreviousDriverVersion ?? "неизвестен"}, сейчас {s.CurrentDriverVersion}. " +
                     $"Повторите диагностику (allyflow-diag.exe) и замеры{game}: поведение AFMF могло измениться.";
        Journal.Warn(msg);
        State.ShowNotice(NoticeLevel.Warning, "Рекомендуется диагностика", msg);
    }

    private static void OnUi(DispatcherQueue ui, Action a)
    {
        if (ui.HasThreadAccess) a();
        else ui.TryEnqueue(() => a());
    }

    public static void Shutdown()
    {
        Actions?.EndSessionOnExit();
        try { Power?.Dispose(); } catch { /* best effort on exit */ }
        try { WriterLock?.Dispose(); } catch { }
        try { FluidMotion?.Dispose(); } catch { }
    }
}

public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyFlow");

    public static string JournalFile => Path.Combine(DataDir, "ui-journal.log");
    public static string SettingsFile => Path.Combine(DataDir, "app-settings.json");
    /// <summary>Raw PresentMon CSVs of the last generation checks (newest five).</summary>
    public static string ChecksDir => Path.Combine(DataDir, "checks");
}
