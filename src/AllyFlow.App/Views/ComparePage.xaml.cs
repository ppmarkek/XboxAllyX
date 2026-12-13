using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

namespace AllyFlow.App.Views;

public sealed partial class ComparePage : Page, IConsolePage
{
    private IReadOnlyList<ButtonHint> _hints = Array.Empty<ButtonHint>();

    public ComparePage()
    {
        InitializeComponent();
        ResponsivenessSelector.Labels = RatingSelector.ResponsivenessLabels;
        GhostingSelector.Labels = RatingSelector.GhostingLabels;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        Loaded += (_, _) => UpdateSteps();
        UpdateHints();
    }

    public CompareViewModel ViewModel => AppServices.Compare;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.OnShown();
    }

    // ---------------- IConsolePage ----------------

    public IReadOnlyList<ButtonHint> Hints => _hints;
    public string StatusText => ViewModel.HasGame ? ViewModel.ProcessText : "";
    public event EventHandler? HintsChanged;

    public bool HandleAction(GamepadAction action)
    {
        if (!ViewModel.HasGame) return false;
        switch (action)
        {
            // B reverts only when something was applied; otherwise it falls through to the usual «Назад».
            case GamepadAction.Back:
                return ViewModel.Revert();

            case GamepadAction.X:
                if (ViewModel.IsRunning) { ViewModel.Cancel(); return true; }
                if (InRatingCard()) return false;
                ViewModel.CycleTestMode();
                return true;

            case GamepadAction.Y:
                if (ViewModel.IsRunning) return false;
                if (FocusedRun() is { } run) { ViewModel.SaveWinner(run); return true; }
                if (InRatingCard()) { ViewModel.SaveRating(); return true; }
                if (ViewModel.RatingTarget is { } target) { ViewModel.SaveWinner(target); return true; }
                return false;
        }
        return false;
    }

    public bool FocusDefault()
    {
        if (!ViewModel.HasGame) return ConsoleHints.FocusKeyboard(ToLibraryButton);
        if (ViewModel.IsRunning) return ConsoleHints.FocusKeyboard(CancelButton);
        return ConsoleHints.FocusKeyboard(StartButton) || ConsoleHints.FocusKeyboard(RevertButton);
    }

    private void UpdateHints()
    {
        var h = new List<ButtonHint>();
        if (!ViewModel.HasGame)
        {
            h.Add(new("A", "К библиотеке"));
            h.Add(new("B", "Назад"));
        }
        else if (ViewModel.IsRunning)
        {
            h.Add(new("B", "Вернуть настройки"));
            h.Add(new("X", "Отменить замер"));
        }
        else
        {
            var focused = ConsoleHints.Focused(this);
            bool onStart = ReferenceEquals(focused, StartButton);
            bool inRating = InRatingCard();
            h.Add(new("A", onStart ? "Начать замер" : "Выбрать"));
            h.Add(new("B", ViewModel.CanRevert ? "Вернуть настройки" : "Назад"));
            if (!inRating) h.Add(new("X", "Сменить режим"));
            if (FocusedRun() is not null || (!inRating && ViewModel.RatingTarget is not null))
                h.Add(new("Y", "Сохранить победителем"));
            else if (inRating)
                h.Add(new("Y", "Сохранить оценку"));
        }

        bool changed = !ConsoleHints.Same(h, _hints);
        _hints = h;
        if (changed) HintsChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool InRatingCard() => ConsoleHints.IsWithin(ConsoleHints.Focused(this), RatingCard);

    private RunItem? FocusedRun()
    {
        var focused = ConsoleHints.Focused(this);
        if (!ConsoleHints.IsWithin(focused, RunsRepeater)) return null;
        for (var d = focused; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement { Tag: RunItem r }) return r;
        return null;
    }

    private void Page_GotFocus(object sender, RoutedEventArgs e) => UpdateHints();

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CompareViewModel.Step):
                UpdateSteps();
                UpdateHints();
                if (ViewModel.Step == 3 && AppServices.State.IsForeground)
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusRating);
                else if (ViewModel.Step == 2)
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ConsoleHints.FocusKeyboard(CancelButton));
                else if (ViewModel.Step == 1 && ConsoleHints.Focused(this) is null)
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusDefault());
                break;
            case nameof(CompareViewModel.ProcessText):
                HintsChanged?.Invoke(this, EventArgs.Empty);
                break;
            case nameof(CompareViewModel.IsRunning):
            case nameof(CompareViewModel.CanRevert):
            case nameof(CompareViewModel.HasRatingTarget):
            case nameof(CompareViewModel.HasGame):
            case nameof(CompareViewModel.HasRuns):
                UpdateHints();
                break;
        }
    }

    private void FocusRating()
    {
        if (FocusManager.FindFirstFocusableElement(GhostingSelector) is Control c) ConsoleHints.FocusKeyboard(c);
    }

    // ---------------- Step row ----------------

    private void UpdateSteps()
    {
        int step = ViewModel.Step;
        SetStep(1, step, Step1Disc, Step1Num, Step1Check, Step1Text);
        SetStep(2, step, Step2Disc, Step2Num, Step2Check, Step2Text);
        SetStep(3, step, Step3Disc, Step3Num, Step3Check, Step3Text);
    }

    /// <summary>Current: accent disc + bright text; done: check mark; future: outline + tertiary text. Never color alone.</summary>
    private static void SetStep(int n, int current, Ellipse disc, TextBlock num, FontIcon check, TextBlock text)
    {
        bool done = n < current, now = n == current;
        disc.Fill = now ? ThemeLookup.Brush("AfAccentBrush", 0xFF8AA4FF)
            : done ? ThemeLookup.Brush("AfSurfaceRaisedBrush", 0xFF1E222A)
            : null;
        disc.Stroke = now ? null : ThemeLookup.Brush("AfStrokeStrongBrush", 0xFF3C4350);
        disc.StrokeThickness = now ? 0 : 2;
        num.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        num.Foreground = now ? ThemeLookup.Brush("AfOnAccentBrush", 0xFF0B0E17) : ThemeLookup.Brush("AfTextTertiaryBrush", 0xFF858C9A);
        check.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        check.Foreground = ThemeLookup.Brush("AfAccentBrush", 0xFF8AA4FF);
        text.Foreground = now ? ThemeLookup.Brush("AfTextBrush", 0xFFECEEF3)
            : done ? ThemeLookup.Brush("AfTextSecondaryBrush", 0xFFA9B0BD)
            : ThemeLookup.Brush("AfTextTertiaryBrush", 0xFF858C9A);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text,
            $"Шаг {n}: {text.Text}" + (now ? ", текущий" : done ? ", пройден" : ""));
    }

    // ---------------- Buttons ----------------

    private async void Start_Click(object sender, RoutedEventArgs e) => await ViewModel.StartAsync();
    private void Revert_Click(object sender, RoutedEventArgs e) => ViewModel.Revert();
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
    private void FindProcess_Click(object sender, RoutedEventArgs e) => ViewModel.FindProcess();
    private void Elevate_Click(object sender, RoutedEventArgs e) => ViewModel.RestartElevated();
    private void SaveRating_Click(object sender, RoutedEventArgs e) => ViewModel.SaveRating();
    private void ToLibrary_Click(object sender, RoutedEventArgs e) => AppServices.State.RequestNavigate("library");

    private void RateRun_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RunItem r)
        {
            ViewModel.SelectForRating(r);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusRating);
        }
    }

    private void Winner_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RunItem r) ViewModel.SaveWinner(r);
    }
}
