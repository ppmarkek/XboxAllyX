using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.Views;
using AllyFlow.Core.Contracts;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace AllyFlow.App;

public sealed partial class MainWindow : Window
{
    // Short names (docs/design/console-ui.md §11): full ones take ~1000 of 1216 epx and push out the session capsule.
    private static readonly (string Tag, string Title, Type Page)[] Pages =
    {
        ("library", "Библиотека", typeof(LibraryPage)),
        ("card", "Игра", typeof(GameCardPage)),
        ("compare", "Сравнение", typeof(ComparePage)),
        ("journal", "Журнал", typeof(JournalPage)),
        ("settings", "Настройки", typeof(SettingsPage)),
    };

    private readonly GamepadService _gamepad;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _driverTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _noticeTimer;
    private Notice? _transientNotice;
    private bool? _shownAfmf;
    private bool _closing;
    private HotkeyService? _hotkey;
    private IConsolePage? _page;
    private string _currentTag = "";
    private bool _focusPageOnNavigate;
    private bool _isMinimized;
    private bool _isActive = true;
    private bool _showHints = true;

    public MainWindow()
    {
        InitializeComponent();
        Title = "Ally Flow";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "AllyFlow.ico"));
        var title = AppWindow.TitleBar;
        title.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        title.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        title.ButtonForegroundColor = Microsoft.UI.Colors.White;
        title.ButtonInactiveForegroundColor = Microsoft.UI.Colors.LightGray;
        title.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, 49, 62, 94);
        title.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
        DevBanner.Visibility = AppServices.UsesDevServices ? Visibility.Visible : Visibility.Collapsed;

        _gamepad = new GamepadService(DispatcherQueue);
        _driverTimer = DispatcherQueue.CreateTimer();
        _driverTimer.Interval = TimeSpan.FromSeconds(4);
        _driverTimer.Tick += (_, _) => ReadDriver();
        _noticeTimer = DispatcherQueue.CreateTimer();
        _noticeTimer.Interval = TimeSpan.FromSeconds(6);
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Tick += (_, _) => DismissTransientNotice();
        AppServices.GameCard.PropertyChanged += DriverChanged;
        _gamepad.ConnectionChanged += connected => PadStatus.Text = connected
            ? "Геймпад ✓" : "Нет геймпада";
        AppWindow.Changed += OnAppWindowChanged;
        Activated += OnActivated;
        Closed += OnClosed;
        _gamepad.ActionRaised += OnGamepadAction;
        _gamepad.PanicComboTriggered += () => AppServices.Actions.EmergencyDisable("сочетание на геймпаде");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _hotkey = new HotkeyService(hwnd);
        _hotkey.Pressed += () => DispatcherQueue.TryEnqueue(() => AppServices.Actions.EmergencyDisable("сочетание клавиш"));

        AppServices.Settings.Changed += ApplySettings;
        ApplySettings(AppServices.Settings.Current);

        AppServices.State.NavigateRequested += tag => Navigate(tag, focusPage: true);
        AppServices.State.MinimizeRequested += Minimize;
        AppServices.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.ActiveSession) or nameof(AppState.ActiveSessionName))
            {
                UpdateSessionBadge();
                DispatcherQueue.TryEnqueue(ReadDriver);
                UpdatePolling();
            }
            else if (e.PropertyName == nameof(AppState.Afmf))
            {
                // A confirmation of the previous value is wrong once the value changed (card switch, outside change).
                if (_shownAfmf is not null && AppServices.State.Afmf.Enabled != _shownAfmf) DismissTransientNotice();
                ShowDriver();
                UpdatePolling(); // the panic combo also watches the game while AFMF is on
            }
            else if (e.PropertyName == nameof(AppState.Notice))
            {
                UpdateNotice();
            }
            else if (e.PropertyName == nameof(AppState.CurrentPower))
            {
                UpdatePower();
            }
        };
        NoticeBar.Closed += (_, _) => AppServices.State.DismissNotice();
        UpdateSessionBadge();
        UpdatePower();
        UpdateNotice();

        TabBar.Tabs = Pages.Select(p => new ConsoleTab(p.Title, p.Tag)).ToList();
        _focusPageOnNavigate = true;
        TabBar.SelectedIndex = 0;
        RootGrid.Loaded += OnShellLoaded;
    }

    private void OnShellLoaded(object sender, RoutedEventArgs args)
    {
        RootGrid.Loaded -= OnShellLoaded;
        ToggleScreen();
        UpdatePolling();
        ReadDriver();
        // Restarted with administrator rights from a game card: open that card again.
        if (App.StartupGameKey is { } key && AppServices.State.FindGame(key) is { } game)
        {
            AppServices.State.SelectedGame = game;
            Navigate("card", focusPage: true);
        }
    }

    private void ReadDriver()
    {
        if (_closing || !_isActive || _isMinimized) return;
        AppServices.GameCard.RefreshDriver();
        ShowDriver();
    }

    private void DriverChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppServices.GameCard.AfmfState)) ShowDriver();
    }

    /// <summary>Top-bar switch: word, glyph and color follow the driver value (and «работает» after a frame check).</summary>
    private void ShowDriver()
    {
        var reading = AppServices.State.Afmf;
        _shownAfmf = reading.Enabled;
        var state = AppServices.GameCard.AfmfState;
        (string text, string glyph, string brush, uint fallback, string action) = reading.Enabled switch
        {
            true when state == FrameGenState.Working => ("AFMF: ВКЛ · работает", "\uE930", "AfStateWorkingBrush", 0xFF4FD1A5u, "Выключить AFMF"),
            true => ("AFMF: ВКЛ", "\uE930", "AfAccentBrush", 0xFF8AA4FFu, "Выключить AFMF"),
            false => ("AFMF: ВЫКЛ", "\uE7E8", "AfTextSecondaryBrush", 0xFFA9B0BDu, "Включить AFMF"),
            null when reading.Available && !reading.Supported =>
                ("AFMF: не поддерживается", "\uE733", "AfStateUnavailableBrush", 0xFFFF7A6Bu, "Почему AFMF недоступен"),
            null => ("AFMF: нет связи", "\uE733", "AfStateUnavailableBrush", 0xFFFF7A6Bu, "Почему AFMF недоступен"),
        };
        AfmfText.Text = text;
        AfmfIcon.Glyph = glyph;
        var fg = ThemeLookup.Brush(brush, fallback);
        AfmfText.Foreground = fg;
        AfmfIcon.Foreground = fg;
        ToolTipService.SetToolTip(AfmfButton, action);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AfmfButton, $"{text}. {action}");
    }

    private void AfmfButton_Click(object sender, RoutedEventArgs e)
    {
        var reading = AppServices.State.Afmf;
        if (!reading.CanSwitch)
        {
            AppServices.GameCard.RefreshDriver();
            reading = AppServices.State.Afmf;
        }
        if (!reading.CanSwitch)
        {
            AppServices.State.ShowNotice(NoticeLevel.Warning, "AFMF недоступен",
                (reading.Problem ?? "Нет данных от драйвера.") + " AFMF можно переключить вручную в AMD Software: Adrenalin.");
            return;
        }

        bool enable = reading.Enabled != true;
        DismissTransientNotice();
        var r = AppServices.GameCard.SetAfmf(enable, "кнопка «AFMF» в верхней панели");
        string message = AppServices.GameCard.SwitchMessage ?? "";
        if (r is { Succeeded: true })
        {
            // The game card shows the same line under its switch; elsewhere a short confirmation says what happened.
            if (_currentTag != "card" || AppServices.State.SelectedGame is null)
                ShowTransientNotice(NoticeLevel.Info, enable ? "AFMF включён" : "AFMF выключен", message);
        }
        else
        {
            AppServices.State.ShowNotice(NoticeLevel.Error, enable ? "AFMF не включён" : "AFMF не выключен", message);
        }
    }

    /// <summary>Confirmation that closes by itself after 6 s unless another notice replaced it.</summary>
    private void ShowTransientNotice(NoticeLevel level, string title, string message)
    {
        AppServices.State.ShowNotice(level, title, message);
        _transientNotice = AppServices.State.Notice;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    /// <summary>A switch confirmation must not outlive the value it confirms.</summary>
    private void DismissTransientNotice()
    {
        _noticeTimer.Stop();
        if (_transientNotice is not null && ReferenceEquals(AppServices.State.Notice, _transientNotice))
            AppServices.State.DismissNotice();
        _transientNotice = null;
    }

    private void ToggleScreen_Click(object sender, RoutedEventArgs e) => ToggleScreen();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private void Minimize_Click(object sender, RoutedEventArgs e) => Minimize();

    private void ToggleScreen()
    {
        bool full = AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;
        SetTitleBar(null);
        AppWindow.SetPresenter(full ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        if (!full) SetTitleBar(TitleStrip);
        ScreenToggle.Content = full ? "В окно · F11" : "На весь экран";
        WindowActions.Margin = new Thickness(0, 0, full ? 12 : 150, 0);
        MinButton.Visibility = ExitButton.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- Navigation ----------------

    private void TabBar_SelectionChanged(object? sender, int index)
    {
        if (index < 0 || index >= Pages.Length) return;
        _focusPageOnNavigate = true;
        ShowPage(Pages[index].Tag);
    }

    private void Navigate(string tag, bool focusPage)
    {
        _focusPageOnNavigate = focusPage;
        if (TabBar.SelectedTab?.Tag == tag) { ShowPage(tag); return; }
        TabBar.SelectByTag(tag); // → TabBar_SelectionChanged → ShowPage
    }

    private void ShowPage(string tag)
    {
        var page = Pages.FirstOrDefault(t => t.Tag == tag).Page;
        if (page is null) return;
        if (tag != _currentTag)
        {
            _currentTag = tag;
            NavigationTransitionInfo transition = MotionPolicy.AnimationsEnabled
                ? new EntranceNavigationTransitionInfo()
                : new SuppressNavigationTransitionInfo();
            ContentFrame.Navigate(page, null, transition);
            ContentFrame.BackStack.Clear();
            return; // focus is placed in ContentFrame_Navigated once the page is loaded
        }
        FocusPageIfRequested();
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (_page is not null) _page.HintsChanged -= Page_HintsChanged;
        _page = e.Content as IConsolePage;
        if (_page is not null) _page.HintsChanged += Page_HintsChanged;
        UpdateHints();

        if (e.Content is FrameworkElement fe)
        {
            void OnLoaded(object s, RoutedEventArgs a)
            {
                fe.Loaded -= OnLoaded;
                FocusPageIfRequested();
            }
            fe.Loaded += OnLoaded;
        }
    }

    private void FocusPageIfRequested()
    {
        if (!_focusPageOnNavigate) return;
        _focusPageOnNavigate = false;
        // Low priority: ItemsRepeater realizes its tiles during the first layout pass.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusPageDefault);
    }

    private void FocusPageDefault()
    {
        if (_page?.FocusDefault() == true) return;
        FocusFirstInPage();
    }

    private void Page_HintsChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _page)) UpdateHints();
    }

    private void UpdateHints()
    {
        HintBar.StatusText = _page?.StatusText ?? string.Empty;
        HintBar.Hints = _showHints ? _page?.Hints ?? Array.Empty<ButtonHint>() : Array.Empty<ButtonHint>();
    }

    private void Back()
    {
        if (_currentTag != "library") Navigate("library", focusPage: true);
    }

    // ---------------- Controller → page → default ----------------

    private void OnGamepadAction(GamepadAction action)
    {
        if (Content?.XamlRoot is null) return;
        Dispatch(action);
    }

    private void Dispatch(GamepadAction action)
    {
        if (_page?.HandleAction(action) == true) return;
        switch (action)
        {
            case GamepadAction.Up: MoveFocus(FocusNavigationDirection.Up); break;
            case GamepadAction.Down: MoveFocus(FocusNavigationDirection.Down); break;
            case GamepadAction.Left: MoveFocus(FocusNavigationDirection.Left); break;
            case GamepadAction.Right: MoveFocus(FocusNavigationDirection.Right); break;
            case GamepadAction.Accept:
                if (FocusManager.GetFocusedElement(Content.XamlRoot) is not Control)
                    FocusPageDefault();
                InvokeFocused();
                break;
            case GamepadAction.Back: Back(); break;
            case GamepadAction.PrevTab: TabBar.MovePrevious(); break;
            case GamepadAction.NextTab: TabBar.MoveNext(); break;
        }
    }

    private void HintBar_HintInvoked(object? sender, ButtonHintEventArgs e)
    {
        var focused = FocusManager.GetFocusedElement(Content.XamlRoot) as DependencyObject;
        if (e.Hint.Button is "A" or "X" && !ConsoleHints.IsWithin(focused, ContentFrame))
            FocusPageDefault();
        GamepadAction? action = e.Hint.Button switch
        {
            "A" => GamepadAction.Accept,
            "B" => GamepadAction.Back,
            "X" => GamepadAction.X,
            "Y" => GamepadAction.Y,
            "LB" => GamepadAction.PrevTab,
            "RB" => GamepadAction.NextTab,
            _ => null,
        };
        if (action is { } a) Dispatch(a);
    }

    private void MoveFocus(FocusNavigationDirection direction)
    {
        var root = Content.XamlRoot;
        if (FocusManager.GetFocusedElement(root) is not Control)
        {
            FocusPageDefault();
            return;
        }
        var options = new FindNextElementOptions { SearchRoot = root.Content };
        var current = FocusManager.GetFocusedElement(root) as DependencyObject;
        var next = FocusManager.FindNextElement(direction, options);

        // XY navigation ignores focusable elements scrolled out of view, so Up from the bottom of a long page
        // would jump straight to the tab bar. Scroll the page first and look again before leaving it.
        if (direction is FocusNavigationDirection.Up or FocusNavigationDirection.Down
            && ConsoleHints.IsWithin(current, ContentFrame) && !ConsoleHints.IsWithin(next, ContentFrame)
            && FindScroller(current) is { } sv)
        {
            for (int i = 0; i < 12; i++)
            {
                bool up = direction == FocusNavigationDirection.Up;
                if (up ? sv.VerticalOffset <= 0 : sv.VerticalOffset >= sv.ScrollableHeight) break;
                double step = sv.ViewportHeight * 0.6;
                sv.ChangeView(null, Math.Clamp(sv.VerticalOffset + (up ? -step : step), 0, sv.ScrollableHeight), null, true);
                sv.UpdateLayout();
                var candidate = FocusManager.FindNextElement(direction, options);
                if (ConsoleHints.IsWithin(candidate, ContentFrame)) { next = candidate; break; }
            }
        }
        if (next is UIElement el) FocusElement(el);
    }

    /// <summary>Nearest vertically scrollable ScrollViewer around the focused element.</summary>
    private static ScrollViewer? FindScroller(DependencyObject? d)
    {
        for (; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer { ScrollableHeight: > 0 } sv && sv.VerticalScrollMode != ScrollMode.Disabled) return sv;
        return null;
    }

    private void FocusFirstInPage()
    {
        var target = (ContentFrame.Content as DependencyObject) is { } pageRoot
            ? FocusManager.FindFirstFocusableElement(pageRoot)
            : null;
        target ??= FocusManager.FindFirstFocusableElement(RootGrid);
        if (target is UIElement el) FocusElement(el);
    }

    private static void FocusElement(UIElement el)
    {
        el.Focus(FocusState.Keyboard);
        el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void InvokeFocused()
    {
        var el = FocusManager.GetFocusedElement(Content.XamlRoot);
        if (el is Control { IsEnabled: false }) return;
        try
        {
            switch (el)
            {
                case RadioButton rb:
                    rb.IsChecked = true;
                    break;
                case ToggleSwitch ts:
                    ts.IsOn = !ts.IsOn;
                    break;
                case ToggleButton tb: // CheckBox, ToggleButton
                    tb.IsChecked = !(tb.IsChecked ?? false);
                    break;
                case ButtonBase b:
                    var peer = FrameworkElementAutomationPeer.FromElement(b) ?? FrameworkElementAutomationPeer.CreatePeerForElement(b);
                    (peer?.GetPattern(PatternInterface.Invoke) as IInvokeProvider)?.Invoke();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppServices.Journal.Warn("Не удалось выполнить действие кнопкой A: " + ex.Message);
        }
    }

    /// <summary>
    /// Keyboard mirror of the controller for desktop testing: arrows take the D-pad path (so radio groups and lists
    /// do not trap focus), Esc = B, PgUp/PgDn = LB/RB, X/Y = X/Y. Text fields keep arrows and letters.
    /// </summary>
    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F11)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) ToggleScreen();
            return;
        }
        GamepadAction? pad = e.Key switch
        {
            VirtualKey.GamepadLeftShoulder => GamepadAction.PrevTab,
            VirtualKey.GamepadRightShoulder => GamepadAction.NextTab,
            VirtualKey.GamepadA => GamepadAction.Accept,
            VirtualKey.GamepadB => GamepadAction.Back,
            VirtualKey.GamepadX => GamepadAction.X,
            VirtualKey.GamepadY => GamepadAction.Y,
            VirtualKey.GamepadDPadUp => GamepadAction.Up,
            VirtualKey.GamepadDPadDown => GamepadAction.Down,
            VirtualKey.GamepadDPadLeft => GamepadAction.Left,
            VirtualKey.GamepadDPadRight => GamepadAction.Right,
            _ => null
        };
        if (pad is { } mapped)
        {
            e.Handled = true;
            if (!_gamepad.IsConnected && !e.KeyStatus.WasKeyDown) Dispatch(mapped);
            return;
        }
        bool typing = FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox;
        GamepadAction? action = e.Key switch
        {
            VirtualKey.Up when !typing => GamepadAction.Up,
            VirtualKey.Down when !typing => GamepadAction.Down,
            VirtualKey.Left when !typing => GamepadAction.Left,
            VirtualKey.Right when !typing => GamepadAction.Right,
            VirtualKey.Escape => GamepadAction.Back,
            VirtualKey.Enter when !typing && FocusManager.GetFocusedElement(Content.XamlRoot) is not ButtonBase => GamepadAction.Accept,
            VirtualKey.PageUp => GamepadAction.PrevTab,
            VirtualKey.PageDown => GamepadAction.NextTab,
            VirtualKey.X when !typing => GamepadAction.X,
            VirtualKey.Y when !typing => GamepadAction.Y,
            _ => null,
        };
        if (action is not { } a) return;
        Dispatch(a);
        e.Handled = true;
    }

    // ---------------- Foreground / minimized ----------------

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_closing) return; // a last deactivation arrives after Closed; Content is gone by then
        _isActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_isActive) _isMinimized = false;
        if (_isActive) { AppServices.State.RefreshPower(); ReadDriver(); }
        UpdatePolling();
        // Coming back from the game (or any other window) must not leave the controller without a focused element.
        if (_isActive && Content?.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is not Control)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusPageDefault);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange && !args.DidSizeChange && !args.DidVisibilityChange) return;
        _isMinimized = !sender.IsVisible ||
                       (sender.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized);
        UpdatePolling();
    }

    /// <summary>
    /// Foreground: full UI navigation polling. Background/minimized: no UI work; only the panic combo is watched
    /// at 10 Hz, and only while a session is active or AFMF is on (the combo is needed while the game has focus).
    /// Animations are suspended whenever the window is not in front (§9).
    /// </summary>
    private void UpdatePolling()
    {
        if (_closing) return;
        bool foreground = _isActive && !_isMinimized;
        if (foreground) _driverTimer.Start();
        else _driverTimer.Stop();
        AppServices.State.IsForeground = foreground;
        MotionPolicy.IsSuspended = !foreground;
        bool watchCombo = AppServices.State.ActiveSession is not null || AppServices.State.Afmf.Enabled == true;
        var mode = foreground
            ? GamepadPollMode.Foreground
            : watchCombo ? GamepadPollMode.ComboOnly : GamepadPollMode.Stopped;
        _gamepad.SetMode(mode);
    }

    private void Minimize()
    {
        if (AppWindow.Presenter is OverlappedPresenter p) p.Minimize();
        else ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(this), 6);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    internal void ReturnFromCheck()
    {
        if (_closing) return;
        ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(this), 9);
        Activate();
    }

    private void UpdateSessionBadge()
    {
        var s = AppServices.State.ActiveSession;
        SessionPill.Visibility = s is null ? Visibility.Collapsed : Visibility.Visible;
        SessionText.Text = s is null ? "" : $"Сессия: {AppServices.State.ActiveSessionName}";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SessionPill, SessionText.Text);
    }

    private void UpdatePower()
    {
        var p = AppServices.State.CurrentPower;
        PowerIcon.Glyph = p == PowerSource.Battery ? "\uE83F" : "\uE945";
        PowerText.Text = Texts.Power(p);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PowerPanel, "Питание: " + Texts.Power(p));
    }

    private void UpdateNotice()
    {
        var n = AppServices.State.Notice;
        if (n is null)
        {
            NoticeBar.IsOpen = false;
            return;
        }
        NoticeBar.Severity = n.Level switch
        {
            NoticeLevel.Error => InfoBarSeverity.Error,
            NoticeLevel.Warning => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Informational,
        };
        NoticeBar.Title = n.Title;
        NoticeBar.Message = n.Message;
        NoticeBar.IsOpen = true;
    }

    private void ApplySettings(AppSettings s)
    {
        _gamepad.PanicCombo = s.PanicButtons;
        _gamepad.PanicHoldMs = s.PanicHoldMs;

        ElementSoundPlayer.State = s.UiSounds ? ElementSoundPlayerState.On : ElementSoundPlayerState.Off;
        MotionPolicy.ReduceMotion = s.ReduceMotion;
        if (_showHints != s.ShowButtonHints)
        {
            _showHints = s.ShowButtonHints;
            UpdateHints();
        }

        bool ok = _hotkey?.Register(s.PanicKeyCtrl, s.PanicKeyAlt, s.PanicKeyShift, s.PanicKeyWin, s.PanicKey) ?? false;
        AppServices.SettingsPage.HotkeyStatus = ok
            ? "Сочетание клавиш зарегистрировано в системе."
            : "Не удалось зарегистрировать сочетание клавиш: оно занято другой программой или недоступно. Выберите другое.";
        if (!ok) AppServices.Journal.Warn("Сочетание клавиш для быстрого отключения не зарегистрировано (занято?).");
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _driverTimer.Stop();
        _noticeTimer.Stop();
        AppServices.GameCard.PropertyChanged -= DriverChanged;
        AppServices.Compare.Cancel();
        AppServices.GameCard.ClearProbe();
        AppServices.Settings.Changed -= ApplySettings;
        _gamepad.Dispose();
        _hotkey?.Dispose();
        _hotkey = null;
        AppServices.Shutdown();
    }
}
