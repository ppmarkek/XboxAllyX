using AllyFlow.App.Native;
using AllyFlow.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AllyFlow.App;

public partial class App : Application
{
    /// <summary>Exists while an Ally Flow instance runs (per user session). Kept alive for the process lifetime.</summary>
    private const string InstanceMutexName = @"Local\AllyFlow.App.SingleInstance";
    private static Mutex? s_instanceMutex;

    public static MainWindow? MainWindow { get; private set; }

    /// <summary>Game whose card opens once the window is shown (after a restart with administrator rights).</summary>
    public static string? StartupGameKey { get; private set; }

    public App()
    {
        InitializeComponent();
        // One focus look for the whole app: light outer ring + ground-colored gap (docs/design/console-ui.md §6).
        FocusVisualKind = FocusVisualKind.HighVisibility;
        UnhandledException += (_, e) =>
        {
            AppServices.Journal?.Error($"Ошибка интерфейса: {e.Exception}");
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var options = StartupOptions.Parse(Environment.GetCommandLineArgs());
        // Restart with administrator rights: the replaced instance holds the single-instance mutex until it exits.
        options.WaitForPreviousInstance();

        // Checked before asking for rights, so a second launch shows no UAC prompt.
        if (InstanceExists())
        {
            ShowAlreadyRunning();
            return;
        }

        // PresentMon needs administrator rights. Ask once, before any real service touches ADLX or the session journal.
        if (Elevation.TryElevateAtStartup(options, SettingsService.PeekRunElevated(AppPaths.SettingsFile)))
        {
            Exit();
            return;
        }

        try
        {
            s_instanceMutex = new Mutex(initiallyOwned: false, InstanceMutexName, out bool createdNew);
            if (!createdNew)
            {
                ShowAlreadyRunning();
                return;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            // Created by an instance with other rights (elevated): it is running.
            ShowAlreadyRunning();
            return;
        }

        StartupGameKey = options.GameKey;
        AppServices.Initialize(DispatcherQueue.GetForCurrentThread());
        AppServices.ReportRights();
        AppServices.Actions.RecoverUnfinishedSession();

        MainWindow = new MainWindow();
        MainWindow.Activate();
    }

    private static bool InstanceExists()
    {
        try
        {
            if (!Mutex.TryOpenExisting(InstanceMutexName, out var existing)) return false;
            existing.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // exists, created with other rights
        }
    }

    private void ShowAlreadyRunning()
    {
        Win32.MessageBox(IntPtr.Zero,
            "Ally Flow уже запущен. Переключитесь на открытое окно (Alt+Tab или кнопка Xbox → открытые приложения).",
            "Ally Flow", Win32.MB_OK | Win32.MB_ICONINFORMATION);
        Exit();
    }
}
