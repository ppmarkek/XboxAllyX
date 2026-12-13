using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AllyFlow.App.Controls;

/// <summary>
/// Attached property: <c>ctl:FocusLift.Scale="1.04"</c> scales an element up while it (or a child) holds
/// gamepad/keyboard focus. Uses <see cref="UIElement.Scale"/> with a <see cref="Vector3Transition"/>, so the
/// animation runs on the compositor and never re-lays out. Pointer/touch focus does not lift.
/// With <see cref="MotionPolicy.AnimationsEnabled"/> false the scale changes instantly.
/// </summary>
public static class FocusLift
{
    private static readonly TimeSpan s_duration = TimeSpan.FromMilliseconds(150);

    public static readonly DependencyProperty ScaleProperty =
        DependencyProperty.RegisterAttached("Scale", typeof(double), typeof(FocusLift),
            new PropertyMetadata(1.0, OnScaleChanged));

    public static double GetScale(DependencyObject d) => (double)d.GetValue(ScaleProperty);
    public static void SetScale(DependencyObject d, double value) => d.SetValue(ScaleProperty, value);

    private static void OnScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        el.GotFocus -= OnGotFocus;
        el.LostFocus -= OnLostFocus;
        if ((double)e.NewValue != 1.0)
        {
            el.GotFocus += OnGotFocus;
            el.LostFocus += OnLostFocus;
        }
        else
        {
            Apply(el, 1.0);
        }
    }

    private static void OnGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not UIElement el) return;
        var state = (e.OriginalSource as Control)?.FocusState ?? FocusState.Keyboard;
        if (state == FocusState.Pointer) return;
        Apply(el, GetScale(el));
    }

    private static void OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is UIElement el) Apply(el, 1.0);
    }

    private static void Apply(UIElement el, double scale)
    {
        var size = el.ActualSize;
        el.CenterPoint = new Vector3(size.X / 2f, size.Y / 2f, 0f);
        if (MotionPolicy.AnimationsEnabled)
        {
            el.ScaleTransition ??= new Vector3Transition { Duration = s_duration };
        }
        else
        {
            el.ScaleTransition = null;
        }
        var s = (float)scale;
        el.Scale = new Vector3(s, s, 1f);
    }
}
