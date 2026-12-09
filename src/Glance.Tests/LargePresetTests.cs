using Glance.Core.Presets;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Tests;

/// <summary>The Large gallery category, the compact summary cards and the starter themes built from them (docs/design/large-presets.md).</summary>
public class LargePresetTests
{
    private static readonly PresetOptions Options = new("#FF40C4FF", PanelStyle.Glass);
    private static WidgetPreset Get(string id) => PresetLibrary.All.Single(p => p.Id == id);
    private static readonly string[] LargeIds = { "large-cpu", "large-gpu", "large-memory", "large-drives", "large-network", "large-cores", "large-strip", "large-clock" };
    private static readonly string[] CompactIds = { "cpu-summary", "gpu-summary", "memory-summary", "drive-summary" };
    public static IEnumerable<object[]> NewPresets() => LargeIds.Concat(CompactIds).Select(id => new object[] { id });

    /// <summary>A typical PC with these drive letters instead of just C.</summary>
    private static List<SensorInfo> WithDrives(params string[] letters)
    {
        var list = Fake.Typical().Where(s => !s.Id.StartsWith("/drive/")).ToList();
        foreach (var l in letters)
        {
            var up = l.ToUpperInvariant() + ":";
            list.Add(new($"/drive/{l}/data/0", "Drive " + up, up + " Used Space", "Data", 100, "GB"));
            list.Add(new($"/drive/{l}/data/1", "Drive " + up, up + " Free Space", "Data", 400, "GB"));
            list.Add(new($"/drive/{l}/data/2", "Drive " + up, up + " Total Size", "Data", 500, "GB"));
            list.Add(new($"/drive/{l}/load/0", "Drive " + up, up + " Utilization", "Load", 20, "%"));
        }
        return list;
    }

    [Fact]
    public void The_drive_summary_shows_drive_C_when_there_is_one()
    {
        var r = Get("drive-summary").Build(WithDrives("a", "c", "d"), Options);
        Assert.Contains(r.Widgets, w => w.Text == "Drive C");
        Assert.Contains(r.Widgets, w => w.SensorId == "/drive/c/load/0");
        var other = Get("drive-summary").Build(WithDrives("d", "e"), Options);
        Assert.Contains(other.Widgets, w => w.SensorId == "/drive/d/load/0");
    }

    [Fact]
    public void The_Large_category_has_the_eight_large_presets_in_order()
    {
        Assert.Contains("Large", PresetLibrary.Categories);
        Assert.Equal(LargeIds, PresetLibrary.All.Where(p => p.Category == "Large").Select(p => p.Id));
        Assert.All(CompactIds, id => Assert.Equal("Overview", Get(id).Category));
    }

    [Theory]
    [InlineData("large-cpu", 560, 260)]
    [InlineData("large-gpu", 560, 260)]
    [InlineData("large-memory", 560, 160)]
    [InlineData("large-network", 560, 200)]
    [InlineData("large-cores", 560, 220)]
    [InlineData("large-strip", 1600, 110)]
    [InlineData("large-clock", 560, 220)]
    [InlineData("cpu-summary", 216, 136)]
    [InlineData("drive-summary", 216, 136)]
    public void Presets_have_the_agreed_sizes(string id, double w, double h)
    {
        var r = Get(id).Build(Fake.Typical(), Options);
        Assert.Equal((w, h), (r.Width, r.Height));
    }

    [Theory, MemberData(nameof(NewPresets))]
    public void New_presets_build_on_a_typical_PC_and_on_one_without_sensors_and_stay_in_bounds(string id)
    {
        foreach (var sensors in new[] { Fake.Typical(), new List<SensorInfo>() })
        {
            var r = Get(id).Build(sensors, Options);
            Assert.NotEmpty(r.Widgets);
            if (sensors.Count > 0) Assert.Empty(r.Missing);
            foreach (var w in r.Widgets)
            {
                Assert.InRange(w.X, -0.5, r.Width + 0.5);
                Assert.InRange(w.Y, -0.5, r.Height + 0.5);
                if (w.Kind is WidgetKind.Panel or WidgetKind.Bar or WidgetKind.Graph)
                    Assert.True(w.X + w.Width <= r.Width + 0.5 && w.Y + w.Height <= r.Height + 0.5, $"{id}: '{w.Name}' sticks out");
            }
        }
    }

    [Theory, MemberData(nameof(NewPresets))]
    public void Every_text_and_number_draws_inside_the_preset(string id)
    {
        // text widgets size themselves, so measure them by drawing
        var r = Get(id).Build(Fake.Typical(), Options);
        var theme = new Theme { Width = (int)r.Width, Height = (int)r.Height };
        foreach (var w in r.Widgets) theme.Widgets.Add(w);
        using var bmp = Fake.Render(theme, new FakeSource(Fake.Typical()));
        foreach (var w in r.Widgets.Where(w => w.Kind is WidgetKind.Text or WidgetKind.Sensor or WidgetKind.Clock))
        {
            var b = w.LastBounds;
            Assert.True(b.Left >= -0.5 && b.Right <= r.Width + 0.5 && b.Top >= -0.5 && b.Bottom <= r.Height + 0.5,
                $"{id}: '{w.Name}' draws outside the preset ({b})");
        }
    }

    [Theory, MemberData(nameof(NewPresets))]
    public void Numbers_use_Bahnschrift_and_labels_are_quiet_sentence_case(string id)
    {
        var r = Get(id).Build(Fake.Typical(), Options);
        Assert.All(r.Widgets.Where(w => w.Kind is WidgetKind.Sensor), w => Assert.Equal("Bahnschrift", w.FontFamily));
        Assert.All(r.Widgets.Where(w => w.Kind is WidgetKind.Sensor), w => Assert.Contains(w.Color, new[] { "#FFF2F4F7", "#FF8B95A7" }));
        foreach (var label in r.Widgets.Where(w => w.Kind == WidgetKind.Text && w.FontFamily != "Bahnschrift"))
        {
            Assert.Equal("#FF8B95A7", label.Color);
            Assert.False(label.Bold);
            Assert.DoesNotContain("·", label.Text);
            // acronyms such as CPU are fine; a longer all-caps label is not
            Assert.False(label.Text.Count(char.IsLetter) > 3 && label.Text == label.Text.ToUpperInvariant(), $"{id}: '{label.Text}' is all caps");
        }
    }

    [Theory, MemberData(nameof(NewPresets))]
    public void Bars_and_graphs_take_the_accent_on_a_thin_track_without_a_gradient(string id)
    {
        var pink = new PresetOptions("#FFF472B6", PanelStyle.None);
        var r = Get(id).Build(Fake.Typical(), pink);
        Assert.DoesNotContain(r.Widgets, w => w.Kind == WidgetKind.Panel && w.Name == "Card");
        foreach (var w in r.Widgets.Where(w => w.Kind is WidgetKind.Bar or WidgetKind.Graph))
        {
            Assert.Equal("#FFF472B6", w.Color);
            Assert.Equal("#FF1F2630", w.BackColor);
            if (w.Kind == WidgetKind.Graph) { Assert.False(w.FillArea); Assert.Equal(120, w.HistorySeconds); }
            else Assert.True((w.Vertical ? w.Width : w.Height) <= 28);
        }
    }

    [Fact]
    public void Card_style_adds_a_card_behind_the_large_presets()
    {
        foreach (var id in LargeIds)
        {
            Assert.Equal(WidgetKind.Panel, Get(id).Build(Fake.Typical(), Options).Widgets[0].Kind);
            Assert.Equal(WidgetKind.Panel, Get(id).Build(Fake.Typical(), new PresetOptions(Options.Accent, PanelStyle.Solid)).Widgets[0].Kind);
        }
    }

    [Fact]
    public void Temperatures_warn_at_75_and_90_and_loads_at_80_and_95()
    {
        foreach (var id in new[] { "large-cpu", "large-gpu", "large-strip", "cpu-summary", "gpu-summary" })
        {
            var r = Get(id).Build(Fake.Typical(), Options);
            Assert.All(r.Widgets.Where(w => w.Kind == WidgetKind.Sensor && w.Unit == "°C"), w => Assert.Equal((75.0, 90.0), (w.WarnAt, w.CritAt)));
            Assert.All(r.Widgets.Where(w => w.Kind == WidgetKind.Sensor && w.Name.EndsWith(" load")), w => Assert.Equal((80.0, 95.0), (w.WarnAt, w.CritAt)));
        }
        var cpu = Get("large-cpu").Build(Fake.Typical(), Options).Widgets;
        Assert.Equal("/amdcpu/0/temperature/2", cpu.Single(w => w.Name == "CPU temp").SensorId);
        Assert.Equal(0.001, cpu.Single(w => w.Name == "CPU clock").Multiplier, 6);   // MHz shown as GHz
    }

    [Fact]
    public void Video_memory_shows_GB_when_the_GPU_reports_it_and_a_percentage_otherwise()
    {
        var gb = Get("large-gpu").Build(Fake.Typical(), Options).Widgets.Single(w => w.Kind == WidgetKind.Sensor && w.Name.StartsWith("Video memory"));
        Assert.Equal(("/gpu-nvidia/0/smalldata/1", " GB"), (gb.SensorId, gb.Unit));
        Assert.Equal(1.0 / 1024, gb.Multiplier, 6);

        var noGb = Fake.Typical().Where(s => s.Type != "SmallData").ToList();
        var r = Get("large-gpu").Build(noGb, Options);
        var pct = r.Widgets.Single(w => w.Kind == WidgetKind.Sensor && w.Name.StartsWith("Video memory"));
        Assert.Equal(("/gpu-nvidia/0/load/3", "%"), (pct.SensorId, pct.Unit));
        Assert.Empty(r.Missing);
    }

    [Fact]
    public void The_drives_preset_makes_one_row_per_drive_up_to_six()
    {
        foreach (var letters in new[] { new[] { "c" }, new[] { "c", "d", "e" }, new[] { "c", "d", "e", "f", "g", "h", "i", "j" } })
        {
            var r = Get("large-drives").Build(WithDrives(letters), Options);
            int rows = Math.Min(letters.Length, PresetLibrary.MaxDriveRows);
            var bars = r.Widgets.Where(w => w.Kind == WidgetKind.Bar).ToList();
            Assert.Equal(rows, bars.Count);
            Assert.Equal(letters.Take(rows).Select(l => $"/drive/{l}/load/0"), bars.Select(b => b.SensorId));
            Assert.Equal(PresetLibrary.DrivesHeight(rows), r.Height);
            Assert.Equal(letters.Take(rows).Select(l => l.ToUpperInvariant() + ":"), r.Widgets.Where(w => w.Kind == WidgetKind.Text && w.Text.EndsWith(':')).Select(w => w.Text));
            Assert.Contains(r.Widgets, w => w.SensorId == $"/drive/{letters[0]}/data/2" && w.Text == "of ");
            Assert.Empty(r.Missing);
        }
        Assert.Equal(PresetLibrary.DrivesHeight(3) - PresetLibrary.DrivesHeight(2), PresetLibrary.DriveRowHeight(PresetLibrary.LargeWidth));
    }

    [Fact]
    public void The_drives_preset_takes_fewer_rows_when_its_height_is_limited_and_one_placeholder_row_without_drives()
    {
        var preset = Get("large-drives");
        var limited = preset.Build(WithDrives("c", "d", "e", "f"), Options, new PresetFit(560, PresetLibrary.DrivesHeight(2) + 10));
        Assert.Equal(2, limited.Widgets.Count(w => w.Kind == WidgetKind.Bar));

        var none = preset.Build(new List<SensorInfo>(), Options);
        Assert.Single(none.Widgets.Where(w => w.Kind == WidgetKind.Bar));
        Assert.Contains("Drive used space", none.Missing);
    }

    [Fact]
    public void The_core_bars_narrow_as_the_core_count_grows()
    {
        List<SensorInfo> Cores(int n) => Fake.Typical().Where(s => !s.Name.StartsWith("CPU Core #"))
            .Concat(Enumerable.Range(1, n).Select(i => new SensorInfo($"/amdcpu/0/load/{i}", "cpu", $"CPU Core #{i}", "Load", 50, "%"))).ToList();
        var eight = Get("large-cores").Build(Cores(8), Options).Widgets.Where(w => w.Kind == WidgetKind.Bar).ToList();
        var thirtyTwo = Get("large-cores").Build(Cores(32), Options).Widgets.Where(w => w.Kind == WidgetKind.Bar).ToList();
        Assert.Equal(8, eight.Count); Assert.Equal(32, thirtyTwo.Count);
        Assert.True(thirtyTwo[0].Width < eight[0].Width);
        Assert.All(eight.Concat(thirtyTwo), b => Assert.True(b.Vertical));
        Assert.True(thirtyTwo.Zip(thirtyTwo.Skip(1)).All(p => p.First.X + p.First.Width < p.Second.X), "core bars overlap");
    }

    [Fact]
    public void Resizable_presets_lay_out_at_the_sidebar_width()
    {
        foreach (var id in LargeIds.Where(i => i != "large-strip"))
        {
            var r = Get(id).Build(Fake.Typical(), Options, new PresetFit(388));
            Assert.Equal(388, r.Width);
            Assert.All(r.Widgets.Where(w => w.Kind is WidgetKind.Panel or WidgetKind.Bar or WidgetKind.Graph), w => Assert.True(w.X + w.Width <= 388.5, $"{id}: '{w.Name}'"));
        }
    }

    [Fact]
    public void A_graph_without_area_fill_draws_only_its_line()
    {
        PresetResult Of(bool fill)
        {
            var g = new Widget { Kind = WidgetKind.Graph, X = 0, Y = 0, Width = 100, Height = 60, SensorId = "/s", Min = 0, Max = 100, ShowGrid = false, FillArea = fill, Color = "#FFFFFFFF" };
            return new PresetResult(new List<Widget> { g }, 100, 60, new());
        }
        int Lit(bool fill)
        {
            var theme = Fake.Canvas(100, 60);
            theme.Widgets.Add(Of(fill).Widgets[0]);
            var src = new FakeSource(new[] { new SensorInfo("/s", "x", "s", "Load", 50, "%") });
            using var r = new ThemeRenderer();
            r.SeedGraphHistory(theme.ActivePage, src);
            using var bmp = Fake.Render(theme, src, renderer: r);
            int n = 0;
            for (int y = 40; y < 60; y++) for (int x = 10; x < 90; x++) if (bmp.GetPixel(x, y).Red > 10) n++;   // well below the line at 50 %
            return n;
        }
        Assert.True(Lit(true) > 500);
        Assert.Equal(0, Lit(false));
        Assert.True(new Widget().FillArea);   // existing graphs keep their fill
        var t = new Theme(); t.Widgets.Add(new Widget { Kind = WidgetKind.Graph });
        var old = System.Text.RegularExpressions.Regex.Replace(t.ToSnapshot(), @"""FillArea""\s*:\s*true\s*,?", "");
        Assert.DoesNotContain("FillArea", old);
        t.ApplySnapshot(old);   // a theme saved before the option existed
        Assert.True(t.Widgets[0].FillArea);
    }

    [Fact]
    public void Bahnschrift_draws_the_numbers_and_a_missing_font_falls_back_to_the_default_face()
    {
        int Ink(string family)
        {
            var t = Fake.Canvas(300, 100);
            t.Widgets.Add(new Widget { Kind = WidgetKind.Text, Text = "65°C 4.50", FontFamily = family, FontSize = 48, X = 4, Y = 4, Color = "#FFFFFFFF" });
            using var bmp = Fake.Render(t, null);
            int n = 0;
            for (int y = 0; y < bmp.Height; y++) for (int x = 0; x < bmp.Width; x++) if (bmp.GetPixel(x, y).Red > 128) n++;
            return n;
        }
        int missing = Ink("No Such Font Family 42");
        Assert.True(missing > 500, "a missing family must still draw text");
        Assert.Equal(Ink(SKTypeface.Default.FamilyName), missing);   // what Windows' font manager falls back to
        if (SKFontManager.Default.GetFontFamilies().Contains("Bahnschrift"))
            Assert.NotEqual(missing, Ink("Bahnschrift"));   // when installed it is really used
    }

    [Fact]
    public void Preview_cards_span_more_columns_for_wide_presets_and_screens()
    {
        Assert.Equal(1, PreviewSizing.GallerySpan(262));
        Assert.Equal(2, PreviewSizing.GallerySpan(560));
        Assert.Equal(3, PreviewSizing.GallerySpan(1600));
        Assert.Equal(1, PreviewSizing.TemplateSpan(480, 320));
        Assert.Equal(1, PreviewSizing.TemplateSpan(420, 1080));
        Assert.Equal(2, PreviewSizing.TemplateSpan(1920, 1080));
        Assert.Equal(3, PreviewSizing.TemplateSpan(1600, 110));
        Assert.Equal(612, PreviewSizing.SpanWidth(2, 300, 12));
        // gallery cards: one column, half a row (two large presets side by side, shown at about 3/4 size), or the whole row
        Assert.Equal(300, PreviewSizing.GalleryCardWidth(262, 300, 12));
        Assert.Equal(456, PreviewSizing.GalleryCardWidth(560, 300, 12));
        Assert.Equal(924, PreviewSizing.GalleryCardWidth(1600, 300, 12));
        Assert.True(2 * (PreviewSizing.GalleryCardWidth(560, 300, 12) + 12) <= 3 * (300 + 12));
        Assert.True((PreviewSizing.GalleryCardWidth(560, 300, 12) - 48) / 560 >= 0.7);
        // template previews: the display keeps 300 x 200, a tall sidebar gets twice the height, wide screens their own shape
        Assert.Equal((300.0, 200.0), PreviewSizing.TemplatePreview(480, 320, 324, 12, 24, 200));
        Assert.Equal((300.0, 400.0), PreviewSizing.TemplatePreview(420, 1080, 324, 12, 24, 200));
        Assert.Equal((636.0, 358.0), PreviewSizing.TemplatePreview(1920, 1080, 324, 12, 24, 200));
        Assert.Equal((972.0, 67.0), PreviewSizing.TemplatePreview(1600, 110, 324, 12, 24, 200));
        Assert.Equal("1920 × 1080, 1 page", PreviewSizing.TemplateCaption(1920, 1080, 1));
        Assert.Equal("480 × 320, 2 pages", PreviewSizing.TemplateCaption(480, 320, 2));
        Assert.True(PreviewSizing.IsDisplaySize(480, 320));
        Assert.False(PreviewSizing.IsDisplaySize(1920, 1080));
    }

    /// <summary>
    /// Not a check: with GLANCE_RENDER_DIR set, writes every new preset and starter theme as a PNG (fake typical PC,
    /// pre-filled graphs), for docs/design/large-presets/. Run with
    /// <c>$env:GLANCE_RENDER_DIR="..."; dotnet test --filter Render_the_new_presets_and_themes</c>.
    /// </summary>
    [Fact]
    public void Render_the_new_presets_and_themes()
    {
        var dir = Environment.GetEnvironmentVariable("GLANCE_RENDER_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var src = new FakeSource(WithDrives("c", "d", "e"));
        var style = Enum.TryParse<PanelStyle>(Environment.GetEnvironmentVariable("GLANCE_RENDER_PANEL"), out var ps) ? ps : PanelStyle.Glass;
        var opts = new PresetOptions(Options.Accent, style);

        void Save(Theme theme, string name)
        {
            using var r = new ThemeRenderer();
            r.SeedGraphHistory(theme.Pages[0], src);
            using var bmp = Fake.Render(theme, src, theme.Pages[0], r);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
        }
        foreach (var id in LargeIds.Concat(CompactIds))
        {
            var r = Get(id).Build(src.Snapshot, opts);
            var t = new Theme { Width = (int)r.Width, Height = (int)r.Height, BackgroundColor = "#FF000000" };
            foreach (var w in r.Widgets) t.Widgets.Add(w);
            Save(t, "preset-" + id);
        }
        foreach (var id in new[] { "large-cpu", "large-gpu", "large-memory", "large-drives", "large-network", "large-clock" })
        {
            var r = Get(id).Build(src.Snapshot, opts, new PresetFit(388));
            var t = new Theme { Width = (int)r.Width, Height = (int)r.Height, BackgroundColor = "#FF000000" };
            foreach (var w in r.Widgets) t.Widgets.Add(w);
            Save(t, "narrow-" + id);
        }
        foreach (var id in new[] { "essentials", "full-hd", "sidebar", "status-strip" })
            Save(ThemeTemplates.All.Single(t => t.Id == id).Build(src.Snapshot, opts), "theme-" + id);
    }
}

public class LargeTemplateTests
{
    private static readonly PresetOptions Options = new("#FF40C4FF", PanelStyle.Glass);
    private static ThemeTemplate Get(string id) => ThemeTemplates.All.Single(t => t.Id == id);

    [Theory]
    [InlineData("essentials", 480, 320)]
    [InlineData("full-hd", 1920, 1080)]
    [InlineData("sidebar", 420, 1080)]
    [InlineData("status-strip", 1600, 110)]
    public void New_starter_themes_have_their_screen_size_and_build_with_or_without_sensors(string id, int w, int h)
    {
        foreach (var sensors in new[] { Fake.Typical(), new List<SensorInfo>() })
        {
            var t = Get(id).Build(sensors, Options);
            Assert.Equal((w, h), (t.Width, t.Height));
            Assert.Equal("#FF000000", t.BackgroundColor);
            Assert.NotEmpty(t.Pages[0].Widgets);
        }
    }

    [Fact]
    public void Existing_templates_come_first_and_the_LCD_ones_before_the_monitor_ones()
    {
        var ids = ThemeTemplates.All.Select(t => t.Id).ToList();
        Assert.Equal(new[] { "minimal", "dashboard", "gamer", "pages", "desk-clock", "essentials", "blank", "full-hd", "sidebar", "status-strip" }, ids);
    }

    [Theory]
    [InlineData("essentials")]
    [InlineData("full-hd")]
    [InlineData("sidebar")]
    [InlineData("status-strip")]
    public void Every_widget_and_every_text_stays_on_the_screen(string id)
    {
        var sensors = Fake.Typical();
        sensors.AddRange(new[] { "d", "e", "f", "g", "h" }.SelectMany(l => new[]
        {
            new SensorInfo($"/drive/{l}/data/0", "d", "Used", "Data", 100, "GB"), new SensorInfo($"/drive/{l}/data/2", "d", "Total", "Data", 900, "GB"),
            new SensorInfo($"/drive/{l}/load/0", "d", "Utilization", "Load", 11, "%"),
        }));
        var t = Get(id).Build(sensors, Options);
        using var bmp = Fake.Render(t, new FakeSource(sensors));
        foreach (var w in t.Pages[0].Widgets)
        {
            var b = w.LastBounds;
            Assert.True(b.Left >= -0.5 && b.Top >= -0.5 && b.Right <= t.Width + 0.5 && b.Bottom <= t.Height + 0.5, $"{id}: '{w.Name}' is off the screen ({b})");
        }
    }

    [Theory]
    [InlineData("full-hd")]
    [InlineData("sidebar")]
    [InlineData("essentials")]
    public void Preset_groups_do_not_overlap_and_keep_a_margin(string id)
    {
        var t = Get(id).Build(Fake.Typical(), Options);
        var boxes = t.Pages[0].Widgets.Where(w => w.Kind == WidgetKind.Panel && w.Name == "Card")
            .Select(w => new SKRect((float)w.X, (float)w.Y, (float)(w.X + w.Width), (float)(w.Y + w.Height))).ToList();
        Assert.Equal(t.Pages[0].Widgets.Select(w => w.Group).Distinct().Count(), boxes.Count);   // one card per group
        for (int i = 0; i < boxes.Count; i++)
        {
            Assert.True(boxes[i].Left >= 16 && boxes[i].Top >= 16 && boxes[i].Right <= t.Width - 16 && boxes[i].Bottom <= t.Height - 16, $"{id}: card {i} has no margin");
            for (int j = i + 1; j < boxes.Count; j++) Assert.False(boxes[i].IntersectsWith(boxes[j]), $"{id}: cards {i} and {j} overlap");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public void The_full_HD_grid_fills_the_screen_inside_an_80_px_margin(int driveCount)
    {
        var sensors = Fake.Typical().Where(s => !s.Id.StartsWith("/drive/", StringComparison.Ordinal)).ToList();
        foreach (var l in "cdefgh".Take(driveCount).Select(ch => ch.ToString()))
        {
            sensors.Add(new SensorInfo($"/drive/{l}/load/0", "d", "Utilization", "Load", 11, "%"));
            sensors.Add(new SensorInfo($"/drive/{l}/data/0", "d", "Used", "Data", 100, "GB"));
            sensors.Add(new SensorInfo($"/drive/{l}/data/2", "d", "Total", "Data", 900, "GB"));
        }
        var cards = Get("full-hd").Build(sensors, Options).Pages[0].Widgets.Where(w => w.Name == "Card").ToList();
        Assert.Equal(80, cards.Min(w => w.X));
        Assert.Equal(80, cards.Min(w => w.Y));
        Assert.Equal(1840, cards.Max(w => w.X + w.Width));
        Assert.Equal(1000, cards.Max(w => w.Y + w.Height));
    }

    [Fact]
    public void The_big_clock_centres_the_time_and_date_as_one_block()
    {
        foreach (var h in new double[] { 220, 300, 486 })
        {
            var r = PresetLibrary.All.Single(p => p.Id == "large-clock").Build(Fake.Typical(), Options, new PresetFit(560, h));
            var time = r.Widgets.Single(w => w.Name == "Time");
            var date = r.Widgets.Single(w => w.Name == "Date");
            Assert.Equal(TextAlign.Center, time.Align);
            Assert.Equal(280, time.X);
            double capTop = time.Y + 0.794 * time.FontSize - 0.71 * time.FontSize;
            double dateBottom = date.Y + 1.079 * date.FontSize;   // the date's baseline
            Assert.InRange(capTop - (h - dateBottom), -2, 2);   // as much space above the block as below it
        }
    }

    [Fact]
    public void The_full_HD_theme_uses_every_large_preset_but_the_strip_and_the_sidebar_stacks_its_own()
    {
        var hd = Get("full-hd").Build(Fake.Typical(), Options).Pages[0].Widgets.Select(w => w.Group).Distinct().ToList();
        Assert.Equal(new[] { "CPU readout 1", "GPU readout 1", "Big clock 1", "All cores 1", "Memory 1", "Network 1", "Drives 1" }, hd);
        var side = Get("sidebar").Build(Fake.Typical(), Options);
        Assert.Equal(new[] { "Big clock 1", "CPU readout 1", "GPU readout 1", "Memory 1", "Network 1", "Drives 1" }, side.Pages[0].Widgets.Select(w => w.Group).Distinct());
        Assert.All(side.Pages[0].Widgets.Where(w => w.Name == "Card"), w => Assert.Equal(388, w.Width));
        var strip = Get("status-strip").Build(Fake.Typical(), Options).Pages[0].Widgets;
        Assert.All(strip, w => Assert.Equal("Status strip 1", w.Group));
    }

    private static List<SensorInfo> SixDrives()
    {
        var sensors = Fake.Typical().Where(s => !s.Id.StartsWith("/drive/")).ToList();
        foreach (var l in "cdefgh")
        {
            sensors.Add(new($"/drive/{l}/data/0", "d", "Used", "Data", 100, "GB"));
            sensors.Add(new($"/drive/{l}/data/2", "d", "Total", "Data", 900, "GB"));
            sensors.Add(new($"/drive/{l}/load/0", "d", "Utilization", "Load", 11, "%"));
        }
        return sensors;
    }

    [Fact]
    public void The_sidebar_shows_three_drives_above_the_taskbar()
    {
        var t = Get("sidebar").Build(SixDrives(), Options);
        Assert.Equal(3, t.Pages[0].Widgets.Count(w => w.Group == "Drives 1" && w.Kind == WidgetKind.Bar));
        // a desktop-layer widget sits behind the taskbar: nothing may reach into the bottom 48 px plus the margin
        Assert.All(t.Pages[0].Widgets, w => Assert.True(w.Y + w.Height <= t.Height - 16 - ThemeTemplates.SidebarTaskbar + 0.5, $"{w.Name} reaches the taskbar"));
    }

    [Theory]
    [InlineData(392)]   // the narrowest the presets are laid out for: 360 plus the margins
    [InlineData(420)]
    [InlineData(480)]
    public void The_sidebar_builds_at_other_widths_and_keeps_inside_them(int width)
    {
        var t = ThemeTemplates.Sidebar(new Composer(SixDrives(), Options), width);
        Assert.Equal(width, t.Width);
        Assert.All(t.Pages[0].Widgets.Where(w => w.Name == "Card"), w => Assert.Equal(width - 32, w.Width));
        using var bmp = Fake.Render(t, new FakeSource(SixDrives()));
        foreach (var w in t.Pages[0].Widgets)
        {
            var b = w.LastBounds.Width > 0 ? w.LastBounds : new SKRect((float)w.X, (float)w.Y, (float)(w.X + w.Width), (float)(w.Y + w.Height));
            Assert.True(b.Left >= 15.5 && b.Right <= width - 15.5, $"{width}: {w.Name} leaves the sidebar ({b.Left}..{b.Right})");
        }
    }

    [Fact]
    public void Full_HD_puts_three_drives_on_a_row_on_the_card_columns()
    {
        var drives = Get("full-hd").Build(SixDrives(), Options).Pages[0].Widgets.Where(w => w.Group == "Drives 1" && w.Kind == WidgetKind.Bar).ToList();
        Assert.Equal(6, drives.Count);
        Assert.Equal(2, drives.Select(b => b.Y).Distinct().Count());
        Assert.Equal(3, drives.Select(b => b.X).Distinct().Count());
        // each column of drives starts inside the card column above it
        var cards = Get("full-hd").Build(SixDrives(), Options).Pages[0].Widgets.Where(w => w.Name == "Card" && w.Group != "Drives 1").Select(w => w.X).Distinct().OrderBy(x => x).ToList();
        var columns = drives.Select(b => b.X).Distinct().OrderBy(x => x).ToList();
        for (int i = 0; i < 3; i++) Assert.InRange(columns[i] - cards[i], 0, 100);
    }

    [Fact]
    public void Each_full_HD_row_has_cards_of_one_height()
    {
        var cards = Get("full-hd").Build(Fake.Typical(), Options).Pages[0].Widgets.Where(w => w.Name == "Card" && w.Group != "Drives 1").ToList();
        var rows = cards.GroupBy(w => w.Y).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => { Assert.Equal(3, r.Count()); Assert.Single(r.Select(w => w.Height).Distinct()); });
    }
}
