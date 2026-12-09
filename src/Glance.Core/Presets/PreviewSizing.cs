namespace Glance.Core.Presets;

/// <summary>
/// How big the gallery and the templates window show a preview. Small presets and 480 x 320 themes keep the usual one-column
/// card; large presets and monitor-sized themes span two or three columns so their text stays readable instead of shrinking.
/// </summary>
public static class PreviewSizing
{
    /// <summary>Gallery card size for a preset of this width: 1 = one column (up to 280 px), 2 = half a row (up to 600 px), 3 = a whole row.</summary>
    public static int GallerySpan(double width) => width <= 280 ? 1 : width <= 600 ? 2 : 3;

    /// <summary>
    /// Width of a gallery card: one column; half of a three-column row, so two large presets sit side by side (a 560 px preset
    /// shows at about three quarters of its size); or the whole row.
    /// </summary>
    public static double GalleryCardWidth(double presetWidth, double column, double gap)
    {
        double row = SpanWidth(3, column, gap);
        return GallerySpan(presetWidth) switch { 1 => column, 2 => (row - gap) / 2, _ => row };
    }

    /// <summary>
    /// Template columns a theme of this size spans: a strip (4:1 or wider) the whole row, a large landscape screen two columns,
    /// the 480 x 320 display and tall screens (shown taller instead) one.
    /// </summary>
    public static int TemplateSpan(int width, int height)
    {
        if (width <= 0 || height <= 0) return 1;
        if (width >= height * 4) return 3;
        return width > height && (width > 640 || height > 480) ? 2 : 1;
    }

    /// <summary>Width of a card spanning <paramref name="span"/> columns of <paramref name="column"/> px with <paramref name="gap"/> px between them.</summary>
    public static double SpanWidth(int span, double column, double gap) => span * column + (span - 1) * gap;

    /// <summary>
    /// The box a template's preview is drawn into: the card's width less its <paramref name="inset"/>; the usual
    /// <paramref name="baseHeight"/> for a one-column card, twice that for a tall screen, and the theme's own shape for a wide card.
    /// </summary>
    public static (double Width, double Height) TemplatePreview(int width, int height, double column, double gap, double inset, double baseHeight)
    {
        int span = TemplateSpan(width, height);
        double w = SpanWidth(span, column, gap) - inset;
        if (height > width) return (w, 2 * baseHeight);
        if (span == 1 || width <= 0) return (w, baseHeight);
        return (w, Math.Round(w * height / width));
    }

    /// <summary>True for the Glance USB display's own size.</summary>
    public static bool IsDisplaySize(int width, int height) => width == 480 && height == 320;

    /// <summary>"1920 × 1080, 1 page" under a template's name.</summary>
    public static string TemplateCaption(int width, int height, int pages) =>
        $"{width} × {height}, {pages} {(pages == 1 ? "page" : "pages")}";
}
