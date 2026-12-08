namespace Glance.Core.Outputs;

/// <summary>
/// The screen display's window as <see cref="ScreenController"/> drives it (the tray app's <c>ScreenForm</c>; a fake in the
/// tests). Every call comes on the UI thread. Coordinates are physical pixels of the virtual screen.
/// </summary>
public interface IScreenView : IDisposable
{
    /// <summary><see cref="ScreenMode.FullScreen"/>: borderless over a whole monitor (not topmost); <see cref="ScreenMode.Window"/>: a normal resizable window.</summary>
    void SetMode(ScreenMode mode);
    /// <summary>Moves and sizes the window (its outer rectangle, physical pixels).</summary>
    void SetBounds(PixelRect bounds);
    /// <summary>False: draw nothing (Windows is asleep); true: draw again, at once.</summary>
    void SetRendering(bool on);
    /// <summary>Shows the window, called once after the first mode and bounds. <paramref name="activate"/>: bring it to the front with the focus.</summary>
    void Show(bool activate);
}

/// <summary>Where the screen display's window sits: its outer rectangle relative to a monitor's top-left (the monitor's bounds, not its work area).</summary>
/// <param name="MonitorId">The monitor's device name (<c>\\.\DISPLAY2</c>); null = the primary.</param>
public sealed record ScreenWindowPlace(string? MonitorId, PixelRect Bounds);

/// <summary>A change of the screen display to save (F11, Esc, the menus): the mode, the monitor, and the window's place (null: keep the saved one).</summary>
public sealed record ScreenChoice(ScreenMode Mode, string? MonitorId, PixelRect? WindowBounds)
{
    /// <summary>Applies this choice to the settings (the tray saves it with <c>TraySettingsSync.Save</c>, the editor with <c>AppSettings.Update</c>).</summary>
    public void ApplyTo(ScreenOutputSettings s)
    {
        s.Mode = Mode;
        s.MonitorId = MonitorId;
        if (WindowBounds is { } b) s.WindowBounds = b;
    }
}

/// <summary>
/// The rules for the screen display (full screen on a monitor, or a resizable window), apart from WinForms so they are
/// tested: when the window is created, changed or closed, where it goes (<see cref="MonitorMath"/>), what a move or a resize
/// by the user saves, and what F11 does. Not thread-safe: the tray app calls it on its UI thread only.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Only "screen on" creates the window and only "screen off" (or a session end) closes it; a mode, monitor or place change
/// and sleep change the existing window.</item>
/// <item>Full screen covers the whole monitor (<see cref="MonitorMath.FullScreenRect"/>; a monitor that is gone falls back to the primary).</item>
/// <item>Window mode keeps the user's place: a moved or resized window is remembered monitor-relative and stays <em>pending</em>
/// until a plan carries it (the save is on its way), so an older plan never pulls it back. A place that is not reachable
/// any more (its monitor is gone, the layout changed) is moved back onto a monitor.</item>
/// </list>
/// </remarks>
public sealed class ScreenController : IDisposable
{
    /// <summary>The smallest window the display opens with (it is still a normal resizable window).</summary>
    public const int MinWindowWidth = 200, MinWindowHeight = 150;
    /// <summary>How much of a window's top edge (its title bar) must stay on some monitor's work area to count as reachable.</summary>
    public const int TitleBand = 32;
    /// <summary>A window with no saved place opens at this share of its monitor's work area (the theme's shape).</summary>
    public const double DefaultShare = 0.6;
    /// <summary>Room for a window's invisible resize borders (about 7 px a side at 100 %, more at higher scales).</summary>
    public const int BorderSlack = 16;

    private readonly Func<IScreenView> _create;
    private IScreenView? _view;
    private ScreenPlan? _plan;                 // the plan applied last (with a pending place in it)
    private ScreenPlan? _closedPlan;           // closed by the user (Esc, the close button, the menu) while the plan still showed it (review L1)
    private ScreenWindowPlace? _pending;       // moved or resized by the user, not seen in a plan yet
    private IReadOnlyList<MonitorInfo> _monitors = Array.Empty<MonitorInfo>();
    private (int W, int H) _themeSize = (1, 1);

    // what the view shows now, so only differences are sent to it
    private ScreenMode? _mode;
    private bool? _rendering;
    private PixelRect? _bounds;

    /// <param name="create">Makes the window (hidden); called when the screen display is switched on.</param>
    public ScreenController(Func<IScreenView> create) => _create = create ?? throw new ArgumentNullException(nameof(create));

    /// <summary>True while the window exists.</summary>
    public bool IsShown => _view is not null;

    /// <summary>The mode shown now; null when the window is not shown.</summary>
    public ScreenMode? Mode => _mode;

    /// <summary>Where the window is (as last placed by this controller or moved by the user); null when it is not shown.</summary>
    public PixelRect? Bounds => _bounds;

    /// <summary>True while the user closed the window and the plan has not caught up yet (the save of "off" is on its way, or failed).</summary>
    public bool HeldClosed => _closedPlan is not null;

    /// <summary>
    /// The user closed the screen display (Esc, the close button, its menu, or Windows closed the window): the window goes at
    /// once, whether or not the "off" setting can be saved (review L1). Plans that still show the same thing keep it closed; a
    /// plan that is off, or shows something else (another mode or monitor), ends the hold, and so does <see cref="Reopen"/>.
    /// </summary>
    public void CloseByUser()
    {
        if (_plan is { } shown) _closedPlan = shown;
        Close();
    }

    /// <summary>The user picked the screen display again (a menu): the next plan opens it even if it equals the one closed.</summary>
    public void Reopen() => _closedPlan = null;

    /// <summary>A window place the user chose that no plan has carried yet.</summary>
    public ScreenWindowPlace? PendingPlace => _pending;

    /// <summary>
    /// Brings the window in line with <paramref name="plan"/> (null: the screen display is off), the monitors as they are now
    /// and the theme's pixel size. <paramref name="activate"/>: a window created now takes the focus (the user asked for it;
    /// not at sign-in).
    /// </summary>
    public void Apply(ScreenPlan? plan, IReadOnlyList<MonitorInfo> monitors, (int W, int H) themeSize, bool activate = false)
    {
        if (_closedPlan is { } closed)
        {
            bool same = plan is not null && plan.Mode == closed.Mode && (plan.Mode == ScreenMode.Window || Same(plan.MonitorId, closed.MonitorId));
            if (same) plan = null;            // the user closed it: stay closed until the plan says off or something new
            else _closedPlan = null;
        }
        if (plan is not null && _pending is not null)
        {
            if (plan.Mode != ScreenMode.Window) _pending = null;                              // full screen now: the place was saved with that choice
            else if (Same(plan.MonitorId, _pending.MonitorId) && plan.WindowBounds == _pending.Bounds) _pending = null;   // the settings file has it now
            else plan = plan with { MonitorId = _pending.MonitorId, WindowBounds = _pending.Bounds };                    // not yet: stay where the user put it
        }
        _plan = plan;
        _monitors = monitors ?? Array.Empty<MonitorInfo>();
        _themeSize = themeSize;

        if (plan is null) { Close(); return; }
        bool created = false;
        if (_view is null)
        {
            _view = _create();
            created = true;
        }
        Sync();
        if (created) _view.Show(activate);
    }

    /// <summary>
    /// The user finished moving or resizing the window (Window mode), which is now at <paramref name="actual"/> (its normal,
    /// not maximised, rectangle). Returns the place to save, or null when nothing changed or the display is not a window.
    /// </summary>
    public ScreenWindowPlace? Moved(PixelRect actual)
    {
        if (_view is null || _plan is not { Mode: ScreenMode.Window } plan) return null;
        var place = CaptureWindow(actual, _monitors);
        _bounds = actual;   // where the user left it; Sync moves it only if it is not reachable
        bool changed = !Same(place.MonitorId, plan.MonitorId) || place.Bounds != plan.WindowBounds;
        if (changed)
        {
            _plan = plan with { MonitorId = place.MonitorId, WindowBounds = place.Bounds };
            _pending = place;
        }
        Sync();
        return changed ? place : null;
    }

    /// <summary>Saving <paramref name="place"/> failed: stop holding it, so the next plan (the saved settings) decides again.</summary>
    public void PlaceNotSaved(ScreenWindowPlace place)
    {
        if (_pending == place) _pending = null;
    }

    /// <summary>
    /// F11: a window goes full screen on the monitor that holds most of it (its centre), and its place is saved with that
    /// choice so F11 again brings it back there; full screen goes back to a window on the same monitor. Null when the display
    /// is not shown. <paramref name="windowNow"/> is the window's normal (not maximised) rectangle.
    /// </summary>
    public ScreenChoice? Toggle(PixelRect windowNow)
    {
        if (_view is null || _plan is not { } plan) return null;
        _pending = null;   // the choice carries the latest place
        return ToggleTarget(plan.Mode, plan.MonitorId, windowNow, _monitors);
    }

    /// <summary>The pure F11 rule (see <see cref="Toggle"/>).</summary>
    public static ScreenChoice ToggleTarget(ScreenMode mode, string? monitorId, PixelRect windowNow, IReadOnlyList<MonitorInfo> monitors)
    {
        if (mode == ScreenMode.FullScreen) return new ScreenChoice(ScreenMode.Window, monitorId, null);
        var place = CaptureWindow(windowNow, monitors);
        return new ScreenChoice(ScreenMode.FullScreen, place.MonitorId, place.Bounds);
    }

    /// <summary>The window's DPI changed or Windows moved it: put it back where the rules say (full screen: the whole monitor).</summary>
    public void Reclamp(IReadOnlyList<MonitorInfo> monitors)
    {
        _monitors = monitors ?? Array.Empty<MonitorInfo>();
        if (_view is null) return;
        _bounds = null;   // the view may have moved: send the bounds again
        Sync();
    }

    /// <summary>The window's outer rectangle for a plan: the whole monitor when full screen, else the saved place (or a default) kept reachable.</summary>
    public static PixelRect TargetBounds(ScreenPlan plan, IReadOnlyList<MonitorInfo> monitors, (int W, int H) themeSize) =>
        plan.Mode == ScreenMode.FullScreen
            ? MonitorMath.FullScreenRect(plan.MonitorId, monitors) ?? new PixelRect(0, 0, 1920, 1080)
            : ResolveWindow(plan.MonitorId, plan.WindowBounds, monitors, themeSize);

    /// <summary>
    /// Where a window with a saved place goes: the place's offset from its monitor's top-left (the primary when that monitor is
    /// gone), never bigger than that monitor's work area. A window whose title bar is still on some monitor stays exactly
    /// there (the user put it there); otherwise it is moved onto its monitor's work area. No saved place: centred on the
    /// monitor's work area at <see cref="DefaultShare"/> of it, in the theme's shape.
    /// </summary>
    public static PixelRect ResolveWindow(string? monitorId, PixelRect? relative, IReadOnlyList<MonitorInfo> monitors, (int W, int H) themeSize)
    {
        var m = MonitorMath.Find(monitorId, monitors);
        if (m is null)
            return relative is { Width: > 0, Height: > 0 } only ? only : new PixelRect(0, 0, 960, 640);
        var area = m.WorkArea.Width > 0 && m.WorkArea.Height > 0 ? m.WorkArea : m.Bounds;

        if (relative is not { Width: > 0, Height: > 0 } r)
        {
            var (dw, dh) = DefaultWindowSize(themeSize, area);
            return new PixelRect(area.X + (area.Width - dw) / 2, area.Y + (area.Height - dh) / 2, dw, dh);
        }

        // a window's outer rectangle includes its invisible resize borders, so a snapped or full-height one is a little bigger than the work area
        int w = Math.Clamp(r.Width, Math.Min(MinWindowWidth, area.Width), Math.Max(MinWindowWidth, area.Width + 2 * BorderSlack));
        int h = Math.Clamp(r.Height, Math.Min(MinWindowHeight, area.Height), Math.Max(MinWindowHeight, area.Height + 2 * BorderSlack));
        var rect = new PixelRect(Clamp(m.Bounds.X + (long)r.X), Clamp(m.Bounds.Y + (long)r.Y), w, h);
        if (Reachable(rect, monitors)) return rect;

        // moved back onto its monitor: at least MinReachable pixels across, and the title bar inside the work area
        long x = Math.Clamp((long)rect.X, (long)area.X + MonitorMath.MinReachable - w, (long)area.Right - MonitorMath.MinReachable);
        long y = Math.Clamp((long)rect.Y, area.Y, Math.Max(area.Y, (long)area.Bottom - MonitorMath.MinReachable));
        return new PixelRect((int)x, (int)y, w, h);
    }

    /// <summary>True when the window's title bar (its top <see cref="TitleBand"/> pixels) has at least <see cref="MonitorMath.MinReachable"/> pixels on some monitor's work area.</summary>
    public static bool Reachable(PixelRect window, IReadOnlyList<MonitorInfo> monitors)
    {
        var band = new PixelRect(window.X, window.Y, window.Width, Math.Min(TitleBand, Math.Max(1, window.Height)));
        foreach (var m in monitors)
        {
            var a = m.WorkArea.Width > 0 && m.WorkArea.Height > 0 ? m.WorkArea : m.Bounds;
            long iw = Math.Min((long)band.Right, a.Right) - Math.Max(band.X, a.X);
            long ih = Math.Min((long)band.Bottom, a.Bottom) - Math.Max(band.Y, a.Y);
            if (iw >= Math.Min(MonitorMath.MinReachable, band.Width) && ih >= Math.Min(8, band.Height)) return true;
        }
        return false;
    }

    /// <summary>The place to save for a window now at <paramref name="absolute"/>: the monitor holding its centre (the nearest one) and the offset from its top-left.</summary>
    public static ScreenWindowPlace CaptureWindow(PixelRect absolute, IReadOnlyList<MonitorInfo> monitors)
    {
        var p = MonitorMath.Capture(absolute, monitors);
        return new ScreenWindowPlace(p.MonitorId, new PixelRect(p.X, p.Y, absolute.Width, absolute.Height));
    }

    /// <summary>A first window: <see cref="DefaultShare"/> of the work area in the theme's shape, at least the minimum size.</summary>
    public static (int W, int H) DefaultWindowSize((int W, int H) themeSize, PixelRect workArea)
    {
        double tw = Math.Max(1, themeSize.W), th = Math.Max(1, themeSize.H);
        double s = Math.Min(DefaultShare * workArea.Width / tw, DefaultShare * workArea.Height / th);
        int w = (int)Math.Round(tw * s), h = (int)Math.Round(th * s);
        return (Math.Max(Math.Min(MinWindowWidth, workArea.Width), w), Math.Max(Math.Min(MinWindowHeight, workArea.Height), h));
    }

    private static int Clamp(long v) => (int)Math.Clamp(v, int.MinValue / 2, int.MaxValue / 2);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Sync()
    {
        var plan = _plan!;
        var view = _view!;
        if (_mode != plan.Mode)
        {
            view.SetMode(plan.Mode);
            _mode = plan.Mode;
            _bounds = null;   // a new mode needs its own bounds (a border, or the whole monitor)
        }
        // a window the user left where it is (it is the plan's place, and still reachable) stays exactly there, even if it is
        // bigger than its monitor's work area; anything else goes where the rules say
        var bounds = plan.Mode == ScreenMode.Window && _bounds is { } current && Reachable(current, _monitors) && SamePlace(current, plan)
            ? current
            : TargetBounds(plan, _monitors, _themeSize);
        if (_bounds != bounds) { view.SetBounds(bounds); _bounds = bounds; }
        bool render = !plan.Suspended;
        if (_rendering != render) { view.SetRendering(render); _rendering = render; }
    }

    private bool SamePlace(PixelRect current, ScreenPlan plan)
    {
        var place = CaptureWindow(current, _monitors);
        return Same(place.MonitorId, plan.MonitorId) && place.Bounds == plan.WindowBounds;
    }

    private void Close()
    {
        var view = _view;
        _view = null;
        _plan = null;
        _pending = null;
        _mode = null; _rendering = null; _bounds = null;
        view?.Dispose();
    }

    /// <summary>Closes the window (the session ends or the tray app quits).</summary>
    public void Dispose() => Close();
}
