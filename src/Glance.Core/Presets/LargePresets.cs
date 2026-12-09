using System.Globalization;
using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.Core.Presets;

/// <summary>
/// The instrument-panel look of the large presets (docs/design/large-presets.md): numbers in Bahnschrift, labels in the UI font
/// in muted steel, thin tracks for bars and graphs, no gradients. Bars and graphs take the gallery's accent colour.
/// Text is placed by its baseline, so labels and numbers of different sizes line up.
/// </summary>
internal static class Instrument
{
    /// <summary>The DIN-style face that ships with Windows 10 and later. Where it is missing the renderer gets Windows' default face.</summary>
    public const string NumberFont = "Bahnschrift";
    public const string LabelFont = "Segoe UI";
    public const string LabelColor = "#FF8B95A7";
    public const string ValueColor = "#FFF2F4F7";
    public const string TrackColor = "#FF1F2630";
    public const string Background = "#FF000000";
    public const double LabelSize = 15;
    public const double GraphSeconds = 120;

    // Measured font metrics, in ems: where the baseline sits below a text widget's Y, and how tall the capitals are.
    private const double NumberAscent = 0.794, LabelAscent = 1.079;
    public const double NumberCap = 0.71, LabelCap = 0.70;

    /// <summary>The baseline under capitals of <paramref name="cap"/> em at <paramref name="size"/> whose tops are at <paramref name="top"/>.</summary>
    public static double BaselineFor(double top, double size, double cap = NumberCap) => top + cap * size;

    public static Widget Label(string text, double x, double baseline, double size = LabelSize, TextAlign align = TextAlign.Left) =>
        new()
        {
            Kind = WidgetKind.Text, Name = text.Length > 18 ? text[..18] : text, X = x, Y = Math.Round(baseline - LabelAscent * size, 1), Text = text,
            FontFamily = LabelFont, FontSize = size, Color = LabelColor, Align = align,
        };

    /// <summary>A static text set like a number (a drive letter next to its values).</summary>
    public static Widget Figure(string text, double x, double baseline, double size, string color = ValueColor) =>
        new()
        {
            Kind = WidgetKind.Text, Name = text, X = x, Y = Math.Round(baseline - NumberAscent * size, 1), Text = text,
            FontFamily = NumberFont, FontSize = size, Color = color,
        };

    public static Widget Number(string name, (string id, double mult) s, double x, double baseline, double size, string unit, string format = "0",
        TextAlign align = TextAlign.Left, double warn = 0, double crit = 0, string color = ValueColor) =>
        new()
        {
            Kind = WidgetKind.Sensor, Name = name, X = x, Y = Math.Round(baseline - NumberAscent * size, 1), Text = "", SensorId = s.id, Multiplier = s.mult,
            Unit = unit, Format = format, FontFamily = NumberFont, FontSize = size, Align = align, Color = color, WarnAt = warn, CritAt = crit,
        };

    public static Widget Time(string name, string format, double x, double baseline, double size, TextAlign align = TextAlign.Left) =>
        new()
        {
            Kind = WidgetKind.Clock, Name = name, X = x, Y = Math.Round(baseline - NumberAscent * size, 1), Text = format,
            FontFamily = NumberFont, FontSize = size, Align = align, Color = ValueColor,
        };

    public static Widget Date(string name, string format, double x, double baseline, double size, TextAlign align = TextAlign.Left) =>
        new()
        {
            Kind = WidgetKind.Clock, Name = name, X = x, Y = Math.Round(baseline - LabelAscent * size, 1), Text = format,
            FontFamily = LabelFont, FontSize = size, Color = LabelColor, Align = align,
        };

    public static Widget Bar(Ctx c, string name, (string id, double mult) s, double x, double y, double w, double h = 6, double warn = 0, double crit = 0)
    {
        var b = c.Bar(name, s, x, y, w, h, 0, 100, warn, crit);
        b.BackColor = TrackColor;
        b.CornerRadius = Math.Min(w, h) / 2;
        return b;
    }

    public static Widget Graph(Ctx c, string name, (string id, double mult) s, double x, double y, double w, double h, double min = 0, double max = 0)
    {
        var g = c.Graph(name, s, x, y, w, h, min, max, seconds: GraphSeconds);
        g.BackColor = TrackColor;
        g.FillArea = false;
        return g;
    }
}

public static partial class PresetLibrary
{
    /// <summary>Width of the large presets in the gallery; templates may ask for other widths.</summary>
    internal const double LargeWidth = 560;
    /// <summary>The narrowest a resizable large preset lays out sensibly.</summary>
    internal const double LargeMinWidth = 360;
    /// <summary>At most this many drives are shown by the drives preset.</summary>
    internal const int MaxDriveRows = 6;
    /// <summary>From this width on, the drives preset lays its drives out in three columns (a full-width row under three 560 px cards).</summary>
    internal const double DriveColumnsFrom = 1200;
    private const double ColumnGap = 40;

    private static WidgetPreset L(string id, string name, string description, Func<Ctx, double, double?, PresetResult> build) =>
        new(id, name, "Large", description, (c, fit) => build(c, Math.Max(LargeMinWidth, fit?.Width ?? LargeWidth), fit?.Height));

    private static List<WidgetPreset> Large() => new()
    {
        L("large-cpu", "CPU readout", "Large temperature with load, clock and power, and two minutes of load underneath.",
            (c, w, h) => Readout(c, w, h, gpu: false)),
        L("large-gpu", "GPU readout", "Large temperature with load, video memory, clock and power, and two minutes of load.",
            (c, w, h) => Readout(c, w, h, gpu: true)),
        L("large-memory", "Memory", "Memory and video memory in use, each with a level bar and what is free.", Memory),
        L("large-drives", "Drives", "Every fixed drive, up to six: space used of the total, with a fill bar.", Drives),
        L("large-network", "Network", "Download and upload speed, each with two minutes of history.", Network),
        L("large-cores", "All cores", "One bar per CPU core, up to 32, sized to the number of cores.", Cores),
        new("large-strip", "Status strip", "Large", "One line for a wide screen: temperatures, loads, memory, drive C, download and the time.",
            (c, _) => Strip(c)),
        L("large-clock", "Big clock", "The time in large figures, with the date underneath.", BigClock),
    };

    /// <summary>Small instrument cards (216 x 136) for the 480 x 320 display, two by two.</summary>
    private static List<WidgetPreset> Compact() => new()
    {
        P("cpu-summary", "CPU summary", "Overview", "Temperature in large figures, the load beside the name, and a temperature bar.", c =>
        {
            var temp = c.Sensor("TCPU", "CPU temperature");
            return Summary(c, "CPU", temp, "°C", "0", 75, 90, c.Sensor("SCPUUTI", "CPU utilization"), "% load", "0", 80, 95);
        }),
        P("gpu-summary", "GPU summary", "Overview", "Temperature in large figures, the load beside the name, and a temperature bar.", c =>
        {
            var temp = c.Sensor("TGPU1", "GPU temperature");
            return Summary(c, "GPU", temp, "°C", "0", 75, 90, c.Sensor("SGPU1UTI", "GPU utilization"), "% load", "0", 80, 95);
        }),
        P("memory-summary", "Memory summary", "Overview", "Memory in use as a percentage, the amount used, and a level bar.", c =>
        {
            var load = c.Sensor("SMEMUTI", "Memory utilization");
            return Summary(c, "Memory", load, "%", "0", 80, 95, c.Sensor("SUSEDMEM", "Memory used", " GB"), " GB used", "0.0", 0, 0);
        }),
        P("drive-summary", "Drive summary", "Overview", "How full drive C (or the first drive) is, the space left, and a fill bar.", c =>
        {
            var letters = DriveLetters(c.Sensors);
            var letter = letters.Contains("c") ? "c" : letters.FirstOrDefault();   // the system drive when there is one, as the strip does
            var pct = DriveSensor(c, letter, "load/0", "Drive utilization");
            var free = DriveSensor(c, letter, "data/1", "Drive free space");
            return Summary(c, $"Drive {(letter ?? "c").ToUpperInvariant()}", pct, "%", "0", 85, 95, free, " GB free", "0", 0, 0);
        }),
    };

    // ---- compact ------------------------------------------------------------------------------------------------

    /// <summary>Name and a second reading on one line, the main reading in large figures, and its bar along the bottom.</summary>
    private static PresetResult Summary(Ctx c, string title, (string, double) big, string bigUnit, string bigFormat, double warn, double crit,
        (string, double) side, string sideUnit, string sideFormat, double sideWarn, double sideCrit)
    {
        const double w = 216, h = 136, p = 16, bigSize = 64;
        double head = Instrument.BaselineFor(p, Instrument.LabelSize, Instrument.LabelCap);
        double bigBase = Instrument.BaselineFor(head + 14, bigSize);
        return c.Done(w, h, c.Panel(w, h),
            Instrument.Label(title, p, head),
            Instrument.Number(title + " " + sideUnit.Split(' ').Last(), side, w - p, head, 17, sideUnit, sideFormat, TextAlign.Right, sideWarn, sideCrit),
            Instrument.Number(title + " value", big, p - 2, bigBase, bigSize, bigUnit, bigFormat, warn: warn, crit: crit),
            Instrument.Bar(c, title + " bar", big, p, h - p - 6, w - 2 * p, 6, warn, crit));
    }

    // ---- large --------------------------------------------------------------------------------------------------

    private static bool Wide(double w) => w >= 500;
    private static double Pad(double w) => Wide(w) ? 24 : 18;
    /// <summary>The baseline of a card's heading, whose capitals start at the padding.</summary>
    private static double Head(double w) => Instrument.BaselineFor(Pad(w), Instrument.LabelSize, Instrument.LabelCap);
    /// <summary>A slot height from a template stretches a card, never shrinks it.</summary>
    private static double Stretch(double natural, double? slot) => slot is { } s && s > natural ? s : natural;

    /// <summary>
    /// CPU or GPU: the temperature as the hero, a column of readings on the right whose first row lines up with the heading and
    /// whose third row sits on the hero's baseline, and a load graph across the bottom.
    /// </summary>
    private static PresetResult Readout(Ctx c, double w, double? slot, bool gpu)
    {
        string name = gpu ? "GPU" : "CPU";
        var temp = c.Sensor(gpu ? "TGPU1" : "TCPU", name + " temperature");
        var load = c.Sensor(gpu ? "SGPU1UTI" : "SCPUUTI", name + " utilization");
        var clock = c.Sensor(gpu ? "SGPU1CLK" : "SCPUCLK", name + " clock");
        var power = gpu ? c.Find("GPU power", Ctx.GpuIds, "Power", "GPU Package", "Package", "Power")
                        : c.Find("CPU power", Ctx.CpuIds, "Power", "Package");

        bool wide = Wide(w);
        double p = Pad(w), head = Head(w), hero = wide ? 100 : 68, row = wide ? 26 : 20;
        double h = Stretch(wide ? 260 : 194, slot);
        double heroBase = Instrument.BaselineFor(head + (wide ? 18 : 14), hero);
        double first = Instrument.BaselineFor(p, row), step = (heroBase - first) / 2;
        // the graph starts under the GPU's fourth row in both readouts, so side by side they line up, and fills the rest
        double graphY = Math.Round(first + 3 * step + (wide ? 20 : 16)), graphH = h - p - graphY;
        double colX = Math.Round(w * (wide ? 0.54 : 0.50)), right = w - p, labelSize = wide ? Instrument.LabelSize : 14;

        var rows = new List<(string label, Func<double, Widget> value)>
        {
            ("Load", y => Instrument.Number(name + " load", load, right, y, row, "%", align: TextAlign.Right, warn: 80, crit: 95)),
        };
        if (gpu) rows.Add(("Video memory", y => VideoMemory(c, right, y, row)));
        rows.Add(("Clock", y => gpu
            ? Instrument.Number("GPU clock", clock, right, y, row, " MHz", align: TextAlign.Right)
            : Instrument.Number("CPU clock", (clock.Item1, clock.Item2 / 1000), right, y, row, " GHz", "0.00", TextAlign.Right)));
        rows.Add(("Power", y => Instrument.Number(name + " power", power, right, y, row, " W", align: TextAlign.Right)));

        var items = new List<Widget?>
        {
            c.Panel(w, h), Instrument.Label(name, p, head),
            Instrument.Number(name + " temp", temp, p - hero * 0.04, heroBase, hero, "°C", warn: 75, crit: 90),
        };
        for (int i = 0; i < rows.Count; i++)
        {
            double y = first + i * step;
            items.Add(Instrument.Label(rows[i].label, colX, y, labelSize));
            items.Add(rows[i].value(y));
        }
        items.Add(Instrument.Graph(c, name + " load graph", load, p, graphY, w - 2 * p, graphH, 0, 100));
        return c.Done(w, h, items.ToArray());
    }

    /// <summary>Video memory in use: in GB when the GPU reports it, otherwise as a percentage.</summary>
    private static Widget VideoMemory(Ctx c, double x, double baseline, double size)
    {
        if (GpuMemory(c.Sensors, "GPU Memory Used", "D3D Dedicated Memory Used") is { } gb)
            return Instrument.Number("Video memory used", gb, x, baseline, size, " GB", "0.0", TextAlign.Right);
        return Instrument.Number("Video memory", c.Sensor("SVMEMUSAGE", "Video memory utilization"), x, baseline, size, "%", align: TextAlign.Right, warn: 85, crit: 95);
    }

    /// <summary>A GPU memory amount by name ("GPU Memory Used", LibreHardwareMonitor reports it in MB), as GB; null when the GPU has none.</summary>
    internal static (string id, double mult)? GpuMemory(IReadOnlyList<SensorInfo> sensors, params string[] names)
    {
        foreach (var name in names)
        {
            var s = sensors.FirstOrDefault(x => x.Type is "SmallData" or "Data" && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                                && Ctx.GpuIds.Any(h => x.Id.Contains(h, StringComparison.OrdinalIgnoreCase)));
            if (s is not null) return (s.Id, string.Equals(s.Unit, "GB", StringComparison.OrdinalIgnoreCase) ? 1.0 : 1.0 / 1024);
        }
        return null;
    }

    /// <summary>Memory and video memory side by side: amount in use in large figures, the percentage on the heading line, a level bar and what is free.</summary>
    private static PresetResult Memory(Ctx c, double w, double? slot)
    {
        bool wide = Wide(w);
        double p = Pad(w), head = Head(w), gap = wide ? 32 : 24, col = (w - 2 * p - gap) / 2, big = wide ? 48 : 30, small = wide ? 15 : 13;
        double h = Stretch(wide ? 160 : 124, slot);
        double bigBase = Instrument.BaselineFor(head + 14, big);
        double freeBase = h - p, barY = freeBase - Instrument.NumberCap * small - 12 - 6;

        var ramPct = c.Sensor("SMEMUTI", "Memory utilization");
        var ramUsed = c.Sensor("SUSEDMEM", "Memory used", " GB");
        var ramFree = c.Sensors.Any(s => s.Id.StartsWith("/ram/", StringComparison.Ordinal) && s.Name == "Memory Available")
            ? c.Sensor("SFREEMEM", "Memory available", " GB") : ((string, double)?)null;
        var vramPct = c.Sensor("SVMEMUSAGE", "Video memory utilization");
        var vramUsed = GpuMemory(c.Sensors, "GPU Memory Used", "D3D Dedicated Memory Used");
        var vramFree = vramUsed is null ? null : GpuMemory(c.Sensors, "GPU Memory Free");

        var items = new List<Widget?> { c.Panel(w, h) };
        void Column(double x, string title, (string, double) pct, (string, double)? used, (string, double)? free, double warn, double crit)
        {
            items.Add(Instrument.Label(title, x, head));
            if (used is { } u)
            {
                items.Add(Instrument.Number(title + " used", u, x - big * 0.04, bigBase, big, " GB", "0.0"));
                items.Add(Instrument.Number(title + " %", pct, x + col, head, wide ? 20 : 17, "%", align: TextAlign.Right, warn: warn, crit: crit));
            }
            else items.Add(Instrument.Number(title + " %", pct, x - big * 0.04, bigBase, big, "%", warn: warn, crit: crit));
            items.Add(Instrument.Bar(c, title + " bar", pct, x, barY, col, 6, warn, crit));
            if (free is { } f) items.Add(Instrument.Number(title + " free", f, x, freeBase, small, " GB free", "0.0", color: Instrument.LabelColor));
        }
        Column(p, "Memory", ramPct, ramUsed, ramFree, 80, 95);
        Column(p + col + gap, "Video memory", vramPct, vramUsed, vramFree, 85, 95);
        return c.Done(w, h, items.ToArray());
    }

    /// <summary>The fixed drives' letters ("c", "d", ...) from the drive-space sensors, in order.</summary>
    internal static List<string> DriveLetters(IReadOnlyList<SensorInfo> sensors) =>
        sensors.Where(s => s.Id.StartsWith("/drive/", StringComparison.Ordinal) && s.Id.EndsWith("/load/0", StringComparison.Ordinal))
               .Select(s => s.Id.Split('/')[2]).Where(l => l.Length > 0).Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();

    private static (string, double) DriveSensor(Ctx c, string? letter, string suffix, string what) =>
        letter is not null && c.Sensors.FirstOrDefault(s => s.Id == $"/drive/{letter}/{suffix}") is { } x ? (x.Id, 1.0) : Miss(c, what);

    internal static double DriveTop(double w) => Wide(w) ? 50 : 42;
    internal static double DriveRowHeight(double w) => Wide(w) ? 64 : 52;
    internal static int DriveColumns(double w) => w >= DriveColumnsFrom ? 3 : 1;
    /// <summary>Height of the drives preset with this many rows of drives.</summary>
    internal static double DrivesHeight(int rows, double w = LargeWidth) => DriveTop(w) + rows * DriveRowHeight(w);

    /// <summary>
    /// One row per fixed drive (at most <see cref="MaxDriveRows"/>, fewer when the slot is short): letter, used of the total, a fill bar.
    /// From <see cref="DriveColumnsFrom"/> on, three drives share a row, on the same columns as three cards above.
    /// </summary>
    private static PresetResult Drives(Ctx c, double w, double? slot)
    {
        bool wide = Wide(w);
        double p = Pad(w), top = DriveTop(w), rowH = DriveRowHeight(w), size = wide ? 28 : 24;
        int cols = DriveColumns(w);
        int fitRows = slot is { } s ? (int)Math.Floor((s - top) / rowH) : int.MaxValue;
        var letters = DriveLetters(c.Sensors).Take(Math.Clamp(fitRows * cols, 1, MaxDriveRows)).ToList();
        bool none = letters.Count == 0;
        if (none) letters.Add("c");   // a placeholder row; its sensors are reported missing

        int rows = (letters.Count + cols - 1) / cols;
        double h = DrivesHeight(rows, w), cellW = (w - (cols - 1) * ColumnGap) / cols;
        var items = new List<Widget?> { c.Panel(w, h), Instrument.Label("Drives", p, Head(w)) };
        for (int i = 0; i < letters.Count; i++)
        {
            string l = letters[i], up = l.ToUpperInvariant();
            double x = (i % cols) * (cellW + ColumnGap) + p, right = (i % cols) * (cellW + ColumnGap) + cellW - p;
            double baseline = Instrument.BaselineFor(top + (i / cols) * rowH, size), numX = x + (wide ? 56 : 46);
            var used = none ? Miss(c, "Drive used space") : DriveSensor(c, l, "data/0", "Drive used space");
            var total = none ? Miss(c, "Drive total size") : DriveSensor(c, l, "data/2", "Drive total size");
            var pct = none ? Miss(c, "Drive utilization") : DriveSensor(c, l, "load/0", "Drive utilization");
            items.Add(Instrument.Figure(up + ":", x - 1, baseline, size));
            items.Add(Instrument.Number($"Drive {up} used", used, numX, baseline, size, " GB"));
            var of = Instrument.Number($"Drive {up} total", total, right, baseline, wide ? 17 : 15, " GB", align: TextAlign.Right, color: Instrument.LabelColor);
            of.Text = "of ";
            items.Add(of);
            items.Add(Instrument.Bar(c, $"Drive {up} bar", pct, numX, baseline + 12, right - numX, 6, 85, 95));
        }
        return c.Done(w, h, items.ToArray());
    }

    /// <summary>Download and upload in MB/s, each with two minutes of history filling the rest of the card.</summary>
    private static PresetResult Network(Ctx c, double w, double? slot)
    {
        bool wide = Wide(w);
        double p = Pad(w), head = Head(w), gap = wide ? 32 : 24, col = (w - 2 * p - gap) / 2, big = wide ? 40 : 26;
        double h = Stretch(wide ? 200 : 136, slot);
        double bigBase = Instrument.BaselineFor(head + 14, big), graphY = bigBase + (wide ? 20 : 14);
        var down = c.Sensor("SNIC1DLRATE", "Download speed", "MB/s");
        var up = c.Sensor("SNIC1ULRATE", "Upload speed", "MB/s");
        var items = new List<Widget?> { c.Panel(w, h) };
        void Column(double x, string title, (string, double) s)
        {
            items.Add(Instrument.Label(title, x, head));
            items.Add(Instrument.Number(title + " speed", s, x - big * 0.04, bigBase, big, " MB/s", "0.00"));
            items.Add(Instrument.Graph(c, title + " graph", s, x, graphY, col, h - p - graphY));
        }
        Column(p, "Download", down);
        Column(p + col + gap, "Upload", up);
        return c.Done(w, h, items.ToArray());
    }

    /// <summary>One thin vertical bar per core; the bars narrow as the core count grows, and core numbers show while they fit.</summary>
    private static PresetResult Cores(Ctx c, double w, double? slot)
    {
        var cores = c.CpuCoreLoads();
        if (cores.Count == 0) c.Missing.Add("CPU core load");
        var load = c.Sensor("SCPUUTI", "CPU utilization");
        double p = Pad(w), head = Head(w), h = Stretch(220, slot), top = head + 18, numBase = h - p, bottom = numBase - 22;
        int n = Math.Max(1, cores.Count);
        double slotW = (w - 2 * p) / n, barW = Math.Clamp(Math.Floor(slotW * 0.4), 3, 14);
        var items = new List<Widget?>
        {
            c.Panel(w, h), Instrument.Label("CPU cores", p, head),
            Instrument.Number("CPU load", load, w - p, head, 20, "%", align: TextAlign.Right, warn: 80, crit: 95),
        };
        for (int i = 0; i < cores.Count; i++)
        {
            double cx = p + slotW * (i + 0.5);
            var b = Instrument.Bar(c, $"Core {i + 1}", (cores[i].Id, 1.0), Math.Round(cx - barW / 2), top, barW, bottom - top, 80, 95);
            b.Vertical = true;
            b.CornerRadius = Math.Min(3, barW / 2);
            items.Add(b);
            if (slotW >= 22) items.Add(Instrument.Label((i + 1).ToString(CultureInfo.InvariantCulture), cx, numBase, 12, TextAlign.Center));
        }
        if (cores.Count == 0)   // an empty track keeps the shape on a PC without per-core sensors
        {
            var b = Instrument.Bar(c, "Core 1", ("", 1.0), p, top, w - 2 * p, bottom - top);
            b.CornerRadius = 3;
            items.Add(b);
        }
        return c.Done(w, h, items.ToArray());
    }

    /// <summary>One line for a 1600 px wide screen: label over value, left to right, with the time on the right.</summary>
    private static PresetResult Strip(Ctx c)
    {
        const double w = 1600, h = 110, p = 28, size = 48;
        // label and value as one block, centred vertically
        double block = Instrument.LabelCap * Instrument.LabelSize + 12 + Instrument.NumberCap * size, top = (h - block) / 2;
        double labelBase = Instrument.BaselineFor(top, Instrument.LabelSize, Instrument.LabelCap), valueBase = h - top;
        var letters = DriveLetters(c.Sensors);
        var letter = letters.Count == 0 ? null : letters.Contains("c") ? "c" : letters[0];
        var cells = new (string label, Widget value)[]
        {
            ("CPU temperature", Instrument.Number("CPU temp", c.Sensor("TCPU", "CPU temperature"), 0, valueBase, size, "°C", warn: 75, crit: 90)),
            ("CPU load", Instrument.Number("CPU load", c.Sensor("SCPUUTI", "CPU utilization"), 0, valueBase, size, "%", warn: 80, crit: 95)),
            ("GPU temperature", Instrument.Number("GPU temp", c.Sensor("TGPU1", "GPU temperature"), 0, valueBase, size, "°C", warn: 75, crit: 90)),
            ("GPU load", Instrument.Number("GPU load", c.Sensor("SGPU1UTI", "GPU utilization"), 0, valueBase, size, "%", warn: 80, crit: 95)),
            ("Memory", Instrument.Number("Memory", c.Sensor("SMEMUTI", "Memory utilization"), 0, valueBase, size, "%", warn: 80, crit: 95)),
            ($"Drive {(letter ?? "c").ToUpperInvariant()}",
                Instrument.Number("Drive", DriveSensor(c, letter, "load/0", "Drive utilization"), 0, valueBase, size, "%", warn: 85, crit: 95)),
            ("Download", Instrument.Number("Download", c.Sensor("SNIC1DLRATE", "Download speed", "MB/s"), 0, valueBase, size, " MB/s", "0.00")),
        };
        // cells on a 176 px grid; the CPU pair, the GPU pair and the rest are set apart by hairlines
        double[] xs = { p, p + 176, p + 400, p + 576, p + 800, p + 976, p + 1152 };
        var items = new List<Widget?> { c.Panel(w, h) };
        for (int i = 0; i < cells.Length; i++)
        {
            items.Add(Instrument.Label(cells[i].label, xs[i], labelBase));
            cells[i].value.X = xs[i] - size * 0.04;
            items.Add(cells[i].value);
        }
        foreach (var x in new[] { p + 376, p + 776 })
            items.Add(new Widget { Kind = WidgetKind.Panel, Name = "Divider", X = x, Y = top, Width = 1, Height = h - 2 * top, Color = Instrument.TrackColor, CornerRadius = 0 });
        items.Add(Instrument.Date("Date", "dddd, d MMMM", w - p, labelBase, Instrument.LabelSize, TextAlign.Right));
        items.Add(Instrument.Time("Time", "HH:mm", w - p, valueBase, size, TextAlign.Right));
        return c.Done(w, h, items.ToArray());
    }

    /// <summary>The time in large figures with the date under it, centred in the card.</summary>
    private static PresetResult BigClock(Ctx c, double w, double? slot)
    {
        // the time and the date are one block, centred in the card; a tall slot gets larger figures instead of empty space
        bool wide = Wide(w);
        double h = Stretch(wide ? 220 : 104, slot);
        double size = wide ? (h >= 360 ? 190 : 150) : 72, dateSize = wide ? 24 : 18, gap = wide ? 30 : 12;
        double block = Instrument.NumberCap * size + gap + Instrument.LabelCap * dateSize;
        double top = Math.Round((h - block) / 2), timeBase = Instrument.BaselineFor(top, size);
        double dateBase = Math.Round(timeBase + gap + Instrument.LabelCap * dateSize);
        return c.Done(w, h, c.Panel(w, h),
            Instrument.Time("Time", "HH:mm", w / 2, timeBase, size, TextAlign.Center),
            Instrument.Date("Date", "dddd, d MMMM", w / 2, dateBase, dateSize, TextAlign.Center));
    }
}
