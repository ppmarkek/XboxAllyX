using AllyFlow.App.DevServices;
using AllyFlow.App.ViewModels;
using AllyFlow.Core.Contracts;
using Microsoft.UI.Dispatching;

namespace AllyFlow.App.Services;

/// <summary>
/// Composition root of the app. The UI depends only on the contracts from AllyFlow.Core.Contracts.
/// </summary>
public static class AppServices
{
    public static IFluidMotionController FluidMotion { get; private set; } = null!;
    public static IProfileStore Profiles { get; private set; } = null!;
    public static ISessionManager Sessions { get; private set; } = null!;
    public static IFrameMetricsSampler Metrics { get; private set; } = null!;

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

        // ================= SWAP REAL IMPLEMENTATIONS HERE =================
        // Replace the four Dev* stubs with the real Core/Metrics classes, e.g.:
        //   FluidMotion = new AdlxFluidMotionController();
        //   Profiles    = new JsonProfileStore(AppPaths.ProfilesDir);
        //   Sessions    = new SessionManager(FluidMotion, AppPaths.SessionJournalFile);
        //   Metrics     = new PresentMonFrameMetricsSampler(...);
        //   UsesDevServices = false;
        // Set ALLYFLOW_DEV_NO_ADLX=1 to simulate a machine without ADLX/AFMF.
        FluidMotion = new DevFluidMotionController(
            simulateUnavailable: Environment.GetEnvironmentVariable("ALLYFLOW_DEV_NO_ADLX") == "1");
        Profiles = new InMemoryProfileStore();
        Sessions = new DevSessionManager(FluidMotion, Journal);
        Metrics = new DevFrameMetricsSampler();
        UsesDevServices = true;
        // ===================================================================

        State = new AppState(Profiles, Journal);
        State.ReloadGames();
        State.RefreshPower();
        Actions = new SessionActions(State, Journal);

        Library = new LibraryViewModel();
        GameCard = new GameCardViewModel();
        Compare = new CompareViewModel(uiQueue);
        JournalPage = new JournalViewModel();
        SettingsPage = new SettingsViewModel();
    }

    public static void Shutdown()
    {
        Actions?.EndSessionOnExit();
        try { FluidMotion?.Dispose(); } catch { /* best effort on exit */ }
    }
}

public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyFlow");

    public static string JournalFile => Path.Combine(DataDir, "ui-journal.log");
    public static string SettingsFile => Path.Combine(DataDir, "app-settings.json");
    public static string ProfilesDir => Path.Combine(DataDir, "profiles");
    public static string SessionJournalFile => Path.Combine(DataDir, "session.json");
}
