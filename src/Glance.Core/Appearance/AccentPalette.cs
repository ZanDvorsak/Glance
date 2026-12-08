using System.Globalization;

namespace Glance.Core.Appearance;

/// <summary>An opaque or translucent colour as four bytes (no UI library needed, so the rules can be tested).</summary>
public readonly record struct Argb(byte A, byte R, byte G, byte B)
{
    public static Argb Rgb(byte r, byte g, byte b) => new(255, r, g, b);

    /// <summary>Reads <c>#RRGGBB</c> or <c>#AARRGGBB</c>.</summary>
    public static Argb Parse(string hex)
    {
        var s = hex.TrimStart('#');
        uint v = uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return s.Length switch
        {
            6 => new Argb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v),
            8 => new Argb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v),
            _ => throw new FormatException("Expected #RRGGBB or #AARRGGBB: " + hex),
        };
    }

    public Argb WithAlpha(byte a) => this with { A = a };

    /// <summary><c>#AARRGGBB</c>, the form Avalonia's <c>Color.Parse</c> reads.</summary>
    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    /// <summary>WCAG relative luminance (0 black .. 1 white), alpha ignored.</summary>
    public double Luminance
    {
        get
        {
            static double Channel(byte c)
            {
                double s = c / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(R) + 0.7152 * Channel(G) + 0.0722 * Channel(B);
        }
    }

    /// <summary>WCAG contrast ratio between two colours (1 .. 21).</summary>
    public static double Contrast(Argb a, Argb b)
    {
        double la = a.Luminance, lb = b.Luminance;
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>This colour moved <paramref name="amount"/> (0..1) of the way towards <paramref name="other"/>; alpha stays.</summary>
    public Argb Mix(Argb other, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        return new Argb(A, M(R, other.R), M(G, other.G), M(B, other.B));
    }
}

/// <summary>
/// The accent colours the editor uses, made from the Windows accent colour (or a calm teal when Windows gives none), in the
/// seven shades Windows apps know (<c>SystemAccentColor</c>, <c>Light1..3</c>, <c>Dark1..3</c>), plus the few roles Glance
/// uses them for. The accent is used sparingly: selection, the primary action and outputs that are on.
/// </summary>
public sealed record AccentPalette(Argb Accent, Argb Light1, Argb Light2, Argb Light3, Argb Dark1, Argb Dark2, Argb Dark3)
{
    /// <summary>Used when Windows reports no accent colour (or a transparent one): a calm teal.</summary>
    public static readonly Argb Fallback = Argb.Parse("#FF2B8A82");

    /// <summary>The panel colours the accent is drawn on (see <c>App.axaml</c>); text in the accent must stay readable on them.</summary>
    public static readonly Argb DarkSurface = Argb.Parse("#FF202020"), LightSurface = Argb.Parse("#FFF3F3F3");

    /// <summary>Accent text and icons need at least this contrast on the panel colour (WCAG AA for normal text).</summary>
    public const double MinTextContrast = 4.5;

    /// <summary>The palette for an accent colour from Windows; null, or one that is not opaque enough to see, gives <see cref="Fallback"/>.</summary>
    public static AccentPalette From(Argb? platformAccent)
    {
        var a = platformAccent is { A: >= 0x80 } p ? p with { A = 255 } : Fallback;
        var white = Argb.Rgb(255, 255, 255);
        var black = Argb.Rgb(0, 0, 0);
        return new AccentPalette(a,
            a.Mix(white, 0.25), a.Mix(white, 0.5), a.Mix(white, 0.7),
            a.Mix(black, 0.2), a.Mix(black, 0.4), a.Mix(black, 0.6));
    }

    /// <summary>Fill of the primary button, the active output and the selection marker: lighter in dark mode, darker in light mode (as Windows does).</summary>
    public Argb Fill(bool dark) => dark ? Light2 : Dark1;

    /// <summary>Black or white, whichever reads better on <see cref="Fill"/>.</summary>
    public Argb OnFill(bool dark)
    {
        var fill = Fill(dark);
        var white = Argb.Rgb(255, 255, 255);
        var black = Argb.Rgb(0, 0, 0);
        return Argb.Contrast(fill, white) >= Argb.Contrast(fill, black) ? white : black;
    }

    /// <summary>
    /// Accent text and icons on the panel colour: <c>Light3</c> in dark mode, <c>Dark2</c> in light mode, moved further towards
    /// white (dark mode) or black (light mode) until it reaches <see cref="MinTextContrast"/>.
    /// </summary>
    public Argb Text(bool dark)
    {
        var surface = dark ? DarkSurface : LightSurface;
        var target = dark ? Argb.Rgb(255, 255, 255) : Argb.Rgb(0, 0, 0);
        var c = dark ? Light3 : Dark2;
        for (int i = 0; i < 20 && Argb.Contrast(c, surface) < MinTextContrast; i++) c = c.Mix(target, 0.15);
        return c;
    }

    /// <summary>A quiet tint of the accent for selected rows and outputs that are on (translucent over the panel).</summary>
    public Argb Subtle(bool dark) => Fill(dark).WithAlpha(dark ? (byte)0x33 : (byte)0x29);
}
