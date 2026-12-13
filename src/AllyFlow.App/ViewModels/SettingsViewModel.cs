using System.Collections.ObjectModel;
using AllyFlow.App.Input;
using AllyFlow.App.Services;
using AllyFlow.Metrics.PresentMon;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllyFlow.App.ViewModels;

public sealed class ButtonOption : ObservableObject
{
    private readonly Action _changed;
    private bool? _isChecked;

    public ButtonOption(GamepadButtons button, string label, bool isChecked, Action changed)
    {
        Button = button;
        Label = label;
        _isChecked = isChecked;
        _changed = changed;
    }

    public GamepadButtons Button { get; }
    public string Label { get; }

    /// <summary>GlyphCap name for the button (A, LB, View, Up …).</summary>
    public string Cap => Button switch
    {
        GamepadButtons.LeftStick => "L3",
        GamepadButtons.RightStick => "R3",
        GamepadButtons.DPadUp => "Up",
        GamepadButtons.DPadDown => "Down",
        GamepadButtons.DPadLeft => "Left",
        GamepadButtons.DPadRight => "Right",
        _ => Button.ToString(),
    };

    /// <summary>Words next to the cap, so the button reads without knowing the cap shapes.</summary>
    public string Caption => Button switch
    {
        GamepadButtons.LB => "Левый бампер",
        GamepadButtons.RB => "Правый бампер",
        GamepadButtons.LT => "Левый курок",
        GamepadButtons.RT => "Правый курок",
        GamepadButtons.View => "Просмотр",
        GamepadButtons.Menu => "Меню",
        GamepadButtons.LeftStick => "Левый стик",
        GamepadButtons.RightStick => "Правый стик",
        GamepadButtons.DPadUp => "Крестовина",
        GamepadButtons.DPadDown => "Крестовина",
        GamepadButtons.DPadLeft => "Крестовина",
        GamepadButtons.DPadRight => "Крестовина",
        _ => "Кнопка",
    };

    public bool? IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) _changed(); } }
}

public sealed class KeyOption : ObservableObject
{
    private readonly Action<KeyOption> _selected;
    private bool? _isChecked;

    public KeyOption(string key, bool isChecked, Action<KeyOption> selected)
    {
        Key = key;
        _isChecked = isChecked;
        _selected = selected;
    }

    public string Key { get; }
    public bool? IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value) && value == true) _selected(this); }
    }
}

/// <summary>A conflict check line: warnings get the warning glyph, «no conflicts» gets the info glyph.</summary>
public sealed record CheckLine(string Text, bool IsWarning)
{
    public string Glyph => IsWarning ? "\uE7BA" : "\uE946";
}

public sealed class SettingsViewModel : ObservableObject
{
    private int _holdMs;
    private bool? _ctrl, _alt, _shift, _win;
    private string _key;
    private string _status = "";
    private string _hotkeyStatus = "";

    public SettingsViewModel()
    {
        var s = AppServices.Settings.Current;
        _holdMs = s.PanicHoldMs;
        _ctrl = s.PanicKeyCtrl;
        _alt = s.PanicKeyAlt;
        _shift = s.PanicKeyShift;
        _win = s.PanicKeyWin;
        _key = s.PanicKey;
        foreach (var (b, label) in GamepadButtonNames.All)
            Buttons.Add(new ButtonOption(b, label, s.PanicButtons.HasFlag(b), Recheck));
        foreach (var k in HotkeyService.Keys)
            Keys.Add(new KeyOption(k, k == _key, OnKeySelected));
        Recheck();
    }

    public ObservableCollection<ButtonOption> Buttons { get; } = new();
    public ObservableCollection<KeyOption> Keys { get; } = new();
    public ObservableCollection<CheckLine> GamepadWarnings { get; } = new();
    public ObservableCollection<CheckLine> KeyboardWarnings { get; } = new();

    public IReadOnlyList<CheckLine> KnownComboLines { get; } =
        KnownCombos.Gamepad.Select(k => new CheckLine($"{k.Owner}: {k.Description}{(k.Verified ? "" : " — TODO: проверить на устройстве")}", !k.Verified))
            .Concat(KnownCombos.Keyboard.Select(k => new CheckLine($"{k.Owner}: {k.Description}{(k.Verified ? "" : " — TODO: проверить на устройстве")}", !k.Verified)))
            .ToList();

    private GamepadButtons Combo => Buttons.Where(b => b.IsChecked == true).Aggregate(GamepadButtons.None, (a, b) => a | b.Button);

    public string ComboText => $"Сочетание: {GamepadButtonNames.Format(Combo)}, удерживать {_holdMs / 1000.0:0.#} с";
    public string KeyText => $"Клавиатура: {FormatKey()}";

    public bool? Hold500 { get => _holdMs == 500; set => SetHold(value, 500); }
    public bool? Hold1000 { get => _holdMs == 1000; set => SetHold(value, 1000); }
    public bool? Hold2000 { get => _holdMs == 2000; set => SetHold(value, 2000); }

    public bool? Ctrl { get => _ctrl; set { if (SetProperty(ref _ctrl, value)) Recheck(); } }
    public bool? Alt { get => _alt; set { if (SetProperty(ref _alt, value)) Recheck(); } }
    public bool? Shift { get => _shift; set { if (SetProperty(ref _shift, value)) Recheck(); } }
    public bool? Win { get => _win; set { if (SetProperty(ref _win, value)) Recheck(); } }

    // ---- «Интерфейс»: applied and saved at once ----
    public bool UiSounds
    {
        get => AppServices.Settings.Current.UiSounds;
        set => SaveInterface(s => s.UiSounds = value, nameof(UiSounds), AppServices.Settings.Current.UiSounds != value);
    }

    public bool ReduceMotion
    {
        get => AppServices.Settings.Current.ReduceMotion;
        set => SaveInterface(s => s.ReduceMotion = value, nameof(ReduceMotion), AppServices.Settings.Current.ReduceMotion != value);
    }

    public bool ShowButtonHints
    {
        get => AppServices.Settings.Current.ShowButtonHints;
        set => SaveInterface(s => s.ShowButtonHints = value, nameof(ShowButtonHints), AppServices.Settings.Current.ShowButtonHints != value);
    }

    // ---- «Права администратора» ----
    /// <summary>Ask for administrator rights at the next start (one UAC prompt).</summary>
    public bool RunElevated
    {
        get => AppServices.Settings.Current.RunElevated;
        set
        {
            if (AppServices.Settings.Current.RunElevated == value) return;
            SaveInterface(s => s.RunElevated = value, nameof(RunElevated), differs: true);
            Status = "Сохранено. Действует со следующего запуска Ally Flow.";
        }
    }

    public string RightsStatus =>
        Elevation.IsElevated
            ? "Сейчас Ally Flow работает с правами администратора: проверка генерации и замер FPS доступны."
            : PresentMonRunner.HasCaptureRights(out _)
                ? "Сейчас Ally Flow работает без прав администратора, но захват кадров разрешён группой «Пользователи журналов производительности»."
                : Elevation.CanElevate
                    ? "Сейчас Ally Flow работает без прав администратора: проверка генерации и замер FPS недоступны."
                    : "Ваша учётная запись Windows не администратор, поэтому Ally Flow не может попросить права. " +
                      "Попросите администратора добавить вас в группу «Пользователи журналов производительности».";

    public bool CanRestartElevated => Elevation.CanElevate;

    public void RestartElevated()
    {
        var r = Elevation.RestartElevated(AppServices.State.SelectedGame?.Key, out string? error);
        Status = r switch
        {
            Elevation.RelaunchResult.Declined => "Права не получены: в запросе Windows выбрано «Нет».",
            Elevation.RelaunchResult.Failed => "Не удалось перезапустить: " + error,
            _ => "Перезапуск с правами администратора…",
        };
    }

    private void SaveInterface(Action<AppSettings> change, string name, bool differs)
    {
        if (!differs) return;
        var s = AppServices.Settings.Current.Clone();
        change(s);
        AppServices.Settings.Save(s);
        OnPropertyChanged(name);
        Status = "Сохранено.";
    }

    public string Status { get => _status; set => SetProperty(ref _status, value); }

    /// <summary>Set by MainWindow after trying RegisterHotKey.</summary>
    public string HotkeyStatus { get => _hotkeyStatus; set => SetProperty(ref _hotkeyStatus, value); }

    public void Save()
    {
        var s = AppServices.Settings.Current.Clone();
        s.PanicButtons = Combo;
        s.PanicHoldMs = _holdMs;
        s.PanicKeyCtrl = _ctrl == true;
        s.PanicKeyAlt = _alt == true;
        s.PanicKeyShift = _shift == true;
        s.PanicKeyWin = _win == true;
        s.PanicKey = _key;
        AppServices.Settings.Save(s);
        AppServices.Journal.Info($"Быстрое отключение: геймпад {GamepadButtonNames.Format(s.PanicButtons)} ({s.PanicHoldMs} мс), клавиатура {FormatKey()}.");
        Status = "Сочетания сохранены.";
    }

    public void Emergency() => AppServices.Actions.EmergencyDisable("кнопка в настройках");

    private string FormatKey()
    {
        var parts = new List<string>();
        if (_ctrl == true) parts.Add("Ctrl");
        if (_alt == true) parts.Add("Alt");
        if (_shift == true) parts.Add("Shift");
        if (_win == true) parts.Add("Win");
        parts.Add(_key);
        return string.Join(" + ", parts);
    }

    private void OnKeySelected(KeyOption k)
    {
        _key = k.Key;
        Recheck();
    }

    private void SetHold(bool? v, int ms)
    {
        if (v != true || _holdMs == ms) return;
        _holdMs = ms;
        OnPropertyChanged(nameof(Hold500));
        OnPropertyChanged(nameof(Hold1000));
        OnPropertyChanged(nameof(Hold2000));
        Recheck();
    }

    private void Recheck()
    {
        GamepadWarnings.Clear();
        foreach (var w in KnownCombos.CheckGamepad(Combo, _holdMs)) GamepadWarnings.Add(new CheckLine(w, true));
        if (GamepadWarnings.Count == 0)
            GamepadWarnings.Add(new CheckLine("Известных конфликтов нет (список предположений нужно проверить на устройстве).", false));

        KeyboardWarnings.Clear();
        foreach (var w in KnownCombos.CheckKeyboard(_ctrl == true, _alt == true, _shift == true, _win == true, _key))
            KeyboardWarnings.Add(new CheckLine(w, true));
        if (KeyboardWarnings.Count == 0)
            KeyboardWarnings.Add(new CheckLine("Известных конфликтов нет. Занятость другими программами проверяется при сохранении.", false));

        OnPropertyChanged(nameof(ComboText));
        OnPropertyChanged(nameof(KeyText));
        Status = "";
    }
}
