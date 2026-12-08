using System.Text.Json;
using Glance.Core.Display;
using Glance.Core.Outputs;
using Glance.Core.Settings;
using Glance.Core.Setup;

namespace Glance.Tests;

/// <summary>settings.json <c>Outputs</c>: old files, enums as strings, bad values.</summary>
public class OutputSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "glance-outputs-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "settings.json");

    public OutputSettingsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private AppSettings LoadText(string json)
    {
        File.WriteAllText(File_, json);
        var read = AppSettings.Read(File_, _ => { });
        Assert.Equal(SettingsFileState.Loaded, read.State);
        return read.Settings;
    }

    [Fact]
    public void An_old_file_without_outputs_loads_unchanged_with_the_LCD_on_and_nothing_else()
    {
        var s = LoadText("""{"LastTheme":"C:\\t\\theme.json","Brightness":5,"PinDisplayToPage":true,"SetupCheckShown":true}""");
        Assert.Equal(@"C:\t\theme.json", s.LastTheme);
        Assert.Equal(5, s.Brightness);
        Assert.True(s.Outputs.LcdEnabled);
        Assert.False(s.Outputs.Widget.Enabled);
        Assert.Equal(ScreenMode.Off, s.Outputs.Screen.Mode);
        Assert.False(OutputPlan.Decide(s, new RuntimeFacts()) is { Widget: not null } or { Screen: not null });
    }

    [Fact]
    public void Nulls_in_the_file_read_as_defaults_not_as_null_objects()
    {
        var s = LoadText("""{"Outputs":{"Widget":null,"Screen":null}}""");
        Assert.NotNull(s.Outputs.Widget.Placement);
        Assert.Equal(ScreenMode.Off, s.Outputs.Screen.Mode);
        s = LoadText("""{"Outputs":null}""");
        Assert.True(s.Outputs.LcdEnabled);
        s = LoadText("""{"Outputs":{"Widget":{"Placement":null}}}""");
        Assert.Equal(1.0, s.Outputs.Widget.Placement.Scale);
    }

    [Fact]
    public void Enums_are_saved_as_strings_and_the_whole_shape_round_trips()
    {
        var s = new AppSettings();
        s.Outputs.LcdEnabled = false;
        s.Outputs.Widget = new WidgetOutputSettings { Enabled = true, Layer = WidgetLayer.TopMost, ClickThrough = true, Placement = new WidgetPlacement { MonitorId = @"\\.\DISPLAY2", X = -1500, Y = 40, Scale = 0.75 } };
        s.Outputs.Screen = new ScreenOutputSettings { Mode = ScreenMode.Window, MonitorId = @"\\.\DISPLAY1", StartAtSignIn = false, WindowBounds = new PixelRect(10, 20, 640, 400) };
        s.Save(File_);

        var json = File.ReadAllText(File_);
        Assert.Contains("\"Layer\":\"TopMost\"", json);
        Assert.Contains("\"Mode\":\"Window\"", json);

        var back = AppSettings.Read(File_, _ => { }).Settings.Outputs;
        Assert.False(back.LcdEnabled);
        Assert.Equal(WidgetLayer.TopMost, back.Widget.Layer);
        Assert.True(back.Widget.ClickThrough);
        Assert.Equal(s.Outputs.Widget.Placement, back.Widget.Placement);
        Assert.Equal(ScreenMode.Window, back.Screen.Mode);
        Assert.False(back.Screen.StartAtSignIn);
        Assert.Equal(new PixelRect(10, 20, 640, 400), back.Screen.WindowBounds);
    }

    [Theory]
    [InlineData("\"Hologram\"")]   // a name from a newer version
    [InlineData("\"\"")]
    [InlineData("\"7\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("{\"x\":1}")]
    [InlineData("[1,2]")]
    [InlineData("\"Desktop, TopMost\"")]   // a comma list (review N2): not a value of its own
    public void An_unknown_enum_value_falls_back_to_the_default_instead_of_losing_the_file(string value)
    {
        var s = LoadText("{\"Brightness\":3,\"Outputs\":{\"Widget\":{\"Enabled\":true,\"Layer\":" + value + "},\"Screen\":{\"Mode\":" + value + "}}}");
        Assert.Equal(3, s.Brightness);   // the rest of the file survives
        Assert.True(s.Outputs.Widget.Enabled);
        Assert.Equal(WidgetLayer.Desktop, s.Outputs.Widget.Layer);
        Assert.Equal(ScreenMode.Off, s.Outputs.Screen.Mode);
    }

    [Fact]
    public void Enum_names_are_read_in_any_case_and_defined_numbers_are_accepted()
    {
        var s = LoadText("""{"Outputs":{"Widget":{"Layer":"topmost"},"Screen":{"Mode":2}}}""");
        Assert.Equal(WidgetLayer.TopMost, s.Outputs.Widget.Layer);
        Assert.Equal(ScreenMode.Window, s.Outputs.Screen.Mode);
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(-2, 1.0)]
    [InlineData(1000, WidgetPlacement.MaxScale)]
    [InlineData(0.01, WidgetPlacement.MinScale)]
    [InlineData(1.5, 1.5)]
    public void A_bad_scale_reads_as_a_sane_one(double saved, double expected) =>
        Assert.Equal(expected, LoadText("{\"Outputs\":{\"Widget\":{\"Placement\":{\"Scale\":" + saved.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}}}").Outputs.Widget.Placement.Scale);

    [Fact]
    public void Update_changes_only_what_it_is_asked_to_and_keeps_the_rest_of_the_file()
    {
        new AppSettings { LastTheme = "a", Brightness = 2 }.Save(File_);
        Assert.True(AppSettings.Update(File_, s => s.Outputs.LcdEnabled = false, _ => { }));
        var s = AppSettings.Read(File_, _ => { }).Settings;
        Assert.False(s.Outputs.LcdEnabled);
        Assert.Equal("a", s.LastTheme);
        Assert.Equal(2, s.Brightness);
    }

    [Fact]
    public void An_old_copy_saved_by_the_editor_does_not_switch_the_LCD_back_on()
    {
        new AppSettings().Save(File_);
        var editorCopy = AppSettings.Read(File_, _ => { }).Settings;        // the editor keeps this open for hours
        AppSettings.Update(File_, s => s.Outputs.LcdEnabled = false, _ => { });   // meanwhile the tray menu turns the LCD off

        editorCopy.Brightness = 4;
        Assert.True(editorCopy.SaveKeepingOutputs(File_, _ => { }));

        var s = AppSettings.Read(File_, _ => { }).Settings;
        Assert.False(s.Outputs.LcdEnabled);
        Assert.Equal(4, s.Brightness);
        Assert.False(editorCopy.Outputs.LcdEnabled);   // and the editor now knows it
    }

    [Fact]
    public void Update_does_not_replace_a_file_it_could_not_read()
    {
        File.WriteAllText(File_, """{"Brightness":6}""");
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.False(AppSettings.Update(File_, s => s.Outputs.LcdEnabled = false, _ => { }));
        Assert.Equal("""{"Brightness":6}""", File.ReadAllText(File_));
    }
}

public class MonitorMathTests
{
    // primary 1920x1080 with a 40 px taskbar; a second monitor to the LEFT (negative x), a third above
    private static readonly MonitorInfo Primary = new(@"\\.\DISPLAY1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 96, true);
    private static readonly MonitorInfo Left = new(@"\\.\DISPLAY2", new(-2560, -200, 2560, 1440), new(-2560, -200, 2560, 1440), 144, false);
    private static readonly MonitorInfo Above = new(@"\\.\DISPLAY3", new(0, -1080, 1920, 1080), new(0, -1080, 1920, 1080), 96, false);
    private static readonly MonitorInfo[] All = { Primary, Left, Above };

    private static WidgetPlacement At(string? id, int x, int y) => new() { MonitorId = id, X = x, Y = y };

    [Fact]
    public void A_placement_on_a_monitor_left_of_the_primary_resolves_to_negative_coordinates() =>
        Assert.Equal(new PixelRect(-2460, -150, 480, 320), MonitorMath.Resolve(At(Left.Id, 100, 50), (480, 320), All));

    [Fact]
    public void A_placement_on_a_monitor_above_the_primary_works() =>
        Assert.Equal(new PixelRect(10, -1070, 480, 320), MonitorMath.Resolve(At(Above.Id, 10, 10), (480, 320), All));

    [Fact]
    public void The_monitor_id_ignores_case() =>
        Assert.Equal(-2460, MonitorMath.Resolve(At(@"\\.\display2", 100, 50), (480, 320), All).X);

    [Fact]
    public void A_monitor_that_is_gone_falls_back_to_the_primary_keeping_the_offset() =>
        Assert.Equal(new PixelRect(100, 50, 480, 320), MonitorMath.Resolve(At(@"\\.\DISPLAY9", 100, 50), (480, 320), All));

    [Fact]
    public void No_id_means_the_primary_and_without_a_primary_the_first_monitor()
    {
        Assert.Equal(new PixelRect(5, 5, 100, 100), MonitorMath.Resolve(At(null, 5, 5), (100, 100), All));
        var noPrimary = new[] { Left with { IsPrimary = false }, Above };
        Assert.Equal(-2555, MonitorMath.Resolve(At(null, 5, 5), (100, 100), noPrimary).X);
    }

    [Fact]
    public void A_window_that_fits_is_moved_fully_inside_the_work_area_not_under_the_taskbar()
    {
        Assert.Equal(new PixelRect(1440, 720, 480, 320), MonitorMath.Resolve(At(Primary.Id, 5000, 5000), (480, 320), All));
        Assert.Equal(new PixelRect(0, 0, 480, 320), MonitorMath.Resolve(At(Primary.Id, -900, -900), (480, 320), All));
    }

    [Fact]
    public void A_window_bigger_than_the_work_area_keeps_at_least_48_pixels_reachable()
    {
        var r = MonitorMath.Resolve(At(Primary.Id, 99999, 99999), (4000, 3000), All);
        Assert.Equal(1920 - MonitorMath.MinReachable, r.X);
        Assert.Equal(1040 - MonitorMath.MinReachable, r.Y);
        r = MonitorMath.Resolve(At(Primary.Id, -99999, -99999), (4000, 3000), All);
        Assert.Equal(MonitorMath.MinReachable - 4000, r.X);   // its right 48 px are on screen
        Assert.Equal(MonitorMath.MinReachable - 3000, r.Y);
        // in between, it is left where it was
        Assert.Equal(new PixelRect(-100, -50, 4000, 3000), MonitorMath.Resolve(At(Primary.Id, -100, -50), (4000, 3000), All));
    }

    [Fact]
    public void No_monitors_and_empty_sizes_do_not_throw()
    {
        Assert.Equal(new PixelRect(7, 8, 1, 1), MonitorMath.Resolve(At("x", 7, 8), (0, -5), Array.Empty<MonitorInfo>()));
        Assert.Null(MonitorMath.FullScreenRect("x", Array.Empty<MonitorInfo>()));
        var p = MonitorMath.Capture(new PixelRect(7, 8, 10, 10), Array.Empty<MonitorInfo>());
        Assert.Equal((null as string, 7, 8), (p.MonitorId, p.X, p.Y));
    }

    [Fact]
    public void Capture_takes_the_monitor_holding_the_centre_and_the_offset_from_its_top_left()
    {
        // mostly on the left monitor, a little over the edge onto the primary
        var p = MonitorMath.Capture(new PixelRect(-400, 100, 480, 320), All, 1.25);
        Assert.Equal(Left.Id, p.MonitorId);
        Assert.Equal((2160, 300), (p.X, p.Y));
        Assert.Equal(1.25, p.Scale);
    }

    [Fact]
    public void Capture_then_resolve_puts_the_window_back_where_it_was()
    {
        foreach (var rect in new[] { new PixelRect(-2000, 0, 480, 320), new PixelRect(300, -900, 480, 320), new PixelRect(100, 100, 480, 320) })
            Assert.Equal(rect, MonitorMath.Resolve(MonitorMath.Capture(rect, All), (rect.Width, rect.Height), All));
    }

    [Fact]
    public void Capture_with_the_centre_off_every_monitor_takes_the_nearest() =>
        Assert.Equal(Primary.Id, MonitorMath.Capture(new PixelRect(2100, 500, 100, 100), All).MonitorId);

    [Fact]
    public void Full_screen_is_the_whole_monitor_or_the_primary_when_it_is_gone()
    {
        Assert.Equal(Left.Bounds, MonitorMath.FullScreenRect(Left.Id, All));
        Assert.Equal(Primary.Bounds, MonitorMath.FullScreenRect(@"\\.\GONE", All));
    }
}

public class FitPolicyTests
{
    [Fact]
    public void Same_shape_fills_the_target() =>
        Assert.Equal(new FitResult(2, 0, 0), FitPolicy.Compute((480, 320), (960, 640)));

    [Fact]
    public void A_wider_target_gets_bars_left_and_right() =>
        Assert.Equal(new FitResult(2, 480, 0), FitPolicy.Compute((480, 320), (1920, 640)));

    [Fact]
    public void A_taller_target_gets_bars_top_and_bottom() =>
        Assert.Equal(new FitResult(1, 0, 340), FitPolicy.Compute((480, 320), (480, 1000)));

    [Theory]
    [InlineData(0, 0, 100, 100)]
    [InlineData(1, 1, 100, 50)]
    [InlineData(-5, 320, 480, 320)]
    [InlineData(480, 320, 0, 10)]
    [InlineData(480, 320, 1, 1)]
    public void Tiny_and_empty_sizes_never_divide_by_zero(int tw, int th, int w, int h)
    {
        var f = FitPolicy.Compute((tw, th), (w, h));
        Assert.True(float.IsFinite(f.Scale) && float.IsFinite(f.OffsetX) && float.IsFinite(f.OffsetY));
        Assert.True(f.Scale >= 0);
        if (w <= 0 || h <= 0) Assert.Equal(0, f.Scale);
    }
}

public class OutputPlanTests
{
    private static OutputSettings Everything()
    {
        var o = new OutputSettings();
        o.Widget.Enabled = true;
        o.Widget.Layer = WidgetLayer.TopMost;
        o.Screen.Mode = ScreenMode.FullScreen;
        o.Screen.MonitorId = @"\\.\DISPLAY2";
        return o;
    }

    [Fact]
    public void Defaults_run_only_the_USB_display() =>
        Assert.Equal(new OutputPlan(true, null, null), OutputPlan.Decide(new OutputSettings(), new RuntimeFacts()));

    [Fact]
    public void A_session_ending_runs_nothing() =>
        Assert.Equal(OutputPlan.Nothing, OutputPlan.Decide(Everything(), new RuntimeFacts(SessionEnding: true)));

    [Fact]
    public void Asleep_stops_USB_and_suspends_the_on_screen_outputs()
    {
        var plan = OutputPlan.Decide(Everything(), new RuntimeFacts(Asleep: true));
        Assert.False(plan.RunUsb);
        Assert.True(plan.Widget!.Suspended);
        Assert.True(plan.Screen!.Suspended);
    }

    [Fact]
    public void Paused_releases_only_the_USB_display()
    {
        var plan = OutputPlan.Decide(Everything(), new RuntimeFacts(Paused: true));
        Assert.False(plan.RunUsb);
        Assert.False(plan.Widget!.Suspended);
        Assert.False(plan.Screen!.Suspended);
    }

    [Fact]
    public void Plans_compare_by_value()
    {
        Assert.Equal(OutputPlan.Decide(Everything(), new RuntimeFacts()), OutputPlan.Decide(Everything(), new RuntimeFacts()));
        var moved = Everything(); moved.Widget.Placement.X = 10;
        Assert.NotEqual(OutputPlan.Decide(Everything(), new RuntimeFacts()), OutputPlan.Decide(moved, new RuntimeFacts()));
    }

    [Fact]
    public void A_change_of_theme_alone_does_not_change_the_plan()
    {
        var a = new AppSettings { LastTheme = @"C:\a\theme.json", Outputs = Everything() };
        var b = new AppSettings { LastTheme = @"C:\b\theme.json", Outputs = Everything() };
        Assert.Equal(OutputPlan.Decide(a, new RuntimeFacts()), OutputPlan.Decide(b, new RuntimeFacts()));
    }

    [Fact]
    public void A_plan_does_not_change_when_the_settings_are_edited_later()
    {
        var o = Everything();
        var plan = OutputPlan.Decide(o, new RuntimeFacts());
        o.Widget.Placement.X = 999;
        Assert.Equal(0, plan.Widget!.Placement.X);
    }

    [Fact]
    public void Window_bounds_matter_only_in_window_mode()
    {
        var o = Everything(); o.Screen.WindowBounds = new PixelRect(1, 2, 3, 4);
        Assert.Null(OutputPlan.Decide(o, new RuntimeFacts()).Screen!.WindowBounds);
        o.Screen.Mode = ScreenMode.Window;
        Assert.Equal(new PixelRect(1, 2, 3, 4), OutputPlan.Decide(o, new RuntimeFacts()).Screen!.WindowBounds);
    }

    [Fact]
    public void The_facts_come_from_the_display_power_policy()
    {
        var power = new DisplayPowerPolicy();
        Assert.Equal(new RuntimeFacts(Paused: true), RuntimeFacts.From(power, paused: true));
        power.Handle(PowerEvent.Suspend);
        Assert.Equal(new RuntimeFacts(Asleep: true), RuntimeFacts.From(power, paused: false));
        power.Handle(PowerEvent.Quit);
        Assert.True(RuntimeFacts.From(power, paused: false).SessionEnding);
    }

    [Fact]
    public void A_USB_display_problem_offers_I_dont_have_one()
    {
        var r = SetupChecks.DiagnoseDisplay(dllPresent: false, found: false, runnerRunning: false, openError: null, registered: false, driverService: null);
        Assert.Equal(FixKind.NoUsbDisplay, r.AltFix);
        Assert.NotNull(r.AltFixLabel);
        // and with no USB display the row offers the way back
        Assert.Equal(FixKind.UseUsbDisplay, SetupChecks.DiagnoseDisplay(false, false, false, null, false, null, lcdEnabled: false).Fix);
    }

    [Fact]
    public void A_working_USB_display_does_not_offer_I_dont_have_one() =>
        Assert.Equal(FixKind.None, SetupChecks.DiagnoseDisplay(true, true, false, null, true, "libusb0").AltFix);
}
