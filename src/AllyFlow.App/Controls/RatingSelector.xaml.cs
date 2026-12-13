using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace AllyFlow.App.Controls;

/// <summary>
/// Gamepad-first 0..3 rating. D-pad left/right moves between segments, A chooses.
/// The value is readable three ways: numeral, number of filled bars, and a word.
/// Bar color encodes quality, so it follows <see cref="HigherIsBetter"/>
/// (ghosting: 0 is best; responsiveness: 3 is best, matching Texts.cs).
/// </summary>
public sealed partial class RatingSelector : UserControl
{
    public static readonly string[] GhostingLabels = { "Не видны", "При замедлении", "Видны в игре", "Мешают" };
    public static readonly string[] ResponsivenessLabels = { "Мешает играть", "Заметная задержка", "Приемлемо", "Без замечаний" };

    private static readonly string[] s_ratingBrushKeys = { "AfRating0Brush", "AfRating1Brush", "AfRating2Brush", "AfRating3Brush" };
    private static readonly uint[] s_ratingFallback = { 0xFF4FD1A5, 0xFFB5D96A, 0xFFF2B04E, 0xFFFF7A6B };

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(int), typeof(RatingSelector),
            new PropertyMetadata(-1, (d, e) => ((RatingSelector)d).OnValueChanged((int)e.OldValue, (int)e.NewValue)));

    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(RatingSelector),
            new PropertyMetadata(string.Empty, (d, _) => ((RatingSelector)d).UpdateHeader()));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(RatingSelector),
            new PropertyMetadata(null, (d, _) => ((RatingSelector)d).UpdateDescription()));

    public static readonly DependencyProperty LabelsProperty =
        DependencyProperty.Register(nameof(Labels), typeof(IList<string>), typeof(RatingSelector),
            new PropertyMetadata(null, (d, _) => ((RatingSelector)d).Rebuild()));

    public static readonly DependencyProperty HigherIsBetterProperty =
        DependencyProperty.Register(nameof(HigherIsBetter), typeof(bool), typeof(RatingSelector),
            new PropertyMetadata(false, (d, _) => ((RatingSelector)d).Rebuild()));

    public static readonly DependencyProperty IsReadOnlyProperty =
        DependencyProperty.Register(nameof(IsReadOnly), typeof(bool), typeof(RatingSelector),
            new PropertyMetadata(false, (d, _) => ((RatingSelector)d).UpdateReadOnly()));

    private readonly string _group = "rating-" + Guid.NewGuid().ToString("N");
    private readonly RadioButton[] _segments = new RadioButton[4];
    private bool _syncing;

    public RatingSelector()
    {
        InitializeComponent();
        Rebuild();
    }

    public event EventHandler<int>? ValueChanged;

    /// <summary>0..3, or -1 when nothing is chosen yet.</summary>
    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    /// <summary>Full sentence for the chosen value (e.g. Texts.Ghosting(v)), shown under the segments.</summary>
    public string? Description
    {
        get => (string?)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>Four short words for 0..3. Defaults to <see cref="GhostingLabels"/>.</summary>
    public IList<string>? Labels
    {
        get => (IList<string>?)GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public bool HigherIsBetter
    {
        get => (bool)GetValue(HigherIsBetterProperty);
        set => SetValue(HigherIsBetterProperty, value);
    }

    /// <summary>Shows a saved rating without letting focus land on it.</summary>
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    private void Rebuild()
    {
        if (SegmentsHost is null) return;
        SegmentsHost.Children.Clear();
        var labels = Labels is { Count: >= 4 } l ? l : GhostingLabels;
        var style = ThemeLookup.Style("AfRatingSegmentStyle");
        var emptyBrush = ThemeLookup.Brush("AfRatingEmptyBrush", 0xFF3C4350);

        for (int i = 0; i < 4; i++)
        {
            int quality = HigherIsBetter ? 3 - i : i; // 0 = best color
            var fill = ThemeLookup.Brush(s_ratingBrushKeys[quality], s_ratingFallback[quality]);

            var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            for (int b = 0; b < 3; b++)
            {
                bars.Children.Add(new Rectangle
                {
                    Width = 20,
                    Height = 6,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = b < i ? fill : emptyBrush,
                });
            }

            var numeral = new TextBlock
            {
                Text = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                FontSize = 24,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                LineHeight = 28,
            };
            if (ThemeLookup.Get("AfFontDisplay") is FontFamily display) numeral.FontFamily = display;

            var word = new TextBlock
            {
                Text = labels[i],
                FontSize = 16,
                LineHeight = 20,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.WrapWholeWords,
                Foreground = ThemeLookup.Brush("AfTextSecondaryBrush", 0xFFA9B0BD),
            };

            var content = new StackPanel { Spacing = 6 };
            content.Children.Add(numeral);
            content.Children.Add(bars);
            content.Children.Add(word);

            var segment = new RadioButton
            {
                GroupName = _group,
                Content = content,
                Tag = i,
                IsChecked = Value == i,
            };
            if (style is not null) segment.Style = style;
            AutomationProperties.SetName(segment, $"{Header}: {i}, {labels[i]}");
            segment.Checked += Segment_Checked;
            FocusLift.SetScale(segment, 1.04);

            _segments[i] = segment;
            SegmentsHost.Children.Add(segment);
        }

        UpdateHeader();
        UpdateReadOnly();
        UpdateDescription();
    }

    private void Segment_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not RadioButton { Tag: int i }) return;
        Value = i;
    }

    private void OnValueChanged(int oldValue, int newValue)
    {
        _syncing = true;
        try
        {
            for (int i = 0; i < _segments.Length; i++)
                if (_segments[i] is { } s) s.IsChecked = i == newValue;
        }
        finally { _syncing = false; }

        if (oldValue != newValue) ValueChanged?.Invoke(this, newValue);
    }

    private void UpdateHeader()
    {
        if (HeaderBlock is null) return;
        HeaderBlock.Text = Header ?? string.Empty;
        HeaderBlock.Visibility = string.IsNullOrEmpty(Header) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateDescription()
    {
        if (DescriptionBlock is null) return;
        DescriptionBlock.Text = Description ?? string.Empty;
        DescriptionBlock.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateReadOnly()
    {
        foreach (var s in _segments)
        {
            if (s is null) continue;
            s.IsHitTestVisible = !IsReadOnly;
            s.IsTabStop = !IsReadOnly;
        }
    }
}
