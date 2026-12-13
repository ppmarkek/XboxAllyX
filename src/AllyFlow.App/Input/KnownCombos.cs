namespace AllyFlow.App.Input;

public sealed record KnownGamepadCombo(string Owner, string Description, GamepadButtons Buttons, bool Verified);
public sealed record KnownKeyCombo(string Owner, string Description, bool Ctrl, bool Alt, bool Shift, bool Win, string Key, bool Verified);

/// <summary>
/// Combos used by Armoury Crate SE, Xbox Game Bar and common software on ROG Xbox Ally X.
/// TODO(device): every entry with Verified=false is an assumption and must be checked on the RC73XA
/// with the shipped Armoury Crate SE / Xbox full-screen experience. Buttons that are not visible
/// through XInput (Xbox/Guide, Command Center, Library) cannot be detected or overlapped by us directly.
/// </summary>
public static class KnownCombos
{
    public static readonly KnownGamepadCombo[] Gamepad =
    {
        // TODO(device): Xbox button is not reported by XInputGetState; listed for information only.
        new("Xbox Game Bar", "Кнопка Xbox — открыть Game Bar; удержание — меню питания/выключения", GamepadButtons.None, false),
        // TODO(device): Game Bar controller shortcuts (Xbox + X record, Xbox + Y screenshot) — verify defaults.
        new("Xbox Game Bar", "Кнопка Xbox + X / Y — запись и снимок экрана (если включено)", GamepadButtons.None, false),
        // TODO(device): Armoury Crate SE Command Center/Library buttons are vendor HID, not XInput.
        new("Armoury Crate SE", "Кнопка Command Center + A/B/X/Y/крестовина — системные сочетания (клавиатура, снимок, диспетчер задач и т.п.)", GamepadButtons.None, false),
        // TODO(device): verify whether AC SE uses View + Menu in "gamepad/desktop" mode switching.
        new("Armoury Crate SE / Steam / эмуляторы", "View + Menu — меню и выход в лаунчерах и эмуляторах",
            GamepadButtons.View | GamepadButtons.Menu, false),
        new("Игры и Steam Input", "L3 + R3 — часто занято в играх (фонарик, ближний бой, сброс камеры)",
            GamepadButtons.LeftStick | GamepadButtons.RightStick, false),
        new("Игры", "LB + RB — частое игровое сочетание (способности, переключение)",
            GamepadButtons.LB | GamepadButtons.RB, false),
    };

    public static readonly KnownKeyCombo[] Keyboard =
    {
        new("Xbox Game Bar", "Win + G — открыть Game Bar", false, false, false, true, "G", true),
        new("Xbox Game Bar", "Win + Alt + R — начать/остановить запись", false, true, false, true, "R", true),
        new("Xbox Game Bar", "Win + Alt + G — записать последние секунды", false, true, false, true, "G", true),
        new("Xbox Game Bar", "Win + Alt + PrtScn — снимок экрана", false, true, false, true, "PrtScn", true),
        new("Xbox Game Bar", "Win + Alt + B — включить/выключить HDR", false, true, false, true, "B", true),
        new("Xbox Game Bar", "Win + Alt + T — показать/скрыть таймер записи", false, true, false, true, "T", true),
        new("Xbox Game Bar", "Win + Alt + M — микрофон при записи", false, true, false, true, "M", true),
        // TODO(device): Armoury Crate SE maps hardware buttons to keyboard shortcuts; check actual defaults.
        new("Armoury Crate SE", "Ctrl + Shift + Esc — диспетчер задач (через сочетание Command Center)", true, false, true, false, "Esc", false),
        new("Armoury Crate SE", "Win + Ctrl + O — экранная клавиатура (через сочетание Command Center)", true, false, false, true, "O", false),
        new("Armoury Crate SE", "Win + D — показать рабочий стол (через сочетание Command Center)", false, false, false, true, "D", false),
        new("AMD Software", "Alt + R — оверлей AMD Software", false, true, false, false, "R", true),
        new("AMD Software", "Ctrl + Shift + O — метрики производительности AMD", true, false, true, false, "O", true),
    };

    public static IReadOnlyList<string> CheckGamepad(GamepadButtons combo, int holdMs)
    {
        var w = new List<string>();
        if (combo == GamepadButtons.None) { w.Add("Сочетание не задано: быстрое отключение с геймпада не работает."); return w; }
        if (GamepadButtonNames.Count(combo) < 2) w.Add("Одна кнопка: легко нажать случайно во время игры. Используйте 2–4 кнопки.");
        if (holdMs < 500) w.Add("Удержание меньше 0,5 с: возможны случайные срабатывания.");

        var faceOrDpad = GamepadButtons.A | GamepadButtons.B | GamepadButtons.X | GamepadButtons.Y |
                         GamepadButtons.DPadUp | GamepadButtons.DPadDown | GamepadButtons.DPadLeft | GamepadButtons.DPadRight;
        if ((combo & ~faceOrDpad) == GamepadButtons.None)
            w.Add("Только кнопки A/B/X/Y и крестовина: в играх они нажимаются постоянно.");

        foreach (var k in Gamepad.Where(k => k.Buttons != GamepadButtons.None))
        {
            var tag = k.Verified ? "" : " (предположение, проверить на устройстве)";
            if (k.Buttons == combo)
                w.Add($"Конфликт: {k.Owner} — {k.Description}{tag}.");
            else if ((combo & k.Buttons) == k.Buttons)
                w.Add($"Частичное совпадение: ваше сочетание включает «{GamepadButtonNames.Format(k.Buttons)}» ({k.Owner}){tag}. Пока вы зажимаете кнопки, может сработать и оно.");
            else if ((combo & k.Buttons) == combo)
                w.Add($"Частичное совпадение: ваше сочетание входит в «{GamepadButtonNames.Format(k.Buttons)}» ({k.Owner}){tag}.");
        }
        return w;
    }

    public static IReadOnlyList<string> CheckKeyboard(bool ctrl, bool alt, bool shift, bool win, string key)
    {
        var w = new List<string>();
        if (!ctrl && !alt && !shift && !win)
            w.Add("Клавиша без модификаторов может мешать играм. Добавьте Ctrl и/или Alt.");
        if (win) w.Add("Сочетания с Win в основном зарезервированы Windows и Game Bar.");
        foreach (var k in Keyboard)
        {
            if (k.Ctrl == ctrl && k.Alt == alt && k.Shift == shift && k.Win == win &&
                string.Equals(k.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                var tag = k.Verified ? "" : " (предположение, проверить на устройстве)";
                w.Add($"Конфликт: {k.Owner} — {k.Description}{tag}.");
            }
        }
        return w;
    }
}
