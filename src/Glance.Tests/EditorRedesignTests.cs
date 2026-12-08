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

    [Theory]
    [InlineData("WIDGET_MOVE", ControlVerb.WidgetMove)]
    [InlineData("widget_reset", ControlVerb.WidgetReset)]
    public void Widget_commands_have_wire_words(string line, ControlVerb verb)
    {
        Assert.True(ControlCommand.TryParse(line, out var cmd, out _));
        Assert.Equal(verb, cmd!.Verb);
        Assert.Equal(line.ToUpperInvariant(), cmd.Encode());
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
