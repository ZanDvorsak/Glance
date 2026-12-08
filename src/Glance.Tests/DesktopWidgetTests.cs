using Glance.Core.Outputs;
using Glance.Core.Settings;

namespace Glance.Tests;

/// <summary>Records what <see cref="WidgetController"/> asks of the window, in order.</summary>
internal sealed class FakeWidgetView : IWidgetView
{
    public static int Created;
    public readonly List<string> Calls = new();
    public WidgetLayer? Layer;
    public bool ClickThrough, Rendering = true, MoveHint, Shown, Disposed;
    public PixelRect? Bounds;

    public FakeWidgetView() => Interlocked.Increment(ref Created);

    public void SetLayer(WidgetLayer layer) { Layer = layer; Calls.Add("layer " + layer); }
    public void SetClickThrough(bool on) { ClickThrough = on; Calls.Add("through " + on); }
    public void SetBounds(PixelRect bounds) { Bounds = bounds; Calls.Add($"bounds {bounds.X},{bounds.Y} {bounds.Width}x{bounds.Height}"); }
    public void SetRendering(bool on) { Rendering = on; Calls.Add("render " + on); }
    public void SetMoveHint(bool on) { MoveHint = on; Calls.Add("hint " + on); }
    public void Show() { Shown = true; Calls.Add("show"); }
    public void KeepLayer() => Calls.Add("keep");
    public void Dispose() { Disposed = true; Calls.Add("dispose"); }
}

public class OutputPlanDiffTests
{
    private static WidgetPlan Plan(WidgetLayer layer = WidgetLayer.Desktop, bool through = false, int x = 10, int y = 20, bool suspended = false, string? monitor = null) =>
        new(layer, through, new WidgetPlacement { MonitorId = monitor, X = x, Y = y }, suspended);

    [Fact]
    public void Turning_the_widget_on_and_off_creates_and_destroys_and_nothing_else_does()
    {
        Assert.Equal(WindowStep.Create, OutputPlanDiff.Widget(null, Plan()).Step);
        Assert.Equal(WindowStep.Destroy, OutputPlanDiff.Widget(Plan(), null).Step);
        Assert.False(OutputPlanDiff.Widget(null, null).Any);
        foreach (var after in new[] { Plan(x: 99), Plan(WidgetLayer.TopMost), Plan(through: true), Plan(suspended: true), Plan(monitor: @"\\.\DISPLAY2") })
            Assert.Equal(WindowStep.Keep, OutputPlanDiff.Widget(Plan(), after).Step);
    }

    [Fact]
    public void Each_kind_of_change_is_reported_alone()
    {
        Assert.Equal(new WidgetChange(WindowStep.Keep, false, false, true, false), OutputPlanDiff.Widget(Plan(), Plan(x: 11)));
        Assert.Equal(new WidgetChange(WindowStep.Keep, true, false, false, false), OutputPlanDiff.Widget(Plan(), Plan(WidgetLayer.Normal)));
        Assert.Equal(new WidgetChange(WindowStep.Keep, false, true, false, false), OutputPlanDiff.Widget(Plan(), Plan(through: true)));
        Assert.Equal(new WidgetChange(WindowStep.Keep, false, false, false, true), OutputPlanDiff.Widget(Plan(), Plan(suspended: true)));
    }

    [Fact]
    public void A_theme_change_is_not_a_plan_change()
    {
        var settings = new AppSettings { LastTheme = @"C:\a\theme.json" };
        settings.Outputs.Widget.Enabled = true;
        var before = OutputPlan.Decide(settings, new RuntimeFacts());
        settings.LastTheme = @"C:\b\theme.json";
        Assert.False(OutputPlanDiff.Widget(before.Widget, OutputPlan.Decide(settings, new RuntimeFacts()).Widget).Any);
    }

    [Fact]
    public void Sleep_suspends_the_widget_without_closing_it_and_a_session_end_closes_it()
    {
        var s = new AppSettings();
        s.Outputs.Widget.Enabled = true;
        var awake = OutputPlan.Decide(s, new RuntimeFacts()).Widget;
        var asleep = OutputPlan.Decide(s, new RuntimeFacts(Asleep: true)).Widget;
        Assert.Equal(new WidgetChange(WindowStep.Keep, false, false, false, true), OutputPlanDiff.Widget(awake, asleep));
        Assert.Equal(WindowStep.Destroy, OutputPlanDiff.Widget(awake, OutputPlan.Decide(s, new RuntimeFacts(SessionEnding: true)).Widget).Step);
    }

    [Fact]
    public void The_screen_display_diff_is_ready_for_CR3()
    {
        var full = new ScreenPlan(ScreenMode.FullScreen, @"\\.\DISPLAY1", null, false);
        Assert.Equal(WindowStep.Create, OutputPlanDiff.Screen(null, full).Step);
        Assert.Equal(WindowStep.Destroy, OutputPlanDiff.Screen(full, null).Step);
        Assert.False(OutputPlanDiff.Screen(full, full with { MonitorId = @"\\.\display1" }).Any);
        Assert.True(OutputPlanDiff.Screen(full, full with { MonitorId = @"\\.\DISPLAY2" }).Reconfigure);
        Assert.True(OutputPlanDiff.Screen(full, full with { Suspended = true }).Suspended);
    }
}

public class WidgetControllerTests
{
    // primary 1920x1080 at 100 % with a 40 px taskbar; a 150 % 4K monitor to the right; a 100 % monitor to the left (negative x)
    private static readonly MonitorInfo Primary = new(@"\\.\DISPLAY1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 96, true);
    private static readonly MonitorInfo Right4K = new(@"\\.\DISPLAY2", new(1920, 0, 3840, 2160), new(1920, 0, 3840, 2100), 144, false);
    private static readonly MonitorInfo Left = new(@"\\.\DISPLAY3", new(-1280, 0, 1280, 1024), new(-1280, 0, 1280, 1024), 96, false);
    private static readonly MonitorInfo[] All = { Primary, Right4K, Left };
    private static readonly (int, int) Lcd = (480, 320);

    private readonly List<FakeWidgetView> _views = new();
    private readonly WidgetController _c;

    public WidgetControllerTests() => _c = new WidgetController(() => { var v = new FakeWidgetView(); _views.Add(v); return v; });

    private FakeWidgetView View => _views.Single();

    private static WidgetPlan Plan(int x = 100, int y = 100, string? monitor = null, WidgetLayer layer = WidgetLayer.Desktop, bool through = false, double scale = 1, bool suspended = false) =>
        new(layer, through, new WidgetPlacement { MonitorId = monitor, X = x, Y = y, Scale = scale }, suspended);

    [Fact]
    public void Switching_on_creates_one_window_styled_and_placed_before_it_is_shown()
    {
        _c.Apply(Plan(), All, Lcd);
        Assert.Equal(new[] { "layer Desktop", "through False", "hint False", "bounds 100,100 480x320", "render True", "show" }, View.Calls);
        Assert.True(_c.IsShown);
    }

    [Fact]
    public void The_same_plan_again_only_re_asserts_the_layer()
    {
        _c.Apply(Plan(), All, Lcd);
        View.Calls.Clear();
        _c.Apply(Plan(), All, Lcd);
        _c.Apply(Plan(), All, Lcd);
        Assert.Equal(new[] { "keep", "keep" }, View.Calls);
    }

    [Fact]
    public void A_placement_only_change_moves_the_window_and_never_recreates_it()
    {
        _c.Apply(Plan(), All, Lcd);
        View.Calls.Clear();
        _c.Apply(Plan(x: 300, monitor: Right4K.Id), All, Lcd);
        Assert.Single(_views);
        Assert.Equal(new[] { "bounds 2220,100 480x320", "keep" }, View.Calls);
    }

    [Fact]
    public void Layer_and_click_through_changes_restyle_the_same_window()
    {
        _c.Apply(Plan(), All, Lcd);
        View.Calls.Clear();
        _c.Apply(Plan(layer: WidgetLayer.TopMost, through: true), All, Lcd);
        Assert.Single(_views);
        Assert.Equal(new[] { "layer TopMost", "through True", "keep" }, View.Calls);
    }

    [Fact]
    public void Switching_off_closes_the_window_and_on_again_makes_a_new_one()
    {
        _c.Apply(Plan(), All, Lcd);
        _c.Apply(null, All, Lcd);
        Assert.True(_views[0].Disposed);
        Assert.False(_c.IsShown);
        _c.Apply(Plan(), All, Lcd);
        Assert.Equal(2, _views.Count);
        Assert.True(_views[1].Shown);
    }

    [Fact]
    public void Sleep_stops_drawing_and_wake_draws_again_in_the_same_window()
    {
        _c.Apply(Plan(), All, Lcd);
        View.Calls.Clear();
        _c.Apply(Plan(suspended: true), All, Lcd);
        _c.Apply(Plan(), All, Lcd);
        Assert.Equal(new[] { "render False", "keep", "render True", "keep" }, View.Calls);
    }

    [Fact]
    public void The_size_is_the_theme_size_times_the_scale_in_physical_pixels()
    {
        _c.Apply(Plan(scale: 1.5), All, Lcd);
        Assert.Equal(new PixelRect(100, 100, 720, 480), View.Bounds);
        Assert.Equal((1, 1), WidgetController.WindowSize((0, -5), 1));
        Assert.Equal((FramePump.MaxSide, FramePump.MaxSide), WidgetController.WindowSize((100_000, 100_000), 1));
        Assert.Equal((480, 320), WidgetController.WindowSize((480, 320), double.NaN));   // a bad scale reads as 1
    }

    [Fact]
    public void A_bigger_theme_resizes_the_widget_and_keeps_it_inside_the_work_area()
    {
        // near the bottom-right corner of the primary: 480x320 fits at (1400, 700)
        _c.Apply(Plan(x: 1400, y: 700), All, Lcd);
        Assert.Equal(new PixelRect(1400, 700, 480, 320), View.Bounds);
        View.Calls.Clear();
        _c.Apply(Plan(x: 1400, y: 700), All, (800, 480));   // the editor made the theme 800x480
        Assert.Single(_views);
        Assert.Equal(new PixelRect(1920 - 800, 1040 - 480, 800, 480), View.Bounds);
        Assert.Equal(new[] { "bounds 1120,560 800x480", "keep" }, View.Calls);
    }

    [Fact]
    public void A_drag_saves_the_monitor_relative_place_and_an_older_plan_does_not_pull_it_back()
    {
        _c.Apply(Plan(), All, Lcd);
        // dragged onto the 4K monitor
        var saved = _c.Moved(new PixelRect(2500, 300, 480, 320));
        Assert.Equal(new WidgetPlacement { MonitorId = Right4K.Id, X = 580, Y = 300, Scale = 1 }, saved);
        View.Calls.Clear();

        _c.Apply(Plan(), All, Lcd);   // the 2 s tick, from settings not saved yet: stays
        Assert.Equal(new[] { "keep" }, View.Calls);
        Assert.NotNull(_c.PendingPlacement);

        _c.Apply(Plan(580, 300, Right4K.Id), All, Lcd);   // the save landed: nothing to do, nothing pending
        Assert.Null(_c.PendingPlacement);
        Assert.Equal(new[] { "keep", "keep" }, View.Calls);

        _c.Apply(Plan(10, 10, Primary.Id), All, Lcd);   // a later change from elsewhere moves it again
        Assert.Equal(new PixelRect(10, 10, 480, 320), View.Bounds);
    }

    [Fact]
    public void Dragging_to_a_monitor_with_another_DPI_keeps_the_physical_size_and_round_trips()
    {
        _c.Apply(Plan(), All, Lcd);
        View.Calls.Clear();
        var actual = new PixelRect(3000, 1200, 480, 320);   // the user dragged it onto the 150 % monitor
        var saved = _c.Moved(actual)!;
        Assert.Equal(Right4K.Id, saved.MonitorId);
        Assert.Equal(actual, _c.Bounds);
        Assert.DoesNotContain(View.Calls, c => c.StartsWith("bounds"));   // not rescaled, not moved
        Assert.Equal(actual, MonitorMath.Resolve(saved, (480, 320), All));
        // and back to the 100 % monitor on the left
        var back = _c.Moved(new PixelRect(-900, 200, 480, 320))!;
        Assert.Equal(new WidgetPlacement { MonitorId = Left.Id, X = 380, Y = 200, Scale = 1 }, back);
        Assert.Equal(new PixelRect(-900, 200, 480, 320), _c.Bounds);
        Assert.DoesNotContain(View.Calls, c => c.StartsWith("bounds"));
    }

    [Fact]
    public void A_drag_partly_off_the_screen_is_pulled_back_into_the_work_area_and_that_place_is_saved()
    {
        _c.Apply(Plan(), All, Lcd);
        View.Calls.Clear();
        var saved = _c.Moved(new PixelRect(1600, 900, 480, 320))!;   // centre on the primary, hanging over the taskbar and the right edge
        Assert.Equal(new PixelRect(1440, 720, 480, 320), View.Bounds);
        Assert.Equal(new WidgetPlacement { MonitorId = Primary.Id, X = 1440, Y = 720, Scale = 1 }, saved);
        Assert.Equal(new[] { "bounds 1440,720 480x320" }, View.Calls);
    }

    [Fact]
    public void A_click_without_a_move_saves_nothing()
    {
        _c.Apply(Plan(100, 100, Primary.Id), All, Lcd);
        View.Calls.Clear();
        Assert.Null(_c.Moved(new PixelRect(100, 100, 480, 320)));
        Assert.Null(_c.PendingPlacement);
        Assert.Empty(View.Calls);
    }

    [Fact]
    public void Move_widget_lifts_it_and_makes_it_clickable_until_the_drag_ends()
    {
        _c.Apply(Plan(layer: WidgetLayer.Desktop, through: true), All, Lcd);
        View.Calls.Clear();
        Assert.True(_c.BeginMove());
        Assert.Equal(new[] { "layer TopMost", "through False", "hint True" }, View.Calls);
        View.Calls.Clear();
        _c.Apply(Plan(layer: WidgetLayer.Desktop, through: true), All, Lcd);   // a tick meanwhile does not undo it
        Assert.Equal(new[] { "keep" }, View.Calls);
        View.Calls.Clear();
        _c.Moved(new PixelRect(500, 400, 480, 320));
        Assert.False(_c.Moving);
        Assert.Equal(new[] { "layer Desktop", "through True", "hint False" }, View.Calls);
    }

    [Fact]
    public void Move_widget_ends_without_a_drag_and_needs_a_widget()
    {
        Assert.False(_c.BeginMove());
        _c.Apply(Plan(through: true), All, Lcd);
        _c.BeginMove();
        _c.EndMove();
        Assert.False(_c.Moving);
        Assert.True(View.ClickThrough);
        Assert.Equal(WidgetLayer.Desktop, View.Layer);
        Assert.False(View.MoveHint);
    }

    [Fact]
    public void Reset_position_centres_the_widget_on_the_primary_work_area()
    {
        _c.Apply(Plan(300, 200, Left.Id, scale: 0.5), All, Lcd);
        var p = _c.ResetPosition(1);
        Assert.Equal(new WidgetPlacement { MonitorId = Primary.Id, X = (1920 - 240) / 2, Y = (1040 - 160) / 2, Scale = 0.5 }, p);
        Assert.Equal(new PixelRect(840, 440, 240, 160), View.Bounds);
        Assert.Equal(p, _c.PendingPlacement);
        // with the widget off it still gives a place to save, for next time
        var off = new WidgetController(() => new FakeWidgetView());
        Assert.Equal(new WidgetPlacement { Scale = 2 }, off.ResetPosition(2));
    }

    [Fact]
    public void A_failed_save_lets_the_saved_settings_decide_again()
    {
        _c.Apply(Plan(100, 100, Primary.Id), All, Lcd);
        var p = _c.Moved(new PixelRect(600, 300, 480, 320))!;
        _c.PlacementNotSaved(p);
        _c.Apply(Plan(100, 100, Primary.Id), All, Lcd);
        Assert.Equal(new PixelRect(100, 100, 480, 320), View.Bounds);
    }

    [Fact]
    public void An_unplugged_monitor_moves_the_widget_to_the_primary_and_plugging_it_back_returns_it()
    {
        var plan = Plan(580, 300, Right4K.Id);
        _c.Apply(plan, All, Lcd);
        Assert.Equal(new PixelRect(2500, 300, 480, 320), View.Bounds);
        _c.Apply(plan, new[] { Primary, Left }, Lcd);
        Assert.Equal(new PixelRect(580, 300, 480, 320), View.Bounds);   // same offset on the primary, nothing saved
        Assert.Null(_c.PendingPlacement);
        _c.Apply(plan, All, Lcd);
        Assert.Equal(new PixelRect(2500, 300, 480, 320), View.Bounds);
        Assert.Single(_views);
    }

    [Fact]
    public void A_DPI_or_work_area_change_re_clamps_without_resizing()
    {
        _c.Apply(Plan(1400, 700, Primary.Id), All, Lcd);
        var taller = Primary with { WorkArea = new PixelRect(0, 0, 1920, 900) };   // a bigger taskbar, or a new scale
        _c.Reclamp(new[] { taller, Right4K, Left });
        Assert.Equal(new PixelRect(1400, 900 - 320, 480, 320), View.Bounds);
    }

    [Fact]
    public void A_session_end_closes_the_widget()
    {
        var s = new AppSettings();
        s.Outputs.Widget.Enabled = true;
        _c.Apply(OutputPlan.Decide(s, new RuntimeFacts()).Widget, All, Lcd);
        _c.Apply(OutputPlan.Decide(s, new RuntimeFacts(SessionEnding: true)).Widget, All, Lcd);
        Assert.True(View.Disposed);
        _c.Dispose();   // twice is fine
        Assert.Equal(1, View.Calls.Count(c => c == "dispose"));
    }

    [Fact]
    public void Placement_capture_and_resolve_round_trip_on_every_monitor_and_scale()
    {
        foreach (var m in All)
            foreach (var scale in new[] { 0.5, 1.0, 1.75 })
            {
                var size = WidgetController.WindowSize(Lcd, scale);
                var rect = new PixelRect(m.WorkArea.X + 37, m.WorkArea.Y + 21, size.W, size.H);
                var p = MonitorMath.Capture(rect, All, scale);
                Assert.Equal(m.Id, p.MonitorId);
                Assert.Equal(rect, MonitorMath.Resolve(p, size, All));
            }
    }
}

public class SettingsReloadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "glance-reload-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");
    private string ThemePath => Path.Combine(_dir, "Themes", "Mine", "theme.json");

    public SettingsReloadTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static SettingsRead Loaded(AppSettings s) => new(s, SettingsFileState.Loaded, null, null);

    private static AppSettings Settings(Action<AppSettings>? change = null)
    {
        var s = new AppSettings { LastTheme = @"C:\t\theme.json", Brightness = 5 };
        change?.Invoke(s);
        return s;
    }

    [Fact]
    public void An_explicit_reload_is_always_full()
    {
        Assert.Equal(ReloadKind.Full, SettingsReload.Decide(true, Array.Empty<string>(), SettingsPath, Settings(), Loaded(Settings())));
    }

    [Fact]
    public void A_changed_theme_file_is_a_full_reload()
    {
        Assert.Equal(ReloadKind.Full, SettingsReload.Decide(false, new[] { SettingsPath, ThemePath }, SettingsPath, Settings(), Loaded(Settings())));
    }

    [Fact]
    public void Only_the_outputs_changed_in_settings_json_keeps_the_display_running()
    {
        var after = Settings(s => s.Outputs.Widget.Enabled = true);
        Assert.Equal(ReloadKind.OutputsOnly, SettingsReload.Decide(false, new[] { SettingsPath }, SettingsPath, Settings(), Loaded(after)));
    }

    [Fact]
    public void The_tray_s_own_write_that_is_already_in_memory_is_nothing()
    {
        var mine = Settings(s => s.Outputs.Widget.Placement = new WidgetPlacement { MonitorId = @"\\.\DISPLAY2", X = 5, Y = 6 });
        var read = Settings(s => s.Outputs.Widget.Placement = new WidgetPlacement { MonitorId = @"\\.\DISPLAY2", X = 5, Y = 6 });
        Assert.Equal(ReloadKind.Nothing, SettingsReload.Decide(false, new[] { SettingsPath.ToUpperInvariant() }, SettingsPath, mine, Loaded(read)));
    }

    [Theory]
    [InlineData("theme")]
    [InlineData("brightness")]
    [InlineData("pin")]
    public void Anything_else_in_settings_json_is_a_full_reload(string what)
    {
        var after = Settings(s =>
        {
            s.Outputs.Widget.Enabled = true;   // also changed: the rest still decides
            if (what == "theme") s.LastTheme = @"C:\other\theme.json";
            if (what == "brightness") s.Brightness = 2;
            if (what == "pin") s.PinDisplayToPage = true;
        });
        Assert.Equal(ReloadKind.Full, SettingsReload.Decide(false, new[] { SettingsPath }, SettingsPath, Settings(), Loaded(after)));
    }

    [Theory]
    [InlineData(SettingsFileState.Unreadable)]
    [InlineData(SettingsFileState.Corrupt)]
    [InlineData(SettingsFileState.Missing)]
    public void A_file_that_was_not_read_keeps_the_old_full_handling(SettingsFileState state)
    {
        Assert.Equal(ReloadKind.Full, SettingsReload.Decide(false, new[] { SettingsPath }, SettingsPath, Settings(), new SettingsRead(Settings(), state, null, null)));
    }

    [Fact]
    public void A_watcher_reload_with_nothing_left_to_take_does_nothing()
    {
        Assert.Equal(ReloadKind.Nothing, SettingsReload.Decide(false, Array.Empty<string>(), SettingsPath, Settings(), Loaded(Settings(s => s.Brightness = 1))));
    }

    [Fact]
    public void Real_files_the_tray_saving_the_place_is_nothing_and_the_editor_saving_a_theme_is_full()
    {
        // the tray: AppSettings.Update on the file, then the same change in memory
        var tray = Settings();
        tray.Save(SettingsPath);
        var place = new WidgetPlacement { MonitorId = @"\\.\DISPLAY1", X = 40, Y = 50, Scale = 1.25 };
        Assert.True(AppSettings.Update(SettingsPath, s => s.Outputs.Widget.Placement = place));
        tray.Outputs.Widget.Placement = place;
        Assert.Equal(ReloadKind.Nothing, SettingsReload.Decide(false, new[] { SettingsPath }, SettingsPath, tray, AppSettings.Read(SettingsPath, _ => { })));

        // the editor's setup window: outputs only
        Assert.True(AppSettings.Update(SettingsPath, s => s.Outputs.Widget.Layer = WidgetLayer.TopMost));
        Assert.Equal(ReloadKind.OutputsOnly, SettingsReload.Decide(false, new[] { SettingsPath }, SettingsPath, tray, AppSettings.Read(SettingsPath, _ => { })));

        // the editor opening another theme (it keeps the outputs on disk)
        var editor = Settings(s => s.LastTheme = @"C:\new\theme.json");
        Assert.True(editor.SaveKeepingOutputs(SettingsPath));
        Assert.Equal(ReloadKind.Full, SettingsReload.Decide(false, new[] { SettingsPath }, SettingsPath, tray, AppSettings.Read(SettingsPath, _ => { })));
    }
}
