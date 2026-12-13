using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace AllyFlow.App.Controls;

/// <summary>
/// Read-only 0..3 rating as three small bars plus the numeral, for summaries (game card, run cards).
/// Same encoding as <see cref="RatingSelector"/>: bar count = value, color = quality per <see cref="HigherIsBetter"/>.
/// -1 shows empty bars and «—».
/// </summary>
public sealed class RatingBars : StackPanel
{
    private static readonly string[] s_brushKeys = { "AfRating0Brush", "AfRating1Brush", "AfRating2Brush", "AfRating3Brush" };
    private static readonly uint[] s_fallback = { 0xFF4FD1A5, 0xFFB5D96A, 0xFFF2B04E, 0xFFFF7A6B };

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(int), typeof(RatingBars),
            new PropertyMetadata(-1, (d, _) => ((RatingBars)d).Rebuild()));

    public static readonly DependencyProperty HigherIsBetterProperty =
        DependencyProperty.Register(nameof(HigherIsBetter), typeof(bool), typeof(RatingBars),
            new PropertyMetadata(false, (d, _) => ((RatingBars)d).Rebuild()));

    public RatingBars()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        VerticalAlignment = VerticalAlignment.Center;
        Rebuild();
    }

    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public bool HigherIsBetter
    {
        get => (bool)GetValue(HigherIsBetterProperty);
        set => SetValue(HigherIsBetterProperty, value);
    }

    private void Rebuild()
    {
        Children.Clear();
        int v = Value;
        bool rated = v is >= 0 and <= 3;
        var empty = ThemeLookup.Brush("AfRatingEmptyBrush", 0xFF3C4350);
        var fill = empty;
        if (rated)
        {
            int quality = HigherIsBetter ? 3 - v : v;
            fill = ThemeLookup.Brush(s_brushKeys[quality], s_fallback[quality]);
        }

        for (int b = 0; b < 3; b++)
        {
            Children.Add(new Rectangle
            {
                Width = 16,
                Height = 6,
                RadiusX = 2,
                RadiusY = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = rated && b < v ? fill : empty,
            });
        }

        var numeral = new TextBlock
        {
            Text = rated ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—",
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeLookup.Brush("AfTextBrush", 0xFFECEEF3),
        };
        Children.Add(numeral);
    }
}
