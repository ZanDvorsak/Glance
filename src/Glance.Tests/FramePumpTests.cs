using System.Collections.Concurrent;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Tests;

/// <summary>Records what a pump presents, copying the pixels as a real sink must.</summary>
internal sealed class FakeSink : IFrameSink
{
    public sealed record Frame(int Width, int Height, int RowBytes, byte[] Pixels, int Thread);

    private readonly ConcurrentQueue<Frame> _frames = new();
    private readonly SemaphoreSlim _presented = new(0);

    public Exception? Throw { get; set; }
    public int Count => _frames.Count;
    public Frame[] Frames => _frames.ToArray();
    public Frame Last => _frames.Last();

    public void Present(PumpFrame frame)
    {
        if (Throw is { } e) throw e;
        _frames.Enqueue(new Frame(frame.Width, frame.Height, frame.RowBytes, frame.Pixels.ToArray(), Environment.CurrentManagedThreadId));
        _presented.Release();
    }

    /// <summary>Waits until <paramref name="count"/> frames in all were presented (bounded).</summary>
    public bool WaitFor(int count)
    {
        var deadline = DateTime.UtcNow + TestWait.Generous;
        while (Count < count)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !_presented.Wait(left)) return Count >= count;
        }
        return true;
    }
}

/// <summary>A renderer that counts, can fail on demand and can be slowed down; wraps a real one so pixels are real.</summary>
internal sealed class CountingRenderer : IPageRenderer
{
    private static int _next;
    private readonly ThemePageRenderer _inner = new();
    public int Id { get; } = Interlocked.Increment(ref _next);
    public int Disposes;
    public int Renders;
    public int Thread = -1;
    public Func<Exception?>? Fail;
    public int DelayMs;

    /// <summary>What Render says the frame needs; null: what the real renderer says.</summary>
    public RedrawHint? Hint;

    public RedrawHint Render(SKCanvas canvas, Theme theme, ISensorSource sensors, ThemePage page)
    {
        Thread = Environment.CurrentManagedThreadId;
        Interlocked.Increment(ref Renders);
        if (DelayMs > 0) System.Threading.Thread.Sleep(DelayMs);
        if (Fail?.Invoke() is { } e) throw e;
        var inner = _inner.Render(canvas, theme, sensors, page);
        return Hint ?? inner;
    }

    public void Dispose() { Interlocked.Increment(ref Disposes); _inner.Dispose(); }
}

public class FramePumpTests
{
    private static readonly PumpTiming Fast = new(TickMs: 10, ForcedRefreshMs: 60_000, ErrorBackoffMs: 20, NoPagesReportMs: 50);

    private static Theme Plain(string color = "#FF2040A0") => new() { Name = "t", Width = 48, Height = 32, BackgroundColor = color };

    private static (FramePump Pump, FakeSink Sink, List<CountingRenderer> Renderers) Make(
        Func<Theme?> theme, Func<(int, int)> size, PumpTiming? timing = null, ISensorSource? sensors = null, Action<CountingRenderer>? setup = null)
    {
        var sink = new FakeSink();
        var made = new List<CountingRenderer>();
        var pump = new FramePump(theme, sensors ?? new FakeSource(Array.Empty<SensorInfo>()), size, sink, timing ?? Fast,
            () => { var r = new CountingRenderer(); setup?.Invoke(r); lock (made) made.Add(r); return r; });
        return (pump, sink, made);
    }

    private static bool Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TestWait.Generous;
        while (!condition()) { if (DateTime.UtcNow > deadline) return false; Thread.Sleep(5); }
        return true;
    }

    [Theory]
    [InlineData(false)]   // any error: back-off, then again
    [InlineData(true)]    // "collection was modified" (the theme edited mid-frame): again next tick
    public void CR3_L3_a_frame_that_failed_after_a_good_one_is_drawn_again_though_no_input_changed(bool invalidOperation)
    {
        int failures = 0;
        var theme = Plain();   // one theme: nothing changes between frames
        var (pump, sink, renderers) = Make(() => theme, () => (48, 32), setup: r => r.Fail = () =>
            Interlocked.Decrement(ref failures) >= 0 ? (invalidOperation ? new InvalidOperationException("Collection was modified") : new IOException("font file busy")) : null);
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.True(Eventually(() => renderers.Count == 1 && renderers[0].Renders == 1));
            Thread.Sleep(50);
            Assert.Equal(1, renderers[0].Renders);   // nothing changed: the gate keeps it idle

            Interlocked.Exchange(ref failures, 1);
            pump.Wake();   // a forced frame (same inputs) that fails once
            Assert.True(Eventually(() => renderers[0].Renders >= 3),
                $"after the failed frame the pump must try again; renders = {renderers[0].Renders} (without RenderGate.Failed it waits for the 60 s refresh)");
        }
    }

    [Fact]
    public void Frames_come_at_the_requested_size_as_premultiplied_BGRA_with_the_theme_fitted_and_black_bars()
    {
        var theme = Plain("#FFFF0000");   // red, 48x32 (3:2)
        var (pump, sink, _) = Make(() => theme, () => (200, 80));   // wider: bars left and right
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
        }
        var f = sink.Last;
        Assert.Equal((200, 80), (f.Width, f.Height));
        Assert.True(f.RowBytes >= 200 * 4);
        SKColor Px(int x, int y) { int i = y * f.RowBytes + x * 4; return new SKColor(f.Pixels[i + 2], f.Pixels[i + 1], f.Pixels[i], f.Pixels[i + 3]); }
        Assert.Equal(new SKColor(255, 0, 0, 255), Px(100, 40));   // the theme, scaled 2.5x into the middle (40..160)
        Assert.Equal(new SKColor(0, 0, 0, 255), Px(5, 40));       // bar on the left
        Assert.Equal(new SKColor(0, 0, 0, 255), Px(195, 40));     // bar on the right
    }

    [Fact]
    public void A_size_change_reallocates_the_frame_and_presents_at_the_new_size()
    {
        var size = (W: 100, H: 50);
        var (pump, sink, _) = Make(() => Plain(), () => size);
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.Equal(1, pump.BitmapAllocations);
            size = (300, 120);
            pump.Wake();
            Assert.True(Eventually(() => sink.Last.Width == 300));
            Assert.Equal(2, pump.BitmapAllocations);
            Assert.Equal(120, sink.Last.Height);
        }
    }

    [Fact]
    public void An_identical_frame_is_not_presented_again()
    {
        var (pump, sink, renderers) = Make(() => Plain(), () => (64, 64));
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.True(Eventually(() => pump.RendersAttempted >= 10));   // it keeps rendering...
            Assert.Equal(1, sink.Count);                                   // ...but presents nothing new
        }
    }

    [Fact]
    public void A_changed_sensor_value_presents_a_new_frame()
    {
        var sensors = new FakeSource(new[] { new SensorInfo("/cpu/load", "CPU", "Load", "Load", 10, "%") });
        var theme = Plain("#FF000000");
        theme.Widgets.Add(new Widget { Kind = WidgetKind.Bar, X = 0, Y = 0, Width = 48, Height = 32, SensorId = "/cpu/load", Color = "#FFFFFFFF" });
        var (pump, sink, _) = Make(() => theme, () => (96, 64), sensors: sensors);
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Thread.Sleep(50);   // 5 ticks: nothing changed, so nothing new is drawn or presented (RenderGateTests)
            Assert.Equal(1, sink.Count);
            sensors.Snapshot = new[] { new SensorInfo("/cpu/load", "CPU", "Load", "Load", 90, "%") };
            Assert.True(sink.WaitFor(2));
            Assert.False(sink.Frames[0].Pixels.AsSpan().SequenceEqual(sink.Frames[1].Pixels));
        }
    }

    [Fact]
    public void An_unchanged_frame_is_presented_again_when_the_forced_refresh_is_due()
    {
        var (pump, sink, _) = Make(() => Plain(), () => (32, 32), Fast with { ForcedRefreshMs = 40 });
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(3));
        }
        Assert.All(sink.Frames, f => Assert.True(f.Pixels.AsSpan().SequenceEqual(sink.Frames[0].Pixels)));
    }

    [Fact]
    public void Not_visible_stops_rendering_and_visible_again_presents_at_once()
    {
        var (pump, sink, renderers) = Make(() => Plain(), () => (32, 32));
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            pump.Visible = false;
            Thread.Sleep(30);   // let a frame that was under way finish
            var renders = pump.RendersAttempted;
            Thread.Sleep(150);  // 15 ticks
            Assert.Equal(renders, pump.RendersAttempted);

            pump.Visible = true;   // the same picture, but a shown window needs it
            Assert.True(sink.WaitFor(2));
        }
    }

    [Fact]
    public void A_render_error_is_reported_and_the_pump_recovers()
    {
        int failures = 3;
        var (pump, sink, renderers) = Make(() => Plain(), () => (32, 32),
            setup: r => r.Fail = () => Interlocked.Decrement(ref failures) >= 0 ? new ArgumentException("bad value") : null);
        using (pump)
        {
            pump.Start();
            Assert.True(Eventually(() => pump.LastRenderError?.Contains("bad value") == true));
            Assert.True(sink.WaitFor(1));               // then it drew
            Assert.True(Eventually(() => pump.LastRenderError is null));
            Assert.True(pump.IsAlive);
        }
    }

    [Fact]
    public void A_theme_edited_mid_frame_is_retried_silently()
    {
        int failures = 2;
        var (pump, sink, _) = Make(() => Plain(), () => (32, 32),
            setup: r => r.Fail = () => Interlocked.Decrement(ref failures) >= 0 ? new InvalidOperationException("Collection was modified") : null);
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.Null(pump.LastRenderError);
        }
    }

    [Fact]
    public void A_sink_that_throws_is_reported_and_does_not_stop_the_pump()
    {
        var (pump, sink, _) = Make(() => Plain(), () => (32, 32), Fast with { ForcedRefreshMs = 20 });
        sink.Throw = new IOException("window gone");
        using (pump)
        {
            pump.Start();
            Assert.True(Eventually(() => pump.LastPresentError?.Contains("window gone") == true));
            sink.Throw = null;
            Assert.True(sink.WaitFor(1));
            Assert.True(Eventually(() => pump.LastPresentError is null));
        }
    }

    [Fact]
    public void No_theme_no_pages_or_an_empty_target_draw_nothing_and_do_not_fail()
    {
        Theme? theme = null;
        var size = (W: 0, H: 0);
        var (pump, sink, _) = Make(() => theme, () => size);
        using (pump)
        {
            pump.Start();
            Thread.Sleep(50);
            theme = Plain();
            Thread.Sleep(50);
            Assert.Equal(0, sink.Count);   // empty target
            theme.Pages.Clear();
            size = (10, 10);
            Assert.True(Eventually(() => pump.LastRenderError == FramePump.NoPagesMessage));
            Assert.Equal(0, sink.Count);
            Assert.True(pump.IsAlive);
        }
    }

    [Fact]
    public void Next_and_previous_change_the_page()
    {
        var theme = Plain();
        theme.Pages.Add(new ThemePage { Name = "two", BackgroundColor = "#FF00FF00" });
        theme.AutoRotate = false;
        var (pump, sink, _) = Make(() => theme, () => (16, 16));
        using (pump)
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.Equal(0, pump.CurrentPageIndex);
            pump.Next();
            Assert.True(Eventually(() => pump.CurrentPageIndex == 1));
            pump.Prev();
            Assert.True(Eventually(() => pump.CurrentPageIndex == 0));
            pump.PinnedPage = 1;
            Assert.True(Eventually(() => pump.CurrentPageIndex == 1));
        }
    }

    [Fact]
    public void Stop_ends_the_loop_within_its_timeout_and_disposes_the_renderer_once()
    {
        var (pump, sink, renderers) = Make(() => Plain(), () => (32, 32));
        pump.Start();
        Assert.True(sink.WaitFor(1));
        Assert.True(pump.Stop(TimeSpan.FromSeconds(5)));
        Assert.False(pump.IsAlive);
        Assert.True(pump.Stop(TimeSpan.FromSeconds(5)));   // again: fine
        pump.Dispose();                                    // and once more
        var r = Assert.Single(renderers);
        Assert.Equal(1, r.Disposes);
        Assert.Throws<ObjectDisposedException>(() => pump.Start());
    }

    [Fact]
    public void Stop_is_bounded_when_a_frame_is_stuck_and_the_renderer_is_disposed_when_it_ends()
    {
        var (pump, sink, renderers) = Make(() => Plain(), () => (32, 32), setup: r => r.DelayMs = 400);
        pump.Start();
        Assert.True(Eventually(() => renderers.Count == 1 && renderers[0].Renders > 0));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(pump.Stop(TimeSpan.FromMilliseconds(20)));   // a frame is under way
        Assert.True(sw.ElapsedMilliseconds < 300, $"Stop took {sw.ElapsedMilliseconds} ms");
        Assert.True(Eventually(() => !pump.IsAlive));
        Assert.Equal(1, renderers[0].Disposes);
    }

    [Fact]
    public void StopAll_waits_for_the_pumps_to_end_before_it_returns_so_the_sensors_can_be_disposed_after_it()
    {
        // Review L4: the tray disposed the sensors while a widget pump could still be drawing with them.
        var a = Make(() => Plain(), () => (32, 32), setup: r => r.DelayMs = 150);
        var b = Make(() => Plain(), () => (32, 32), setup: r => r.DelayMs = 150);
        a.Pump.Start(); b.Pump.Start();
        Assert.True(Eventually(() => a.Renderers.Count == 1 && a.Renderers[0].Renders > 0 && b.Renderers.Count == 1 && b.Renderers[0].Renders > 0));

        Assert.True(FramePump.StopAll(new[] { a.Pump, b.Pump }, TimeSpan.FromSeconds(2)));

        Assert.False(a.Pump.IsAlive);   // checked at once: no Eventually
        Assert.False(b.Pump.IsAlive);
        Assert.Equal(1, a.Renderers[0].Disposes);
        Assert.Equal(1, b.Renderers[0].Disposes);
    }

    [Fact]
    public void StopAll_keeps_to_one_budget_for_all_pumps_and_says_when_one_is_still_drawing()
    {
        var pumps = Enumerable.Range(0, 3).Select(_ => Make(() => Plain(), () => (32, 32), setup: r => r.DelayMs = 1500)).ToList();
        foreach (var p in pumps) p.Pump.Start();
        Assert.True(Eventually(() => pumps.All(p => p.Renderers.Count == 1 && p.Renderers[0].Renders > 0)));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(FramePump.StopAll(pumps.Select(p => p.Pump), TimeSpan.FromMilliseconds(100)));
        Assert.True(sw.ElapsedMilliseconds < 600, $"StopAll took {sw.ElapsedMilliseconds} ms");   // one budget, not 100 ms per pump
        Assert.True(pumps.All(p => Eventually(() => !p.Pump.IsAlive)));
    }

    [Fact]
    public void A_pump_that_never_started_stops_at_once_and_creates_no_renderer()
    {
        var (pump, _, renderers) = Make(() => Plain(), () => (32, 32));
        Assert.True(pump.Stop(TimeSpan.Zero));
        pump.Dispose();
        Assert.Empty(renderers);
    }

    [Fact]
    public void Two_pumps_never_share_a_renderer_and_render_on_their_own_threads()
    {
        var a = Make(() => Plain(), () => (32, 32));
        var b = Make(() => Plain(), () => (32, 32));
        using (a.Pump) using (b.Pump)
        {
            a.Pump.Start(); b.Pump.Start();
            Assert.True(a.Sink.WaitFor(1)); Assert.True(b.Sink.WaitFor(1));
        }
        var ra = Assert.Single(a.Renderers);
        var rb = Assert.Single(b.Renderers);
        Assert.NotSame(ra, rb);
        Assert.NotEqual(ra.Thread, rb.Thread);
        Assert.NotEqual(Environment.CurrentManagedThreadId, ra.Thread);
        Assert.Equal((1, 1), (ra.Disposes, rb.Disposes));
    }

    [Fact]
    public void The_real_renderer_draws_a_starter_theme_at_a_large_size()
    {
        var sink = new FakeSink();
        using (var pump = new FramePump(() => Theme.CreateDefault(null), new FakeSource(Fake.Typical()), () => (1920, 1280), sink, Fast))
        {
            pump.Start();
            Assert.True(sink.WaitFor(1));
            Assert.Null(pump.LastRenderError);
        }
        Assert.Equal((1920, 1280), (sink.Last.Width, sink.Last.Height));
    }

    [Fact]
    public void Start_and_stop_from_a_UI_like_thread_never_post_back_to_it()
    {
        var sink = new FakeSink();
        var pump = new FramePump(() => Plain(), new FakeSource(Array.Empty<SensorInfo>()), () => (32, 32), sink, Fast);
        var outcome = UiLikeContext.Run(() =>
        {
            pump.Start();
            if (!sink.WaitFor(1)) throw new TimeoutException("no frame");
            pump.Visible = false; pump.Visible = true; pump.Next();
            if (!pump.Stop(TimeSpan.FromSeconds(5))) throw new TimeoutException("did not stop");
        }, TestWait.Generous);
        Assert.True(outcome.Finished);
        Assert.Null(outcome.Error);
        Assert.Equal(0, outcome.Context.Posted);
    }
}
