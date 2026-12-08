using Glance.Core.Control;

namespace Glance.Core.Outputs;

/// <summary>How an output's state reads at a glance (the colour of its small state marker in the editor).</summary>
public enum OutputTone
{
    /// <summary>Turned off.</summary>
    Off,
    /// <summary>On and shown.</summary>
    On,
    /// <summary>Turned on, but not shown yet (no tray app, nothing driving the USB display, still checking).</summary>
    Waiting,
    /// <summary>Turned on, but something is wrong.</summary>
    Problem,
}

/// <summary>One output in the editor's "Show on" bar: whether it is switched on and a short state, written for the user.</summary>
public sealed record OutputBadge(bool IsOn, string State, OutputTone Tone);

/// <summary>What the editor knows about the USB display right now (besides the settings and the tray app's state).</summary>
/// <param name="EditorDriving">The editor itself opened the display ("Show edits live" with no tray app).</param>
/// <param name="EditorError">The USB or drawing error of the editor's own display, or null.</param>
/// <param name="LiveViaTray">The editor hands its unsaved edits to the tray app.</param>
/// <param name="Tray">What the tray app's <c>STATUS</c> reply said about the display, or null when it did not answer.</param>
/// <param name="EditorPage">The page (0-based) the editor's own display shows.</param>
/// <param name="PageCount">Pages of the theme being edited.</param>
public sealed record UsbFacts(bool EditorDriving, string? EditorError, bool LiveViaTray, TrayDisplayStatus? Tray, int EditorPage, int PageCount)
{
    public static UsbFacts None { get; } = new(false, null, false, null, 0, 1);
}

/// <summary>The display part of the tray app's <c>STATUS</c> reply.</summary>
/// <param name="HasDisplay">The tray app has the USB display open.</param>
/// <param name="Page">1-based page it shows, when it has the display.</param>
/// <param name="Pages">Pages of the theme it shows.</param>
/// <param name="Paused">The tray app is paused: it let go of the display on purpose (its menu, or the editor's "Turn the display off").</param>
public sealed record TrayDisplayStatus(bool HasDisplay, int? Page, int? Pages, bool Paused = false)
{
    /// <summary>
    /// Reads the reply <c>OK &lt;tray status&gt; | no display</c> (or <c>| paused</c>) or <c>OK &lt;tray status&gt; | page 2/3, pinned=..., ...</c>.
    /// Null for no reply, an error reply or a reply without the display part (an older tray app).
    /// </summary>
    public static TrayDisplayStatus? Parse(string? reply)
    {
        if (reply is null || !reply.StartsWith("OK", StringComparison.Ordinal)) return null;
        int bar = reply.LastIndexOf(" | ", StringComparison.Ordinal);
        if (bar < 0) return null;
        var part = reply[(bar + 3)..].Trim();
        if (part.StartsWith("no display", StringComparison.Ordinal)) return new TrayDisplayStatus(false, null, null);
        if (part.StartsWith("paused", StringComparison.Ordinal)) return new TrayDisplayStatus(false, null, null, Paused: true);
        if (!part.StartsWith("page ", StringComparison.Ordinal)) return null;
        var numbers = part[5..].Split(',')[0].Split('/');
        if (numbers.Length == 2 && int.TryParse(numbers[0], out var page) && int.TryParse(numbers[1], out var pages) && page >= 1 && pages >= 1)
            return new TrayDisplayStatus(true, page, pages);
        return new TrayDisplayStatus(true, null, null);
    }
}

/// <summary>
/// The words the editor's "Show on" bar and status bar use for the three outputs (USB display, desktop widget, full screen /
/// window) and the tray app. Pure, so it can be tested; the editor only shows the results.
/// <para>The desktop widget and the screen display are drawn by the tray app, so without it they are on but waiting.</para>
/// </summary>
public static class ShowOnStatus
{
    public static OutputBadge Usb(OutputSettings outputs, TrayState tray, UsbFacts facts)
    {
        if (!outputs.LcdEnabled) return new(false, "Off", OutputTone.Off);
        if (facts.EditorDriving)
            return facts.EditorError is null ? new(true, "Your edits", OutputTone.On) : new(true, "Not working", OutputTone.Problem);
        if (facts.LiveViaTray) return new(true, "Your edits", OutputTone.On);
        return tray switch
        {
            TrayState.Answering when facts.Tray is { Paused: true } => new(true, "Paused", OutputTone.Waiting),
            TrayState.Answering when facts.Tray is { HasDisplay: false } => new(true, "Not connected", OutputTone.Waiting),
            TrayState.Answering => new(true, "Saved theme", OutputTone.On),
            TrayState.None => new(true, "Not shown", OutputTone.Waiting),
            TrayState.NotAnswering => new(true, "Tray app busy", OutputTone.Problem),
            TrayState.OtherAccount => new(true, "Not available", OutputTone.Problem),
            _ => new(true, "Checking", OutputTone.Waiting),
        };
    }

    public static OutputBadge Widget(OutputSettings outputs, TrayState tray)
    {
        var w = outputs.Widget;
        if (!w.Enabled) return new(false, "Off", OutputTone.Off);
        return ByTray(tray) ?? new(true, LayerText(w.Layer), OutputTone.On);
    }

    public static OutputBadge Screen(OutputSettings outputs, TrayState tray, IReadOnlyList<NamedMonitor> monitors)
    {
        var s = outputs.Screen;
        if (s.Mode == ScreenMode.Off) return new(false, "Off", OutputTone.Off);
        if (ByTray(tray) is { } waiting) return waiting;
        if (s.Mode == ScreenMode.Window) return new(true, "In a window", OutputTone.On);
        var shown = MonitorMath.Find(s.MonitorId, monitors.Select(m => m.Monitor).ToList());
        var named = shown is null ? null : monitors.FirstOrDefault(m => m.Monitor == shown);
        return new(true, named is null ? "Full screen" : "On " + ShortMonitorName(named, monitors), OutputTone.On);
    }

    /// <summary>The widget's layer in the words the editor and the tray menu use.</summary>
    public static string LayerText(WidgetLayer layer) => layer switch
    {
        WidgetLayer.Normal => "Normal window",
        WidgetLayer.TopMost => "Always on top",
        _ => "On the desktop",
    };

    /// <summary>The monitor's own name (or "Display n"), without the resolution, for the short state.</summary>
    public static string ShortMonitorName(NamedMonitor monitor, IReadOnlyList<NamedMonitor> all)
    {
        if (!string.IsNullOrWhiteSpace(monitor.FriendlyName)) return monitor.FriendlyName.Trim();
        int index = Math.Max(0, IndexOf(all, monitor));
        return "Display " + MonitorLabels.DisplayNumber(monitor.Monitor.Id, index);
    }

    /// <summary>The status bar's tray app line.</summary>
    public static string TrayLine(TrayState tray) => tray switch
    {
        TrayState.Answering => "Tray app: running",
        TrayState.None => "Tray app: not running",
        TrayState.NotAnswering => "Tray app: not answering",
        TrayState.OtherAccount => "Tray app: another account's",
        _ => "Tray app: checking",
    };

    /// <summary>The status bar's USB display line, for example "USB display: showing page 2 of 3".</summary>
    public static string UsbLine(OutputSettings outputs, TrayState tray, UsbFacts facts)
    {
        const string Head = "USB display: ";
        if (!outputs.LcdEnabled) return Head + "off";
        if (facts.EditorDriving)
            return Head + (facts.EditorError is not null ? "not working" : "showing your edits" + PageText(facts.EditorPage + 1, facts.PageCount));
        if (tray == TrayState.Answering)
        {
            if (facts.Tray is { Paused: true }) return Head + "paused";
            if (facts.Tray is { HasDisplay: false }) return Head + "not connected";
            var page = facts.Tray is { Page: { } p, Pages: { } n } ? PageText(p, n) : "";
            return Head + (facts.LiveViaTray ? "showing your edits" : "showing the saved theme") + page;
        }
        return Head + (tray == TrayState.None ? "not shown" : "waiting for the tray app");
    }

    /// <summary>
    /// Turning an output on with no tray app running starts it first: the tray app draws the desktop widget and the screen display
    /// and keeps them (and the USB display) going after the editor closes. Not for a tray app that runs but does not answer or
    /// belongs to another account (there is one already), nor when the state is not known yet.
    /// </summary>
    public static bool ShouldStartTray(bool turnsSomethingOn, TrayState tray) => turnsSomethingOn && tray == TrayState.None;

    private static string PageText(int page, int pages) => pages > 1 ? $", page {page} of {pages}" : "";

    private static OutputBadge? ByTray(TrayState tray) => tray switch
    {
        TrayState.Answering => null,
        TrayState.None => new(true, "Tray app not running", OutputTone.Waiting),
        TrayState.NotAnswering => new(true, "Tray app busy", OutputTone.Problem),
        TrayState.OtherAccount => new(true, "Not available", OutputTone.Problem),
        _ => new(true, "Checking", OutputTone.Waiting),
    };

    private static int IndexOf(IReadOnlyList<NamedMonitor> all, NamedMonitor m)
    {
        for (int i = 0; i < all.Count; i++) if (all[i] == m) return i;
        return -1;
    }
}
