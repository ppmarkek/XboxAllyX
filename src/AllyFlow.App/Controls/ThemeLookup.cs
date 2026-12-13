using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AllyFlow.App.Controls;

/// <summary>Resolves Ally Flow tokens from application resources for controls that build visuals in code.</summary>
internal static class ThemeLookup
{
    public static object? Get(string key)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return null;
        try
        {
            return resources.TryGetValue(key, out var value) ? value : null;
        }
        catch
        {
            return null;
        }
    }

    public static Brush Brush(string key, uint fallbackArgb)
    {
        if (Get(key) is Brush b) return b;
        return new SolidColorBrush(Color.FromArgb(
            (byte)(fallbackArgb >> 24), (byte)(fallbackArgb >> 16), (byte)(fallbackArgb >> 8), (byte)fallbackArgb));
    }

    public static Style? Style(string key) => Get(key) as Style;
}
