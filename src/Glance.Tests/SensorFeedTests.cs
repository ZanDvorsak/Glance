using System.Security.Principal;
using Glance.Core.Sensors;
using Glance.Core.Service;
using LibreHardwareMonitor.Hardware;

namespace Glance.Tests;

/// <summary>
/// Review M8 and the sensor dispose nits (docs/design/fix-sensor-feed.md): non-finite values, a stalled sensor loop behind a
/// connected pipe, one failing device, and closing LibreHardwareMonitor while an update runs. No real sensor is read: the
/// hardware is <see cref="FakeHw"/>, and every pipe has a random name.
/// </summary>
public class SensorFeedTests
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private static string PipeName() => "glance-test-" + Guid.NewGuid().ToString("N");   // never the real pipe name

    private static async Task<bool> Eventually(Func<bool> condition, int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until) { if (condition()) return true; await Task.Delay(25); }
        return condition();
    }

    /// <summary>A fake device: fixed readings, optional work (or a throw, or a block) inside <see cref="Update"/>.</summary>
    private sealed class FakeHw : IHardwareNode
    {
        public string Name { get; init; } = "hw";
        public List<SensorReading> List { get; } = new();
        public List<FakeHw> Kids { get; } = new();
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
        public IEnumerable<IHardwareNode> Children => Kids;
    }

    private static FakeHw Device(string name, params (string Id, float? Value)[] readings)
    {
        var hw = new FakeHw { Name = name };
        foreach (var (id, v) in readings) hw.List.Add(new SensorReading(id, id, SensorType.Load, v));
        return hw;
    }

    private static List<SensorInfo> NoDrives() => new();

    // ---- non-finite values ----------------------------------------------------------------------------------------

    [Fact]
    public void M8_a_NaN_or_infinite_reading_becomes_no_value()
    {
        var hw = Device("cpu", ("/nan", float.NaN), ("/inf", float.PositiveInfinity), ("/ninf", float.NegativeInfinity), ("/ok", 5f), ("/none", null));
        using var service = new SensorService(() => new[] { hw });
        service.Update();

        var byId = service.Snapshot.ToDictionary(s => s.Id, s => s.Value);
        Assert.Null(byId["/nan"]);
        Assert.Null(byId["/inf"]);
        Assert.Null(byId["/ninf"]);
        Assert.Equal(5f, byId["/ok"]);
        Assert.Null(byId["/none"]);
    }

    [Fact]
    public async Task M8_publishing_a_NaN_never_throws_and_the_client_gets_no_value_for_it()
    {
        var name = PipeName();
        var clock = new ManualClock();   // never moves: the snapshot stays live however long the test waits for a thread (fix-ci-flaky-tests)
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        var ex = Record.Exception(() => server.Publish(new[]
        {
            new SensorInfo("/nan", "hw", "A", "Load", float.NaN, "%"),
            new SensorInfo("/inf", "hw", "B", "Load", float.PositiveInfinity, "%"),
            new SensorInfo("/ok", "hw", "C", "Load", 7f, "%"),
        }));
        Assert.Null(ex);   // before: System.ArgumentException (.NET number values must be finite)

        using var client = new PipeSensorClient(name, TimeSpan.FromSeconds(3), TestPipes.Own, clock.Now);
        Assert.True(await Eventually(() => client.HasData, TestWait.GenerousMs), "the snapshot with a NaN in it never arrived");
        var byId = client.Snapshot.ToDictionary(s => s.Id, s => s.Value);
        Assert.Null(byId["/nan"]);
        Assert.Null(byId["/inf"]);
        Assert.Equal(7f, byId["/ok"]);
    }

    [Fact]
    public async Task M8_one_sensor_that_stays_NaN_does_not_freeze_the_others()
    {
        var name = PipeName();
        var clock = new ManualClock();   // never moves (see above)
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", 1f, "%"), new SensorInfo("/b", "hw", "B", "Load", 1f, "%") });
        using var client = new PipeSensorClient(name, TimeSpan.FromSeconds(3), TestPipes.Own, clock.Now);
        Assert.True(await Eventually(() => client.HasData, TestWait.GenerousMs), "the first snapshot never arrived");

        for (int i = 2; i <= 3; i++)   // the service's update loop: /a has no reading any more, /b keeps changing
        {
            try { server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", float.NaN, "%"), new SensorInfo("/b", "hw", "B", "Load", i, "%") }); }
            catch { /* before: LocalSensorSource's loop swallowed this, so nothing new was ever published */ }
        }
        Assert.True(await Eventually(() => client.Snapshot.Any(s => s.Id == "/b" && s.Value == 3f), TestWait.GenerousMs), "every sensor froze because one was NaN");
    }

    // ---- a stalled sensor loop behind a connected pipe ---------------------------------------------------------------

    [Fact]
    public async Task M8_a_feed_that_stops_changing_is_stale_while_the_pipe_stays_connected()
    {
        var name = PipeName();
        // ages run on a clock the test moves: on the real clock the snapshot was live for only 1.5 s, and a test waiting for a
        // thread longer than that missed it (fix-ci-flaky-tests)
        var clock = new ManualClock();
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", 1f, "%") });   // then the sensor loop hangs: nothing new
        using var client = new PipeSensorClient(name, TimeSpan.FromMilliseconds(1500), TestPipes.Own, clock.Now);
        Assert.True(await Eventually(() => client.HasData, TestWait.GenerousMs), "the first snapshot never arrived");

        clock.Advance(3500);   // more than twice the stale time
        int lines = client.LinesReceived;
        // the server keeps re-sending the old snapshot every second (real time): wait for one, which must not count as new
        Assert.True(await TestWait.Until(() => client.LinesReceived > lines), "no re-send arrived, so the test proves nothing");
        Assert.NotEmpty(client.Snapshot);   // still connected: the snapshot is only dropped when the connection goes
        Assert.False(client.HasData, "the old snapshot kept looking live although the sensors stopped");
    }

    [Fact]
    public async Task M8_a_client_that_connects_after_the_feed_stalled_never_sees_it_as_live()
    {
        var name = PipeName();
        var clock = new ManualClock();   // the feed ages only when the test says so (fix-ci-flaky-tests)
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", 1f, "%") });
        clock.Advance(2500);   // the sensor loop has been silent for longer than the client's stale time

        using var client = new PipeSensorClient(name, TimeSpan.FromMilliseconds(1500), TestPipes.Own, clock.Now);
        bool everLive = false;
        Assert.True(await Eventually(() => { everLive |= client.HasData; return client.Snapshot.Count > 0; }, TestWait.GenerousMs), "nothing arrived");
        var until = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < until) { everLive |= client.HasData; await Task.Delay(25); }
        Assert.False(everLive, "a new client took an old snapshot for live values");
    }

    [Fact]
    public async Task M8_new_snapshots_keep_the_feed_live()
    {
        var name = PipeName();
        // the service's 1 s update loop, on a clock the test moves: each snapshot is checked right after it arrives and again a
        // full second later, just before the next one (stale time 1.5 s). A busy machine can delay a step, never age a snapshot.
        var clock = new ManualClock();
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        using var client = new PipeSensorClient(name, TimeSpan.FromMilliseconds(1500), TestPipes.Own, clock.Now);
        bool everStale = false, seen = false;
        for (int i = 0; i < 5; i++)
        {
            server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", i, "%") });
            Assert.True(await Eventually(() => client.Sequence == i + 1, TestWait.GenerousMs), $"snapshot {i + 1} never arrived");
            if (client.HasData) seen = true; else everStale = true;   // just arrived
            clock.Advance(1000);
            if (!client.HasData) everStale = true;                    // a whole update interval later, just before the next snapshot
        }
        Assert.True(seen, "nothing arrived");
        Assert.False(everStale, "a feed that keeps changing was reported stale");
    }

    [Fact]
    public async Task M8_each_new_snapshot_has_the_next_number_and_reaches_the_client_at_once()
    {
        var name = PipeName();
        // the re-send waits a minute here, so a snapshot that arrives within a few seconds was sent at once (robust under load)
        var clock = new ManualClock();   // never moves: the snapshot cannot go stale while the test waits (fix-ci-flaky-tests)
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromMinutes(1), clock.Now);
        server.Start();
        server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", 1f, "%") });
        using var client = new PipeSensorClient(name, null, TestPipes.Own, clock.Now);
        Assert.True(await Eventually(() => client.HasData, TestWait.GenerousMs), "the first snapshot never arrived");
        Assert.Equal(1, client.Sequence);
        await Task.Delay(300);   // the server is now waiting for its re-send

        server.Publish(new[] { new SensorInfo("/a", "hw", "A", "Load", 2f, "%") });
        Assert.True(await Eventually(() => client.Sequence == 2, 5000), "a new snapshot waited for the next re-send");
        Assert.Equal(2f, client.Snapshot[0].Value);
    }

    [Fact]
    public void M8_the_client_reads_the_numbered_line_and_the_older_bare_list()
    {
        var line = PipeSensorClient.Parse("{\"Seq\":7,\"AgeMs\":1200,\"Sensors\":[{\"Id\":\"/a\",\"Hardware\":\"hw\",\"Name\":\"A\",\"Type\":\"Load\",\"Value\":null,\"Unit\":\"%\"}]}");
        Assert.NotNull(line);
        Assert.Equal(7, line!.Value.Seq);
        Assert.Equal(1200, line.Value.AgeMs);
        Assert.Null(Assert.Single(line.Value.Sensors).Value);

        var legacy = PipeSensorClient.Parse("[{\"Id\":\"/a\",\"Hardware\":\"hw\",\"Name\":\"A\",\"Type\":\"Load\",\"Value\":3,\"Unit\":\"%\"}]");
        Assert.Equal(0, legacy!.Value.AgeMs);
        Assert.Equal(3f, Assert.Single(legacy.Value.Sensors).Value);

        Assert.Equal(0, PipeSensorClient.Parse("{\"Seq\":1,\"AgeMs\":-5,\"Sensors\":[]}")!.Value.AgeMs);   // never newer than now
        Assert.Null(PipeSensorClient.Parse("{\"Seq\":1}"));   // no sensors: not a snapshot
    }

    [Fact]
    public async Task M8_the_hub_falls_back_to_its_own_sensors_when_the_service_feed_stalls()
    {
        var name = PipeName();
        // the feed's age runs on a clock the test moves: live until the test says the service stalled, then stale for good
        var clock = new ManualClock();
        using var server = new SensorPipeServer(name, ServicePipeSecurity.Build(Me), null, TimeSpan.FromSeconds(1), clock.Now);
        server.Start();
        server.Publish(new[] { new SensorInfo("/service", "hw", "S", "Load", 1f, "%") });   // and then nothing new
        var local = Device("local", ("/local", 2f));
        var pipe = new PipeSensorClient(name, TimeSpan.FromMilliseconds(1500), TestPipes.Own, clock.Now);
        using var hub = new SensorHub(pipe, () => new SensorService(() => new[] { local }), NoDrives, TimeSpan.FromMilliseconds(200));

        Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/service"), TestWait.GenerousMs), "the service's feed never arrived");
        clock.Advance(3000);   // the service's sensor loop hangs: no new snapshot for twice the stale time
        Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/local"), TestWait.GenerousMs), "the hub kept showing the stalled service feed as live");
        Assert.False(hub.FromService);
    }

    [Fact]
    public async Task CR3_L4_the_hub_keeps_its_snapshot_while_the_values_stay_equal_and_replaces_it_on_a_change()
    {
        // a frame pump compares snapshots by reference: a new list of equal values every 500 ms would redraw twice a second
        var local = Device("local", ("/local", 2f));
        var pipe = new PipeSensorClient(PipeName(), TimeSpan.FromMilliseconds(1500), TestPipes.Own, new ManualClock().Now);   // no service
        using var hub = new SensorHub(pipe, () => new SensorService(() => new[] { local }), NoDrives, TimeSpan.FromMilliseconds(50));

        Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/local"), TestWait.GenerousMs), "the local sensors never arrived");
        var first = hub.Snapshot;
        await Task.Delay(1600);   // three merges and a local update with the same value
        Assert.Same(first, hub.Snapshot);

        local.List[0] = local.List[0] with { Value = 3f };
        Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/local" && s.Value == 3f), TestWait.GenerousMs), "a changed value never arrived");
        Assert.NotSame(first, hub.Snapshot);
    }

    // ---- one failing device ------------------------------------------------------------------------------------------

    [Fact]
    public void M8_one_failing_device_does_not_freeze_the_others()
    {
        var good = Device("gpu", ("/gpu/load", 10f));
        var bad = Device("ec", ("/ec/fan", 900f));
        bad.OnUpdate = () => throw new InvalidOperationException("EC read failed");
        var badChild = Device("sub", ("/mb/sub/temp", 40f));
        badChild.OnUpdate = () => throw new IOException("SMBus busy");
        var board = Device("mb", ("/mb/temp", 30f));
        board.Kids.Add(badChild);
        using var service = new SensorService(() => new[] { bad, good, board });

        var ex = Record.Exception(service.Update);
        Assert.Null(ex);   // before: the whole update threw and the old list stayed (every sensor frozen)
        good.List[0] = good.List[0] with { Value = 20f };
        service.Update();

        var byId = service.Snapshot.ToDictionary(s => s.Id, s => s.Value);
        Assert.Equal(20f, byId["/gpu/load"]);       // the others keep updating
        Assert.Equal(30f, byId["/mb/temp"]);
        Assert.True(byId.ContainsKey("/ec/fan"));   // the failing device's sensors stay known, with no value
        Assert.Null(byId["/ec/fan"]);
        Assert.Null(byId["/mb/sub/temp"]);
    }

    [Fact]
    public void M8_a_device_that_fails_at_start_does_not_stop_the_service_sensors()
    {
        var good = Device("gpu", ("/gpu/load", 10f));
        var bad = Device("ec", ("/ec/fan", 900f));
        bad.OnUpdate = () => throw new InvalidOperationException("EC read failed");
        var service = new SensorService(() => new[] { bad, good });

        LocalSensorSource? source = null;
        var ex = Record.Exception(() => source = new LocalSensorSource(service, NoDrives));   // before: the constructor threw, so the service had no sensors at all
        using var _ = source;
        Assert.Null(ex);
        Assert.Contains(source!.HardwareSnapshot, s => s.Id == "/gpu/load" && s.Value == 10f);
    }

    [Fact]
    public void M8_a_failing_device_is_logged_once_a_minute_not_every_second()
    {
        var log = new List<string>();
        long now = 0;
        var bad = Device("ec", ("/ec/fan", 900f));
        bad.OnUpdate = () => throw new InvalidOperationException("EC read failed");
        using var service = new SensorService(() => new[] { bad }, log: log.Add, nowMs: () => now);

        for (int i = 0; i < 30; i++) { service.Update(); now += 1000; }   // 30 s of failures
        Assert.Single(log);
        Assert.Contains("ec", log[0]);
        Assert.Contains("EC read failed", log[0]);
        for (int i = 0; i < 40; i++) { service.Update(); now += 1000; }   // past the minute: one more line, with the count
        Assert.Equal(2, log.Count);
        Assert.Contains("repeated", log[1]);
    }

    [Fact]
    public async Task M8_a_sensor_loop_whose_updates_fail_publishes_nothing_new()
    {
        int calls = 0;
        var hw = Device("cpu", ("/cpu", 1f));
        var service = new SensorService(() => Interlocked.Increment(ref calls) == 1 ? new[] { hw } : throw new InvalidOperationException("hardware list changed"));
        using var source = new LocalSensorSource(service, NoDrives);
        int updated = 0;
        source.Updated += () => Interlocked.Increment(ref updated);

        Assert.True(await Eventually(() => Volatile.Read(ref calls) >= 3, 5000), "the loop stopped trying");
        Assert.Equal(0, updated);   // nothing new is published, so the pipe's clients see the snapshot age
        Assert.Contains(source.HardwareSnapshot, s => s.Id == "/cpu");
    }

    // ---- shutdown order: cancel, wait for the loop, then close ----------------------------------------------------------

    /// <summary>
    /// A device whose second and later updates block until <c>release</c> is set; <c>Blocked</c> is set once an update is waiting
    /// there (a signal, not a poll of <c>Inside</c>, which a busy machine could miss); closing records whether an update was running.
    /// </summary>
    private static (FakeHw Hw, ManualResetEventSlim Release, ManualResetEventSlim Blocked, Func<bool> ClosedDuringUpdate, Func<int> Closes, Action Close) Blocking()
    {
        var release = new ManualResetEventSlim(false);
        var blocked = new ManualResetEventSlim(false);
        var hw = Device("cpu", ("/cpu", 1f));
        hw.OnUpdate = () => { if (hw.Updates > 1) Block(blocked, release); };
        bool during = false; int closes = 0;
        void Close() { if (hw.Inside) during = true; Interlocked.Increment(ref closes); }
        return (hw, release, blocked, () => during, () => closes, Close);
    }

    /// <summary>A slow update: says it is inside, then waits for the test (bounded, so a failed test does not leave it waiting for ever).</summary>
    private static void Block(ManualResetEventSlim blocked, ManualResetEventSlim release) { blocked.Set(); release.Wait(TestWait.Generous); }

    [Fact]
    public async Task Nit_the_sensor_service_itself_never_closes_during_an_update()
    {
        var (hw, release, blocked, closedDuringUpdate, closes, close) = Blocking();
        hw.OnUpdate = () => Block(blocked, release);
        var service = new SensorService(() => new[] { hw }, close);
        var update = Task.Run(service.Update);
        Assert.True(blocked.Wait(TestWait.Generous), "the update never started");

        Assert.False(service.Dispose(TimeSpan.FromMilliseconds(200)));   // busy: not closed now...
        Assert.Equal(0, closes());
        release.Set();
        await update.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, closes());                                       // ...but by the update, as it ended
        Assert.False(closedDuringUpdate());

        service.Update();   // after Dispose: nothing is read any more
        Assert.Equal(1, hw.Updates);
        Assert.True(service.Dispose(TimeSpan.Zero));
        Assert.Equal(1, closes());
    }

    [Fact]
    public async Task Nit_the_local_source_never_closes_the_sensors_while_its_loop_is_updating()
    {
        var (hw, release, blocked, closedDuringUpdate, closes, close) = Blocking();
        var source = new LocalSensorSource(new SensorService(() => new[] { hw }, close), NoDrives);
        Assert.True(blocked.Wait(TestWait.Generous), "the loop never started its second update");

        var dispose = Task.Run(source.Dispose);
        await Task.Delay(400);
        release.Set();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await TestWait.Until(() => closes() > 0), "the sensors were never closed");
        Assert.False(closedDuringUpdate(), "LibreHardwareMonitor was closed while the loop was inside Update()");
        Assert.Equal(1, closes());
    }

    [Fact]
    public async Task Nit_the_hub_never_closes_its_local_sensors_while_its_loop_is_updating()
    {
        var (hw, release, blocked, closedDuringUpdate, closes, close) = Blocking();
        hw.OnUpdate = () => Block(blocked, release);   // the hub's first update already blocks
        var pipe = new PipeSensorClient(PipeName(), trustedOwners: TestPipes.Own);   // nobody serves it: local sensors
        var hub = new SensorHub(pipe, () => new SensorService(() => new[] { hw }, close), NoDrives, TimeSpan.FromMilliseconds(50));
        Assert.True(blocked.Wait(TestWait.Generous), "the hub never started reading its local sensors");

        var dispose = Task.Run(hub.Dispose);
        await Task.Delay(400);
        release.Set();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await TestWait.Until(() => closes() > 0), "the local sensors were never closed");
        Assert.False(closedDuringUpdate(), "LibreHardwareMonitor was closed while the hub's loop was inside Update()");
    }

    [Fact]
    public async Task Nit_local_sensors_the_hub_opens_while_it_is_disposed_are_closed()
    {
        var opening = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        int closes = 0;
        var pipe = new PipeSensorClient(PipeName(), trustedOwners: TestPipes.Own);
        var hub = new SensorHub(pipe, () =>
        {
            opening.Set();
            release.Wait(TestWait.Generous);   // LibreHardwareMonitor takes seconds to open
            return new SensorService(() => new[] { Device("cpu", ("/cpu", 1f)) }, () => Interlocked.Increment(ref closes));
        }, NoDrives, TimeSpan.FromMilliseconds(50));
        Assert.True(opening.Wait(TestWait.Generous), "the hub never opened its local sensors");

        var dispose = Task.Run(hub.Dispose);
        await Task.Delay(200);
        release.Set();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await TestWait.Until(() => closes > 0), "sensors opened during Dispose were never closed (the driver stays open)");
    }

    [Fact]
    public async Task The_hub_tries_its_local_sensors_again_after_they_fail_to_open()
    {
        int opens = 0;
        var pipe = new PipeSensorClient(PipeName(), trustedOwners: TestPipes.Own);   // no service
        using var hub = new SensorHub(pipe, () =>
        {
            if (Interlocked.Increment(ref opens) == 1) throw new InvalidOperationException("driver busy");
            return new SensorService(() => new[] { Device("cpu", ("/cpu", 1f)) });
        }, NoDrives, TimeSpan.FromMilliseconds(50));

        Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/cpu"), 5000),
            "one failure to open the local sensors stopped them for good");
    }
}
