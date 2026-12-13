using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AllyFlow.App.Controls;

public sealed partial class GlyphCap : UserControl
{
    public static readonly DependencyProperty ButtonNameProperty =
        DependencyProperty.Register(nameof(ButtonName), typeof(string), typeof(GlyphCap),
            new PropertyMetadata("A", (d, _) => ((GlyphCap)d).Update()));

    public GlyphCap()
    {
        InitializeComponent();
        Update();
    }

    /// <summary>Controller button name: A, B, X, Y, LB, RB, LT, RT, View, Menu, L3, R3, Up, Down, Left, Right (D-pad).</summary>
    public string ButtonName
    {
        get => (string)GetValue(ButtonNameProperty);
        set => SetValue(ButtonNameProperty, value);
    }

    private void Update()
    {
        if (CapText is null) return;
        var name = (ButtonName ?? string.Empty).Trim();

        // Drawn glyphs for the two buttons whose printed label is a picture, not a letter.
        string? glyph = name.ToLowerInvariant() switch
        {
            "menu" => "\uE700",
            "view" => "\uE8C8",
            "up" => "\uE74A",
            "down" => "\uE74B",
            "left" => "\uE72B",
            "right" => "\uE72A",
            _ => null,
        };

        CapIcon.Visibility = glyph is null ? Visibility.Collapsed : Visibility.Visible;
        CapText.Visibility = glyph is null ? Visibility.Visible : Visibility.Collapsed;
        if (glyph is not null) CapIcon.Glyph = glyph;
        CapText.Text = name;

        bool wide = glyph is not null || name.Length > 1;
        var style = ThemeLookup.Style(wide ? "AfGlyphCapWideStyle" : "AfGlyphCapStyle");
        if (style is not null) Cap.Style = style;
    }
}
