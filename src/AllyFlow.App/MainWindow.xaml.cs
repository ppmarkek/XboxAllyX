using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;

namespace AllyFlow.App;

/// <summary>Pages that want to handle B / Escape themselves.</summary>
public interface IBackHandler
{
    bool HandleBack();
}

public sealed partial class MainWindow : Window
{
    private static readonly (string Tag, Type Page)[] Tabs =
    {
        ("library", typeof(LibraryPage)),
        ("card", typeof(GameCardPage)),
        ("compare", typeof(ComparePage)),
        ("journal", typeof(JournalPage)),
        ("settings", typeof(SettingsPage)),
    };

    private readonly GamepadService _gamepad;
    private HotkeyService? _hotkey;
    private string _currentTag = "";
    private bool _focusPageOnNavigate;
    private bool _isMinimized;
    private bool _isActive = true;

    public MainWindow()
    {
        InitializeComponent();
        Title = "Ally Flow";
        DevBanner.Visibility = AppServices.UsesDevServices ? Visibility.Visible : Visibility.Collapsed;

        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
        AppWindow.Changed += OnAppWindowChanged;
        Activated += OnActivated;
        Closed += OnClosed;

        _gamepad = new GamepadService(DispatcherQueue);
        _gamepad.ActionRaised += OnGamepadAction;
        _gamepad.PanicComboTriggered += () => AppServices.Actions.EmergencyDisable("сочетание на геймпаде");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _hotkey = new HotkeyService(hwnd);
        _hotkey.Pressed += () => DispatcherQueue.TryEnqueue(() => AppServices.Actions.EmergencyDisable("сочетание клавиш"));

        AppServices.Settings.Changed += ApplyInputSettings;
        ApplyInputSettings(AppServices.Settings.Current);

        AppServices.State.NavigateRequested += tag => Navigate(tag, focusPage: true);
        AppServices.State.MinimizeRequested += Minimize;
        AppServices.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.ActiveSession) or nameof(AppState.ActiveSessionName))
            {
                UpdateSessionBadge();
                UpdatePolling();
            }
            else if (e.PropertyName == nameof(AppState.Notice))
            {
                UpdateNotice();
            }
        };
        NoticeBar.Closed += (_, _) => AppServices.State.DismissNotice();
        UpdateSessionBadge();
        UpdateNotice();

        Nav.SelectedItem = Nav.MenuItems[0];
    }

    // ---------------- Navigation ----------------

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag }) ShowPage(tag);
    }

    private void Navigate(string tag, bool focusPage)
    {
        _focusPageOnNavigate = focusPage;
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is null) return;
        if (ReferenceEquals(Nav.SelectedItem, item)) { ShowPage(tag); return; }
        Nav.SelectedItem = item;
    }

    private void ShowPage(string tag)
    {
        var page = Tabs.FirstOrDefault(t => t.Tag == tag).Page;
        if (page is null) return;
        if (tag != _currentTag)
        {
            _currentTag = tag;
            ContentFrame.Navigate(page, null, new SuppressNavigationTransitionInfo());
            ContentFrame.BackStack.Clear();
        }
        if (_focusPageOnNavigate)
        {
            _focusPageOnNavigate = false;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusFirstInPage);
        }
    }

    private void SwitchTab(int delta)
    {
        int idx = Array.FindIndex(Tabs, t => t.Tag == _currentTag);
        int next = Math.Clamp(idx + delta, 0, Tabs.Length - 1);
        if (next != idx) Navigate(Tabs[next].Tag, focusPage: true);
    }

    private void Back()
    {
        if (ContentFrame.Content is IBackHandler h && h.HandleBack()) return;
        if (_currentTag != "library") Navigate("library", focusPage: true);
    }

    // ---------------- Gamepad → focus ----------------

    private void OnGamepadAction(GamepadAction action)
    {
        if (Content?.XamlRoot is null) return;
        switch (action)
        {
            case GamepadAction.Up: MoveFocus(FocusNavigationDirection.Up); break;
            case GamepadAction.Down: MoveFocus(FocusNavigationDirection.Down); break;
            case GamepadAction.Left: MoveFocus(FocusNavigationDirection.Left); break;
            case GamepadAction.Right: MoveFocus(FocusNavigationDirection.Right); break;
            case GamepadAction.Accept: InvokeFocused(); break;
            case GamepadAction.Back: Back(); break;
            case GamepadAction.PrevTab: SwitchTab(-1); break;
            case GamepadAction.NextTab: SwitchTab(+1); break;
        }
    }

    private void MoveFocus(FocusNavigationDirection direction)
    {
        var root = Content.XamlRoot;
        if (FocusManager.GetFocusedElement(root) is not Control)
        {
            FocusFirstInPage();
            return;
        }
        var options = new FindNextElementOptions { SearchRoot = root.Content };
        if (FocusManager.FindNextElement(direction, options) is UIElement next) FocusElement(next);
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
        el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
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
                case NavigationViewItem nvi:
                    Nav.SelectedItem = nvi;
                    _focusPageOnNavigate = true;
                    if (nvi.Tag is string tag) ShowPage(tag);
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

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { Back(); e.Handled = true; }
        else if (e.Key == VirtualKey.PageUp) { SwitchTab(-1); e.Handled = true; }
        else if (e.Key == VirtualKey.PageDown) { SwitchTab(+1); e.Handled = true; }
    }

    // ---------------- Foreground / minimized ----------------

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        _isActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_isActive) AppServices.State.RefreshPower();
        UpdatePolling();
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
    /// at 10 Hz, and only while a session is active (the combo is needed while the game has focus).
    /// </summary>
    private void UpdatePolling()
    {
        bool foreground = _isActive && !_isMinimized;
        AppServices.State.IsForeground = foreground;
        var mode = foreground
            ? GamepadPollMode.Foreground
            : AppServices.State.ActiveSession is not null ? GamepadPollMode.ComboOnly : GamepadPollMode.Stopped;
        _gamepad.SetMode(mode);
    }

    private void Minimize()
    {
        if (AppWindow.Presenter is OverlappedPresenter p) p.Minimize();
    }

    private void UpdateSessionBadge()
    {
        var s = AppServices.State.ActiveSession;
        SessionBadge.Text = s is null ? "" : $"● Сессия: {AppServices.State.ActiveSessionName}";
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

    private void ApplyInputSettings(AppSettings s)
    {
        _gamepad.PanicCombo = s.PanicButtons;
        _gamepad.PanicHoldMs = s.PanicHoldMs;

        bool ok = _hotkey?.Register(s.PanicKeyCtrl, s.PanicKeyAlt, s.PanicKeyShift, s.PanicKeyWin, s.PanicKey) ?? false;
        AppServices.SettingsPage.HotkeyStatus = ok
            ? "Сочетание клавиш зарегистрировано в системе."
            : "Не удалось зарегистрировать сочетание клавиш: оно занято другой программой или недоступно. Выберите другое.";
        if (!ok) AppServices.Journal.Warn("Сочетание клавиш для быстрого отключения не зарегистрировано (занято?).");
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppServices.Settings.Changed -= ApplyInputSettings;
        _gamepad.Dispose();
        _hotkey?.Dispose();
        _hotkey = null;
        AppServices.Shutdown();
    }
}
