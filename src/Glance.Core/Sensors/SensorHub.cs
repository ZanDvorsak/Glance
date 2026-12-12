using System.Diagnostics;

namespace Glance.Core.Sensors;

/// <summary>
/// The one sensor source of a user-side process (the editor and the tray app). It uses the Glance service's feed when it
/// arrives (full CPU and motherboard data, read by the service as SYSTEM) and otherwise reads the basic sensors itself,
/// without administrator rights. Drive-space sensors come from Windows in both cases. A feed whose snapshots stop changing
/// counts as gone (<see cref="PipeSensorClient.HasData"/>), so a stalled service falls back to the local sensors (review M8).
/// </summary>
public sealed class SensorHub : ISensorSource, IDisposable
{
    private readonly PipeSensorClient _pipe;
    private readonly CancellationTokenSource _cts = new();
    private volatile SensorService? _local;
    private volatile IReadOnlyList<SensorInfo> _merged = Array.Empty<SensorInfo>();
    private List<SensorInfo> _drives = new();
    private long _drivesAt;
    private readonly Func<SensorService> _openLocal;
    private readonly Func<List<SensorInfo>> _readDrives;
    private readonly TimeSpan _firstWait;
    private readonly Func<TimeSpan, CancellationToken, Task>? _checkDelay;
    private readonly TaskCompletionSource _localStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    /// <param name="pipe">Tests pass their own client; the default reads <see cref="PipeSensorClient.PipeName"/> from the service.</param>
    public SensorHub(PipeSensorClient? pipe = null) : this(pipe, () => new SensorService(), DriveSensors.Read, TimeSpan.FromMilliseconds(1500)) { }

    /// <summary>Tests: fake local sensors and drives (no real sensor is read), and a shorter wait for the service's feed.</summary>
    /// <param name="checkDelay">
    /// Tests: how the local loop waits before its first check and between checks (default: a wait on the hub's cancellation, on
    /// the loop's own thread). A test passes a gate here so it decides exactly when each check runs, instead of racing the 1 s rhythm.
    /// </param>
    internal SensorHub(PipeSensorClient? pipe, Func<SensorService> openLocal, Func<List<SensorInfo>> readDrives, TimeSpan firstWait,
        Func<TimeSpan, CancellationToken, Task>? checkDelay = null)
    {
        _pipe = pipe ?? new PipeSensorClient();
        _openLocal = openLocal;
        _readDrives = readDrives;
        _firstWait = firstWait;
        _checkDelay = checkDelay;
        _ = Task.Run(MergeLoop);
        // its own thread, not the pool: opening and reading LibreHardwareMonitor block (seconds with a slow driver), and on a
        // 2-core PC the pool starts with 2 threads that the pipes and timers need too (fix-ci-flaky-tests)
        new Thread(LocalLoop) { IsBackground = true, Name = "Glance local sensors" }.Start();
    }

    /// <summary>True while the Glance service's feed arrives (all sensors).</summary>
    public bool FromService => _source switch { Service => true, Local => false, _ => _pipe.HasData };

    /// <summary>Hardware sensors (from the service or local reading) plus drive-space sensors from Windows.</summary>
    public IReadOnlyList<SensorInfo> Snapshot => _merged;
    public void Update() { }

    public string Status => FromService
        ? $"Sensors: Glance service ({Snapshot.Count})"
        : _local is null ? "Sensors: starting..." : $"Sensors: limited, service not running ({Snapshot.Count})";

    /// <summary>The hub changes between the service's feed and its own sensors only after this many checks in a row (1 s apart) disagree (review L4).</summary>
    public const int SwitchAfterChecks = 2;

    /// <summary>Time between two checks of the feed (and two reads of the local sensors).</summary>
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    private const int Undecided = 0, Service = 1, Local = 2;
    private volatile int _source = Undecided;
    private int _streak;   // checks in a row that disagreed with _source (local loop only)

    /// <summary>
    /// One check of the feed: the first decides at once; after that the source changes only when <see cref="SwitchAfterChecks"/>
    /// checks in a row disagree. A feed that is stale for a moment (the first second after a resume, one slow service update)
    /// then never makes this process open LibreHardwareMonitor and close it again.
    /// </summary>
    private int Choose(bool feedLive)
    {
        int want = feedLive ? Service : Local;
        if (_source == Undecided || want == _source) { _source = want; _streak = 0; }
        else if (++_streak >= SwitchAfterChecks) { _source = want; _streak = 0; }
        return _source;
    }

    private void Merge()
    {
        var baseList = _source switch
        {
            Service => _pipe.Snapshot,
            Local => _local?.Snapshot ?? Array.Empty<SensorInfo>(),
            _ => _pipe.HasData ? _pipe.Snapshot : Array.Empty<SensorInfo>(),
        };
        if (Environment.TickCount64 - _drivesAt > 5000) { _drives = _readDrives(); _drivesAt = Environment.TickCount64; }
        var next = baseList.Concat(_drives).ToList();
        if (!SameReadings(_merged, next)) _merged = next;   // equal values: keep the old list, so a frame pump sees "nothing changed" (review L4)
    }

    /// <summary>
    /// True when both lists hold the same sensors with the same values in the same order (records compare by value; NaN equals
    /// NaN). The hub then keeps its old snapshot, so readers that compare snapshots by reference (the on-screen outputs'
    /// <c>RenderGate</c>) only redraw for a real change.
    /// </summary>
    public static bool SameReadings(IReadOnlyList<SensorInfo> a, IReadOnlyList<SensorInfo> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }

    private async Task MergeLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { Merge(); } catch (Exception ex) { Debug.WriteLine("Sensor merge failed: " + ex.Message); }
            try { await Task.Delay(500, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Waits on the local loop's thread; false once the hub is disposed. The default waits on the token itself, so the loop needs
    /// neither the thread pool nor a timer to wake up.
    /// </summary>
    private bool WaitForNextCheck(TimeSpan delay)
    {
        if (_checkDelay is null) return !_cts.Token.WaitHandle.WaitOne(delay);
        try { _checkDelay(delay, _cts.Token).GetAwaiter().GetResult(); return true; }   // sync-wait: a test's gate, released by the test; this is the loop's own thread
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>
    /// Opens, reads and closes the local sensors, on its own thread. It owns them: they are closed here, on the way out, so they
    /// are never closed while an update runs, and sensors opened while the hub is disposed are closed too. One failure only skips a second.
    /// </summary>
    private void LocalLoop()
    {
        try
        {
            if (!WaitForNextCheck(_firstWait)) return;   // give the service's feed a moment to arrive first
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    if (Choose(_pipe.HasData) == Service)
                    {
                        if (_local is { } l) { _local = null; l.Dispose(); }
                    }
                    else
                    {
                        _local ??= _openLocal();
                        if (_cts.IsCancellationRequested) return;
                        _local.Update();
                    }
                }
                catch (Exception ex) { Debug.WriteLine("Local sensors failed: " + ex.Message); }   // try again in a second
                if (!WaitForNextCheck(CheckInterval)) return;
            }
        }
        catch (Exception ex) { Debug.WriteLine("Local sensor loop failed: " + ex.Message); }   // a thread's exception would end the process
        finally
        {
            try { if (_local is { } l) { _local = null; l.Dispose(); } }
            catch (Exception ex) { Debug.WriteLine("Closing the local sensors failed: " + ex.Message); }
            _localStopped.TrySetResult();
        }
    }

    /// <summary>Ends when the local loop has let go of its sensors (after <see cref="Dispose"/>). Tests and shutdown code may wait on it, with a timeout.</summary>
    public Task Stopped => _localStopped.Task;

    /// <summary>
    /// Cancels the loops and returns at once: the editor and the tray app call this on their UI threads (review M7). The local
    /// loop closes its sensors on its way out, off the UI thread, and never during an update; sensors it is still opening are
    /// closed as soon as they are open.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        _pipe.Dispose();
    }
}
