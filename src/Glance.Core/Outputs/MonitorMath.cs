namespace Glance.Core.Outputs;

/// <summary>
/// One monitor as Windows lays them out, in physical pixels of the virtual screen (monitors left of or above the primary
/// have negative coordinates). The tray app fills it from <c>Screen.AllScreens</c>.
/// </summary>
/// <param name="Id">The device name, for example <c>\\.\DISPLAY2</c>.</param>
/// <param name="Bounds">The whole monitor.</param>
/// <param name="WorkArea">The monitor without the taskbar and docked bars.</param>
/// <param name="Dpi">Its DPI (96 = 100 %); 0 when the host did not read it (the desktop widget sizes in physical pixels and does not need it).</param>
public sealed record MonitorInfo(string Id, PixelRect Bounds, PixelRect WorkArea, int Dpi, bool IsPrimary);

/// <summary>Pure placement rules for on-screen outputs: monitor-relative settings to screen rectangles and back.</summary>
public static class MonitorMath
{
    /// <summary>How much of a window bigger than the work area stays on it, so it can still be grabbed and moved back.</summary>
    public const int MinReachable = 48;

    /// <summary>The monitor with this id (case ignored); a missing id or one that is gone falls back to the primary (or the first). Null only with no monitors.</summary>
    public static MonitorInfo? Find(string? monitorId, IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0) return null;
        if (monitorId is not null)
            foreach (var m in monitors)
                if (string.Equals(m.Id, monitorId, StringComparison.OrdinalIgnoreCase)) return m;
        foreach (var m in monitors)
            if (m.IsPrimary) return m;
        return monitors[0];
    }

    /// <summary>
    /// Where a window of <paramref name="size"/> goes for a saved placement: the placement's offset from its monitor's
    /// top-left (the primary when that monitor is gone), then moved so it is fully inside the monitor's work area when it
    /// fits, and otherwise so at least <see cref="MinReachable"/> pixels of it stay on the work area.
    /// </summary>
    public static PixelRect Resolve(WidgetPlacement placement, (int W, int H) size, IReadOnlyList<MonitorInfo> monitors)
    {
        int w = Math.Max(1, size.W), h = Math.Max(1, size.H);
        var monitor = Find(placement.MonitorId, monitors);
        if (monitor is null) return new PixelRect(placement.X, placement.Y, w, h);

        long x = (long)monitor.Bounds.X + placement.X, y = (long)monitor.Bounds.Y + placement.Y;
        var area = monitor.WorkArea.Width > 0 && monitor.WorkArea.Height > 0 ? monitor.WorkArea : monitor.Bounds;
        return new PixelRect(Clamp1D(x, w, area.X, area.Width), Clamp1D(y, h, area.Y, area.Height), w, h);
    }

    private static int Clamp1D(long pos, int length, int areaStart, int areaLength)
    {
        long lo, hi;
        if (length <= areaLength) { lo = areaStart; hi = (long)areaStart + areaLength - length; }
        else
        {
            int reach = Math.Min(MinReachable, Math.Min(length, areaLength));
            lo = (long)areaStart + reach - length;
            hi = (long)areaStart + areaLength - reach;
        }
        return (int)Math.Clamp(pos, lo, hi);
    }

    /// <summary>
    /// The placement to save for a window now at <paramref name="absolute"/>: the monitor that holds its centre (the
    /// nearest one when the centre is off every monitor) and the offset from that monitor's top-left.
    /// </summary>
    public static WidgetPlacement Capture(PixelRect absolute, IReadOnlyList<MonitorInfo> monitors, double scale = 1.0)
    {
        if (monitors.Count == 0) return new WidgetPlacement { MonitorId = null, X = absolute.X, Y = absolute.Y, Scale = scale };
        long cx = absolute.X + (long)absolute.Width / 2, cy = absolute.Y + (long)absolute.Height / 2;
        MonitorInfo best = monitors[0];
        long bestDistance = long.MaxValue;
        foreach (var m in monitors)
        {
            long d = DistanceSquared(m.Bounds, cx, cy);
            if (d < bestDistance || (d == bestDistance && m.IsPrimary && !best.IsPrimary)) { best = m; bestDistance = d; }
        }
        return new WidgetPlacement { MonitorId = best.Id, X = absolute.X - best.Bounds.X, Y = absolute.Y - best.Bounds.Y, Scale = scale };
    }

    /// <summary>0 when the point is on the rectangle, else the squared distance to its nearest edge.</summary>
    private static long DistanceSquared(PixelRect r, long x, long y)
    {
        long dx = x < r.X ? r.X - x : x >= r.Right ? x - (r.Right - 1) : 0;
        long dy = y < r.Y ? r.Y - y : y >= r.Bottom ? y - (r.Bottom - 1) : 0;
        return dx * dx + dy * dy;
    }

    /// <summary>The whole monitor for a full-screen display (the primary when that monitor is gone); null with no monitors.</summary>
    public static PixelRect? FullScreenRect(string? monitorId, IReadOnlyList<MonitorInfo> monitors) => Find(monitorId, monitors)?.Bounds;
}

/// <summary>How a theme is fitted into a target: one uniform scale, centred, with black bars where the shapes differ.</summary>
/// <param name="Scale">Theme pixels to target pixels; 0 for an empty target.</param>
/// <param name="OffsetX">Left edge of the drawn theme in the target.</param>
/// <param name="OffsetY">Top edge of the drawn theme in the target.</param>
public readonly record struct FitResult(float Scale, float OffsetX, float OffsetY);

public static class FitPolicy
{
    /// <summary>
    /// The largest uniform scale at which the theme fits the target, and the offset (whole pixels) that centres it. A theme size of 0 or
    /// less counts as 1 pixel (no division by zero); a target of 0 or less gives scale 0 (nothing to draw).
    /// </summary>
    public static FitResult Compute((int W, int H) theme, (int W, int H) target)
    {
        if (target.W <= 0 || target.H <= 0) return new FitResult(0, 0, 0);
        float tw = Math.Max(1, theme.W), th = Math.Max(1, theme.H);
        float s = Math.Min(target.W / tw, target.H / th);
        // whole-pixel offsets: pictures in the theme land on pixel boundaries and stay sharp (review N1)
        return new FitResult(s, MathF.Max(0, MathF.Round((target.W - tw * s) / 2f)), MathF.Max(0, MathF.Round((target.H - th * s) / 2f)));
    }
}
