using AllyFlow.App.Controls;
using AllyFlow.App.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace AllyFlow.App.Views;

/// <summary>
/// Contract between the shell and a page (docs/design/console-ui.md §11). The window shows <see cref="Hints"/> and
/// <see cref="StatusText"/> on the bottom bar, re-reads them on <see cref="HintsChanged"/>, and offers every controller
/// action to <see cref="HandleAction"/> before its own default (move focus, invoke, back to the library, switch tabs).
/// </summary>
public interface IConsolePage
{
    IReadOnlyList<ButtonHint> Hints { get; }

    /// <summary>Short page status for the left side of the bottom bar; may be empty.</summary>
    string StatusText { get; }

    /// <summary>Raised when <see cref="Hints"/> or <see cref="StatusText"/> changed.</summary>
    event EventHandler? HintsChanged;

    /// <summary>Returns true when the page consumed the action.</summary>
    bool HandleAction(GamepadAction action);

    /// <summary>Puts focus on the page's main action or the element the user left from. False = use the default.</summary>
    bool FocusDefault();
}

internal static class ConsoleHints
{
    public static bool Same(IReadOnlyList<ButtonHint> a, IReadOnlyList<ButtonHint> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Button != b[i].Button || a[i].Label != b[i].Label) return false;
        return true;
    }

    /// <summary>The element that has focus now, or null.</summary>
    public static DependencyObject? Focused(UIElement anyElementInWindow) =>
        anyElementInWindow.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;

    /// <summary>True when <paramref name="element"/> is <paramref name="ancestor"/> or sits inside it.</summary>
    public static bool IsWithin(DependencyObject? element, DependencyObject? ancestor)
    {
        if (ancestor is null) return false;
        for (var d = element; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, ancestor)) return true;
        return false;
    }

    /// <summary>Focus as if moved by the controller, so the ring shows and FocusLift lifts.</summary>
    public static bool FocusKeyboard(Microsoft.UI.Xaml.Controls.Control? c)
    {
        if (c is null || !c.IsEnabled || c.Visibility != Visibility.Visible) return false;
        bool ok = c.Focus(FocusState.Keyboard);
        if (ok) c.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        return ok;
    }
}
