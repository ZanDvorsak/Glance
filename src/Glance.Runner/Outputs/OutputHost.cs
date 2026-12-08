using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using Microsoft.Win32;

namespace Glance.Runner.Outputs;

/// <summary>
/// The tray app's on-screen outputs: 0 or 1 desktop widget now, the screen display in CR3. Lives on the tray's UI thread.
/// <see cref="Apply"/> takes an <see cref="OutputPlan"/> (the tray computes it from the settings and the power state) and
/// changes only what differs (<see cref="WidgetController"/>, Core). Each widget has its own <see cref="FramePump"/> (own
/// renderer) drawing the tray's current theme (the editor's live theme, else the saved one) with the tray's sensors.
/// Nothing here blocks: pumps stop with <see cref="FramePump.RequestStop"/>, settings are saved by the caller's worker.
/// </summary>
internal sealed class OutputHost : IDisposable
{
    /// <summary>How long after a drag the place is saved (more drags meanwhile restart the wait).</summary>
    private const int SaveDelayMs = 500;
    /// <summary>"Move widget" ends by itself if no drag comes.</summary>
    private const int MoveTimeoutMs = 60_000;

    private readonly Control _ui;
    private readonly Func<Theme> _theme;
    private readonly ISensorSource _sensors;
    private readonly Action<WidgetPlacement> _savePlacement;
    private readonly Action<string> _log;
    private readonly WidgetController _widget;
    private readonly System.Windows.Forms.Timer _saveDelay = new() { Interval = SaveDelayMs };
    private readonly System.Windows.Forms.Timer _moveTimeout = new() { Interval = MoveTimeoutMs };
    private readonly List<FramePump> _pumps = new();   // every widget's pump not known to have ended (review L4)
    private WidgetPlacement? _toSave;
    private OutputPlan? _last;
    private ScreenPlan? _screen;      // CR3: the screen display is hosted here too (its own window and pump); only noted for now
    private bool _screenNoted, _disposed;

    /// <param name="ui">The tray's UI control (events from other threads are posted to it).</param>
    /// <param name="theme">The theme to show, read by each pump on its own thread.</param>
    /// <param name="savePlacement">Saves the widget's place; called on the UI thread, must hand the file work to a worker.</param>
    public OutputHost(Control ui, Func<Theme> theme, ISensorSource sensors, Action<WidgetPlacement> savePlacement, Action<string> log)
    {
        _ui = ui;
        _theme = theme;
        _sensors = sensors;
        _savePlacement = savePlacement;
        _log = log;
        _widget = new WidgetController(CreateWidget);
        _saveDelay.Tick += (_, _) => { _saveDelay.Stop(); FlushSave(); };
        _moveTimeout.Tick += (_, _) => { _moveTimeout.Stop(); _widget.EndMove(); };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>True while the widget's window exists.</summary>
    public bool WidgetShown => _widget.IsShown;

    /// <summary>Brings the outputs in line with <paramref name="plan"/>, the monitors as they are now and the theme's size.</summary>
    public void Apply(OutputPlan plan)
    {
        if (_disposed) return;
        _last = plan;
        var theme = _theme();
        _widget.Apply(plan.Widget, Monitors(), (theme.Width, theme.Height));

        // CR3 seam: the screen display (full screen or a window) gets its own window + pump here, driven by OutputPlanDiff.Screen
        if (OutputPlanDiff.Screen(_screen, plan.Screen).Step == WindowStep.Create && !_screenNoted)
        {
            _log("The screen display is switched on in settings, but this version does not show it yet");
            _screenNoted = true;
        }
        _screen = plan.Screen;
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

    private void OnMoveEnded(PixelRect actual)
    {
        if (_disposed) return;
        _moveTimeout.Stop();
        if (_widget.Moved(actual) is not { } placement) return;
        _toSave = placement;
        _saveDelay.Stop();
        _saveDelay.Start();
    }

    private void FlushSave()
    {
        if (_toSave is not { } p) return;
        _toSave = null;
        _savePlacement(p);
    }

    /// <summary>A monitor was plugged in or out, moved in the layout, or got another resolution or scale.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try { _ui.BeginInvoke(() => { if (!_disposed && _last is { } plan) Apply(plan); }); }
        catch (InvalidOperationException) { /* the tray is closing */ }
    }

    /// <summary>
    /// The widgets' render loops, including closed widgets' loops that may still finish a frame. The tray's exit stops them with
    /// a bounded wait on its worker (<see cref="FramePump.StopAll"/>) before it disposes the sensors they read (review L4).
    /// </summary>
    public IReadOnlyList<FramePump> Pumps => _pumps.ToArray();

    /// <summary>
    /// The monitors as Windows lays them out now, in physical pixels (the tray app is per-monitor DPI aware). The DPI is not
    /// read (0, review N3): the widget's size is theme pixels x Scale in physical pixels and does not depend on it.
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

    /// <summary>Closes the widget (its pump stops without waiting) and saves a place still waiting for its delay.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _saveDelay.Stop();
        _moveTimeout.Stop();
        FlushSave();
        _widget.Dispose();
        _saveDelay.Dispose();
        _moveTimeout.Dispose();
    }
}
