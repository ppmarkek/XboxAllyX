using AllyFlow.Core.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AllyFlow.App.Controls;

/// <summary>
/// Library tile. Shows <see cref="Image"/> (an extracted exe icon or real art) when set, otherwise a monogram
/// on one of six muted grounds picked by a stable hash of <see cref="HueKey"/>. <see cref="IsAddTile"/> turns it
/// into the "Добавить запущенную игру" tile. Lifts on gamepad focus via <see cref="FocusLift"/>.
/// </summary>
public sealed partial class GameTile : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(GameTile),
            new PropertyMetadata(string.Empty, (d, _) => ((GameTile)d).Update()));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(GameTile),
            new PropertyMetadata(null, (d, _) => ((GameTile)d).Update()));

    public static readonly DependencyProperty ImageProperty =
        DependencyProperty.Register(nameof(Image), typeof(ImageSource), typeof(GameTile),
            new PropertyMetadata(null, (d, _) => ((GameTile)d).Update()));

    public static readonly DependencyProperty HueKeyProperty =
        DependencyProperty.Register(nameof(HueKey), typeof(string), typeof(GameTile),
            new PropertyMetadata(null, (d, _) => ((GameTile)d).Update()));

    public static readonly DependencyProperty IsAddTileProperty =
        DependencyProperty.Register(nameof(IsAddTile), typeof(bool), typeof(GameTile),
            new PropertyMetadata(false, (d, _) => ((GameTile)d).Update()));

    /// <summary>Boxed <see cref="FrameGenState"/> or null (no capsule).</summary>
    public static readonly DependencyProperty StateProperty =
        DependencyProperty.Register(nameof(State), typeof(object), typeof(GameTile),
            new PropertyMetadata(null, (d, _) => ((GameTile)d).Update()));

    public GameTile()
    {
        InitializeComponent();
        Update();
    }

    public event RoutedEventHandler? Click;

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Short secondary line, e.g. the profile summary. Hidden while a state capsule is shown.</summary>
    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public ImageSource? Image
    {
        get => (ImageSource?)GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    /// <summary>Stable key for the monogram ground, usually the game key. Falls back to <see cref="Title"/>.</summary>
    public string? HueKey
    {
        get => (string?)GetValue(HueKeyProperty);
        set => SetValue(HueKeyProperty, value);
    }

    public bool IsAddTile
    {
        get => (bool)GetValue(IsAddTileProperty);
        set => SetValue(IsAddTileProperty, value);
    }

    public FrameGenState? State
    {
        get => GetValue(StateProperty) as FrameGenState?;
        set => SetValue(StateProperty, value);
    }

    /// <summary>Moves focus into the tile, e.g. when a page opens or after B returns here.</summary>
    public bool FocusTile(FocusState state = FocusState.Programmatic) => TileButton.Focus(state);

    public static string Monogram(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "?";
        var words = title.Split(new[] { ' ', '-', ':', '_', '.' }, StringSplitOptions.RemoveEmptyEntries)
                         .Where(w => char.IsLetterOrDigit(w[0]))
                         .ToArray();
        if (words.Length == 0) return title.Trim()[..1].ToUpperInvariant();
        var letters = words.Length == 1 ? words[0][..Math.Min(2, words[0].Length)] : $"{words[0][0]}{words[1][0]}";
        return letters.ToUpperInvariant();
    }

    private static int StableHue(string key)
    {
        // FNV-1a: string.GetHashCode is randomized per process, tiles must keep their color between launches.
        uint h = 2166136261;
        foreach (char c in key) { h ^= c; h *= 16777619; }
        return (int)(h % 6);
    }

    /// <summary>The same monogram ground a tile with this key gets, for art drawn outside a tile (card header).</summary>
    public static Brush ArtBrush(string? key) =>
        ThemeLookup.Brush($"AfTileHue{StableHue(key ?? string.Empty)}Brush", 0xFF2A3550);

    private void TileButton_Click(object sender, RoutedEventArgs e) => Click?.Invoke(this, e);

    private void Update()
    {
        if (TitleBlock is null) return;

        TitleBlock.Text = Title ?? string.Empty;
        AutomationProperties.SetName(TileButton, Title ?? string.Empty);

        bool add = IsAddTile;
        bool hasImage = !add && Image is not null;
        Cover.Source = hasImage ? Image : null;
        Cover.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        AddIcon.Visibility = add ? Visibility.Visible : Visibility.Collapsed;
        MonogramBlock.Visibility = !add && !hasImage ? Visibility.Visible : Visibility.Collapsed;
        MonogramBlock.Text = Monogram(Title);

        Art.Background = add
            ? ThemeLookup.Brush("AfAccentSubtleBrush", 0xFF232C47)
            : ThemeLookup.Brush($"AfTileHue{StableHue(HueKey ?? Title ?? string.Empty)}Brush", 0xFF2A3550);

        if (State is { } s && !add)
        {
            Pill.State = s;
            Pill.Visibility = Visibility.Visible;
            SubtitleBlock.Visibility = Visibility.Collapsed;
        }
        else
        {
            Pill.Visibility = Visibility.Collapsed;
            SubtitleBlock.Text = Subtitle ?? string.Empty;
            SubtitleBlock.Visibility = string.IsNullOrEmpty(Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
