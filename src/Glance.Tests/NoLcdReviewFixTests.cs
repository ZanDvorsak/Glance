using Glance.Core.Display;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Service;
using Glance.Core.Settings;
using Glance.Core.Themes;

namespace Glance.Tests;

/// <summary>
/// Fixes after the review of no-lcd-foundation (review-no-lcd-foundation.md in git history). Each was run first against a stub
/// that kept the reviewed behaviour, and failed; the fix made it pass.
/// </summary>
public class NoLcdReviewFixTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "glance-nolcd-review-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "settings.json");

    public NoLcdReviewFixTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // ---- M1: an open editor's setup check follows the tray's "Use USB display" -----------------------------------------

    [Fact]
    public void M1_an_open_editor_sees_the_USB_display_switched_off_from_the_tray()
    {
        new AppSettings().Save(File_);
        var editorCopy = AppSettings.Read(File_, _ => { }).Settings;              // read when the editor started
        AppSettings.Update(File_, s => s.Outputs.LcdEnabled = false, _ => { });   // then the tray menu unticks it
        Assert.False(AppSettings.ReadLcdEnabled(File_, fallback: editorCopy.Outputs.LcdEnabled, _ => { }));

        AppSettings.Update(File_, s => s.Outputs.LcdEnabled = true, _ => { });    // and ticks it again
        Assert.True(AppSettings.ReadLcdEnabled(File_, fallback: false, _ => { }));
    }

    [Fact]
    public void M1_without_a_readable_file_the_editors_own_value_is_used()
    {
        Assert.False(AppSettings.ReadLcdEnabled(File_, fallback: false, _ => { }));   // missing
        File.WriteAllText(File_, """{"Outputs":{"LcdEnabled":false}}""");
        using (new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(AppSettings.ReadLcdEnabled(File_, fallback: true, _ => { }));   // locked: not the defaults' answer, the editor's
    }

    // ---- L5: the tray's no-LCD rules --------------------------------------------------------------------------------------

    private static IEnumerable<(DisplayPowerPolicy Power, bool Paused, string What)> EveryTrayState()
    {
        foreach (var paused in new[] { false, true })
        {
            var awake = new DisplayPowerPolicy();
            yield return (awake, paused, "awake");
            var asleep = new DisplayPowerPolicy(); asleep.Handle(PowerEvent.Suspend);
            yield return (asleep, paused, "asleep");
            var woke = new DisplayPowerPolicy(); woke.Handle(PowerEvent.Suspend); woke.Handle(PowerEvent.Resume);
            yield return (woke, paused, "woke");
            var ended = new DisplayPowerPolicy(); ended.Handle(PowerEvent.SessionEnding);
            yield return (ended, paused, "session ended");
            var quit = new DisplayPowerPolicy(); quit.Handle(PowerEvent.Quit);
            yield return (quit, paused, "quit");
        }
    }

    [Fact]
    public void L5_with_the_LCD_off_the_tray_never_drives_whatever_pause_and_power_do()
    {
        foreach (var (power, paused, what) in EveryTrayState())
            Assert.True(TrayUsbRules.Step(power, paused, lcdEnabled: false) != TraySuperviseStep.Drive, $"drives while {what}, paused={paused}");
    }

    [Fact]
    public void L5_with_the_LCD_off_the_tray_says_so_and_never_wants_an_opened_display()
    {
        Assert.Equal(TraySuperviseStep.Release, TrayUsbRules.Step(new DisplayPowerPolicy(), paused: false, lcdEnabled: false));
        Assert.Equal(TrayUsbRules.UsbOffStatus, TrayUsbRules.ReleaseStatus(lcdEnabled: false));
        Assert.Equal(TrayUsbRules.PausedStatus, TrayUsbRules.ReleaseStatus(lcdEnabled: true));
        Assert.False(TrayUsbRules.WantsOpenedDisplay(paused: false, lcdEnabled: false));
        Assert.False(TrayUsbRules.WantsOpenedDisplay(paused: true, lcdEnabled: true));
    }

    [Fact]
    public void L5_with_the_LCD_off_an_owed_blank_never_reaches_USB_directly()
    {
        Assert.Equal(OwedBlankAction.None, TrayUsbRules.PayOwedBlank(owed: true, hasPusher: false, closingStillHeld: false, lcdEnabled: false));
        // a display the tray still holds (switched off a moment ago) is its own to blank
        Assert.Equal(OwedBlankAction.StopPusher, TrayUsbRules.PayOwedBlank(true, hasPusher: true, false, lcdEnabled: false));
        Assert.Equal(OwedBlankAction.StopClosingPusher, TrayUsbRules.PayOwedBlank(true, false, closingStillHeld: true, lcdEnabled: false));
        // unchanged with the LCD on
        Assert.Equal(OwedBlankAction.BlankDirect, TrayUsbRules.PayOwedBlank(true, false, false, lcdEnabled: true));
        Assert.Equal(OwedBlankAction.None, TrayUsbRules.PayOwedBlank(false, false, false, lcdEnabled: true));
    }

    [Fact]
    public void L5_with_the_LCD_back_on_the_tray_drives_again()
    {
        Assert.Equal(TraySuperviseStep.Drive, TrayUsbRules.Step(new DisplayPowerPolicy(), paused: false, lcdEnabled: true));
        Assert.True(TrayUsbRules.WantsOpenedDisplay(paused: false, lcdEnabled: true));
        var asleep = new DisplayPowerPolicy(); asleep.Handle(PowerEvent.Suspend);
        Assert.Equal(TraySuperviseStep.PowerOff, TrayUsbRules.Step(asleep, paused: false, lcdEnabled: true));
    }

    /// <summary>A tray whose "Paused" is the rule, as RunnerContext wires it.</summary>
    private sealed class Owner : ITrayDisplayOwner
    {
        public volatile bool LcdEnabled;
        public int Adopts;
        public object Gate { get; } = new();
        public DisplayPowerPolicy Power { get; } = new();
        public bool Paused => !TrayUsbRules.WantsOpenedDisplay(paused: false, LcdEnabled);
        public bool HasPusher => false;
        public void Adopt(DisplayPusher pusher) => Adopts++;
        public void RememberClosing(DisplayPusher pusher) { }
        public void OpenFailed(string message) { }
        public void Log(string line) { }
        public void Changed() { }
    }

    [Fact]
    public void L5_a_display_that_finishes_opening_after_the_LCD_was_switched_off_is_blanked_and_closed()
    {
        var owner = new Owner { LcdEnabled = true };
        var lcd = new FakeDisplay(480, 320);
        var opener = new TrayDisplayOpener(owner, (b, _) =>
        {
            owner.LcdEnabled = false;   // the user unticks Use USB display while the open is under way
            return new DisplayPusher(() => Theme.CreateDefault(null), new FakeSource(Array.Empty<SensorInfo>()), b, lcd,
                new PusherTiming(FrameIntervalMs: 20, ErrorBackoffMs: 20, NoPagesReportMs: 100));
        });
        Assert.True(opener.Start(4, null));
        Assert.True(SpinWait.SpinUntil(() => lcd.Disposes == 1 && !opener.IsOpening, 10_000));
        Assert.Equal(0, owner.Adopts);
        Assert.True(lcd.Blanks >= 1);
    }

    // ---- N3: the tray's service row ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ServiceState.NotInstalled)]
    [InlineData(ServiceState.Stopped)]
    public void N3_the_service_row_does_not_mention_USB_in_no_LCD_mode(ServiceState state)
    {
        var text = TrayUsbRules.ServiceText(null, () => state, lcdEnabled: false);
        Assert.DoesNotContain("USB", text);
        Assert.Contains("on-screen only", text);
        Assert.Contains("display over USB", TrayUsbRules.ServiceText(null, () => state, lcdEnabled: true));   // unchanged with the LCD on
    }

    [Fact]
    public void N3_a_service_that_answers_is_not_queried_again() =>
        Assert.Equal("running, ok", TrayUsbRules.ServiceText("ok", () => throw new InvalidOperationException("not asked"), lcdEnabled: false));
}

public class FramePumpReviewFixTests
{
    private static readonly PumpTiming Fast = new(TickMs: 10, ForcedRefreshMs: 60_000, ErrorBackoffMs: 20, NoPagesReportMs: 50);
    private static Theme Plain() => new() { Name = "t", Width = 48, Height = 32, BackgroundColor = "#FF2040A0" };

    private static (FramePump Pump, List<CountingRenderer> Renderers) Make(IFrameSink sink, Action<CountingRenderer>? setup = null)
    {
        var made = new List<CountingRenderer>();
        var pump = new FramePump(Plain, new FakeSource(Array.Empty<SensorInfo>()), () => (32, 32), sink, Fast,
            () => { var r = new CountingRenderer(); setup?.Invoke(r); lock (made) made.Add(r); return r; });
        return (pump, made);
    }

    private static bool Eventually(Func<bool> condition) => SpinWait.SpinUntil(condition, TestWait.Generous);

    // ---- L3: the wake-up event is released on every path ----

    [Fact]
    public void L3_a_pump_that_never_started_releases_its_event()
    {
        var (pump, _) = Make(new FakeSink());
        pump.Dispose();
        Assert.True(pump.WakeHandleDisposed);
    }

    [Fact]
    public void L3_a_stop_that_times_out_releases_the_event_when_the_loop_ends()
    {
        var (pump, renderers) = Make(new FakeSink(), r => r.DelayMs = 300);
        pump.Start();
        Assert.True(Eventually(() => renderers.Count == 1 && renderers[0].Renders > 0));
        Assert.False(pump.Stop(TimeSpan.FromMilliseconds(10)));
        Assert.True(Eventually(() => !pump.IsAlive && pump.WakeHandleDisposed));
        Assert.Equal(1, renderers[0].Disposes);
    }

    private sealed class SelfStoppingSink : IFrameSink
    {
        public FramePump? Pump;
        public bool? StopResult;
        public void Present(PumpFrame frame) { if (Pump is { } p && StopResult is null) StopResult = p.Stop(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public void L3_a_sink_that_stops_its_own_pump_does_not_wait_for_itself_and_the_event_is_released()
    {
        var sink = new SelfStoppingSink();
        var (pump, renderers) = Make(sink);
        sink.Pump = pump;
        pump.Start();
        Assert.True(Eventually(() => sink.StopResult is not null));
        Assert.False(sink.StopResult);   // it cannot join its own thread
        Assert.True(Eventually(() => !pump.IsAlive && pump.WakeHandleDisposed));
        Assert.Equal(1, renderers[0].Disposes);
    }

    // ---- L2: a UI host stops without waiting for a sink that is waiting for the host ----

    /// <summary>Like a WinForms sink calling Control.Invoke: Present waits until the host's thread is free.</summary>
    private sealed class InvokingSink : IFrameSink
    {
        public readonly ManualResetEventSlim InPresent = new(), HostFree = new();
        public void Present(PumpFrame frame) { InPresent.Set(); HostFree.Wait(TestWait.Generous); }
    }

    [Fact]
    public void L2_RequestStop_returns_at_once_even_while_a_sink_waits_for_the_host_thread()
    {
        var sink = new InvokingSink();
        var (pump, renderers) = Make(sink);
        pump.Start();
        Assert.True(sink.InPresent.Wait(TestWait.Generous));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        pump.RequestStop();                 // the host closing its window, on the thread the sink is waiting for
        var took = sw.ElapsedMilliseconds;
        sink.HostFree.Set();                // the host's message loop runs again

        Assert.True(took < 500, $"RequestStop blocked the host for {took} ms");
        Assert.True(Eventually(() => !pump.IsAlive && pump.WakeHandleDisposed));
        Assert.Equal(1, renderers[0].Disposes);
    }

    // ---- N1: one scale factor for an oversized target, whole-pixel offsets ----

    [Theory]
    [InlineData(10000, 100, 8192, 82)]
    [InlineData(100, 20000, 41, 8192)]
    [InlineData(16384, 16384, 8192, 8192)]
    [InlineData(8192, 4000, 8192, 4000)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(100000, 1, 8192, 1)]
    public void N1_an_oversized_target_keeps_its_shape(int w, int h, int ew, int eh) =>
        Assert.Equal((ew, eh), FramePump.RenderSize(w, h));

    [Theory]
    [InlineData(480, 320, 481, 320)]
    [InlineData(480, 320, 483, 777)]
    [InlineData(480, 320, 1366, 768)]
    [InlineData(333, 211, 1920, 1080)]
    public void N1_fit_offsets_are_whole_pixels(int tw, int th, int w, int h)
    {
        var f = FitPolicy.Compute((tw, th), (w, h));
        Assert.Equal(MathF.Round(f.OffsetX), f.OffsetX);
        Assert.Equal(MathF.Round(f.OffsetY), f.OffsetY);
        Assert.True(f.OffsetX >= 0 && f.OffsetY >= 0);
    }
}
