using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AllyFlow.App.Controls;

/// <summary>One controller hint, e.g. ("A", "Начать замер"). <see cref="Tag"/> lets the page map a tap to its action.</summary>
public sealed class ButtonHint
{
    public ButtonHint(string button, string label, object? tag = null)
    {
        Button = button;
        Label = label;
        Tag = tag ?? button;
    }

    public string Button { get; }
    public string Label { get; }
    public object Tag { get; }
    public string AutomationName => $"{Button}: {Label}";
}

public sealed class ButtonHintEventArgs : EventArgs
{
    public ButtonHintEventArgs(ButtonHint hint) => Hint = hint;
    public ButtonHint Hint { get; }
}

/// <summary>
/// Bottom hint bar. The page supplies the hints for its current state; a tap raises <see cref="HintInvoked"/>
/// so touch does exactly what the physical button does.
/// </summary>
public sealed partial class ButtonHintBar : UserControl
{
    public static readonly DependencyProperty HintsProperty =
        DependencyProperty.Register(nameof(Hints), typeof(IEnumerable<ButtonHint>), typeof(ButtonHintBar),
            new PropertyMetadata(null, (d, e) => ((ButtonHintBar)d).HintsHost.ItemsSource = e.NewValue));

    public static readonly DependencyProperty StatusTextProperty =
        DependencyProperty.Register(nameof(StatusText), typeof(string), typeof(ButtonHintBar),
            new PropertyMetadata(string.Empty, (d, e) => ((ButtonHintBar)d).StatusBlock.Text = e.NewValue as string ?? string.Empty));

    public ButtonHintBar()
    {
        InitializeComponent();
    }

    public event EventHandler<ButtonHintEventArgs>? HintInvoked;

    public IEnumerable<ButtonHint>? Hints
    {
        get => (IEnumerable<ButtonHint>?)GetValue(HintsProperty);
        set => SetValue(HintsProperty, value);
    }

    public string StatusText
    {
        get => (string)GetValue(StatusTextProperty);
        set => SetValue(StatusTextProperty, value);
    }

    private void Hint_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ButtonHint hint)
            HintInvoked?.Invoke(this, new ButtonHintEventArgs(hint));
    }
}
