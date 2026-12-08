using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.Tests;

/// <summary>
/// CR3 / review L4 of CR1: the pump renders only when something that changes the picture changed (theme, theme version,
/// sensor snapshot, page, size), while the last frame said it animates or shows the time, on a forced refresh, or when asked
/// (<see cref="FramePump.Wake"/>, shown again). The pixel hash stays as a fallback that skips presenting an identical frame.
/// </summary>
public class RenderGateTests
{
    private static readonly PumpTiming Fast = new(TickMs: 10, ForcedRefreshMs: 60_000, ErrorBackoffMs: 20, NoPagesReportMs: 50);

    private static Theme Plain() => new() { Name = "t", Width = 48, Height = 32, BackgroundColor = "#FF2040A0" };

    private static RenderInputs Inputs(Theme theme, long version = 0, IReadOnlyList<SensorInfo>? sensors = null, int page = 0, int w = 100, int h = 50) =>
        new(theme, version, sensors, page, w, h);

    // ---- the rule (pure) ------------------------------------------------------------------------------------------

    [Fact]
    public void The_first_frame_is_due_and_the_same_inputs_are_not_due_again()
    {
        var gate = new RenderGate(10_000);
        var t = Plain();
        Assert.True(gate.Due(Inputs(t), 0, 0));
        gate.Rendered(Inputs(t), default, 0, 0);
        Assert.False(gate.Due(Inputs(t), 100, 100));
        Assert.False(gate.Due(Inputs(t), 9_999, 9_999));
    }

    [Fact]
    public void Each_input_that_changes_the_picture_makes_a_frame_due()
    {
        var t = Plain();
        var sensors = new List<SensorInfo>();
        var before = Inputs(t, 1, sensors, 0, 100, 50);
        var changed = new[]
        {
            before with { Theme = Plain() },                       // a new theme object (reload, the editor's next live theme)
            before with { ThemeVersion = 2 },                      // the same theme object, edited in place (the editor)
            before with { Sensors = new List<SensorInfo>() },      // a new sensor snapshot
            before with { Page = 1 },
            before with { Width = 101 },
            before with { Height = 49 },
        };
        foreach (var after in changed)
        {
            var gate = new RenderGate(10_000);
            gate.Rendered(before, default, 0, 0);
            Assert.False(gate.Due(before, 50, 50));
            Assert.True(gate.Due(after, 50, 50), after.ToString());
        }
    }

    [Fact]
    public void A_frame_that_animates_makes_every_tick_due()
    {
        var gate = new RenderGate(10_000);
        var i = Inputs(Plain());
        gate.Rendered(i, new RedrawHint(Animating: true, PeriodMs: 0), 0, 0);
        Assert.True(gate.Due(i, 10, 10));
    }

    [Fact]
    public void A_frame_showing_the_time_is_due_when_its_period_rolls_over_on_the_wall_clock()
    {
        var gate = new RenderGate(10_000);
        var i = Inputs(Plain());
        gate.Rendered(i, new RedrawHint(false, 1000), 0, 12_300);    // a clock drawn at 12.3 s past some second
        Assert.False(gate.Due(i, 500, 12_800));                      // same second: same text
        Assert.True(gate.Due(i, 750, 13_050));                       // the next second began: the text changed
    }

    [Fact]
    public void A_forced_refresh_is_due_after_its_interval_and_Force_at_once()
    {
        var gate = new RenderGate(1000);
        var i = Inputs(Plain());
        gate.Rendered(i, default, 0, 0);
        Assert.False(gate.Due(i, 999, 999));
        Assert.True(gate.Due(i, 1000, 1000));

        gate.Rendered(i, default, 1000, 1000);
        gate.Force();
        Assert.True(gate.Due(i, 1001, 1001));
        gate.Rendered(i, default, 1001, 1001);
        Assert.False(gate.Due(i, 1002, 1002));   // one Force, one frame
    }

    [Fact]
    public void A_failed_frame_is_tried_again_at_the_next_due_check()
    {
        var gate = new RenderGate(10_000);
        var i = Inputs(Plain());
        Assert.True(gate.Due(i, 0, 0));
        gate.Failed();   // render threw: nothing was drawn
        Assert.True(gate.Due(i, 20, 20));
    }

    // ---- the renderer says what animates ----------------------------------------------------------------------------

    private static RedrawHint HintFor(params Widget[] widgets)
    {
        var t = new Theme { Name = "t", Width = 200, Height = 100 };
        foreach (var w in widgets) t.Widgets.Add(w);
        using var r = new ThemeRenderer();
        using var bmp = new SkiaSharp.SKBitmap(200, 100);
        using var c = new SkiaSharp.SKCanvas(bmp);
        r.Render(c, t, new FakeSource(Fake.Typical()));
        return r.LastRedrawHint;
    }

    [Fact]
    public void Sensors_texts_bars_and_panels_need_no_redraw_of_their_own()
    {
        var hint = HintFor(
            new Widget { Kind = WidgetKind.Text, Text = "Hi" },
            new Widget { Kind = WidgetKind.Sensor, SensorId = "/amdcpu/0/load/0" },
            new Widget { Kind = WidgetKind.Bar, SensorId = "/amdcpu/0/load/0" },
            new Widget { Kind = WidgetKind.Gauge, SensorId = "/amdcpu/0/load/0", Width = 80, Height = 80 },
            new Widget { Kind = WidgetKind.Panel });
        Assert.Equal(new RedrawHint(false, 0), hint);
    }

    [Fact]
    public void A_clock_redraws_each_second_or_every_tick_with_fractions_and_a_graph_each_sample()
    {
        Assert.Equal(new RedrawHint(false, 1000), HintFor(new Widget { Kind = WidgetKind.Clock, Text = "HH:mm:ss" }));
        Assert.True(HintFor(new Widget { Kind = WidgetKind.Clock, Text = "ss.ff" }).Animating);
        Assert.Equal(new RedrawHint(false, SensorHistory.SampleMs), HintFor(new Widget { Kind = WidgetKind.Graph, SensorId = "/amdcpu/0/load/0", Width = 80, Height = 40 }));
        // the shortest period wins; a hidden clock does not count
        Assert.Equal(new RedrawHint(false, SensorHistory.SampleMs), HintFor(
            new Widget { Kind = WidgetKind.Clock, Text = "HH:mm" },
            new Widget { Kind = WidgetKind.Graph, SensorId = "/amdcpu/0/load/0", Width = 80, Height = 40 }));
        Assert.Equal(default, HintFor(new Widget { Kind = WidgetKind.Clock, Text = "HH:mm", Visible = false }));
    }

    [Fact]
    public void An_animated_picture_redraws_every_tick_and_a_still_one_does_not()
    {
        var dir = Path.Combine(Path.GetTempPath(), "glance_gate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var gif = Path.Combine(dir, "two.gif");
            File.WriteAllBytes(gif, RendererMemoryTests.TwoFrameGif());
            var png = Path.Combine(dir, "still.png");
            using (var still = new SkiaSharp.SKBitmap(8, 8))
            using (var data = still.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
                File.WriteAllBytes(png, data.ToArray());

            Assert.True(HintFor(new Widget { Kind = WidgetKind.Image, ImagePath = gif, Width = 40, Height = 40 }).Animating);
            Assert.False(HintFor(new Widget { Kind = WidgetKind.Image, ImagePath = png, Width = 8, Height = 8 }).Animating);
        }
        finally { try { Directory.Delete(dir, true); } catch { /* best effort */ } }
    }

    // ---- the pump ------------------------------------------------------------------------------------------------

    private static (FramePump Pump, FakeSink Sink, List<CountingRenderer> Renderers) Make(
        Func<Theme?> theme, Func<(int, int)> size, ISensorSource? sensors = null, Func<long>? version = null, Action<CountingRenderer>? setup = null, PumpTiming? timing = null)
    {
        var sink = new FakeSink();
        var made = new List<CountingRenderer>();
        var pump = new FramePump(theme, sensors ?? new FakeSource(Array.Empty<SensorInfo>()), size, sink, timing ?? Fast,
            () => { var r = new CountingRenderer(); setup?.Invoke(r); lock (made) made.Add(r); return r; }, version);
        return (pump, sink, made);
    }

    private static bool Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TestWait.Generous;
        while (!condition()) { if (DateTime.UtcNow > deadline) return false; Thread.Sleep(5); }
        return true;
    }

    [Fact]
    public void With_nothing_changing_the_pump_renders_once_not_every_tick()
    {
        var theme = Plain();
        var (pump, sink, _) = Make(() => theme, () => (64, 64));
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Thread.Sleep(200);   // 20 ticks
            Assert.Equal(1, pump.RendersAttempted);
            Assert.Equal(1, sink.Count);
        }
    }

    [Fact]
    public void A_new_sensor_snapshot_a_theme_version_a_new_size_and_Wake_each_render_again()
    {
        var theme = Plain();
        long version = 0;
        var size = (W: 64, H: 64);
        var sensors = new FakeSource(Array.Empty<SensorInfo>());
        var (pump, sink, _) = Make(() => theme, () => size, sensors, () => Interlocked.Read(ref version));
        using (pump)
        {
            pump.Start();
            Assert.True(Eventually(() => pump.RendersAttempted == 1));

            sensors.Snapshot = new List<SensorInfo>();
            Assert.True(Eventually(() => pump.RendersAttempted == 2));
            Interlocked.Increment(ref version);
            Assert.True(Eventually(() => pump.RendersAttempted == 3));
            size = (80, 64);
            Assert.True(Eventually(() => pump.RendersAttempted == 4));
            pump.Wake();
            Assert.True(Eventually(() => pump.RendersAttempted == 5));
            Thread.Sleep(100);
            Assert.Equal(5, pump.RendersAttempted);
        }
    }

    [Fact]
    public void A_renderer_that_says_it_animates_is_rendered_every_tick()
    {
        var (pump, _, _) = Make(() => Plain(), () => (32, 32), setup: r => r.Hint = new RedrawHint(true, 0));
        var theme = Plain();
        using (pump)
        {
            pump.Start();
            Assert.True(Eventually(() => pump.RendersAttempted >= 10));
        }
    }

    [Fact]
    public void An_identical_rendered_frame_is_still_not_presented_again()
    {
        var theme = Plain();
        var (pump, sink, _) = Make(() => theme, () => (32, 32), setup: r => r.Hint = new RedrawHint(true, 0));
        using (pump)
        {
            pump.Start();
            Assert.True(Eventually(() => pump.RendersAttempted >= 10));   // rendered, identical pixels...
            Assert.Equal(1, sink.Count);                                   // ...so the hash fallback presents nothing new
        }
    }

    [Fact]
    public void A_failed_frame_is_rendered_again_after_the_backoff()
    {
        int failures = 2;
        var theme = Plain();
        var (pump, sink, _) = Make(() => theme, () => (32, 32),
            setup: r => r.Fail = () => Interlocked.Decrement(ref failures) >= 0 ? new ArgumentException("bad value") : null);
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.Equal(3, pump.RendersAttempted);
        }
    }

    [Fact]
    public void Shown_again_renders_again_even_with_nothing_changed()
    {
        var theme = Plain();
        var (pump, sink, _) = Make(() => theme, () => (32, 32));
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            pump.Visible = false;
            pump.Visible = true;
            Assert.True(sink.WaitFor(2));
            Assert.Equal(2, pump.RendersAttempted);
        }
    }
}
