using Glance.Core.Appearance;
using Glance.Core.Themes;

namespace Glance.Core.Presets;

/// <summary>One of the gallery's ready-made accent colours.</summary>
public sealed record AccentSwatch(string Name, string Argb);

/// <summary>
/// The accent colours of the presets: the gallery's ready-made swatches, reading a custom colour, and the rule that keeps any
/// colour readable on the dark screens the presets are drawn on (walkthrough <c>docs/walkthroughs/widgets-custom-accent.md</c> in git history).
/// </summary>
/// <remarks>
/// The presets draw the accent as a bar or arc on a thin grey track, as a graph line on a dark card, and as small arrows on the
/// network card; the tracks and cards stay the same whatever the accent. The seven swatches are all light enough for that, and so
/// is any light colour (White is one of the swatches). A dark colour, or a grey close to the track, would vanish, so it is made
/// lighter just far enough to stand out: lighter than <see cref="MinLightness"/> and at least <see cref="MinTrackDistance"/> away
/// from every track, both in OKLab (perceptual lightness and colour distance, so a saturated blue or red counts as visible where a
/// grey of the same luminance would not). Only its OKLab lightness is raised: the hue stays, and so does the colourfulness as far
/// as the screen's colours allow, so a dark navy becomes a lighter navy rather than a grey.
/// </remarks>
public static class PresetAccents
{
    public static IReadOnlyList<AccentSwatch> Swatches { get; } = new AccentSwatch[]
    {
        new("Blue", "#FF40C4FF"), new("Green", "#FF34D399"), new("Orange", "#FFFF9F43"), new("Purple", "#FFA78BFA"),
        new("Pink", "#FFF472B6"), new("Red", "#FFFF6B6B"), new("White", "#FFFFFFFF"),
    };

    /// <summary>The accent presets use when none is given, or when the given text is not a colour.</summary>
    public static string Default => Swatches[0].Argb;

    /// <summary>The least OKLab lightness (0 black .. 1 white) an accent needs to show on a near-black screen.</summary>
    public const double MinLightness = 0.42;

    /// <summary>The least OKLab distance an accent needs from each track it fills, so a bar or arc stands out from its track.</summary>
    public const double MinTrackDistance = 0.15;

    /// <summary>
    /// The tracks the presets draw the accent on, as they look on the screen: the translucent track on a solid card and on a glass
    /// card over black, and the instrument track of the large presets. The first is the lightest, so it is the one that matters most.
    /// </summary>
    public static IReadOnlyList<Argb> Tracks { get; } = new[]
    {
        Over(Argb.Parse(Ctx.TrackColor), Argb.Parse(Ctx.SolidPanel)),
        Over(Argb.Parse(Ctx.TrackColor), Over(Argb.Parse(Ctx.GlassPanel), Argb.Rgb(0, 0, 0))),
        Argb.Parse(Instrument.TrackColor),
    };

    /// <summary>
    /// Reads a colour as a user may give it (<c>#rgb</c>, <c>#rrggbb</c>, <c>#aarrggbb</c> or a colour name) and returns it as an
    /// opaque <c>#FFRRGGBB</c>: the presets draw their accent at full strength, so any transparency is dropped.
    /// </summary>
    public static bool TryRead(string? text, out string argb)
    {
        argb = "";
        if (!ColorText.TryParse(text, out var c)) return false;
        argb = ColorText.ToHex(255, c.Red, c.Green, c.Blue);
        return true;
    }

    /// <summary>
    /// The colour the presets draw with for <paramref name="accent"/>: the colour itself (made opaque) when it is readable on the
    /// tracks and the dark screen, otherwise the same hue made just light enough to be (see <see cref="Lighten"/>). Text that is not
    /// a colour gives <see cref="Default"/>.
    /// </summary>
    public static string Readable(string? accent)
    {
        if (!TryRead(accent, out var hex)) hex = Default;
        var c = Argb.Parse(hex);
        return IsReadable(c) ? hex : Lighten(c).ToString();
    }

    /// <summary>The OKLab lightness steps <see cref="Lighten"/> tries.</summary>
    public const double LightnessStep = 0.005;

    /// <summary>
    /// <paramref name="c"/> with its OKLab lightness raised in <see cref="LightnessStep"/>s until it is readable, keeping its hue
    /// and as much of its chroma as the sRGB gamut holds at that lightness. White when nothing lighter is (not reached in practice).
    /// </summary>
    public static Argb Lighten(Argb c)
    {
        var (l0, a, b) = OkLab(c);
        for (double l = l0 + LightnessStep; l < 1; l += LightnessStep)
        {
            var lifted = InGamut(l, a, b);
            if (IsReadable(lifted)) return lifted;
        }
        return Argb.Rgb(255, 255, 255);
    }

    /// <summary>The colour at OKLab lightness <paramref name="l"/> with the most of chroma (a, b) that fits in sRGB, hue kept.</summary>
    private static Argb InGamut(double l, double a, double b)
    {
        if (TryFromOkLab(l, a, b, out var full)) return full;
        double lo = 0, hi = 1;   // chroma scale: 0 (grey, always fits) .. 1 (does not fit)
        for (int i = 0; i < 16; i++)
        {
            double mid = (lo + hi) / 2;
            if (TryFromOkLab(l, a * mid, b * mid, out _)) lo = mid; else hi = mid;
        }
        TryFromOkLab(l, a * lo, b * lo, out var fitted);
        return fitted;
    }

    private static bool TryFromOkLab(double l, double a, double b, out Argb c)
    {
        double l_ = l + 0.3963377774 * a + 0.2158037573 * b;
        double m_ = l - 0.1055613458 * a - 0.0638541728 * b;
        double s_ = l - 0.0894841775 * a - 1.2914855480 * b;
        double lc = l_ * l_ * l_, mc = m_ * m_ * m_, sc = s_ * s_ * s_;
        double r = 4.0767416621 * lc - 3.3077115913 * mc + 0.2309699292 * sc;
        double g = -1.2684380046 * lc + 2.6097574011 * mc - 0.3413193965 * sc;
        double bl = -0.0041960863 * lc - 0.7034186147 * mc + 1.7076147010 * sc;
        const double eps = 1e-4;
        bool fits = r >= -eps && r <= 1 + eps && g >= -eps && g <= 1 + eps && bl >= -eps && bl <= 1 + eps;
        static byte Encode(double v)
        {
            v = Math.Clamp(v, 0, 1);
            double s = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(s, 0, 1) * 255);
        }
        c = Argb.Rgb(Encode(r), Encode(g), Encode(bl));
        return fits;
    }

    /// <summary>True when the presets can draw with <paramref name="c"/> as it is (see the remarks on <see cref="PresetAccents"/>).</summary>
    public static bool IsReadable(Argb c)
    {
        var lab = OkLab(c);
        if (lab.L < MinLightness) return false;
        foreach (var t in Tracks)
            if (Distance(lab, OkLab(t)) < MinTrackDistance) return false;
        return true;
    }

    /// <summary>OKLab hue angle of a colour in degrees (0 .. 360), alpha ignored; meaningless for greys.</summary>
    public static double Hue(Argb c)
    {
        var (_, a, b) = OkLab(c);
        var h = Math.Atan2(b, a) * 180 / Math.PI;
        return h < 0 ? h + 360 : h;
    }

    /// <summary>OKLab chroma (colourfulness, 0 for greys) of a colour, alpha ignored.</summary>
    public static double Chroma(Argb c)
    {
        var (_, a, b) = OkLab(c);
        return Math.Sqrt(a * a + b * b);
    }

    /// <summary>OKLab lightness of a colour (0 black .. 1 white), alpha ignored.</summary>
    public static double Lightness(Argb c) => OkLab(c).L;

    /// <summary>OKLab distance between two colours (0 the same; about 0.02 is just noticeable), alpha ignored.</summary>
    public static double Distance(Argb a, Argb b) => Distance(OkLab(a), OkLab(b));

    private static double Distance((double L, double A, double B) x, (double L, double A, double B) y) =>
        Math.Sqrt((x.L - y.L) * (x.L - y.L) + (x.A - y.A) * (x.A - y.A) + (x.B - y.B) * (x.B - y.B));

    /// <summary><paramref name="top"/> drawn over the opaque <paramref name="bottom"/>.</summary>
    private static Argb Over(Argb top, Argb bottom) => bottom.Mix(top with { A = 255 }, top.A / 255.0) with { A = 255 };

    // Björn Ottosson's OKLab, from sRGB.
    private static (double L, double A, double B) OkLab(Argb c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }
}
