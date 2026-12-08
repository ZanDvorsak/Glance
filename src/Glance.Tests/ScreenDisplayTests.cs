using Glance.Core.Outputs;

namespace Glance.Tests;

/// <summary>Records what <see cref="ScreenController"/> asks of the window.</summary>
internal sealed class FakeScreenView : IScreenView
{
    public readonly List<string> Calls = new();
    public ScreenMode? Mode;
    public PixelRect? Bounds;
    public bool? Rendering;
    public bool Shown, Activated, Disposed;

    public void SetMode(ScreenMode mode) { Mode = mode; Calls.Add("mode " + mode); }
    public void SetBounds(PixelRect bounds) { Bounds = bounds; Calls.Add("bounds " + bounds); }
    public void SetRendering(bool on) { Rendering = on; Calls.Add("render " + on); }
    public void Show(bool activate) { Shown = true; Activated = activate; Calls.Add("show " + activate); }
    public void Dispose() { Disposed = true; Calls.Add("dispose"); }
}

public class ScreenDisplayTests
{
    // primary 1920x1080 at 0,0 (taskbar 40 px); a 2560x1440 monitor on its left (negative coordinates), top-aligned
    private static readonly MonitorInfo Primary = new(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 0, true);
    private static readonly MonitorInfo Left = new(@"\\.\DISPLAY2", new PixelRect(-2560, 0, 2560, 1440), new PixelRect(-2560, 0, 2560, 1400), 0, false);
    private static readonly IReadOnlyList<MonitorInfo> Two = new[] { Primary, Left };
    private static readonly IReadOnlyList<MonitorInfo> OnlyPrimary = new[] { Primary };
    private static readonly (int, int) Theme = (480, 320);

    private static ScreenPlan Full(string? monitor = null, bool suspended = false) => new(ScreenMode.FullScreen, monitor, null, suspended);
    private static ScreenPlan Win(string? monitor, PixelRect? bounds, bool suspended = false) => new(ScreenMode.Window, monitor, bounds, suspended);

    private static (ScreenController C, List<FakeScreenView> Views) Make()
    {
        var views = new List<FakeScreenView>();
        return (new ScreenController(() => { var v = new FakeScreenView(); views.Add(v); return v; }), views);
    }

    // ---- placement ------------------------------------------------------------------------------------------------

    [Fact]
    public void Full_screen_covers_the_chosen_monitor_and_falls_back_to_the_primary()
    {
        Assert.Equal(Left.Bounds, ScreenController.TargetBounds(Full(@"\\.\display2"), Two, Theme));   // case ignored
        Assert.Equal(Primary.Bounds, ScreenController.TargetBounds(Full(null), Two, Theme));
        Assert.Equal(Primary.Bounds, ScreenController.TargetBounds(Full(@"\\.\DISPLAY9"), Two, Theme));   // unplugged
    }

    public static IEnumerable<object[]> Windows() => new[]
    {
        new object[] { new PixelRect(100, 80, 960, 640) },          // inside the primary
        new object[] { new PixelRect(-2000, 300, 1200, 800) },      // on the left monitor (negative X)
        new object[] { new PixelRect(-500, 100, 1000, 700) },       // across both (centre on the primary)
        new object[] { new PixelRect(-700, 100, 1000, 700) },       // across both (centre on the left one)
        new object[] { new PixelRect(-7, 0, 974, 1047) },           // snapped to the left half (invisible borders)
        new object[] { new PixelRect(1500, 200, 1000, 600) },       // partly off the right edge, title bar still reachable
    };

    [Theory]
    [MemberData(nameof(Windows))]
    public void A_window_place_round_trips_through_the_settings_exactly(PixelRect window)
    {
        var place = ScreenController.CaptureWindow(window, Two);
        Assert.Equal(window, ScreenController.ResolveWindow(place.MonitorId, place.Bounds, Two, Theme));
        Assert.Equal(window, ScreenController.TargetBounds(Win(place.MonitorId, place.Bounds), Two, Theme));
    }

    [Fact]
    public void A_window_is_saved_relative_to_the_monitor_holding_its_centre()
    {
        var place = ScreenController.CaptureWindow(new PixelRect(-2000, 300, 1200, 800), Two);
        Assert.Equal(@"\\.\DISPLAY2", place.MonitorId);
        Assert.Equal(new PixelRect(560, 300, 1200, 800), place.Bounds);
    }

    [Fact]
    public void A_window_whose_monitor_is_gone_opens_on_the_primary_and_stays_reachable()
    {
        // saved on the left monitor far to the right of where the primary ends: moved back onto the primary's work area
        var r = ScreenController.ResolveWindow(@"\\.\DISPLAY2", new PixelRect(2300, 1300, 1000, 600), OnlyPrimary, Theme);
        Assert.True(ScreenController.Reachable(r, OnlyPrimary));
        Assert.Equal((1000, 600), (r.Width, r.Height));
        Assert.True(r.Right - MonitorMath.MinReachable >= 0 && r.X <= 1920 - MonitorMath.MinReachable);
        Assert.True(r.Y >= 0 && r.Y <= 1040 - MonitorMath.MinReachable);
        // a place that fits keeps its offset on the primary
        Assert.Equal(new PixelRect(560, 300, 1200, 600), ScreenController.ResolveWindow(@"\\.\DISPLAY2", new PixelRect(560, 300, 1200, 600), OnlyPrimary, Theme));
    }

    [Fact]
    public void A_window_bigger_than_its_monitor_now_is_shrunk_to_the_work_area()
    {
        var r = ScreenController.ResolveWindow(@"\\.\DISPLAY1", new PixelRect(0, 0, 3000, 2000), OnlyPrimary, Theme);
        Assert.Equal((1920 + 2 * ScreenController.BorderSlack, 1040 + 2 * ScreenController.BorderSlack), (r.Width, r.Height));   // borders allowed
    }

    [Fact]
    public void A_title_bar_above_every_monitor_is_not_reachable_and_is_moved_down()
    {
        var r = ScreenController.ResolveWindow(@"\\.\DISPLAY1", new PixelRect(100, -400, 800, 600), OnlyPrimary, Theme);
        Assert.Equal(new PixelRect(100, 0, 800, 600), r);
    }

    [Fact]
    public void A_first_window_is_centred_on_its_monitor_in_the_theme_shape()
    {
        var r = ScreenController.ResolveWindow(@"\\.\DISPLAY2", null, Two, Theme);
        // 60 % of 2560x1400 in 3:2 -> limited by height: 840 high, 1260 wide
        Assert.Equal((1260, 840), (r.Width, r.Height));
        Assert.Equal(-2560 + (2560 - 1260) / 2, r.X);
        Assert.Equal((1400 - 840) / 2, r.Y);
    }

    // ---- F11 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void F11_on_a_window_goes_full_screen_on_the_monitor_holding_its_centre_and_saves_its_place()
    {
        var choice = ScreenController.ToggleTarget(ScreenMode.Window, @"\\.\DISPLAY1", new PixelRect(-700, 100, 1000, 700), Two);
        Assert.Equal(ScreenMode.FullScreen, choice.Mode);
        Assert.Equal(@"\\.\DISPLAY2", choice.MonitorId);                    // most of it is on the left monitor
        Assert.Equal(new PixelRect(1860, 100, 1000, 700), choice.WindowBounds);   // relative to that monitor: F11 again comes back here
        var back = ScreenController.ToggleTarget(ScreenMode.FullScreen, choice.MonitorId, default, Two);
        Assert.Equal(new ScreenChoice(ScreenMode.Window, @"\\.\DISPLAY2", null), back);   // the saved place is kept

        var s = new ScreenOutputSettings { Mode = ScreenMode.Window, MonitorId = @"\\.\DISPLAY1", WindowBounds = new PixelRect(1, 2, 300, 200) };
        choice.ApplyTo(s);
        Assert.Equal((ScreenMode.FullScreen, @"\\.\DISPLAY2", (PixelRect?)new PixelRect(1860, 100, 1000, 700)), (s.Mode, s.MonitorId, s.WindowBounds));
        back.ApplyTo(s);
        Assert.Equal((ScreenMode.Window, (PixelRect?)new PixelRect(1860, 100, 1000, 700)), (s.Mode, s.WindowBounds));
        var r = ScreenController.TargetBounds(Win(s.MonitorId, s.WindowBounds), Two, Theme);
        Assert.Equal(new PixelRect(-700, 100, 1000, 700), r);   // back where it was
    }

    // ---- the controller -------------------------------------------------------------------------------------------

    [Fact]
    public void Switching_on_creates_one_window_with_its_mode_and_bounds_before_showing_it()
    {
        var (c, views) = Make();
        c.Apply(Full(@"\\.\DISPLAY2"), Two, Theme, activate: true);
        var v = Assert.Single(views);
        Assert.Equal(new[] { "mode FullScreen", "bounds " + Left.Bounds, "render True", "show True" }, v.Calls);
        c.Apply(Full(@"\\.\DISPLAY2"), Two, Theme);   // the 2 s tick: nothing to do
        Assert.Equal(4, v.Calls.Count);
        Assert.Single(views);
    }

    [Fact]
    public void Mode_monitor_and_sleep_change_the_window_and_only_off_closes_it()
    {
        var (c, views) = Make();
        c.Apply(Full(null), Two, Theme);
        var v = views[0];
        v.Calls.Clear();

        c.Apply(Full(@"\\.\DISPLAY2"), Two, Theme);                       // another monitor: moved
        Assert.Equal(new[] { "bounds " + Left.Bounds }, v.Calls);
        v.Calls.Clear();
        c.Apply(Win(@"\\.\DISPLAY2", new PixelRect(100, 100, 800, 600)), Two, Theme);   // a window now: same window, restyled
        Assert.Equal(new[] { "mode Window", "bounds " + new PixelRect(-2460, 100, 800, 600) }, v.Calls);
        v.Calls.Clear();
        c.Apply(Win(@"\\.\DISPLAY2", new PixelRect(100, 100, 800, 600), suspended: true), Two, Theme);
        Assert.Equal(new[] { "render False" }, v.Calls);
        Assert.Single(views);
        Assert.False(v.Disposed);

        c.Apply(null, Two, Theme);
        Assert.True(v.Disposed);
        Assert.False(c.IsShown);
        c.Apply(Full(null), Two, Theme);
        Assert.Equal(2, views.Count);   // on again: a new window
        Assert.False(views[1].Activated);
    }

    [Fact]
    public void A_full_screen_display_follows_its_monitor_when_it_is_unplugged_and_comes_back()
    {
        var (c, views) = Make();
        c.Apply(Full(@"\\.\DISPLAY2"), Two, Theme);
        c.Apply(Full(@"\\.\DISPLAY2"), OnlyPrimary, Theme);   // DisplaySettingsChanged: the monitor is gone
        Assert.Equal(Primary.Bounds, views[0].Bounds);
        c.Apply(Full(@"\\.\DISPLAY2"), Two, Theme);           // plugged back in
        Assert.Equal(Left.Bounds, views[0].Bounds);
        Assert.Single(views);
    }

    [Fact]
    public void A_moved_window_is_saved_and_an_older_plan_does_not_pull_it_back()
    {
        var (c, views) = Make();
        var saved = new PixelRect(100, 100, 800, 600);
        c.Apply(Win(@"\\.\DISPLAY1", saved), Two, Theme);
        var v = views[0];
        v.Calls.Clear();

        var moved = new PixelRect(-1500, 200, 900, 650);   // dragged onto the left monitor and resized
        var place = c.Moved(moved);
        Assert.Equal(new ScreenWindowPlace(@"\\.\DISPLAY2", new PixelRect(1060, 200, 900, 650)), place);
        Assert.Empty(v.Calls);                              // the window is already there

        c.Apply(Win(@"\\.\DISPLAY1", saved), Two, Theme);   // the 2 s tick, before the save landed
        Assert.Empty(v.Calls);
        Assert.Equal(place, c.PendingPlace);

        c.Apply(Win(place!.MonitorId, place.Bounds), Two, Theme);   // the save landed
        Assert.Null(c.PendingPlace);
        Assert.Empty(v.Calls);
        Assert.Null(c.Moved(moved));                       // no change: nothing to save
    }

    [Fact]
    public void A_place_that_could_not_be_saved_is_let_go()
    {
        var (c, views) = Make();
        var saved = new PixelRect(100, 100, 800, 600);
        c.Apply(Win(null, saved), Two, Theme);
        var place = c.Moved(new PixelRect(300, 300, 800, 600))!;
        c.PlaceNotSaved(place);
        c.Apply(Win(null, saved), Two, Theme);
        Assert.Equal(new PixelRect(100, 100, 800, 600), views[0].Bounds);   // back to what the settings say
    }

    [Fact]
    public void Moves_in_full_screen_save_nothing_and_F11_drops_a_place_still_pending()
    {
        var (c, _) = Make();
        c.Apply(Full(null), Two, Theme);
        Assert.Null(c.Moved(new PixelRect(5, 5, 100, 100)));

        var (w, _) = Make();
        w.Apply(Win(null, new PixelRect(100, 100, 800, 600)), Two, Theme);
        w.Moved(new PixelRect(200, 100, 800, 600));
        Assert.NotNull(w.PendingPlace);
        var choice = w.Toggle(new PixelRect(200, 100, 800, 600));
        Assert.Equal(new ScreenChoice(ScreenMode.FullScreen, @"\\.\DISPLAY1", new PixelRect(200, 100, 800, 600)), choice);
        Assert.Null(w.PendingPlace);   // the choice carries it
    }

    [Fact]
    public void A_window_left_partly_off_screen_by_the_user_stays_where_it_is()
    {
        var (c, views) = Make();
        c.Apply(Win(null, new PixelRect(100, 100, 800, 600)), Two, Theme);
        var place = c.Moved(new PixelRect(1700, 500, 800, 600))!;   // most of it off the right edge, title bar still on screen
        views[0].Calls.Clear();
        c.Apply(Win(place.MonitorId, place.Bounds), Two, Theme);
        Assert.Empty(views[0].Calls);
    }

    // ---- plans ------------------------------------------------------------------------------------------------------

    private static OutputSettings Settings(ScreenMode mode, string? monitor = null, PixelRect? bounds = null, bool startAtSignIn = true) =>
        new() { Screen = new ScreenOutputSettings { Mode = mode, MonitorId = monitor, WindowBounds = bounds, StartAtSignIn = startAtSignIn } };

    [Fact]
    public void Plan_diffs_for_the_screen_create_close_and_keep_the_window()
    {
        var awake = new RuntimeFacts();
        ScreenPlan? P(OutputSettings s, RuntimeFacts? f = null) => OutputPlan.Decide(s, f ?? awake).Screen;

        Assert.Null(P(Settings(ScreenMode.Off)));
        Assert.Equal(WindowStep.Create, OutputPlanDiff.Screen(null, P(Settings(ScreenMode.FullScreen))).Step);
        Assert.Equal(WindowStep.Destroy, OutputPlanDiff.Screen(P(Settings(ScreenMode.Window)), null).Step);

        var full = OutputPlanDiff.Screen(P(Settings(ScreenMode.FullScreen)), P(Settings(ScreenMode.Window)));
        Assert.Equal((WindowStep.Keep, true), (full.Step, full.Reconfigure));
        var monitor = OutputPlanDiff.Screen(P(Settings(ScreenMode.FullScreen, @"\\.\DISPLAY1")), P(Settings(ScreenMode.FullScreen, @"\\.\DISPLAY2")));
        Assert.True(monitor.Reconfigure);
        // the window's place means nothing in full screen; start-at-sign-in is not part of the plan
        Assert.False(OutputPlanDiff.Screen(P(Settings(ScreenMode.FullScreen, bounds: new PixelRect(1, 1, 300, 200))), P(Settings(ScreenMode.FullScreen))).Any);
        Assert.False(OutputPlanDiff.Screen(P(Settings(ScreenMode.Window, startAtSignIn: false)), P(Settings(ScreenMode.Window))).Any);
        var moved = OutputPlanDiff.Screen(P(Settings(ScreenMode.Window, bounds: new PixelRect(1, 1, 300, 200))), P(Settings(ScreenMode.Window, bounds: new PixelRect(2, 1, 300, 200))));
        Assert.True(moved.Reconfigure);

        var asleep = OutputPlanDiff.Screen(P(Settings(ScreenMode.Window)), P(Settings(ScreenMode.Window), new RuntimeFacts(Asleep: true)));
        Assert.Equal((WindowStep.Keep, false, true), (asleep.Step, asleep.Reconfigure, asleep.Suspended));
        Assert.Null(P(Settings(ScreenMode.Window), new RuntimeFacts(SessionEnding: true)));
        Assert.NotNull(P(Settings(ScreenMode.Window), new RuntimeFacts(Paused: true)));   // pause releases the USB display only
    }

    // ---- start at sign-in ---------------------------------------------------------------------------------------------

    [Fact]
    public void With_start_at_sign_in_on_the_saved_screen_display_opens_when_the_tray_starts()
    {
        var s = Settings(ScreenMode.FullScreen, @"\\.\DISPLAY2", startAtSignIn: true).Screen;
        var gate = new ScreenStartGate(s);
        var plan = Full(@"\\.\DISPLAY2");
        Assert.Same(plan, gate.Filter(plan, s));
        Assert.Equal(ScreenMode.FullScreen, gate.Shown(s));
    }

    [Fact]
    public void With_start_at_sign_in_off_it_stays_closed_until_the_user_picks_it()
    {
        var s = Settings(ScreenMode.FullScreen, @"\\.\DISPLAY2", startAtSignIn: false).Screen;
        var gate = new ScreenStartGate(s);
        var plan = Full(@"\\.\DISPLAY2");
        Assert.Null(gate.Filter(plan, s));
        Assert.Equal(ScreenMode.Off, gate.Shown(s));   // the menu shows it as off
        Assert.Null(gate.Filter(plan, s));             // the 2 s tick: still closed

        gate.Arm();                                     // tray menu: Full screen on ...
        Assert.Same(plan, gate.Filter(plan, s));
        Assert.Equal(ScreenMode.FullScreen, gate.Shown(s));
    }

    [Fact]
    public void With_start_at_sign_in_off_a_changed_mode_or_monitor_opens_it()
    {
        var start = Settings(ScreenMode.FullScreen, @"\\.\DISPLAY2", startAtSignIn: false).Screen;
        var byMode = new ScreenStartGate(start);
        Assert.NotNull(byMode.Filter(Win(null, null), Settings(ScreenMode.Window, @"\\.\DISPLAY2", startAtSignIn: false).Screen));   // the editor picked Window

        var byMonitor = new ScreenStartGate(start);
        Assert.NotNull(byMonitor.Filter(Full(@"\\.\DISPLAY1"), Settings(ScreenMode.FullScreen, @"\\.\DISPLAY1", startAtSignIn: false).Screen));

        var byCase = new ScreenStartGate(start);   // the same monitor written in another case is not a change
        Assert.Null(byCase.Filter(Full(@"\\.\display2"), Settings(ScreenMode.FullScreen, @"\\.\display2", startAtSignIn: false).Screen));
        // switching start-at-sign-in on does not open it now (it is about the next sign-in)
        Assert.Null(byCase.Filter(Full(@"\\.\DISPLAY2"), Settings(ScreenMode.FullScreen, @"\\.\DISPLAY2", startAtSignIn: true).Screen));
    }

    [Fact]
    public void A_screen_display_that_was_off_at_start_opens_as_soon_as_it_is_switched_on()
    {
        var gate = new ScreenStartGate(Settings(ScreenMode.Off, startAtSignIn: false).Screen);
        Assert.True(gate.Armed);
        Assert.NotNull(gate.Filter(Full(null), Settings(ScreenMode.FullScreen, startAtSignIn: false).Screen));
    }

    // ---- covered, labels, monitors ----------------------------------------------------------------------------------

    [Fact]
    public void Occlusion_needs_the_windows_above_to_cover_every_pixel()
    {
        var me = new PixelRect(0, 0, 100, 100);
        Assert.False(Occlusion.IsFullyCovered(me, Array.Empty<PixelRect>()));
        Assert.True(Occlusion.IsFullyCovered(me, new[] { new PixelRect(-10, -10, 200, 200) }));
        Assert.False(Occlusion.IsFullyCovered(me, new[] { new PixelRect(0, 0, 100, 99) }));                       // one row shows
        Assert.True(Occlusion.IsFullyCovered(me, new[] { new PixelRect(0, 0, 50, 100), new PixelRect(50, 0, 50, 100) }));   // two halves
        Assert.True(Occlusion.IsFullyCovered(me, new[] { new PixelRect(0, 0, 60, 60), new PixelRect(40, 0, 60, 60), new PixelRect(0, 40, 100, 60) }));
        Assert.False(Occlusion.IsFullyCovered(me, new[] { new PixelRect(0, 0, 60, 60), new PixelRect(40, 0, 60, 60), new PixelRect(0, 61, 100, 60) }));   // row 60 shows
        Assert.False(Occlusion.IsFullyCovered(me, new[] { new PixelRect(500, 500, 10, 10), new PixelRect(0, 0, 0, 0) }));
    }

    [Fact]
    public void Occlusion_gives_up_on_a_shattered_area_and_says_not_covered()
    {
        var me = new PixelRect(0, 0, 1000, 1000);
        var dots = Enumerable.Range(0, 200).Select(i => new PixelRect(i * 5 % 1000, i * 37 % 1000, 2, 2)).ToList();
        dots.Add(new PixelRect(0, 0, 1000, 1000));
        Assert.False(Occlusion.IsFullyCovered(me, dots));
    }

    [Fact]
    public void Monitor_labels_use_the_friendly_name_or_the_display_number()
    {
        Assert.Equal("DELL U2720Q (1920 x 1080, main)", MonitorLabels.For(Primary, " DELL U2720Q ", 0));
        Assert.Equal("Display 2 (2560 x 1440)", MonitorLabels.For(Left, null, 0));
        Assert.Equal("Display 5 (2560 x 1440)", MonitorLabels.For(Left with { Id = "odd" }, "", 4));
    }

    [Fact]
    public void Reading_this_PCs_monitors_does_not_fail_and_finds_at_most_one_primary_first()
    {
        var monitors = DisplayMonitors.Read();
        Assert.True(monitors.Count(m => m.Monitor.IsPrimary) <= 1);
        if (monitors.Count > 0 && monitors.Any(m => m.Monitor.IsPrimary)) Assert.True(monitors[0].Monitor.IsPrimary);
        Assert.All(monitors, m => Assert.True(m.Monitor.Bounds.Width > 0 && m.Monitor.Bounds.Height > 0));
    }
}
