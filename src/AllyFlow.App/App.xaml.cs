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

    public App()
    {
        InitializeComponent();
        // One focus look for the whole app: light outer ring + ground-colored gap (docs/design/console-ui.md §6).
        FocusVisualKind = FocusVisualKind.HighVisibility;
        UnhandledException += (_, e) =>
        {
            AppServices.Journal?.Error($"Необработанная ошибка: {e.Exception.GetType().Name}: {e.Message}");
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Single instance, checked before any real service touches ADLX or the session journal.
        s_instanceMutex = new Mutex(initiallyOwned: false, InstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            Win32.MessageBox(IntPtr.Zero,
                "Ally Flow уже запущен. Переключитесь на открытое окно (Alt+Tab или кнопка Xbox → открытые приложения).",
                "Ally Flow", Win32.MB_OK | Win32.MB_ICONINFORMATION);
            Exit();
            return;
        }

        AppServices.Initialize(DispatcherQueue.GetForCurrentThread());
        AppServices.Actions.RecoverUnfinishedSession();

        MainWindow = new MainWindow();
        MainWindow.Activate();
    }
}
