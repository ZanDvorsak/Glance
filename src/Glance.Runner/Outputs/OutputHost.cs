using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using Microsoft.Win32;

namespace Glance.Runner.Outputs;

/// <summary>
/// The tray app's on-screen outputs: 0 or 1 desktop widget and 0 or 1 screen display. Lives on the tray's UI thread.
/// <see cref="Apply"/> takes an <see cref="OutputPlan"/> (the tray computes it from the settings, the power state and the
/// start-at-sign-in gate) and changes only what differs (<see cref="WidgetController"/>, <see cref="ScreenController"/>,
/// Core). Each window has its own <see cref="FramePump"/> (own renderer) drawing the tray's current theme (the editor's live
/// theme, else the saved one) with the tray's sensors. Nothing here blocks: pumps stop with <see cref="FramePump.RequestStop"/>,
/// settings are saved by the caller's worker.
/// </summary>
internal sealed class OutputHost : IDisposable
{
    /// <summary>How long after a drag (widget) or a move/resize (screen window) the place is saved (more moves meanwhile restart the wait).</summary>
    private const int SaveDelayMs = 500;
    /// <summary>"Move widget" ends by itself if no drag comes.</summary>
    private const int MoveTimeoutMs = 60_000;

    private readonly Control _ui;
    private readonly Func<Theme> _theme;
    private readonly ISensorSource _sensors;
    private readonly Action<WidgetPlacement> _savePlacement;
    private readonly Action<Action<ScreenOutputSettings>, string, Action?> _saveScreen;
    private readonly Action<string> _log;
    private readonly WidgetController _widget;
    private readonly ScreenController _screen;
    private readonly System.Windows.Forms.Timer _saveDelay = new() { Interval = SaveDelayMs };
    private readonly System.Windows.Forms.Timer _screenSaveDelay = new() { Interval = SaveDelayMs };
    private readonly System.Windows.Forms.Timer _moveTimeout = new() { Interval = MoveTimeoutMs };
    private readonly List<FramePump> _pumps = new();   // every output's pump not known to have ended (review L4)
    private WidgetPlacement? _toSave;
    private ScreenWindowPlace? _screenToSave;
    private OutputPlan? _last;
    private bool _applied, _disposed;

    /// <param name="ui">The tray's UI control (events from other threads are posted to it).</param>
    /// <param name="theme">The theme to show, read by each pump on its own thread.</param>
    /// <param name="savePlacement">Saves the widget's place; called on the UI thread, must hand the file work to a worker.</param>
    /// <param name="saveScreen">Saves a change of the screen display's settings (what, for the log; called when it could not be saved); same rules.</param>
    public OutputHost(Control ui, Func<Theme> theme, ISensorSource sensors, Action<WidgetPlacement> savePlacement,
        Action<Action<ScreenOutputSettings>, string, Action?> saveScreen, Action<string> log)
    {
        _ui = ui;
        _theme = theme;
        _sensors = sensors;
        _savePlacement = savePlacement;
        _saveScreen = saveScreen;
        _log = log;
        _widget = new WidgetController(CreateWidget);
        _screen = new ScreenController(CreateScreen);
        _saveDelay.Tick += (_, _) => { _saveDelay.Stop(); FlushSave(); };
        _screenSaveDelay.Tick += (_, _) => { _screenSaveDelay.Stop(); FlushScreenSave(); };
        _moveTimeout.Tick += (_, _) => { _moveTimeout.Stop(); _widget.EndMove(); };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>True while the widget's window exists.</summary>
    public bool WidgetShown => _widget.IsShown;

    private volatile bool _widgetShownMirror;

    /// <summary><see cref="WidgetShown"/> as last set on the UI thread, for the control pipe's thread, which never waits for the UI
    /// thread (review L1: <c>WIDGET_MOVE</c> answers from the window, not from the settings).</summary>
    public bool WidgetShownForOtherThreads => _widgetShownMirror;

    /// <summary>True while the screen display's window exists.</summary>
    public bool ScreenShown => _screen.IsShown;

    /// <summary>The user closed the screen display and the settings have not caught up (the "off" save is on its way or failed).</summary>
    public bool ScreenHeldClosed => _screen.HeldClosed;

    /// <summary>The user picked the screen display in a menu: open it even if the settings did not change (after a failed "off" save).</summary>
    public void ReopenScreen() => _screen.Reopen();

    /// <summary>Brings the outputs in line with <paramref name="plan"/>, the monitors as they are now and the theme's size.</summary>
    public void Apply(OutputPlan plan)
    {
        if (_disposed) return;
        _last = plan;
        var theme = _theme();
        var monitors = Monitors();
        _widget.Apply(plan.Widget, monitors, (theme.Width, theme.Height));
        _widgetShownMirror = _widget.IsShown;   // only Apply creates or closes the window
        // a screen display opened at the tray's start (sign-in) does not take the focus; one the user switches on later does
        _screen.Apply(plan.Screen, monitors, (theme.Width, theme.Height), activate: _applied);
        _applied = true;
    }

    /// <summary>"Move widget": above other windows and clickable until the next drag ends (or a minute passes). False when the widget is off.</summary>
    public bool BeginMove()
    {
        if (!_widget.BeginMove()) return false;
        _moveTimeout.Stop();
        _moveTimeout.Start();
        return true;
    }

    /// <summary>"Reset widget position": centred on the primary monitor, saved at once.</summary>
    public void ResetPosition(double scale)
    {
        _saveDelay.Stop();
        _toSave = null;
        _savePlacement(_widget.ResetPosition(scale));
    }

    /// <summary>The caller's save of <paramref name="placement"/> failed.</summary>
    public void PlacementNotSaved(WidgetPlacement placement) => _widget.PlacementNotSaved(placement);

    private IWidgetView CreateWidget()
    {
        var form = new WidgetForm(_theme, _sensors, _log);
        _pumps.RemoveAll(p => !p.IsAlive);
        _pumps.Add(form.Pump);
        form.MoveEnded += OnMoveEnded;
        form.DpiChangedKeepingSize += () => { if (!_disposed) _widget.Reclamp(Monitors()); };
        return form;
    }

    private IScreenView CreateScreen()
    {
        var form = new ScreenForm(_theme, _sensors, _log);
        _pumps.RemoveAll(p => !p.IsAlive);
        _pumps.Add(form.Pump);
        form.MoveEnded += OnScreenMoved;
        form.ToggleRequested += OnScreenToggle;
        form.CloseRequested += () =>
        {
            if (_disposed) return;
            _screenSaveDelay.Stop();
            FlushScreenSave();        // its last place first, so the next window opens there
            _screen.CloseByUser();    // at once, whether or not "off" can be saved (review L1)
            _saveScreen(s => s.Mode = ScreenMode.Off, "Screen display (off)", null);
        };
        form.Gone += () => { if (!_disposed) _screen.CloseByUser(); };   // closed by Windows (shutdown): drop it, save nothing (review N2)
        form.DpiChangedFullScreen += () => { if (!_disposed) _screen.Reclamp(Monitors()); };
        return form;
    }

    private void OnMoveEnded(PixelRect actual)
    {
        if (_disposed) return;
        _moveTimeout.Stop();
        if (_widget.Moved(actual) is not { } placement) return;
        _toSave = placement;
        _saveDelay.Stop();
        _saveDelay.Start();
    }

    private void OnScreenMoved(PixelRect actual)
    {
        if (_disposed) return;
        if (_screen.Moved(actual) is not { } place) return;
        _screenToSave = place;
        _screenSaveDelay.Stop();
        _screenSaveDelay.Start();
    }

    /// <summary>F11: a window goes full screen on its monitor (its place saved with it), full screen goes back to a window.</summary>
    private void OnScreenToggle(PixelRect windowNow)
    {
        if (_disposed) return;
        _screenSaveDelay.Stop();
        _screenToSave = null;   // the choice carries the latest place
        if (_screen.Toggle(windowNow) is not { } choice) return;
        _saveScreen(choice.ApplyTo, choice.Mode == ScreenMode.FullScreen ? "Screen display (full screen, F11)" : "Screen display (window, F11)", null);
    }

    private void FlushSave()
    {
        if (_toSave is not { } p) return;
        _toSave = null;
        _savePlacement(p);
    }

    private void FlushScreenSave()
    {
        if (_screenToSave is not { } p) return;
        _screenToSave = null;
        _saveScreen(s => { s.MonitorId = p.MonitorId; s.WindowBounds = p.Bounds; }, "the screen display window's place",
            () => _ui.BeginInvoke(() => _screen.PlaceNotSaved(p)));
    }

    /// <summary>A monitor was plugged in or out, moved in the layout, or got another resolution or scale.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try { _ui.BeginInvoke(() => { if (!_disposed && _last is { } plan) Apply(plan); }); }
        catch (InvalidOperationException) { /* the tray is closing */ }
    }

    /// <summary>
    /// The outputs' render loops, including closed windows' loops that may still finish a frame. The tray's exit stops them with
    /// a bounded wait on its worker (<see cref="FramePump.StopAll"/>) before it disposes the sensors they read (review L4).
    /// </summary>
    public IReadOnlyList<FramePump> Pumps => _pumps.ToArray();

    /// <summary>
    /// The monitors as Windows lays them out now, in physical pixels (the tray app is per-monitor DPI aware). The DPI is not
    /// read (0, review N3): sizes are physical pixels and do not depend on it.
    /// </summary>
    private static List<MonitorInfo> Monitors()
    {
        var list = new List<MonitorInfo>();
        foreach (var s in Screen.AllScreens)
        {
            var b = s.Bounds;
            var w = s.WorkingArea;
            list.Add(new MonitorInfo(s.DeviceName, new PixelRect(b.X, b.Y, b.Width, b.Height), new PixelRect(w.X, w.Y, w.Width, w.Height), 0, s.Primary));
        }
        return list;
    }

    /// <summary>Closes the windows (their pumps stop without waiting) and saves places still waiting for their delay.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _saveDelay.Stop();
        _screenSaveDelay.Stop();
        _moveTimeout.Stop();
        FlushSave();
        FlushScreenSave();
        _widgetShownMirror = false;
        _widget.Dispose();
        _screen.Dispose();
        _saveDelay.Dispose();
        _screenSaveDelay.Dispose();
        _moveTimeout.Dispose();
    }
}
