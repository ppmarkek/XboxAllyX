namespace AllyFlow.App.Input;

/// <summary>XInput button bits, plus synthetic bits for the analog triggers.</summary>
[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Menu = 0x0010,
    View = 0x0020,
    LeftStick = 0x0040,
    RightStick = 0x0080,
    LB = 0x0100,
    RB = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
    LT = 0x10000,
    RT = 0x20000,
}

public static class GamepadButtonNames
{
    public static readonly (GamepadButtons Button, string Label)[] All =
    {
        (GamepadButtons.LB, "LB"), (GamepadButtons.RB, "RB"),
        (GamepadButtons.LT, "LT"), (GamepadButtons.RT, "RT"),
        (GamepadButtons.View, "View (⧉)"), (GamepadButtons.Menu, "Menu (☰)"),
        (GamepadButtons.LeftStick, "L3 (нажатие левого стика)"), (GamepadButtons.RightStick, "R3 (нажатие правого стика)"),
        (GamepadButtons.A, "A"), (GamepadButtons.B, "B"), (GamepadButtons.X, "X"), (GamepadButtons.Y, "Y"),
        (GamepadButtons.DPadUp, "Крестовина ↑"), (GamepadButtons.DPadDown, "Крестовина ↓"),
        (GamepadButtons.DPadLeft, "Крестовина ←"), (GamepadButtons.DPadRight, "Крестовина →"),
    };

    public static string Format(GamepadButtons b)
    {
        if (b == GamepadButtons.None) return "не задано";
        return string.Join(" + ", All.Where(x => b.HasFlag(x.Button)).Select(x => x.Label.Split(' ')[0]));
    }

    public static int Count(GamepadButtons b) => System.Numerics.BitOperations.PopCount((uint)b);
}
