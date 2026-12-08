using System.Globalization;
using System.Reflection;
using SkiaSharp;

namespace Glance.Core.Themes;

/// <summary>
/// The one way to read and write colour text in a theme (<c>Color</c>, <c>BackColor</c>, <c>TextColor</c>,
/// <c>WarnColor</c>, <c>CritColor</c>, <c>BackgroundColor</c>).
/// Themes store hex (<c>#aarrggbb</c>). Older editor builds stored Avalonia's <c>Color.ToString()</c>, which
/// writes a colour name ("White", "Red") for named colours at full alpha; those names are read here too, so
/// such themes render as they were meant to.
/// </summary>
public static class ColorText
{
    // SKColors has the same .NET/CSS named colours Avalonia's KnownColors writes (plus "Empty", which is no colour name).
    // Checked against Avalonia 12 / SkiaSharp: all 141 names Avalonia writes are here, and only DarkSeaGreen differs
    // (SkiaSharp has #8FBC8B, an old .NET slip; Avalonia and CSS use #8FBC8F, which is what the user picked).
    private static readonly Dictionary<string, SKColor> Names = BuildNames();

    private static Dictionary<string, SKColor> BuildNames()
    {
        var names = typeof(SKColors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(SKColor) && f.Name != nameof(SKColors.Empty))
            .ToDictionary(f => f.Name, f => (SKColor)f.GetValue(null)!, StringComparer.OrdinalIgnoreCase);
        names["DarkSeaGreen"] = new SKColor(0x8F, 0xBC, 0x8F);
        return names;
    }

    /// <summary>Reads hex (<c>#rgb</c>, <c>#argb</c>, <c>#rrggbb</c>, <c>#aarrggbb</c>) or a colour name, case ignored.</summary>
    public static bool TryParse(string? text, out SKColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (SKColor.TryParse(text, out color)) return true;
        return Names.TryGetValue(text.Trim(), out color);
    }

    /// <summary>The colour in <paramref name="text"/>, or <paramref name="fallback"/> when it cannot be read.</summary>
    public static SKColor Parse(string? text, SKColor fallback) => TryParse(text, out var c) ? c : fallback;

    /// <summary>Always <c>#AARRGGBB</c> (never a name), the form themes are saved in.</summary>
    public static string ToHex(byte a, byte r, byte g, byte b) =>
        string.Create(CultureInfo.InvariantCulture, $"#{a:X2}{r:X2}{g:X2}{b:X2}");
}
