using AllyFlow.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AllyFlow.App;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppServices.Journal?.Error($"Необработанная ошибка: {e.Exception.GetType().Name}: {e.Message}");
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppServices.Initialize(DispatcherQueue.GetForCurrentThread());
        AppServices.Actions.RecoverUnfinishedSession();

        MainWindow = new MainWindow();
        MainWindow.Activate();
    }
}
