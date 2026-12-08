using Glance.Core.Display;
using Glance.Core.Settings;

namespace Glance.Core.Outputs;

/// <summary>
/// What the tray app knows at run time that decides which outputs may draw. The power notions are
/// <see cref="DisplayPowerPolicy"/>'s (<see cref="From"/>), so there is no second power state machine.
/// </summary>
/// <param name="Paused">The user paused the display (tray menu or the <c>PAUSE</c> command). It releases the USB display only.</param>
/// <param name="Asleep">Windows is asleep (<see cref="DisplayPowerPolicy.Suspended"/>).</param>
/// <param name="SessionEnding">The session ended or the program is quitting (<see cref="DisplayPowerPolicy.Ended"/>).</param>
public sealed record RuntimeFacts(bool Paused = false, bool Asleep = false, bool SessionEnding = false)
{
    public static RuntimeFacts From(DisplayPowerPolicy power, bool paused) => new(paused, power.Suspended, power.Ended);
}

/// <summary>The desktop widget, when it is on.</summary>
/// <param name="Suspended">Keep the window but do not render (Windows is asleep).</param>
public sealed record WidgetPlan(WidgetLayer Layer, bool ClickThrough, WidgetPlacement Placement, bool Suspended);

/// <summary>The screen display, when it is on.</summary>
/// <param name="Suspended">Keep the window but do not render (Windows is asleep).</param>
public sealed record ScreenPlan(ScreenMode Mode, string? MonitorId, PixelRect? WindowBounds, bool Suspended);

/// <summary>
/// Which outputs run. Pure: the tray decides from the settings and <see cref="RuntimeFacts"/>, compares with the last plan
/// (plans compare by value) and only changes what differs. The theme is not an input: a new theme redraws the outputs,
/// it does not open or close any.
/// </summary>
public sealed record OutputPlan(bool RunUsb, WidgetPlan? Widget, ScreenPlan? Screen)
{
    public static OutputPlan Decide(AppSettings settings, RuntimeFacts facts) => Decide(settings.Outputs, facts);

    /// <summary>Nothing runs at all (the session is ending).</summary>
    public static readonly OutputPlan Nothing = new(false, null, null);

    /// <remarks>
    /// <list type="bullet">
    /// <item>Session ending or quitting: nothing runs (the USB display is blanked by its owner's power handling).</item>
    /// <item>Asleep: no USB; on-screen outputs keep their windows but are <c>Suspended</c> (no rendering).</item>
    /// <item>Paused: no USB (pause exists to release the device, for example to AIDA64); on-screen outputs keep drawing.</item>
    /// <item><c>LcdEnabled</c> false: never USB.</item>
    /// </list>
    /// </remarks>
    public static OutputPlan Decide(OutputSettings outputs, RuntimeFacts facts)
    {
        if (facts.SessionEnding) return Nothing;
        bool suspended = facts.Asleep;
        bool runUsb = outputs.LcdEnabled && !facts.Paused && !facts.Asleep;

        var w = outputs.Widget;
        var widget = w.Enabled
            ? new WidgetPlan(w.Layer, w.ClickThrough, w.Placement with { }, suspended)   // a copy: later edits to the settings do not change this plan
            : null;

        var s = outputs.Screen;
        var screen = s.Mode != ScreenMode.Off
            ? new ScreenPlan(s.Mode, s.MonitorId, s.Mode == ScreenMode.Window ? s.WindowBounds : null, suspended)
            : null;

        return new OutputPlan(runUsb, widget, screen);
    }
}
