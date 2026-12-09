using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.Core.Presets;

/// <summary>A complete starter theme, composed from the premade widgets so it binds to this PC's own sensors.</summary>
public sealed class ThemeTemplate
{
    private readonly Func<Composer, Theme> _builder;

    internal ThemeTemplate(string id, string name, string description, Func<Composer, Theme> builder)
    { Id = id; Name = name; Description = description; _builder = builder; }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }

    public Theme Build(IReadOnlyList<SensorInfo> sensors, PresetOptions options) => _builder(new Composer(sensors, options));
}

/// <summary>Places premade widgets onto a theme page at given positions, giving each a group so it moves as one.</summary>
internal sealed class Composer
{
    private readonly Dictionary<string, int> _counts = new();
    public IReadOnlyList<SensorInfo> Sensors { get; }
    public PresetOptions Options { get; }

    public Composer(IReadOnlyList<SensorInfo> sensors, PresetOptions options) { Sensors = sensors; Options = options; }

    public Theme NewTheme(string name, string background, string firstPageName = "Page 1", int width = 480, int height = 320)
    {
        var t = new Theme { Name = name, BackgroundColor = background, Width = width, Height = height };
        t.Pages[0].Name = firstPageName;
        return t;
    }

    /// <summary>Places a preset with its top left corner at (x, y), laid out for <paramref name="fit"/> when it can resize; returns what was placed.</summary>
    public PresetResult Add(ThemePage page, string presetId, double x, double y, PresetFit? fit = null)
    {
        var preset = PresetLibrary.All.First(p => p.Id == presetId);
        var result = preset.Build(Sensors, Options, fit);
        _counts[preset.Name] = _counts.GetValueOrDefault(preset.Name) + 1;
        var group = $"{preset.Name} {_counts[preset.Name]}";
        foreach (var w in result.Widgets) { w.X += x; w.Y += y; w.Group = group; page.Widgets.Add(w); }
        return result;
    }
}

public static class ThemeTemplates
{
    public static IReadOnlyList<ThemeTemplate> All { get; } = new List<ThemeTemplate>
    {
        new("minimal", "Minimal", "Big clock, CPU and GPU temperature, memory and video memory. Calm and readable.", c =>
        {
            var t = c.NewTheme("Minimal", "#FF0B0D12");
            var p = t.Pages[0];
            c.Add(p, "clock-card", 125, 8);
            c.Add(p, "cpu-temp-card", 20, 110); c.Add(p, "gpu-temp-card", 250, 110);
            c.Add(p, "ram-card", 20, 216); c.Add(p, "vram-card", 250, 216);
            return t;
        }),

        new("dashboard", "Dashboard", "Six gauges at a glance: temperatures, memory, and CPU, GPU and video memory load.", c =>
        {
            var t = c.NewTheme("Dashboard", "#FF0D0F14");
            var p = t.Pages[0];
            c.Add(p, "cpu-temp-gauge", 10, 10); c.Add(p, "gpu-temp-gauge", 165, 10); c.Add(p, "ram-ring", 320, 10);
            c.Add(p, "cpu-load-ring", 10, 165); c.Add(p, "gpu-load-ring", 165, 165); c.Add(p, "vram-ring", 320, 165);
            return t;
        }),

        new("gamer", "Gaming", "GPU first: a large GPU overview with a CPU overview and two temperature gauges.", c =>
        {
            var t = c.NewTheme("Gaming", "#FF10080C");
            var p = t.Pages[0];
            c.Add(p, "gpu-overview", 8, 8); c.Add(p, "cpu-overview", 8, 166);
            c.Add(p, "gpu-temp-gauge", 300, 8); c.Add(p, "cpu-temp-gauge", 300, 166);
            return t;
        }),

        new("pages", "Overview and history", "Two pages that rotate: an overview, then live graphs of CPU and GPU temperature.", c =>
        {
            var t = c.NewTheme("Overview and history", "#FF0C0E13", "Overview");
            var overview = t.Pages[0];
            c.Add(overview, "cpu-overview", 8, 8); c.Add(overview, "gpu-overview", 8, 148);
            c.Add(overview, "ram-ring", 300, 8); c.Add(overview, "vram-ring", 300, 162);

            var history = new ThemePage { Name = "History", DurationSeconds = 8 };
            t.Pages.Add(history);
            c.Add(history, "cpu-temp-graph", 110, 4); c.Add(history, "gpu-temp-graph", 110, 118);
            c.Add(history, "clock-compact", 165, 240);
            return t;
        }),

        new("desk-clock", "Desk clock", "A huge clock and date, with CPU and GPU temperature underneath.", c =>
        {
            var t = c.NewTheme("Desk clock", "#FF0A0C10");
            var p = t.Pages[0];
            p.Widgets.Add(new Widget { Kind = WidgetKind.Clock, Name = "Time", X = 240, Y = 14, Text = "HH:mm", FontSize = 120, Bold = true, Align = TextAlign.Center, Color = "#FFFFFFFF" });
            p.Widgets.Add(new Widget { Kind = WidgetKind.Clock, Name = "Date", X = 240, Y = 158, Text = "dddd, d MMMM", FontSize = 26, Align = TextAlign.Center, Color = "#FF9AA4B5" });
            c.Add(p, "temps-pair", 90, 214);
            return t;
        }),

        new("essentials", "Essentials", "The classic four, readable from across the desk: CPU, GPU, memory and drive C.", c =>
        {
            var t = c.NewTheme("Essentials", Instrument.Background);
            var p = t.Pages[0];
            c.Add(p, "cpu-summary", 16, 16); c.Add(p, "gpu-summary", 248, 16);
            c.Add(p, "memory-summary", 16, 168); c.Add(p, "drive-summary", 248, 168);
            return t;
        }),

        new("blank", "Blank", "An empty screen. Add widgets with Add or More widgets...", c => c.NewTheme("New theme", "#FF000000")),

        // ---- monitors and desktop widgets: built from the Large presets ----------------------------------------------

        new("full-hd", "Full HD monitor", "For a 1920 × 1080 screen in full screen: CPU and GPU, memory, drives, network, every core and a big clock.", c =>
        {
            var t = c.NewTheme("Full HD monitor", Instrument.Background, width: 1920, height: 1080);
            var p = t.Pages[0];
            // three 560 px columns with 80 px margins all round and 40 px gutters: the drives across the full width at the bottom,
            // a row of memory, network and cores above them, and the readouts and clock taking the rest of the height
            const double m = 80, g = 40, col = PresetLibrary.LargeWidth, rowB = 240;
            double full = t.Width - 2 * m;
            int drives = Math.Clamp(PresetLibrary.DriveLetters(c.Sensors).Count, 1, PresetLibrary.MaxDriveRows);
            double drivesH = PresetLibrary.DrivesHeight((drives + 2) / 3, full);
            double rowA = t.Height - 2 * m - rowB - drivesH - 2 * g;
            double y = m;
            double[] x = { m, m + col + g, m + 2 * (col + g) };
            c.Add(p, "large-cpu", x[0], y, new PresetFit(col, rowA));
            c.Add(p, "large-gpu", x[1], y, new PresetFit(col, rowA));
            c.Add(p, "large-clock", x[2], y, new PresetFit(col, rowA));
            y += rowA + g;
            c.Add(p, "large-cores", x[0], y, new PresetFit(col, rowB));
            c.Add(p, "large-memory", x[1], y, new PresetFit(col, rowB));
            c.Add(p, "large-network", x[2], y, new PresetFit(col, rowB));
            y += rowB + g;
            c.Add(p, "large-drives", m, y, new PresetFit(full, drivesH));
            return t;
        }),

        new("sidebar", "Desktop sidebar", "A tall 420 × 1080 desktop widget for a screen edge: clock, CPU, GPU, memory, network and drives.", c => Sidebar(c)),

        new("status-strip", "Status strip", "A 1600 × 110 strip for under or over a monitor: temperatures, loads, memory, drive, download and the time.", c =>
        {
            var t = c.NewTheme("Status strip", Instrument.Background, width: 1600, height: 110);
            c.Add(t.Pages[0], "large-strip", 0, 0);
            return t;
        }),
    };

    /// <summary>Space left free at the bottom of the sidebar for a taskbar (48 px at 100 % on Windows 11), which covers a desktop-layer widget.</summary>
    internal const double SidebarTaskbar = 48;

    /// <summary>
    /// The desktop sidebar at any width from <see cref="PresetLibrary.LargeMinWidth"/> plus its margins: clock, CPU, GPU, memory and
    /// network stacked, then as many drives as fit above the taskbar space.
    /// </summary>
    internal static Theme Sidebar(Composer c, int width = 420, int height = 1080)
    {
        var t = c.NewTheme("Desktop sidebar", Instrument.Background, width: width, height: height);
        var p = t.Pages[0];
        const double m = 16, g = 10;
        var fit = new PresetFit(t.Width - 2 * m);
        double y = m;
        foreach (var id in new[] { "large-clock", "large-cpu", "large-gpu", "large-memory", "large-network" })
            y += c.Add(p, id, m, y, fit).Height + g;
        c.Add(p, "large-drives", m, y, fit with { Height = t.Height - m - SidebarTaskbar - y });   // as many drives as still fit
        return t;
    }
}
