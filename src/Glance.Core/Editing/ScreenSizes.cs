using Glance.Core.Outputs;

namespace Glance.Core.Editing;

/// <summary>One choice in the editor's screen size list.</summary>
/// <param name="Label">What the list shows, for example "Mini LCD, 480 × 320".</param>
public sealed record ScreenSize(string Label, int Width, int Height);

/// <summary>How the editor frames the design on its stage: like the small LCD module it is shown on, or like a monitor.</summary>
public enum StageFrame { LcdModule, Monitor }

/// <summary>
/// The screen sizes the editor offers: the usual small LCDs and panels, Full HD, and the resolution of each monitor of this PC
/// (for the desktop widget and the full-screen display). Pure, so the list can be tested.
/// </summary>
public static class ScreenSizes
{
    /// <summary>The fixed sizes, the first one the Glance USB display's.</summary>
    public static IReadOnlyList<ScreenSize> Fixed { get; } = new[]
    {
        new ScreenSize("Glance display, 480 × 320", 480, 320),
        new ScreenSize("Small LCD, 320 × 240", 320, 240),
        new ScreenSize("Wide LCD, 480 × 272", 480, 272),
        new ScreenSize("Tall LCD, 320 × 480", 320, 480),
        new ScreenSize("7-inch panel, 800 × 480", 800, 480),
        new ScreenSize("10-inch panel, 1024 × 600", 1024, 600),
        new ScreenSize("HD, 1280 × 720", 1280, 720),
        new ScreenSize("Full HD, 1920 × 1080", 1920, 1080),
    };

    /// <summary>
    /// The fixed sizes, then one entry per monitor resolution of this PC that is not already in the list
    /// ("Your monitor DELL U2518D, 2560 × 1440"). A resolution already offered gets no second entry.
    /// </summary>
    public static IReadOnlyList<ScreenSize> All(IReadOnlyList<NamedMonitor> monitors)
    {
        var list = new List<ScreenSize>(Fixed);
        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            int w = m.Monitor.Bounds.Width, h = m.Monitor.Bounds.Height;
            if (w <= 0 || h <= 0 || list.Any(s => s.Width == w && s.Height == h)) continue;
            list.Add(new ScreenSize($"Your monitor {ShowOnStatus.ShortMonitorName(m, monitors)}, {w} × {h}", w, h));
        }
        return list;
    }

    /// <summary>The index of the entry with this size, or -1 (the editor then adds a "Custom" entry).</summary>
    public static int IndexOf(IReadOnlyList<ScreenSize> sizes, int width, int height)
    {
        for (int i = 0; i < sizes.Count; i++) if (sizes[i].Width == width && sizes[i].Height == height) return i;
        return -1;
    }

    public static string CustomLabel(int width, int height) => $"Custom, {width} × {height}";

    /// <summary>Small sizes (up to a 10-inch panel, 1024 × 600, either way round) are framed as an LCD module, bigger ones as a monitor.</summary>
    public static StageFrame FrameFor(int width, int height)
    {
        int longSide = Math.Max(width, height), shortSide = Math.Min(width, height);
        return longSide <= 1024 && shortSide <= 600 ? StageFrame.LcdModule : StageFrame.Monitor;
    }
}

/// <summary>The editor's "Open recent" list (settings <c>RecentThemes</c>), newest first.</summary>
public static class RecentThemes
{
    public const int Max = 8;

    /// <summary>The list with <paramref name="path"/> moved (or added) to the front, without duplicates (case ignored) or empty entries, at most <see cref="Max"/>.</summary>
    public static List<string> Push(IEnumerable<string>? list, string path)
    {
        var result = new List<string> { path };
        foreach (var p in list ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(p) || result.Any(r => string.Equals(r, p, StringComparison.OrdinalIgnoreCase))) continue;
            if (result.Count == Max) break;
            result.Add(p);
        }
        return result;
    }

    /// <summary>The menu text for a theme file: its folder name for a <c>theme.json</c> in its own folder, else the file name.</summary>
    public static string Label(string path)
    {
        var file = Path.GetFileName(path);
        if (string.Equals(file, "theme.json", StringComparison.OrdinalIgnoreCase))
        {
            var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            if (!string.IsNullOrEmpty(folder)) return folder;
        }
        return Path.GetFileNameWithoutExtension(file);
    }
}
