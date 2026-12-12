using System.Diagnostics;
using System.Security.Principal;
using Glance.Core.Sensors;
using Glance.Core.Service;
using LibreHardwareMonitor.Hardware;

namespace Glance.Tests;

/// <summary>
/// Findings of the independent review of the sensor-feed branch (review-sensor-feed.md in git history, "Fixes after review").
/// No real sensor is read (fake devices), and every pipe has a random name.
/// </summary>
public class SensorFeedReviewTests
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private static string PipeName() => "glance-test-" + Guid.NewGuid().ToString("N");

    private static async Task<bool> Eventually(Func<bool> condition, int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until) { if (condition()) return true; await Task.Delay(25); }
        return condition();
    }

    private static List<SensorInfo> NoDrives() => new();

    private sealed class Hw : IHardwareNode
    {
        public string Name { get; init; } = "hw";
        public List<SensorReading> List { get; } = new();
        public Action? OnUpdate { get; set; }
        public int Updates;
        public volatile bool Inside;
        public void Update()
        {
            Inside = true;
            try { Interlocked.Increment(ref Updates); OnUpdate?.Invoke(); }
            finally { Inside = false; }
        }
        public IEnumerable<SensorReading> Readings => List;
        public IEnumerable<IHardwareNode> Children => Array.Empty<IHardwareNode>();
    }

    private static Hw Device(string name, string id, float? value)
    {
        var hw = new Hw { Name = name };
        hw.List.Add(new SensorReading(id, id, SensorType.Temperature, value));
        return hw;
    }

    private static float? ValueOf(SensorService s, string id) => s.Snapshot.Single(x => x.Id == id).Value;

    // ---- L1: a device that fails now and then ---------------------------------------------------------------------------

    [Fact]
    public void L1_a_device_that_fails_now_and_then_keeps_its_last_value_for_a_few_updates()
    {
        var nvme = Device("nvme", "/nvme/temp", 41f);
        bool failing = false;
        nvme.OnUpdate = () => { if (failing) throw new IOException("SMART read timed out"); };
        using var service = new SensorService(() => new[] { nvme });
        service.Update();
        Assert.Equal(41f, ValueOf(service, "/nvme/temp"));

        failing = true;
        for (int i = 1; i <= 3; i++)   // the grace period: 3 failed updates (SensorService.FailedUpdatesKept)
        {
            service.Update();
            Assert.True(ValueOf(service, "/nvme/temp") == 41f, $"failed update {i}: the value blinked to \"no value\"");
        }
        service.Update();   // one more: it is really gone now
        Assert.Null(ValueOf(service, "/nvme/temp"));

        failing = false;
        nvme.List[0] = nvme.List[0] with { Value = 43f };
        service.Update();
        Assert.Equal(43f, ValueOf(service, "/nvme/temp"));

        failing = true;   // the count starts again after a good update
        service.Update();
        Assert.Equal(43f, ValueOf(service, "/nvme/temp"));
    }

    // ---- L3: the service's stop budget ------------------------------------------------------------------------------------

    [Fact]
    public async Task L3_the_service_sensors_stop_within_about_a_second_when_an_update_hangs()
    {
        var release = new ManualResetEventSlim(false);
        var blocked = new ManualResetEventSlim(false);
        var hw = Device("cpu", "/cpu", 1f);
        hw.OnUpdate = () => { if (hw.Updates > 1) { blocked.Set(); release.Wait(TestWait.Generous); } };   // the second update hangs (a stuck driver call)
        bool closedDuring = false; int closes = 0;
        var source = new LocalSensorSource(new SensorService(() => new[] { hw }, () => { if (hw.Inside) closedDuring = true; Interlocked.Increment(ref closes); }), NoDrives);
        Assert.True(blocked.Wait(TestWait.Generous), "the loop never started its second update");

        var sw = Stopwatch.StartNew();
        source.Dispose();   // ServiceRuntime.Stop, after the blank
        sw.Stop();
        release.Set();

        Assert.True(sw.ElapsedMilliseconds < 1500, $"Dispose took {sw.ElapsedMilliseconds} ms of the service's stop budget");
        Assert.True(await TestWait.Until(() => Volatile.Read(ref closes) == 1), "the sensors were never closed");
        Assert.False(closedDuring, "closed while the update was still running");
    }

    // ---- L4: no flip-flop between the service's feed and the local sensors ------------------------------------------------

    [Fact]
    public async Task L4_a_short_gap_in_the_service_feed_does_not_open_the_local_sensors()
    {
        var name = PipeName();
        // the feed's age runs on a clock the test moves, and the hub checks only when the test steps it: each gap below is stale
        // at exactly one check, as in real life (stale ~0.6 s, checks 1 s apart), however busy the machine is
        var clock = new ManualClock();
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        int published = 0;
        void Publish() => server.Publish(new[] { new SensorInfo("/service", "hw", "S", "Load", published++, "%") });
        Publish();
        var pipe = new PipeSensorClient(name, TimeSpan.FromMilliseconds(1500), TestPipes.Own, clock.Now);
        Assert.True(await Eventually(() => pipe.HasData, TestWait.GenerousMs), "the service's feed never arrived");
        int opens = 0;
        var checks = new StepGate();
        using var hub = new SensorHub(pipe, () => { Interlocked.Increment(ref opens); return new SensorService(() => new[] { Device("local", "/local", 2f) }); },
            NoDrives, TimeSpan.FromMilliseconds(100), checks.Delay);
        Assert.True(checks.WaitUntilWaiting(), "the hub never started checking");
        checks.Step();                 // the first check: the feed is live
        Assert.True(hub.FromService);

        for (int g = 0; g < 3; g++)   // three gaps (after a resume, a slow update), each stale for one check only
        {
            clock.Advance(2100);       // the service's loop is late: no new snapshot for 2.1 s (stale time 1.5 s)
            Assert.False(pipe.HasData, "the gap is not stale, so the test proves nothing");
            checks.Step();             // one check sees the stale feed
            Publish();                 // the next snapshot comes before the following check
            Assert.True(await Eventually(() => pipe.Sequence == published && pipe.HasData, TestWait.GenerousMs), "the snapshot after the gap never arrived");
            checks.Step();             // and that check sees it live again
        }

        Assert.Equal(0, Volatile.Read(ref opens));   // before: LibreHardwareMonitor was opened in the user's process, then closed again
        Assert.True(hub.FromService);
    }

    // ---- nits -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Nit_snapshot_numbers_are_not_lost_when_two_threads_publish()
    {
        using var server = new SensorPipeServer(PipeName(), ServicePipeSecurity.Build(Me));
        var one = new[] { new SensorInfo("/a", "hw", "A", "Load", 1f, "%") };
        const int threads = 8, each = 5000;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ => { for (int i = 0; i < each; i++) server.Publish(one); });
        Assert.Equal(threads * each, PipeSensorClient.Parse(server.Line())!.Value.Seq);
    }

    [Fact]
    public void Nit_a_device_whose_error_text_changes_is_still_logged_once_a_minute()
    {
        var log = new List<string>();
        long now = 0;
        int n = 0;
        var ec = Device("ec", "/ec/fan", 900f);
        ec.OnUpdate = () => throw new InvalidOperationException($"EC read failed at port 0x{++n:x}");   // a different text every time
        using var service = new SensorService(() => new[] { ec }, log: log.Add, nowMs: () => now);

        for (int i = 0; i < 30; i++) { service.Update(); now += 1000; }
        Assert.Single(log);
        Assert.Contains("EC read failed", log[0]);
    }

    [Fact]
    public async Task Nit_disposing_the_hub_never_waits_for_its_local_sensors()
    {
        var release = new ManualResetEventSlim(false);
        var blocked = new ManualResetEventSlim(false);
        var hw = Device("cpu", "/cpu", 1f);
        hw.OnUpdate = () => { blocked.Set(); release.Wait(TestWait.Generous); };   // a slow local update while the user closes the editor
        bool closedDuring = false; int closes = 0;
        var pipe = new PipeSensorClient(PipeName(), trustedOwners: TestPipes.Own);   // no service
        var hub = new SensorHub(pipe, () => new SensorService(() => new[] { hw }, () => { if (hw.Inside) closedDuring = true; Interlocked.Increment(ref closes); }),
            NoDrives, TimeSpan.FromMilliseconds(50));
        // a signal, not a poll of hw.Inside: on CI the poll first ran after 48 s, when the fake's 15 s wait had ended (fix-ci-flaky-tests)
        Assert.True(blocked.Wait(TestWait.Generous), "the hub never started reading its local sensors");

        var sw = Stopwatch.StartNew();
        hub.Dispose();   // on the editor's or the tray app's UI thread
        sw.Stop();
        release.Set();

        Assert.True(sw.ElapsedMilliseconds < 150, $"Dispose blocked the UI thread for {sw.ElapsedMilliseconds} ms");
        Assert.True(await TestWait.Until(() => Volatile.Read(ref closes) == 1), "the local sensors were never closed");
        Assert.False(closedDuring, "closed while the update was still running");
    }

    // ---- CI: blocking sensor work never holds a thread-pool thread (fix-ci-flaky-tests) -----------------------------------
    // LibreHardwareMonitor's open and update block, for seconds when a driver is slow. On the pool they took a thread the
    // process's pipes and timers need; on GitHub's 2-core runner the pool starts with 2 threads, and the hub's loop itself then
    // waited for a thread (it never started within 4 s). Each loop has its own thread now.

    [Fact]
    public void CI_the_hub_opens_and_reads_its_local_sensors_off_the_thread_pool()
    {
        bool? openedOnPool = null, readOnPool = null;
        using var read = new ManualResetEventSlim(false);
        var hw = Device("cpu", "/cpu", 1f);
        hw.OnUpdate = () => { readOnPool ??= Thread.CurrentThread.IsThreadPoolThread; read.Set(); };
        var pipe = new PipeSensorClient(PipeName(), trustedOwners: TestPipes.Own);   // no service
        using var hub = new SensorHub(pipe, () => { openedOnPool = Thread.CurrentThread.IsThreadPoolThread; return new SensorService(() => new[] { hw }); },
            NoDrives, TimeSpan.Zero);

        Assert.True(read.Wait(TestWait.Generous), "the hub never read its local sensors");
        Assert.False(openedOnPool, "the local sensors were opened on a thread-pool thread");
        Assert.False(readOnPool, "the local sensors were read on a thread-pool thread");
    }

    [Fact]
    public void CI_the_service_reads_its_sensors_off_the_thread_pool()
    {
        bool? loopOnPool = null;
        using var second = new ManualResetEventSlim(false);
        var hw = Device("cpu", "/cpu", 1f);
        hw.OnUpdate = () => { if (hw.Updates == 2) { loopOnPool = Thread.CurrentThread.IsThreadPoolThread; second.Set(); } };   // the first runs in the constructor
        using var source = new LocalSensorSource(new SensorService(() => new[] { hw }), NoDrives);

        Assert.True(second.Wait(TestWait.Generous), "the loop never ran its first update");
        Assert.False(loopOnPool, "the sensor loop updated on a thread-pool thread");
    }
}
