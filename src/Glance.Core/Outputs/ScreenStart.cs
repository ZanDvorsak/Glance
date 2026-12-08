namespace Glance.Core.Outputs;

/// <summary>
/// "Open when Glance starts" for the screen display (settings <c>Screen.StartAtSignIn</c>; review N5: it applies to every start of the tray app,
/// at sign-in, after a restart or an update). The tray app starts at sign-in, so the
/// rule is about the tray's start: when it is off, a screen display that was on stays closed when the tray starts, until the
/// user picks a screen option (tray menu, <see cref="Arm"/>) or the screen settings change (the editor, <see cref="Filter"/>).
/// One per tray run; not thread-safe (the tray's UI thread).
/// </summary>
/// <remarks>
/// The mode stays as saved (the user's choice of full screen or window, and the monitor, are remembered); only this run of
/// the tray does not open it. Known limit: picking in the editor exactly the mode and monitor already saved is not a change,
/// so it does not open the display; the tray menu does.
/// </remarks>
public sealed class ScreenStartGate
{
    private readonly ScreenMode _startMode;
    private readonly string? _startMonitor;

    /// <param name="atStart">The screen settings the tray started with.</param>
    public ScreenStartGate(ScreenOutputSettings atStart)
    {
        _startMode = atStart.Mode;
        _startMonitor = atStart.MonitorId;
        Armed = atStart.StartAtSignIn || atStart.Mode == ScreenMode.Off;
    }

    /// <summary>True when the screen display may show (the settings decide); false while "do not start at sign-in" holds it closed.</summary>
    public bool Armed { get; private set; }

    /// <summary>The user picked a screen option in the tray menu: from now on the settings decide.</summary>
    public void Arm() => Armed = true;

    /// <summary>
    /// The screen plan to apply: <paramref name="plan"/> once armed, else null (closed). A change of the saved mode or monitor
    /// since the tray started (the editor's Outputs window, a hand edit) arms it.
    /// </summary>
    public ScreenPlan? Filter(ScreenPlan? plan, ScreenOutputSettings now)
    {
        if (!Armed && (now.Mode != _startMode || !string.Equals(now.MonitorId, _startMonitor, StringComparison.OrdinalIgnoreCase))) Armed = true;
        return Armed ? plan : null;
    }

    /// <summary>The mode to show as ticked in a menu: the saved one, or Off while the display is held closed.</summary>
    public ScreenMode Shown(ScreenOutputSettings now) => Armed ? now.Mode : ScreenMode.Off;
}

/// <summary>Whether a window is hidden behind others (the screen display stops drawing then). Pure rectangle arithmetic.</summary>
public static class Occlusion
{
    /// <summary>Rectangles kept while subtracting; past this the answer is "not covered" (cheap, and drawing is the safe side).</summary>
    public const int MaxPieces = 256;

    /// <summary>
    /// True when the rectangles in <paramref name="above"/> (the windows above it in the z-order) together cover all of
    /// <paramref name="target"/>. An empty target counts as covered (nothing to see).
    /// </summary>
    public static bool IsFullyCovered(PixelRect target, IEnumerable<PixelRect> above)
    {
        if (target.Width <= 0 || target.Height <= 0) return true;
        var visible = new List<PixelRect> { target };
        var next = new List<PixelRect>();
        foreach (var cover in above)
        {
            if (cover.Width <= 0 || cover.Height <= 0) continue;
            next.Clear();
            foreach (var piece in visible) Subtract(piece, cover, next);
            (visible, next) = (next, visible);
            if (visible.Count == 0) return true;
            if (visible.Count > MaxPieces) return false;
        }
        return false;
    }

    /// <summary><c>WS_EX_LAYERED</c>: may be (partly) see-through.</summary>
    public const long ExLayered = 0x00080000;
    /// <summary><c>WS_EX_TRANSPARENT</c>: click-through, usually an overlay.</summary>
    public const long ExTransparent = 0x00000020;
    /// <summary><c>WS_EX_NOREDIRECTIONBITMAP</c>: drawn through DirectComposition, which can be see-through (review L2).</summary>
    public const long ExNoRedirectionBitmap = 0x00200000;

    /// <summary>
    /// True when a window above the screen display hides what is under its frame. Anything that may be see-through or is not
    /// really there counts as not covering: hidden, minimised, cloaked (another virtual desktop, a suspended app) or unknown
    /// whether cloaked, layered, click-through, DirectComposition, or clipped by a window region (review L2). When unsure the
    /// display keeps drawing: a wasted frame is better than a frozen screen.
    /// </summary>
    public static bool Hides(WindowFacts w) =>
        w.Visible && !w.Minimized && w.Cloaked == false && !w.HasRegion
        && (w.ExStyle & (ExLayered | ExTransparent | ExNoRedirectionBitmap)) == 0;

    /// <summary>Adds what is left of <paramref name="r"/> outside <paramref name="cut"/> (up to 4 rectangles).</summary>
    private static void Subtract(PixelRect r, PixelRect cut, List<PixelRect> into)
    {
        int ix1 = Math.Max(r.X, cut.X), iy1 = Math.Max(r.Y, cut.Y);
        int ix2 = Math.Min(r.Right, cut.Right), iy2 = Math.Min(r.Bottom, cut.Bottom);
        if (ix1 >= ix2 || iy1 >= iy2) { into.Add(r); return; }   // no overlap
        if (r.Y < iy1) into.Add(new PixelRect(r.X, r.Y, r.Width, iy1 - r.Y));                  // above the cut
        if (iy2 < r.Bottom) into.Add(new PixelRect(r.X, iy2, r.Width, r.Bottom - iy2));        // below
        if (r.X < ix1) into.Add(new PixelRect(r.X, iy1, ix1 - r.X, iy2 - iy1));                // left
        if (ix2 < r.Right) into.Add(new PixelRect(ix2, iy1, r.Right - ix2, iy2 - iy1));        // right
    }
}

/// <summary>What <see cref="Occlusion.Hides"/> needs to know about a window above the screen display.</summary>
/// <param name="Cloaked">DWM's answer; null when it could not be read.</param>
/// <param name="HasRegion">The window is clipped by a window region (<c>GetWindowRgnBox</c> found one).</param>
public readonly record struct WindowFacts(bool Visible, bool Minimized, bool? Cloaked, long ExStyle, bool HasRegion);

/// <summary>Whether the screen display draws (pure, so the tray's window only gathers the facts).</summary>
public static class ScreenVisibility
{
    /// <summary>
    /// Draws only while it can be seen: the plan renders (not asleep), and the window is not minimised, not fully covered, not
    /// cloaked itself (on another virtual desktop) and the session is not locked (review N5).
    /// </summary>
    public static bool Draws(bool planRendering, bool minimized, bool covered, bool selfCloaked, bool sessionLocked) =>
        planRendering && !minimized && !covered && !selfCloaked && !sessionLocked;
}

/// <summary>How a monitor is named in the menus ("Full screen on DELL U2720Q (3840 x 2160, main)").</summary>
public static class MonitorLabels
{
    /// <param name="friendlyName">The monitor's own name from Windows (EDID); null or empty: "Display n" from its device name.</param>
    public static string For(MonitorInfo monitor, string? friendlyName, int index)
    {
        var name = string.IsNullOrWhiteSpace(friendlyName) ? "Display " + DisplayNumber(monitor.Id, index) : friendlyName.Trim();
        return $"{name} ({monitor.Bounds.Width} x {monitor.Bounds.Height}{(monitor.IsPrimary ? ", main" : "")})";
    }

    /// <summary>The number in <c>\\.\DISPLAY3</c> (3), else <paramref name="index"/> + 1.</summary>
    public static int DisplayNumber(string id, int index)
    {
        int end = id.Length, start = end;
        while (start > 0 && char.IsAsciiDigit(id[start - 1])) start--;
        return start < end && int.TryParse(id.AsSpan(start, end - start), out var n) ? n : index + 1;
    }
}
