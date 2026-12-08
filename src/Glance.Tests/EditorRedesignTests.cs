using System.Text.Json;
using Glance.Core.Appearance;
using Glance.Core.Control;
using Glance.Core.Editing;
using Glance.Core.Outputs;
using Glance.Core.Settings;

namespace Glance.Tests;

/// <summary>The editor redesign's testable rules: accent colours, the "Show on" words, screen sizes, saved state, recent themes.</summary>
public class EditorRedesignTests
{
    private static NamedMonitor Monitor(string id, int w, int h, bool primary, string? name = null, int x = 0) =>
        new(new MonitorInfo(id, new PixelRect(x, 0, w, h), new PixelRect(x, 0, w, h - 48), 96, primary), name);

    private static readonly IReadOnlyList<NamedMonitor> TwoMonitors = new[]
    {
        Monitor(@"\\.\DISPLAY1", 2560, 1440, true, "DELL U2518D"),
        Monitor(@"\\.\DISPLAY2", 1920, 1080, false, null, 2560),
    };

    // ---- accent ------------------------------------------------------------------------------------------------------

    [Fact]
    public void No_accent_from_Windows_or_a_transparent_one_gives_the_calm_teal()
    {
        Assert.Equal(AccentPalette.Fallback, AccentPalette.From(null).Accent);
        Assert.Equal(AccentPalette.Fallback, AccentPalette.From(Argb.Parse("#00FF0000")).Accent);
        Assert.Equal(Argb.Parse("#FFDA3B01"), AccentPalette.From(Argb.Parse("#FFDA3B01")).Accent);
    }

    [Fact]
    public void Shades_get_lighter_and_darker_in_order()
    {
        var p = AccentPalette.From(Argb.Parse("#FF0078D4"));
        Assert.True(p.Light1.Luminance > p.Accent.Luminance && p.Light2.Luminance > p.Light1.Luminance && p.Light3.Luminance > p.Light2.Luminance);
        Assert.True(p.Dark1.Luminance < p.Accent.Luminance && p.Dark2.Luminance < p.Dark1.Luminance && p.Dark3.Luminance < p.Dark2.Luminance);
        Assert.Equal(p.Light2, p.Fill(dark: true));
        Assert.Equal(p.Dark1, p.Fill(dark: false));
    }

    [Theory]
    [InlineData("#FF0078D4")]   // Windows blue
    [InlineData("#FFDA3B01")]   // orange
    [InlineData("#FFFFB900")]   // yellow: hard on a light panel
    [InlineData("#FF2D1B4E")]   // very dark purple: hard on a dark panel
    [InlineData("#FFFFFFFF")]
    [InlineData("#FF000000")]
    public void Accent_text_is_readable_on_the_panel_in_both_modes(string accent)
    {
        var p = AccentPalette.From(Argb.Parse(accent));
        Assert.True(Argb.Contrast(p.Text(dark: true), AccentPalette.DarkSurface) >= AccentPalette.MinTextContrast, "dark mode");
        Assert.True(Argb.Contrast(p.Text(dark: false), AccentPalette.LightSurface) >= AccentPalette.MinTextContrast, "light mode");
    }

    [Theory]
    [InlineData("#FF0078D4")]
    [InlineData("#FFFFB900")]
    [InlineData("#FF2D1B4E")]
    public void Text_on_the_accent_fill_is_the_more_readable_of_black_and_white(string accent)
    {
        var p = AccentPalette.From(Argb.Parse(accent));
        foreach (var dark in new[] { true, false })
        {
            var fill = p.Fill(dark);
            var on = p.OnFill(dark);
            var other = on == Argb.Rgb(255, 255, 255) ? Argb.Rgb(0, 0, 0) : Argb.Rgb(255, 255, 255);
            Assert.True(Argb.Contrast(fill, on) >= Argb.Contrast(fill, other));
        }
    }

    [Fact]
    public void Contrast_matches_the_WCAG_extremes()
    {
        Assert.Equal(21, Argb.Contrast(Argb.Rgb(0, 0, 0), Argb.Rgb(255, 255, 255)), 2);
        Assert.Equal(1, Argb.Contrast(Argb.Rgb(80, 90, 100), Argb.Rgb(80, 90, 100)), 6);
        Assert.Equal("#FF2B8A82", AccentPalette.Fallback.ToString());
    }

    // ---- "Show on" ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Usb_display_states()
    {
        var on = new OutputSettings();
        Assert.Equal(new OutputBadge(false, "Off", OutputTone.Off), ShowOnStatus.Usb(new OutputSettings { LcdEnabled = false }, TrayState.Answering, UsbFacts.None));
        Assert.Equal(new OutputBadge(true, "Your edits", OutputTone.On), ShowOnStatus.Usb(on, TrayState.None, UsbFacts.None with { EditorDriving = true }));
        Assert.Equal(OutputTone.Problem, ShowOnStatus.Usb(on, TrayState.None, UsbFacts.None with { EditorDriving = true, EditorError = "gone" }).Tone);
        Assert.Equal("Your edits", ShowOnStatus.Usb(on, TrayState.Answering, UsbFacts.None with { LiveViaTray = true }).State);
        Assert.Equal(new OutputBadge(true, "Saved theme", OutputTone.On), ShowOnStatus.Usb(on, TrayState.Answering, UsbFacts.None));
        Assert.Equal(new OutputBadge(true, "Not connected", OutputTone.Waiting),
            ShowOnStatus.Usb(on, TrayState.Answering, UsbFacts.None with { Tray = new TrayDisplayStatus(false, null, null) }));
        Assert.Equal(OutputTone.Waiting, ShowOnStatus.Usb(on, TrayState.None, UsbFacts.None).Tone);
        Assert.Equal(OutputTone.Problem, ShowOnStatus.Usb(on, TrayState.NotAnswering, UsbFacts.None).Tone);
        Assert.Equal(OutputTone.Waiting, ShowOnStatus.Usb(on, TrayState.Unknown, UsbFacts.None).Tone);
    }

    [Fact]
    public void Widget_states_name_the_layer_and_wait_for_the_tray_app()
    {
        var o = new OutputSettings();
        Assert.Equal(new OutputBadge(false, "Off", OutputTone.Off), ShowOnStatus.Widget(o, TrayState.Answering));
        o.Widget.Enabled = true;
        Assert.Equal(new OutputBadge(true, "On the desktop", OutputTone.On), ShowOnStatus.Widget(o, TrayState.Answering));
        o.Widget.Layer = WidgetLayer.TopMost;
        Assert.Equal("Always on top", ShowOnStatus.Widget(o, TrayState.Answering).State);
        Assert.Equal(new OutputBadge(true, "Tray app not running", OutputTone.Waiting), ShowOnStatus.Widget(o, TrayState.None));
        Assert.Equal(OutputTone.Problem, ShowOnStatus.Widget(o, TrayState.OtherAccount).Tone);
    }

    [Fact]
    public void Screen_states_name_the_monitor_without_its_resolution()
    {
        var o = new OutputSettings();
        Assert.False(ShowOnStatus.Screen(o, TrayState.Answering, TwoMonitors).IsOn);
        o.Screen.Mode = ScreenMode.FullScreen;
        o.Screen.MonitorId = @"\\.\DISPLAY1";
        Assert.Equal(new OutputBadge(true, "On DELL U2518D", OutputTone.On), ShowOnStatus.Screen(o, TrayState.Answering, TwoMonitors));
        o.Screen.MonitorId = @"\\.\DISPLAY2";
        Assert.Equal("On Display 2", ShowOnStatus.Screen(o, TrayState.Answering, TwoMonitors).State);
        o.Screen.MonitorId = @"\\.\DISPLAY9";   // gone: shown on the primary
        Assert.Equal("On DELL U2518D", ShowOnStatus.Screen(o, TrayState.Answering, TwoMonitors).State);
        Assert.Equal("Full screen", ShowOnStatus.Screen(o, TrayState.Answering, Array.Empty<NamedMonitor>()).State);
        o.Screen.Mode = ScreenMode.Window;
        Assert.Equal("In a window", ShowOnStatus.Screen(o, TrayState.Answering, TwoMonitors).State);
        Assert.Equal(OutputTone.Waiting, ShowOnStatus.Screen(o, TrayState.None, TwoMonitors).Tone);
    }

    [Theory]
    [InlineData("OK Showing autumn | page 2/3, pinned=no, autoRotate=True, live=False", true, 2, 3)]
    [InlineData("OK Display off | no display", false, null, null)]
    [InlineData("OK a | b | page 1/1, pinned=1", true, 1, 1)]
    public void Tray_status_reply_gives_the_page(string reply, bool hasDisplay, int? page, int? pages) =>
        Assert.Equal(new TrayDisplayStatus(hasDisplay, page, pages), TrayDisplayStatus.Parse(reply));

    [Theory]
    [InlineData(null)]
    [InlineData("ERR unknown command")]
    [InlineData("OK")]
    [InlineData("OK status | something else")]
    public void Tray_status_reply_without_a_display_part_gives_nothing(string? reply) => Assert.Null(TrayDisplayStatus.Parse(reply));

    [Fact]
    public void Status_bar_lines()
    {
        var o = new OutputSettings();
        var facts = UsbFacts.None with { Tray = new TrayDisplayStatus(true, 2, 3) };
        Assert.Equal("USB display: showing the saved theme, page 2 of 3", ShowOnStatus.UsbLine(o, TrayState.Answering, facts));
        Assert.Equal("USB display: showing your edits, page 2 of 3", ShowOnStatus.UsbLine(o, TrayState.Answering, facts with { LiveViaTray = true }));
        Assert.Equal("USB display: showing your edits", ShowOnStatus.UsbLine(o, TrayState.None, UsbFacts.None with { EditorDriving = true }));
        Assert.Equal("USB display: showing your edits, page 1 of 2", ShowOnStatus.UsbLine(o, TrayState.None, UsbFacts.None with { EditorDriving = true, PageCount = 2 }));
        Assert.Equal("USB display: not shown", ShowOnStatus.UsbLine(o, TrayState.None, UsbFacts.None));
        Assert.Equal("USB display: off", ShowOnStatus.UsbLine(new OutputSettings { LcdEnabled = false }, TrayState.Answering, facts));
        Assert.Equal("Tray app: running", ShowOnStatus.TrayLine(TrayState.Answering));
        Assert.Equal("Tray app: not running", ShowOnStatus.TrayLine(TrayState.None));
    }

    [Theory]
    [InlineData(true, TrayState.None, true)]
    [InlineData(false, TrayState.None, false)]          // turning something off needs no tray app
    [InlineData(true, TrayState.Answering, false)]      // already there
    [InlineData(true, TrayState.NotAnswering, false)]   // there, but busy: never a second one
    [InlineData(true, TrayState.OtherAccount, false)]
    [InlineData(true, TrayState.Unknown, false)]        // ask first
    public void Turning_an_output_on_starts_the_tray_app_only_when_none_runs(bool turnsOn, TrayState tray, bool start) =>
        Assert.Equal(start, ShowOnStatus.ShouldStartTray(turnsOn, tray));

    // ---- screen sizes and the stage frame ----------------------------------------------------------------------------

    [Fact]
    public void Screen_sizes_add_each_new_monitor_resolution_once()
    {
        var monitors = TwoMonitors.Append(Monitor(@"\\.\DISPLAY3", 2560, 1440, false, "Another")).ToList();
        var all = ScreenSizes.All(monitors);
        Assert.Equal(ScreenSizes.Fixed.Count + 1, all.Count);   // 1920 x 1080 is in the fixed list; 2560 x 1440 only once
        Assert.Equal("Your monitor DELL U2518D, 2560 × 1440", all[^1].Label);
        Assert.Equal(0, ScreenSizes.IndexOf(all, 480, 320));
        Assert.Equal(all.Count - 1, ScreenSizes.IndexOf(all, 2560, 1440));
        Assert.Equal(-1, ScreenSizes.IndexOf(all, 333, 222));
        Assert.Contains(all, s => s.Width == 1920 && s.Height == 1080);
    }

    [Theory]
    [InlineData(480, 320, StageFrame.LcdModule)]
    [InlineData(320, 480, StageFrame.LcdModule)]
    [InlineData(1024, 600, StageFrame.LcdModule)]
    [InlineData(1280, 720, StageFrame.Monitor)]
    [InlineData(1920, 1080, StageFrame.Monitor)]
    [InlineData(800, 800, StageFrame.Monitor)]
    public void Small_sizes_are_framed_as_an_LCD_module_and_big_ones_as_a_monitor(int w, int h, StageFrame frame) =>
        Assert.Equal(frame, ScreenSizes.FrameFor(w, h));

    // ---- saved state -------------------------------------------------------------------------------------------------

    [Fact]
    public void Unsaved_changes_follow_edits_undo_and_save()
    {
        var undo = new UndoManager("a");
        Assert.False(undo.HasUnsavedChanges);
        undo.Commit("b");
        Assert.True(undo.HasUnsavedChanges);
        undo.Undo();
        Assert.False(undo.HasUnsavedChanges);   // back where the file is
        undo.Redo();
        undo.AfterSave("b2", themeMoved: false);
        Assert.False(undo.HasUnsavedChanges);
        undo.Commit("c");
        undo.AfterSave("c", themeMoved: true);
        Assert.False(undo.HasUnsavedChanges);
        undo.Reset("d");
        Assert.False(undo.HasUnsavedChanges);
    }

    // ---- recent themes and settings compatibility --------------------------------------------------------------------

    [Fact]
    public void Recent_themes_put_the_newest_first_without_duplicates_and_keep_eight()
    {
        var list = new List<string>();
        for (int i = 0; i < 10; i++) list = RecentThemes.Push(list, $@"C:\t\{i}\theme.json");
        Assert.Equal(RecentThemes.Max, list.Count);
        Assert.Equal(@"C:\t\9\theme.json", list[0]);
        list = RecentThemes.Push(list, @"c:\T\5\THEME.json");
        Assert.Equal(RecentThemes.Max, list.Count);
        Assert.Equal(@"c:\T\5\THEME.json", list[0]);
        Assert.Single(list, p => p.Equals(@"C:\t\5\theme.json", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("autumn26", RecentThemes.Label(@"C:\Users\x\AppData\Roaming\Glance\Themes\autumn26\theme.json"));
        Assert.Equal("mine", RecentThemes.Label(@"D:\mine.json"));
    }

    [Fact]
    public void Old_settings_files_read_with_an_empty_recent_list()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("{\"LastTheme\":\"x\",\"RecentThemes\":null}")!;
        Assert.Empty(s.RecentThemes);
        Assert.Empty(JsonSerializer.Deserialize<AppSettings>("{}")!.RecentThemes);
    }

    // ---- tray commands for the widget ---------------------------------------------------------------------------------

    // The editor's Move widget and Reset position buttons are gone (the tray icon's menu keeps both), and so are their commands.
    // An editor from before that change still sends them: the tray must answer with an error, never throw or act.
    [Theory]
    [InlineData("WIDGET_MOVE")]
    [InlineData("widget_reset")]
    public void The_removed_widget_commands_are_unknown(string line)
    {
        Assert.False(ControlCommand.TryParse(line, out var cmd, out var error));
        Assert.Null(cmd);
        Assert.Equal("unknown command", error);

        using var host = new TrayLiveHost(new object(), () => { }, _ => { }, tick: TimeSpan.FromHours(1));
        bool reachedTray = false;
        Assert.Equal("ERR unknown command", host.ExecuteLine(line, 1, _ => { reachedTray = true; return "OK"; }));
        Assert.False(reachedTray);
    }
}

public class NewWidgetColourTests
{
    private static Glance.Core.Themes.Theme ThemeWithBackground(string bg) => new() { BackgroundColor = bg };

    [Theory]
    [InlineData(Glance.Core.Themes.WidgetKind.Text)]
    [InlineData(Glance.Core.Themes.WidgetKind.Sensor)]
    [InlineData(Glance.Core.Themes.WidgetKind.Clock)]
    public void Text_widgets_added_on_a_white_page_are_black(Glance.Core.Themes.WidgetKind kind)
    {
        var t = ThemeWithBackground("#FFFFFFFF");
        var w = Glance.Core.Themes.Widget.CreateFor(t.ActivePage, t, kind);
        Assert.Equal("#FF000000", w.Color);
    }

    [Theory]
    [InlineData(Glance.Core.Themes.WidgetKind.Text)]
    [InlineData(Glance.Core.Themes.WidgetKind.Sensor)]
    [InlineData(Glance.Core.Themes.WidgetKind.Clock)]
    public void Text_widgets_added_on_a_dark_page_stay_white(Glance.Core.Themes.WidgetKind kind)
    {
        var t = ThemeWithBackground("#FF000000");
        Assert.Equal("#FFFFFFFF", Glance.Core.Themes.Widget.CreateFor(t.ActivePage, t, kind).Color);
    }

    [Fact]
    public void The_page_background_wins_over_the_themes()
    {
        var t = ThemeWithBackground("#FF000000");
        t.ActivePage.BackgroundColor = "#FFF5F5F5";
        Assert.Equal("#FF000000", Glance.Core.Themes.Widget.CreateFor(t.ActivePage, t, Glance.Core.Themes.WidgetKind.Text).Color);
    }

    [Fact]
    public void A_gauge_on_a_white_page_gets_black_value_text_and_a_dark_track()
    {
        var t = ThemeWithBackground("#FFFFFFFF");
        var g = Glance.Core.Themes.Widget.CreateFor(t.ActivePage, t, Glance.Core.Themes.WidgetKind.Gauge);
        Assert.Equal("#FF000000", g.TextColor);
        Assert.StartsWith("#33000000", g.BackColor);
        Assert.Equal("#FF40C4FF", g.Color);   // the arc keeps its colour
    }

    [Theory]
    [InlineData("#FFFFFFFF", true)]
    [InlineData("#FFE4E4E4", true)]
    [InlineData("#FF808080", true)]    // mid grey: black text has more contrast (5.3:1 against 3.9:1)
    [InlineData("#FF404040", false)]
    [InlineData("#FF0A0A0A", false)]
    [InlineData("#00FFFFFF", false)]   // see-through: drawn over black
    [InlineData("not a colour", false)]
    public void Light_backgrounds_are_told_apart(string bg, bool light) => Assert.Equal(light, Glance.Core.Themes.Widget.IsLightBackground(bg));
}

public class NoBackgroundTests
{
    [Theory]
    [InlineData("#00000000", true)]
    [InlineData("#00FF8800", true)]
    [InlineData("#01000000", false)]
    [InlineData("#FF000000", false)]
    [InlineData("#000000", false)]   // #RRGGBB is opaque
    [InlineData("rubbish", false)]
    public void A_fully_see_through_colour_is_no_background(string colour, bool none) =>
        Assert.Equal(none, Glance.Core.Themes.Backgrounds.IsNone(colour));

    [Theory]
    [InlineData("#FF123456", true, "#00123456")]   // the colour is kept for when it is switched back on
    [InlineData("#00123456", false, "#FF123456")]
    [InlineData("#80123456", false, "#80123456")]   // already shown: unchanged
    [InlineData("#123456", true, "#00123456")]
    [InlineData("rubbish", false, "#FF000000")]
    [InlineData("rubbish", true, "#00000000")]
    public void Switching_no_background_keeps_the_colour(string colour, bool none, string expected) =>
        Assert.Equal(expected, Glance.Core.Themes.Backgrounds.WithNone(colour, none));

    [Fact]
    public void Theme_NoBackground_follows_the_background_colour_and_tells_the_inspector()
    {
        var t = new Glance.Core.Themes.Theme { BackgroundColor = "#FF202020" };
        var changed = new List<string?>();
        t.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.False(t.NoBackground);
        t.NoBackground = true;
        Assert.Equal("#00202020", t.BackgroundColor);
        Assert.Contains(nameof(t.NoBackground), changed);
        changed.Clear();
        t.BackgroundColor = "#FFFFFFFF";
        Assert.False(t.NoBackground);
        Assert.Contains(nameof(t.NoBackground), changed);
    }

    [Fact]
    public void NoBackground_is_not_written_to_the_theme_file()
    {
        var t = new Glance.Core.Themes.Theme { BackgroundColor = "#00000000" };
        Assert.DoesNotContain("NoBackground", t.ToSnapshot());
    }

    [Fact]
    public void A_theme_with_no_background_renders_see_through_pixels_and_keeps_its_widgets()
    {
        var t = new Glance.Core.Themes.Theme { Width = 100, Height = 60, NoBackground = true };
        t.Widgets.Add(new Glance.Core.Themes.Widget { Kind = Glance.Core.Themes.WidgetKind.Panel, X = 10, Y = 10, Width = 20, Height = 20, Color = "#FFFF0000", CornerRadius = 0 });
        using var bmp = Fake.Render(t, null);
        Assert.Equal(0, bmp.GetPixel(80, 50).Alpha);
        Assert.Equal(255, bmp.GetPixel(20, 20).Alpha);
    }
}

public class PageBackgroundTests
{
    [Fact]
    public void A_pages_own_background_wins_over_the_themes()
    {
        var t = new Glance.Core.Themes.Theme { BackgroundColor = "#00000000" };
        Assert.Equal("#00000000", Glance.Core.Themes.Backgrounds.Of(t, t.ActivePage));
        t.ActivePage.BackgroundColor = "#FF112233";
        Assert.Equal("#FF112233", Glance.Core.Themes.Backgrounds.Of(t, t.ActivePage));
    }

    [Theory]
    [InlineData("#00000000", true)]
    [InlineData("#80000000", true)]
    [InlineData("#FF000000", false)]
    [InlineData("#000000", false)]
    [InlineData("rubbish", false)]
    public void See_through_means_any_alpha_below_full(string colour, bool seeThrough) =>
        Assert.Equal(seeThrough, Glance.Core.Themes.Backgrounds.IsSeeThrough(colour));
}

/// <summary>Review M1 (named colours): themes saved by older editors hold names such as "White" or "Transparent".</summary>
public class NamedBackgroundTests
{
    [Theory]
    [InlineData("White", true)]
    [InlineData("white", true)]
    [InlineData("Black", false)]
    [InlineData("Transparent", false)]   // see-through: drawn over black
    public void A_named_background_is_told_light_or_dark(string bg, bool light) =>
        Assert.Equal(light, Glance.Core.Themes.Widget.IsLightBackground(bg));

    [Fact]
    public void New_text_on_a_page_saved_as_White_is_black()
    {
        var t = new Glance.Core.Themes.Theme { BackgroundColor = "White" };
        Assert.Equal("#FF000000", Glance.Core.Themes.Widget.CreateFor(t.ActivePage, t, Glance.Core.Themes.WidgetKind.Text).Color);
    }

    [Fact]
    public void No_background_on_White_and_back_gives_white()
    {
        var t = new Glance.Core.Themes.Theme { BackgroundColor = "White" };
        t.NoBackground = true;
        Assert.Equal("#00FFFFFF", t.BackgroundColor);
        t.NoBackground = false;
        Assert.Equal("#FFFFFFFF", t.BackgroundColor);
    }

    [Fact]
    public void A_background_saved_as_Transparent_shows_No_background_ticked_and_see_through()
    {
        var t = new Glance.Core.Themes.Theme { BackgroundColor = "Transparent" };
        Assert.True(t.NoBackground);
        Assert.True(Glance.Core.Themes.Backgrounds.IsSeeThrough("Transparent"));
        Assert.False(Glance.Core.Themes.Backgrounds.IsSeeThrough("White"));
    }
}

/// <summary>Review of the redesign, M1: Show on saves keep the order they were made in, also while a tray app is being started.</summary>
public class OutputSaveQueueTests
{
    [Fact]
    public async Task A_change_made_while_the_tray_starts_is_saved_after_the_one_that_started_it()
    {
        var launching = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var saved = new List<string>();
        var tray = TrayState.None;
        var queue = new OutputSaveQueue(
            probe: () => tray,
            launch: () => { launching.Set(); release.Wait(TimeSpan.FromSeconds(10)); tray = TrayState.Answering; return true; },
            waitForTray: () => tray);

        var on = queue.SaveAsync(turnsOn: true, save: () => { lock (saved) saved.Add("on"); return true; });
        Assert.True(launching.Wait(TimeSpan.FromSeconds(10)));
        var off = queue.SaveAsync(turnsOn: false, save: () => { lock (saved) saved.Add("off"); return true; });   // made while the tray starts
        release.Set();
        var results = await Task.WhenAll(on, off).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new[] { "on", "off" }, saved);   // the user's last choice ends up in settings.json
        Assert.Equal(TrayStart.Started, results[0].Tray);
        Assert.Equal(TrayStart.NotNeeded, results[1].Tray);
    }

    [Fact]
    public async Task The_tray_is_asked_again_inside_the_queue_so_a_second_change_does_not_start_another()
    {
        int launches = 0;
        var tray = TrayState.None;
        var queue = new OutputSaveQueue(() => tray, () => { launches++; tray = TrayState.Answering; return true; }, () => tray);
        await queue.SaveAsync(true, () => true).WaitAsync(TimeSpan.FromSeconds(10));
        var second = await queue.SaveAsync(true, () => true).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, launches);
        Assert.Equal(TrayStart.NotNeeded, second.Tray);
    }

    [Theory]
    [InlineData(false, TrayState.None, TrayStart.NotFound)]
    [InlineData(true, TrayState.NotAnswering, TrayStart.NoAnswer)]
    [InlineData(true, TrayState.Answering, TrayStart.Started)]
    public async Task The_tray_start_is_reported(bool launched, TrayState after, TrayStart expected)
    {
        bool saveRan = false;
        var queue = new OutputSaveQueue(() => TrayState.None, () => launched, () => after);
        var r = await queue.SaveAsync(true, () => saveRan = true).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(expected, r.Tray);
        Assert.True(saveRan && r.Saved);   // saved anyway: the choice shows when the tray app runs
    }

    [Fact]
    public async Task Starting_is_announced_only_when_a_tray_is_started()
    {
        int announced = 0;
        var queue = new OutputSaveQueue(() => TrayState.Answering, () => true, () => TrayState.Answering);
        await queue.SaveAsync(true, () => true, starting: () => announced++).WaitAsync(TimeSpan.FromSeconds(10));
        await queue.SaveAsync(false, () => true, starting: () => announced++).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, announced);
    }
}

/// <summary>Review of the redesign, L2: a paused tray app is "Paused", not "Not connected".</summary>
public class PausedTrayStatusTests
{
    private static readonly OutputSettings Outputs = new();

    [Fact]
    public void The_tray_says_paused_and_the_editor_reads_it()
    {
        var s = TrayDisplayStatus.Parse("OK Paused | paused");
        Assert.NotNull(s);
        Assert.True(s!.Paused);
        Assert.False(s.HasDisplay);
        Assert.False(TrayDisplayStatus.Parse("OK x | no display")!.Paused);
    }

    [Fact]
    public void A_paused_tray_shows_Paused_on_the_button_and_in_the_status_bar()
    {
        var facts = UsbFacts.None with { Tray = TrayDisplayStatus.Parse("OK Paused | paused") };
        Assert.Equal("Paused", ShowOnStatus.Usb(Outputs, TrayState.Answering, facts).State);
        Assert.Equal("USB display: paused", ShowOnStatus.UsbLine(Outputs, TrayState.Answering, facts));
    }

    [Fact]
    public void No_display_still_reads_not_connected()
    {
        var facts = UsbFacts.None with { Tray = TrayDisplayStatus.Parse("OK x | no display") };
        Assert.Equal("Not connected", ShowOnStatus.Usb(Outputs, TrayState.Answering, facts).State);
    }
}
