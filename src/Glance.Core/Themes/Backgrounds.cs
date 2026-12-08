using Glance.Core.Appearance;

namespace Glance.Core.Themes;

/// <summary>
/// "No background": a theme's background colour with alpha 0. The desktop widget then shows the desktop through it; the USB
/// display, full screen and the preview window have nothing behind them and show black.
/// </summary>
public static class Backgrounds
{
    /// <summary>True for a fully see-through colour (#00RRGGBB). #RRGGBB and colours that cannot be read are not.</summary>
    public static bool IsNone(string? colour) => TryParse(colour, out var c) && c.A == 0;

    /// <summary>The background a page is drawn on: its own colour, else the theme's (as <see cref="ThemeRenderer"/> does).</summary>
    public static string Of(Theme theme, ThemePage page) =>
        string.IsNullOrWhiteSpace(page.BackgroundColor) ? theme.BackgroundColor : page.BackgroundColor!;

    /// <summary>True when something behind the page would show through (alpha below 255).</summary>
    public static bool IsSeeThrough(string? colour) => TryParse(colour, out var c) && c.A < 255;

    /// <summary>
    /// The colour with no background switched on (alpha 0) or off (opaque again). The RGB part is kept so switching back
    /// brings the old colour back; a colour that is already partly shown is left alone when switching off.
    /// </summary>
    public static string WithNone(string? colour, bool none)
    {
        if (!TryParse(colour, out var c)) c = new Argb(255, 0, 0, 0);
        if (none) return c.WithAlpha(0).ToString();
        return c.A == 0 ? c.WithAlpha(255).ToString() : c.ToString();
    }

    /// <summary>Reads theme colour text the way the renderer does (<see cref="ColorText"/>: hex or a colour name such as
    /// "White" or "Transparent", which older editor builds saved).</summary>
    internal static bool TryParse(string? colour, out Argb c)
    {
        if (ColorText.TryParse(colour, out var s)) { c = new Argb(s.Alpha, s.Red, s.Green, s.Blue); return true; }
        c = default;
        return false;
    }
}
