using AllyFlow.Core.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AllyFlow.App.Controls;

public sealed partial class StatusPill : UserControl
{
    public static readonly DependencyProperty StateProperty =
        DependencyProperty.Register(nameof(State), typeof(FrameGenState), typeof(StatusPill),
            new PropertyMetadata(FrameGenState.Unavailable, (d, _) => ((StatusPill)d).Update()));

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusPill),
            new PropertyMetadata(null, (d, _) => ((StatusPill)d).Update()));

    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(StatusPill),
            new PropertyMetadata(false, (d, _) => ((StatusPill)d).Update()));

    public StatusPill()
    {
        InitializeComponent();
        Loaded += (_, _) => Update();
    }

    public FrameGenState State
    {
        get => (FrameGenState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    /// <summary>Optional override; by default the short word for <see cref="State"/> is shown.</summary>
    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>28 epx variant for library tiles.</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    /// <summary>Short capsule words. Full sentences stay in <c>Texts.FrameGen</c> and the detail line.</summary>
    public static string ShortText(FrameGenState s) => s switch
    {
        FrameGenState.Working => "Работает",
        FrameGenState.OnUnconfirmed => "Включено, не проверено",
        FrameGenState.Off => "Выключено",
        FrameGenState.Unavailable => "Недоступно",
        _ => s.ToString(),
    };

    private void Update()
    {
        if (Label is null) return;
        var text = string.IsNullOrWhiteSpace(Text) ? ShortText(State) : Text!;
        Label.Text = text;
        AutomationProperties.SetName(this, "AFMF: " + text);
        VisualStateManager.GoToState(this, State.ToString(), false);
        VisualStateManager.GoToState(this, IsCompact ? "Compact" : "Regular", false);
    }
}
