using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AllyFlow.App.Controls;

public sealed class ConsoleTab
{
    public ConsoleTab(string title, string tag, string? glyph = null)
    {
        Title = title;
        Tag = tag;
        Glyph = glyph;
    }

    public string Title { get; }
    /// <summary>Navigation key, e.g. "library".</summary>
    public string Tag { get; }
    /// <summary>Optional Segoe Fluent Icons glyph shown before the title.</summary>
    public string? Glyph { get; }
}

/// <summary>
/// Top tab bar. LB/RB call <see cref="MovePrevious"/>/<see cref="MoveNext"/> (wrapping);
/// the LB/RB caps are tappable too. Selection is shown by brighter text plus an accent bar, not by color alone.
/// </summary>
public sealed partial class ConsoleTabBar : UserControl
{
    public static readonly DependencyProperty TabsProperty =
        DependencyProperty.Register(nameof(Tabs), typeof(IList<ConsoleTab>), typeof(ConsoleTabBar),
            new PropertyMetadata(null, (d, _) => ((ConsoleTabBar)d).Rebuild()));

    public static readonly DependencyProperty SelectedIndexProperty =
        DependencyProperty.Register(nameof(SelectedIndex), typeof(int), typeof(ConsoleTabBar),
            new PropertyMetadata(-1, (d, e) => ((ConsoleTabBar)d).OnSelectedIndexChanged((int)e.OldValue, (int)e.NewValue)));

    public static readonly DependencyProperty TrailingContentProperty =
        DependencyProperty.Register(nameof(TrailingContent), typeof(object), typeof(ConsoleTabBar),
            new PropertyMetadata(null, (d, e) => ((ConsoleTabBar)d).TrailingHost.Content = e.NewValue));

    private readonly string _group = "tabs-" + Guid.NewGuid().ToString("N");
    private readonly List<RadioButton> _headers = new();
    private bool _syncing;

    public ConsoleTabBar()
    {
        InitializeComponent();
    }

    /// <summary>Raised with the new index after the user or code changes the selection.</summary>
    public event EventHandler<int>? SelectionChanged;

    public IList<ConsoleTab>? Tabs
    {
        get => (IList<ConsoleTab>?)GetValue(TabsProperty);
        set => SetValue(TabsProperty, value);
    }

    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public ConsoleTab? SelectedTab =>
        Tabs is { } t && SelectedIndex >= 0 && SelectedIndex < t.Count ? t[SelectedIndex] : null;

    /// <summary>Right side of the bar: session capsule, power source.</summary>
    public object? TrailingContent
    {
        get => GetValue(TrailingContentProperty);
        set => SetValue(TrailingContentProperty, value);
    }

    public void MoveNext() => Step(+1);
    public void MovePrevious() => Step(-1);

    public void SelectByTag(string tag)
    {
        if (Tabs is null) return;
        for (int i = 0; i < Tabs.Count; i++)
            if (Tabs[i].Tag == tag) { SelectedIndex = i; return; }
    }

    private void Step(int delta)
    {
        int n = Tabs?.Count ?? 0;
        if (n == 0) return;
        int current = SelectedIndex < 0 ? 0 : SelectedIndex;
        SelectedIndex = ((current + delta) % n + n) % n;
    }

    private void Rebuild()
    {
        TabsHost.Children.Clear();
        _headers.Clear();
        if (Tabs is null) return;

        var style = ThemeLookup.Style("AfTabHeaderStyle");
        var icons = ThemeLookup.Get("AfFontIcons") as Microsoft.UI.Xaml.Media.FontFamily;
        for (int i = 0; i < Tabs.Count; i++)
        {
            var tab = Tabs[i];
            object content = tab.Title;
            if (tab.Glyph is not null)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                var icon = new FontIcon { Glyph = tab.Glyph, FontSize = 18 };
                if (icons is not null) icon.FontFamily = icons;
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = tab.Title, VerticalAlignment = VerticalAlignment.Center });
                content = row;
            }

            var header = new RadioButton
            {
                GroupName = _group,
                Content = content,
                Tag = i,
                IsChecked = i == SelectedIndex,
            };
            if (style is not null) header.Style = style;
            AutomationProperties.SetName(header, tab.Title);
            header.Checked += Header_Checked;
            _headers.Add(header);
            TabsHost.Children.Add(header);
        }
    }

    private void Header_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not RadioButton { Tag: int i }) return;
        SelectedIndex = i;
    }

    private void OnSelectedIndexChanged(int oldIndex, int newIndex)
    {
        _syncing = true;
        try
        {
            for (int i = 0; i < _headers.Count; i++) _headers[i].IsChecked = i == newIndex;
        }
        finally { _syncing = false; }

        if (oldIndex != newIndex) SelectionChanged?.Invoke(this, newIndex);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => MovePrevious();
    private void Next_Click(object sender, RoutedEventArgs e) => MoveNext();
}
