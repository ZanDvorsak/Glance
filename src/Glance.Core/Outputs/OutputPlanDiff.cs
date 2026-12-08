namespace Glance.Core.Outputs;

/// <summary>What happens to an on-screen window between two plans.</summary>
public enum WindowStep
{
    /// <summary>The window stays (it may still need the changes listed next to this step).</summary>
    Keep,
    /// <summary>The output was off and is on now: create the window.</summary>
    Create,
    /// <summary>The output was on and is off now: close the window.</summary>
    Destroy,
}

/// <summary>The desktop widget's changes between two plans. Only <see cref="WindowStep.Create"/> makes a new window.</summary>
public readonly record struct WidgetChange(WindowStep Step, bool Layer, bool ClickThrough, bool Placement, bool Suspended)
{
    public bool Any => Step != WindowStep.Keep || Layer || ClickThrough || Placement || Suspended;
}

/// <summary>The screen display's changes between two plans (applied in CR3; the tray host ignores them until then).</summary>
public readonly record struct ScreenChange(WindowStep Step, bool Reconfigure, bool Suspended)
{
    public bool Any => Step != WindowStep.Keep || Reconfigure || Suspended;
}

/// <summary>
/// Compares two <see cref="OutputPlan"/>s so the tray app starts, stops or changes only what differs. A changed placement,
/// layer or click-through keeps the window (it is moved or restyled); a new theme is not part of the plan at all (the
/// output's pump simply draws it).
/// </summary>
public static class OutputPlanDiff
{
    public static WidgetChange Widget(WidgetPlan? before, WidgetPlan? after) => (before, after) switch
    {
        (null, null) => default,
        (null, not null) => new WidgetChange(WindowStep.Create, false, false, false, false),
        (not null, null) => new WidgetChange(WindowStep.Destroy, false, false, false, false),
        _ => new WidgetChange(WindowStep.Keep, before!.Layer != after!.Layer, before.ClickThrough != after.ClickThrough,
            before.Placement != after.Placement, before.Suspended != after.Suspended),
    };

    public static ScreenChange Screen(ScreenPlan? before, ScreenPlan? after) => (before, after) switch
    {
        (null, null) => default,
        (null, not null) => new ScreenChange(WindowStep.Create, false, false),
        (not null, null) => new ScreenChange(WindowStep.Destroy, false, false),
        _ => new ScreenChange(WindowStep.Keep,
            before!.Mode != after!.Mode || !string.Equals(before.MonitorId, after.MonitorId, StringComparison.OrdinalIgnoreCase) || before.WindowBounds != after.WindowBounds,
            before.Suspended != after.Suspended),
    };
}
