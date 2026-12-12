using System.Reflection;
using Glance.Core.Appearance;
using Glance.Core.Presets;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Tests;

/// <summary>A custom accent in the More widgets gallery: any colour, kept readable on the dark screens the presets draw on.</summary>
public class PresetAccentTests
{
    private const string Blue = "#FF40C4FF";

    public static IEnumerable<object[]> AllPresets() => PresetLibrary.All.Select(p => new object[] { p.Id });
    private static WidgetPreset Get(string id) => PresetLibrary.All.Single(p => p.Id == id);

    /// <summary>Custom colours from very dark to very light, greys close to the tracks, and saturated primaries.</summary>
    public static IEnumerable<object[]> CustomColours() => new[]
    {
        "#FF000000", "#FF101010", "#FF202733", "#FF000080", "#FF3B1F0A", "#FF2E0B3A", "#FF0A3B2E",   // very dark
        "#FF454951", "#FF555555", "#FF666666", "#FF1F2630",                                         // greys close to the tracks
        "#FF0000FF", "#FFFF0000", "#FF00FF00", "#FFFF00FF", "#FF008080",                             // primaries and the like
        "#FFFFFFFF", "#FFFFFFF0", "#FFFFF3B0", "#FFE0F7FF", "#FFF5E6FF",                             // very light
    }.Select(c => new object[] { c });

    // ---- the rule --------------------------------------------------------------------------------------------------

    [Fact]
    public void The_seven_swatches_are_drawn_exactly_as_they_are()
    {
        Assert.Equal(new[] { "Blue", "Green", "Orange", "Purple", "Pink", "Red", "White" }, PresetAccents.Swatches.Select(s => s.Name));
        Assert.Equal(Blue, PresetAccents.Default);
        foreach (var s in PresetAccents.Swatches)
        {
            Assert.True(PresetAccents.IsReadable(Argb.Parse(s.Argb)), s.Name);
            Assert.Equal(s.Argb, PresetAccents.Readable(s.Argb));
        }
    }

    [Theory]
    [InlineData("#FFFFFFFF")] [InlineData("#FFFFFFF0")] [InlineData("#FFFFF3B0")] [InlineData("#FFE0F7FF")] [InlineData("#FFFFC0CB")]
    [InlineData("#FF0000FF")] [InlineData("#FFFF0000")] [InlineData("#FF00FF00")] [InlineData("#FFFF00FF")] [InlineData("#FF00FFFF")]
    public void Light_and_saturated_colours_are_kept_as_chosen(string colour) =>
        Assert.Equal(colour, PresetAccents.Readable(colour));

    [Theory]
    [InlineData("#FF000000")] [InlineData("#FF101010")] [InlineData("#FF000080")] [InlineData("#FF3B1F0A")] [InlineData("#FF2E0B3A")]
    [InlineData("#FF555555")] [InlineData("#FF454951")] [InlineData("#FF1F2630")]
    public void Dark_colours_and_greys_like_the_track_are_lightened_until_they_show(string colour)
    {
        var chosen = Argb.Parse(colour);
        var drawn = Argb.Parse(PresetAccents.Readable(colour));
        Assert.NotEqual(chosen, drawn);
        Assert.True(PresetAccents.IsReadable(drawn));
        Assert.True(PresetAccents.Lightness(drawn) >= PresetAccents.MinLightness);
        Assert.All(PresetAccents.Tracks, t => Assert.True(PresetAccents.Distance(drawn, t) >= PresetAccents.MinTrackDistance));
        Assert.True(PresetAccents.Lightness(drawn) > PresetAccents.Lightness(chosen));
        // only as light as needed: no lighter than a grey needs to clear the lightest track (the hardest case), give or take a step
        Assert.True(PresetAccents.Lightness(drawn) <= PresetAccents.Lightness(PresetAccents.Tracks[0]) + PresetAccents.MinTrackDistance + 0.02,
            $"{chosen} -> {drawn}, lightness {PresetAccents.Lightness(drawn):0.000}");
    }

    [Theory]
    [InlineData("#FF000080")] [InlineData("#FF121646")] [InlineData("#FF3B1F0A")] [InlineData("#FF2E0B3A")] [InlineData("#FF0A3B2E")]
    [InlineData("#FF400000")] [InlineData("#FF003300")]
    public void A_lightened_colour_keeps_its_hue_and_most_of_its_colour(string colour)
    {
        var chosen = Argb.Parse(colour);
        var drawn = Argb.Parse(PresetAccents.Readable(colour));
        Assert.NotEqual(chosen, drawn);
        double dh = Math.Abs(PresetAccents.Hue(drawn) - PresetAccents.Hue(chosen));
        Assert.True(Math.Min(dh, 360 - dh) <= 6, $"{chosen} -> {drawn}: hue {PresetAccents.Hue(chosen):0} -> {PresetAccents.Hue(drawn):0}");
        // a lighter shade, not a washed-out grey: at least most of the colourfulness stays
        Assert.True(PresetAccents.Chroma(drawn) >= 0.75 * PresetAccents.Chroma(chosen), $"{chosen} -> {drawn}");
    }

    [Fact]
    public void A_grey_stays_grey()
    {
        var drawn = Argb.Parse(PresetAccents.Readable("#FF333333"));
        Assert.True(drawn.R == drawn.G && drawn.G == drawn.B, drawn.ToString());
        Assert.True(drawn.R > 0x33);
    }

    [Fact]
    public void Any_colour_comes_out_opaque_and_readable_and_a_readable_one_unchanged()
    {
        var random = new Random(20261212);
        for (int i = 0; i < 4000; i++)
        {
            var c = new Argb((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            var opaque = c with { A = 255 };
            var drawn = Argb.Parse(PresetAccents.Readable(c.ToString()));
            Assert.Equal(255, drawn.A);
            Assert.True(PresetAccents.IsReadable(drawn), $"{c} -> {drawn}");
            if (PresetAccents.IsReadable(opaque)) Assert.Equal(opaque, drawn);
        }
    }

    [Fact]
    public void The_lightest_track_is_the_translucent_one_on_a_solid_card()
    {
        // the lightest surface a fill has to stand out from; if the cards or tracks change, the rule follows them
        Assert.Equal(Argb.Parse("#FF454951"), PresetAccents.Tracks[0]);   // #33FFFFFF over #FF161B26
        Assert.True(PresetAccents.Tracks.All(t => PresetAccents.Lightness(t) <= PresetAccents.Lightness(PresetAccents.Tracks[0])));
        Assert.True(PresetAccents.MinLightness > PresetAccents.Lightness(PresetAccents.Tracks[2]));
    }

    [Theory]
    // reference values from Björn Ottosson's OKLab (sRGB in, L / chroma / hue in degrees)
    [InlineData("#FFFFFFFF", 1.000, 0.000, double.NaN)]
    [InlineData("#FF000000", 0.000, 0.000, double.NaN)]
    [InlineData("#FFFF0000", 0.628, 0.258, 29.2)]
    [InlineData("#FF00FF00", 0.866, 0.295, 142.5)]
    [InlineData("#FF0000FF", 0.452, 0.313, 264.1)]
    [InlineData("#FF808080", 0.600, 0.000, double.NaN)]
    public void OKLab_matches_known_values(string colour, double l, double chroma, double hue)
    {
        var c = Argb.Parse(colour);
        Assert.Equal(l, PresetAccents.Lightness(c), 0.002);
        Assert.Equal(chroma, PresetAccents.Chroma(c), 0.002);
        if (!double.IsNaN(hue)) Assert.Equal(hue, PresetAccents.Hue(c), 0.3);
    }

    [Fact]
    public void Lightening_lands_on_real_screen_colours_that_read_back_at_their_lightness()
    {
        // the inverse OKLab: a lifted colour measured again has the lightness it was lifted to (give or take one byte of rounding)
        foreach (var colour in new[] { "#FF121646", "#FF400000", "#FF2E0B3A", "#FF000000" })
        {
            var drawn = Argb.Parse(PresetAccents.Readable(colour));
            Assert.InRange(PresetAccents.Lightness(drawn), PresetAccents.MinLightness, 0.62);
        }
        Assert.Equal(Argb.Parse("#FF737373"), Argb.Parse(PresetAccents.Readable("#FF000000")));
    }

    // ---- the window's choice --------------------------------------------------------------------------------------------

    [Fact]
    public void A_new_choice_is_the_default_swatch_with_no_custom_colour()
    {
        var a = new AccentChoice();
        Assert.Equal(PresetAccents.Default, a.Accent);
        Assert.Null(a.Custom);
        Assert.False(a.UseCustom);
        Assert.False(a.Lightened);
        Assert.Equal(PresetAccents.Default, a.PickerColour);
        Assert.False(a.ReuseCustom());   // nothing to bring back yet
        Assert.False(a.UseCustom);
    }

    [Fact]
    public void A_custom_colour_becomes_the_accent_and_stays_after_a_swatch_is_picked()
    {
        var a = new AccentChoice();
        Assert.True(a.PickCustom("#80FFD23F"));
        Assert.Equal("#FFFFD23F", a.Accent);   // opaque
        Assert.True(a.UseCustom);
        Assert.Equal("#FFFFD23F", a.PickerColour);

        Assert.True(a.PickSwatch("#FFFF6B6B"));
        Assert.False(a.UseCustom);
        Assert.Equal("#FFFF6B6B", a.Accent);
        Assert.Equal("#FFFFD23F", a.Custom);          // kept
        Assert.Equal("#FFFFD23F", a.PickerColour);    // the picker still shows it

        Assert.True(a.ReuseCustom());
        Assert.Equal("#FFFFD23F", a.Accent);
        Assert.False(a.ReuseCustom());   // already the accent
    }

    [Fact]
    public void The_picker_starts_from_the_chosen_swatch_until_a_custom_colour_exists()
    {
        var a = new AccentChoice();
        a.PickSwatch("#FFA78BFA");
        Assert.Equal("#FFA78BFA", a.PickerColour);
        Assert.False(a.PickCustom("not a colour"));
        Assert.False(a.UseCustom);
        Assert.Null(a.Custom);
    }

    [Fact]
    public void Only_a_change_of_accent_asks_for_a_redraw()
    {
        var a = new AccentChoice();
        Assert.False(a.PickSwatch(PresetAccents.Default));   // already Blue
        Assert.False(a.PickCustom(PresetAccents.Default));   // same colour, now as the custom one
        Assert.True(a.UseCustom);
        Assert.False(a.PickSwatch(PresetAccents.Default));   // back to the swatch, same colour
        Assert.False(a.UseCustom);
    }

    [Fact]
    public void The_choice_says_when_the_presets_lighten_it()
    {
        var a = new AccentChoice();
        a.PickCustom("#FF121646");
        Assert.True(a.Lightened);
        Assert.Equal(PresetAccents.Readable("#FF121646"), a.Drawn);
        a.PickSwatch("#FFFFFFFF");
        Assert.False(a.Lightened);
        a.PickCustom("#FFFFF3B0");
        Assert.False(a.Lightened);
    }

    [Theory]
    [InlineData("#80FF0000", "#FFFF0000")]
    [InlineData("#00FF6B6B", "#FFFF6B6B")]
    [InlineData("#abc", "#FFAABBCC")]
    [InlineData("#a78bfa", "#FFA78BFA")]
    [InlineData("Orange", "#FFFFA500")]
    [InlineData("white", "#FFFFFFFF")]
    public void Custom_colours_are_read_as_opaque_hex_from_any_form(string text, string expected)
    {
        Assert.True(PresetAccents.TryRead(text, out var hex));
        Assert.Equal(expected, hex);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("not a colour")] [InlineData("#12345")]
    public void Text_that_is_not_a_colour_gives_the_default_accent(string? text)
    {
        Assert.False(PresetAccents.TryRead(text, out _));
        Assert.Equal(PresetAccents.Default, PresetAccents.Readable(text));
    }

    // ---- presets built with a custom accent --------------------------------------------------------------------------

    private static readonly PropertyInfo[] ColourProperties = typeof(Widget).GetProperties()
        .Where(p => p.PropertyType == typeof(string) && p.Name.EndsWith("Color", StringComparison.Ordinal) && p.CanRead).ToArray();

    [Theory, MemberData(nameof(AllPresets))]
    public void A_custom_accent_replaces_the_accent_everywhere_and_nothing_else(string id)
    {
        Assert.Contains(ColourProperties, p => p.Name == nameof(Widget.Color));
        Assert.Contains(ColourProperties, p => p.Name == nameof(Widget.BackColor));
        foreach (var custom in new[] { "#FFC8FF00", "#FF000080", "#FFFFF3B0", "#FF555555" })
            foreach (var style in Enum.GetValues<PanelStyle>())
            {
                var expected = PresetAccents.Readable(custom);
                var reference = Get(id).Build(Fake.Typical(), new PresetOptions(Blue, style)).Widgets;
                var built = Get(id).Build(Fake.Typical(), new PresetOptions(custom, style)).Widgets;
                Assert.Equal(reference.Count, built.Count);
                for (int i = 0; i < built.Count; i++)
                    foreach (var p in ColourProperties)
                    {
                        var was = (string?)p.GetValue(reference[i]);
                        var now = (string?)p.GetValue(built[i]);
                        Assert.Equal(was == Blue ? expected : was, now);
                    }
            }
    }

    [Theory, MemberData(nameof(CustomColours))]
    public void Every_preset_and_template_draws_a_custom_accent_readably(string custom)
    {
        var drawn = PresetAccents.Readable(custom);
        Assert.True(PresetAccents.IsReadable(Argb.Parse(drawn)));
        foreach (var p in PresetLibrary.All)
        {
            var r = p.Build(Fake.Typical(), new PresetOptions(custom));
            foreach (var w in r.Widgets.Where(w => w.Kind is WidgetKind.Bar or WidgetKind.Gauge or WidgetKind.Graph))
                Assert.Equal(drawn, w.Color);
        }
        foreach (var t in ThemeTemplates.All)
        {
            var theme = t.Build(Fake.Typical(), new PresetOptions(custom));
            foreach (var w in theme.Pages.SelectMany(pg => pg.Widgets).Where(w => w.Kind is WidgetKind.Bar or WidgetKind.Gauge or WidgetKind.Graph))
                Assert.Equal(drawn, w.Color);
        }
    }

    [Fact]
    public void The_network_arrows_take_the_custom_accent_too()
    {
        var r = Get("network-card").Build(Fake.Typical(), new PresetOptions("#FF000080"));
        var arrows = r.Widgets.Where(w => w.Kind == WidgetKind.Text && w.Text is "↓" or "↑").ToList();
        Assert.Equal(2, arrows.Count);
        Assert.All(arrows, a => Assert.Equal(PresetAccents.Readable("#FF000080"), a.Color));
    }

    // ---- on the screen -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("#FF000000", PanelStyle.Solid)] [InlineData("#FF000000", PanelStyle.Glass)] [InlineData("#FF555555", PanelStyle.Solid)]
    [InlineData("#FF000080", PanelStyle.Glass)] [InlineData("#FFFFFFF0", PanelStyle.Solid)] [InlineData("#FFFFF3B0", PanelStyle.None)]
    public void A_bar_fill_stands_out_from_its_track_on_the_screen(string custom, PanelStyle style)
    {
        // CPU temperature card on the typical PC: a level bar at 14,78 182 x 8, the CPU at 65 of 100 degrees (below amber)
        var r = Get("cpu-temp-card").Build(Fake.Typical(), new PresetOptions(custom, style));
        var bar = r.Widgets.Single(w => w.Kind == WidgetKind.Bar);
        var theme = new Theme { Width = (int)r.Width, Height = (int)r.Height, BackgroundColor = "#FF000000" };
        foreach (var w in r.Widgets) theme.Widgets.Add(w);
        using var bmp = Fake.Render(theme, new FakeSource(Fake.Typical()));
        int y = (int)(bar.Y + bar.Height / 2);
        var fill = bmp.GetPixel((int)(bar.X + 10), y);
        var track = bmp.GetPixel((int)(bar.X + bar.Width - 10), y);
        var background = bmp.GetPixel((int)(bar.X + bar.Width - 10), (int)bar.Y - 12);   // the card, right of the value
        Assert.True(PresetAccents.Distance(ToArgb(fill), ToArgb(track)) >= PresetAccents.MinTrackDistance - 0.02, $"fill {fill} track {track}");
        Assert.True(PresetAccents.Distance(ToArgb(fill), ToArgb(background)) >= PresetAccents.MinTrackDistance, $"fill {fill} card {background}");
        Assert.True(PresetAccents.Lightness(ToArgb(fill)) >= PresetAccents.MinLightness - 0.02, $"fill {fill}");
    }

    [Theory]
    [InlineData("#FF000000")] [InlineData("#FF000080")] [InlineData("#FFFFFFF0")]
    public void A_graph_line_shows_on_its_card(string custom)
    {
        var r = Get("cpu-load-graph").Build(Fake.Typical(), new PresetOptions(custom, PanelStyle.Glass));
        var graph = r.Widgets.Single(w => w.Kind == WidgetKind.Graph);
        var theme = new Theme { Width = (int)r.Width, Height = (int)r.Height, BackgroundColor = "#FF000000" };
        foreach (var w in r.Widgets) theme.Widgets.Add(w);
        using var renderer = new ThemeRenderer();
        renderer.SeedGraphHistory(theme.ActivePage, new FakeSource(Fake.Typical()));
        using var bmp = Fake.Render(theme, new FakeSource(Fake.Typical()), renderer: renderer);
        var accent = Argb.Parse(PresetAccents.Readable(custom));
        // some pixel in the graph is the line itself, in the drawn accent, and the accent stands out from the card
        bool found = false;
        for (int x = (int)graph.X; x < graph.X + graph.Width && !found; x++)
            for (int y = (int)graph.Y; y < graph.Y + graph.Height && !found; y++)
                found = Fake.Near(bmp.GetPixel(x, y), accent.R, accent.G, accent.B, 10);
        Assert.True(found, "no graph pixel in " + accent);
        var card = ToArgb(bmp.GetPixel((int)graph.X + 2, (int)graph.Y - 4));
        Assert.True(PresetAccents.Distance(accent, card) >= PresetAccents.MinTrackDistance);
    }

    private static Argb ToArgb(SKColor c) => new(255, c.Red, c.Green, c.Blue);
}
