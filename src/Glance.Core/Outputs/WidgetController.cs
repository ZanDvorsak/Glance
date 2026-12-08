namespace Glance.Core.Outputs;

/// <summary>
/// The desktop widget's window as <see cref="WidgetController"/> drives it (the tray app's <c>WidgetForm</c>; a fake in the
/// tests). Every call comes on the UI thread. Coordinates are physical pixels of the virtual screen.
/// </summary>
public interface IWidgetView : IDisposable
{
    /// <summary>Puts the window on this layer (<see cref="WidgetLayer.Desktop"/>: below every other window, and kept there).</summary>
    void SetLayer(WidgetLayer layer);
    /// <summary>Lets mouse clicks pass through the window (and then it cannot be dragged).</summary>
    void SetClickThrough(bool on);
    /// <summary>Moves and sizes the window (physical pixels; the size does not change with the monitor's DPI).</summary>
    void SetBounds(PixelRect bounds);
    /// <summary>False: draw nothing (Windows is asleep); true: draw again, at once.</summary>
    void SetRendering(bool on);
    /// <summary>Shows that the window can be dragged now ("Move widget").</summary>
    void SetMoveHint(bool on);
    /// <summary>Shows the window without taking the focus. Called once, after the first layer, bounds and style.</summary>
    void Show();
    /// <summary>Puts the window back on its layer if something raised it (the 2 s supervise tick).</summary>
    void KeepLayer();
}

/// <summary>
/// The rules for the one desktop widget, apart from WinForms so they are tested: which plan changes create, close, move or
/// restyle the window, where it goes (<see cref="MonitorMath"/>), its size (theme size x scale, in physical pixels), and what
/// a drag by the user means. Not thread-safe: the tray app calls it on its UI thread only.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Only "widget on" creates a window and only "widget off" (or a session end) closes it; placement, layer, click-through,
/// sleep and a new theme size change the existing window.</item>
/// <item>A drag is remembered as <em>pending</em> until a plan carries the same placement (the settings file caught up):
/// a plan built from the settings before the save landed does not move the widget back.</item>
/// <item>"Move widget" lifts the widget above other windows and turns click-through off until the next drag ends.</item>
/// </list>
/// </remarks>
public sealed class WidgetController : IDisposable
{
    private readonly Func<IWidgetView> _create;
    private IWidgetView? _view;
    private WidgetPlan? _plan;                 // the plan applied last (with a pending placement in it)
    private WidgetPlacement? _pending;         // dragged or reset by the user, not seen in a plan yet
    private IReadOnlyList<MonitorInfo> _monitors = Array.Empty<MonitorInfo>();
    private (int W, int H) _themeSize = (1, 1);
    private bool _moving;

    // what the view shows now, so only differences are sent to it
    private WidgetLayer? _layer;
    private bool? _clickThrough, _rendering, _moveHint;
    private PixelRect? _bounds;

    /// <param name="create">Makes the window (hidden); called when the widget is switched on.</param>
    public WidgetController(Func<IWidgetView> create) => _create = create ?? throw new ArgumentNullException(nameof(create));

    /// <summary>True while the widget's window exists.</summary>
    public bool IsShown => _view is not null;

    /// <summary>True between "Move widget" and the end of the next drag.</summary>
    public bool Moving => _moving;

    /// <summary>Where the window is (as last placed by this controller or dragged by the user); null when it is not shown.</summary>
    public PixelRect? Bounds => _bounds;

    /// <summary>A placement the user chose that no plan has carried yet (the save is on its way).</summary>
    public WidgetPlacement? PendingPlacement => _pending;

    /// <summary>The widget's size in physical pixels: the theme's pixel size times the scale, at least 1, at most <see cref="FramePump.MaxSide"/>.</summary>
    public static (int W, int H) WindowSize((int W, int H) themeSize, double scale)
    {
        scale = WidgetPlacement.NormalizeScale(scale);
        static int Side(int v, double s) => (int)Math.Clamp(Math.Round(Math.Max(1, v) * s), 1, FramePump.MaxSide);
        return (Side(themeSize.W, scale), Side(themeSize.H, scale));
    }

    /// <summary>
    /// Brings the window in line with <paramref name="plan"/> (null: the widget is off), the monitors as they are now and the
    /// theme's pixel size. Called at start, on every reload, every supervise tick, on power events and when the monitors change.
    /// </summary>
    public void Apply(WidgetPlan? plan, IReadOnlyList<MonitorInfo> monitors, (int W, int H) themeSize)
    {
        if (plan is not null && _pending is not null)
        {
            if (plan.Placement == _pending) _pending = null;          // the settings file has it now
            else plan = plan with { Placement = _pending };           // not yet: stay where the user put it
        }
        var change = OutputPlanDiff.Widget(_plan, plan);
        _plan = plan;
        _monitors = monitors ?? Array.Empty<MonitorInfo>();
        _themeSize = themeSize;

        if (plan is null) { Close(); return; }
        bool created = false;
        if (change.Step == WindowStep.Create || _view is null)
        {
            _view = _create();
            created = true;
        }
        Sync();
        if (created) _view.Show();
        else _view.KeepLayer();
    }

    /// <summary>
    /// The user finished dragging the window, which is now at <paramref name="actual"/>. The widget is kept inside the work
    /// area of the monitor that holds its centre (moved there if needed), "Move widget" ends, and the placement to save is
    /// returned; null when nothing changed (a click without a move) or nothing is shown.
    /// </summary>
    public WidgetPlacement? Moved(PixelRect actual)
    {
        if (_view is null || _plan is null) return null;
        bool wasMoving = _moving;
        _moving = false;
        var scale = _plan.Placement.Scale;
        // capture, clamp, capture again: the saved placement is the place the widget really ends up in
        var first = MonitorMath.Capture(actual, _monitors, scale);
        var clamped = MonitorMath.Resolve(first, (actual.Width, actual.Height), _monitors);
        var placement = MonitorMath.Capture(clamped, _monitors, scale);
        _bounds = actual;   // where the drag left it; Sync moves it only if the clamp says so
        bool changed = placement != _plan.Placement;
        if (changed)
        {
            _plan = _plan with { Placement = placement };
            _pending = placement;
        }
        if (changed || wasMoving || clamped != actual) Sync();
        return changed ? placement : null;
    }

    /// <summary>"Move widget": above other windows and clickable until the next drag ends. False when the widget is not shown.</summary>
    public bool BeginMove()
    {
        if (_view is null) return false;
        _moving = true;
        Sync();
        return true;
    }

    /// <summary>Ends "Move widget" without a drag (its time ran out, or the user picked it again).</summary>
    public void EndMove()
    {
        if (!_moving) return;
        _moving = false;
        if (_view is not null) Sync();
    }

    /// <summary>
    /// "Reset widget position": centred in the primary monitor's work area, same scale. Returns the placement to save (also
    /// when the widget is off, so it appears there next time).
    /// </summary>
    public WidgetPlacement ResetPosition(double scale)
    {
        if (_plan is not null) scale = _plan.Placement.Scale;
        var size = WindowSize(_themeSize, scale);
        var primary = MonitorMath.Find(null, _monitors);
        WidgetPlacement placement;
        if (primary is null) placement = new WidgetPlacement { Scale = scale };
        else
        {
            var area = primary.WorkArea.Width > 0 && primary.WorkArea.Height > 0 ? primary.WorkArea : primary.Bounds;
            var rect = new PixelRect(area.X + (area.Width - size.W) / 2, area.Y + (area.Height - size.H) / 2, size.W, size.H);
            placement = MonitorMath.Capture(MonitorMath.Resolve(MonitorMath.Capture(rect, _monitors, scale), size, _monitors), _monitors, scale);
        }
        if (_plan is not null)
        {
            _pending = placement;
            _plan = _plan with { Placement = placement };
            if (_view is not null) Sync();
        }
        return placement;
    }

    /// <summary>Saving <paramref name="placement"/> failed: stop holding it, so the next plan (the saved settings) decides again.</summary>
    public void PlacementNotSaved(WidgetPlacement placement)
    {
        if (_pending == placement) _pending = null;
    }

    /// <summary>The window's DPI changed (dragged to another monitor, display settings): keep the size, re-check the place.</summary>
    public void Reclamp(IReadOnlyList<MonitorInfo> monitors)
    {
        _monitors = monitors ?? Array.Empty<MonitorInfo>();
        if (_view is not null) Sync();
    }

    private void Sync()
    {
        var plan = _plan!;
        var view = _view!;
        var layer = _moving ? WidgetLayer.TopMost : plan.Layer;
        bool through = !_moving && plan.ClickThrough;
        if (_layer != layer) { view.SetLayer(layer); _layer = layer; }
        if (_clickThrough != through) { view.SetClickThrough(through); _clickThrough = through; }
        if (_moveHint != _moving) { view.SetMoveHint(_moving); _moveHint = _moving; }
        var bounds = MonitorMath.Resolve(plan.Placement, WindowSize(_themeSize, plan.Placement.Scale), _monitors);
        if (_bounds != bounds) { view.SetBounds(bounds); _bounds = bounds; }
        bool render = !plan.Suspended;
        if (_rendering != render) { view.SetRendering(render); _rendering = render; }
    }

    private void Close()
    {
        var view = _view;
        _view = null;
        _plan = null;
        _pending = null;
        _moving = false;
        _layer = null; _clickThrough = null; _rendering = null; _moveHint = null; _bounds = null;
        view?.Dispose();
    }

    /// <summary>Closes the window (the session ends or the tray app quits).</summary>
    public void Dispose() => Close();
}
