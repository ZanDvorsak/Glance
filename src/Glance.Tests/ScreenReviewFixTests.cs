using Glance.Core.Outputs;
using Glance.Core.Sensors;

namespace Glance.Tests;

/// <summary>Fixes after the CR3 review (<c>review-screen-display.md</c> (in git history)): L1, L2, L3 (cloaked), L4, N5.</summary>
public class ScreenReviewFixTests
{
    private static readonly MonitorInfo Primary = new(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 0, true);
    private static readonly MonitorInfo Left = new(@"\\.\DISPLAY2", new PixelRect(-2560, 0, 2560, 1440), new PixelRect(-2560, 0, 2560, 1400), 0, false);
    private static readonly IReadOnlyList<MonitorInfo> Two = new[] { Primary, Left };
    private static readonly (int, int) ThemeSize = (480, 320);

    private static ScreenPlan Full(string? monitor = null) => new(ScreenMode.FullScreen, monitor, null, false);

    private static (ScreenController C, List<FakeScreenView> Views) Make()
    {
        var views = new List<FakeScreenView>();
        var c = new ScreenController(() => { var v = new FakeScreenView(); views.Add(v); return v; });
        return (c, views);
    }

    // ---- L1: Esc / close closes at once, also when "off" cannot be saved -----------------------------------------------

    [Fact]
    public void L1_closing_by_the_user_closes_the_window_at_once_and_a_stale_plan_does_not_reopen_it()
    {
        var (c, views) = Make();
        c.Apply(Full(Left.Id), Two, ThemeSize);
        c.CloseByUser();   // Esc: the "off" save is only on its way
        Assert.True(views[0].Disposed);
        Assert.False(c.IsShown);

        c.Apply(Full(Left.Id), Two, ThemeSize);   // the 2 s tick, or the save failed: the settings still say full screen
        Assert.False(c.IsShown);
        Assert.Single(views);
        Assert.True(c.HeldClosed);
    }

    [Fact]
    public void L1_the_hold_ends_when_the_plan_says_off_or_something_new_or_the_user_picks_it_again()
    {
        var (c, views) = Make();
        c.Apply(Full(Left.Id), Two, ThemeSize);
        c.CloseByUser();
        c.Apply(null, Two, ThemeSize);             // "off" was saved
        Assert.False(c.HeldClosed);
        c.Apply(Full(Left.Id), Two, ThemeSize);    // switched on again later: opens
        Assert.True(c.IsShown);

        c.CloseByUser();
        c.Apply(Full(Primary.Id), Two, ThemeSize); // the editor picked another monitor: a new choice opens
        Assert.True(c.IsShown);

        c.CloseByUser();
        c.Apply(Full(Primary.Id), Two, ThemeSize); // stale
        Assert.False(c.IsShown);
        c.Reopen();                                // the tray menu: picked the same thing again (its save failed before)
        c.Apply(Full(Primary.Id), Two, ThemeSize);
        Assert.True(c.IsShown);
        Assert.Equal(4, views.Count);
    }

    [Fact]
    public void L1_a_closed_window_mode_display_stays_closed_while_its_place_is_saved_first()
    {
        var (c, _) = Make();
        c.Apply(new ScreenPlan(ScreenMode.Window, Primary.Id, new PixelRect(100, 100, 800, 600), false), Two, ThemeSize);
        var moved = c.Moved(new PixelRect(-2000, 200, 800, 600));   // dragged onto the left monitor, then Esc/close at once
        Assert.NotNull(moved);
        c.CloseByUser();
        // the place save lands before the "off" save: a Window plan on the other monitor must not reopen it
        c.Apply(new ScreenPlan(ScreenMode.Window, moved!.MonitorId, moved.Bounds, false), Two, ThemeSize);
        Assert.False(c.IsShown);
    }

    // ---- L2 and L3: which windows count as covering the display ----------------------------------------------------

    private static WindowFacts Opaque => new(Visible: true, Minimized: false, Cloaked: false, ExStyle: 0, HasRegion: false);

    [Fact]
    public void L2_an_ordinary_window_covers()
    {
        Assert.True(Occlusion.Hides(Opaque));
        Assert.True(Occlusion.Hides(Opaque with { ExStyle = 0x00000100 /* WS_EX_WINDOWEDGE */ }));
    }

    [Theory]
    [InlineData(Occlusion.ExLayered)]
    [InlineData(Occlusion.ExTransparent)]
    [InlineData(Occlusion.ExNoRedirectionBitmap)]   // DirectComposition: may be see-through (review L2)
    public void L2_windows_that_may_be_see_through_do_not_cover(long exStyle) =>
        Assert.False(Occlusion.Hides(Opaque with { ExStyle = exStyle | 0x00000100 }));

    [Fact]
    public void L2_a_window_clipped_by_a_region_does_not_cover() =>
        Assert.False(Occlusion.Hides(Opaque with { HasRegion = true }));

    [Fact]
    public void L3_cloaked_hidden_minimised_or_unknown_windows_do_not_cover()
    {
        Assert.False(Occlusion.Hides(Opaque with { Cloaked = true }));    // another virtual desktop, a suspended app
        Assert.False(Occlusion.Hides(Opaque with { Cloaked = null }));    // DWM did not answer: when unsure, keep drawing
        Assert.False(Occlusion.Hides(Opaque with { Visible = false }));
        Assert.False(Occlusion.Hides(Opaque with { Minimized = true }));
    }

    // ---- N5: nothing drawn while it cannot be seen -----------------------------------------------------------------------

    [Fact]
    public void N5_the_display_draws_only_while_it_can_be_seen()
    {
        Assert.True(ScreenVisibility.Draws(planRendering: true, minimized: false, covered: false, selfCloaked: false, sessionLocked: false));
        Assert.False(ScreenVisibility.Draws(true, false, false, selfCloaked: true, sessionLocked: false));   // on another virtual desktop
        Assert.False(ScreenVisibility.Draws(true, false, false, false, sessionLocked: true));                // the session is locked
        Assert.False(ScreenVisibility.Draws(false, false, false, false, false));                              // asleep
        Assert.False(ScreenVisibility.Draws(true, true, false, false, false));                                // minimised
        Assert.False(ScreenVisibility.Draws(true, false, true, false, false));                                // covered
    }

    // ---- L4: equal sensor values keep the same snapshot -------------------------------------------------------------------

    private static SensorInfo S(string id, float? v) => new(id, "hw", id, "Load", v, "%");

    [Fact]
    public void L4_equal_readings_are_the_same_snapshot_and_any_change_is_not()
    {
        var a = new List<SensorInfo> { S("/a", 1f), S("/b", float.NaN), S("/c", null) };
        Assert.True(SensorHub.SameReadings(a, new List<SensorInfo> { S("/a", 1f), S("/b", float.NaN), S("/c", null) }));
        Assert.False(SensorHub.SameReadings(a, new List<SensorInfo> { S("/a", 2f), S("/b", float.NaN), S("/c", null) }));      // a value
        Assert.False(SensorHub.SameReadings(a, new List<SensorInfo> { S("/a", 1f), S("/b", float.NaN) }));                      // one gone
        Assert.False(SensorHub.SameReadings(a, new List<SensorInfo> { S("/b", float.NaN), S("/a", 1f), S("/c", null) }));      // the order
        Assert.False(SensorHub.SameReadings(a, new List<SensorInfo> { S("/a", 1f), S("/b", float.NaN), S("/c", null) with { Unit = "W" } }));
    }
}
