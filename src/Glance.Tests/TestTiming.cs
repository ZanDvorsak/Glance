using System.Runtime.CompilerServices;
using Glance.Core.Storage;

namespace Glance.Tests;

/// <summary>
/// Retry timing for tests. Tests about busy or half-written files do not race real time: they install a
/// <see cref="FakeRetryClock"/> (virtual time; a gate runs at each wait) or, where real threads must race,
/// a <see cref="LongBudgetClock"/>. The shorter default budget below only speeds up incidental retries elsewhere.
/// </summary>
internal static class TestTiming
{
    /// <summary>The real clock's budget in tests (production: one second).</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(400);

#pragma warning disable CA2255 // a module initializer is the simplest way to set this before any test runs
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Init()
    {
        AtomicFile.RetryBudget = Budget;
        RaiseThreadPoolFloor();
    }

    /// <summary>The fewest pool threads the test process starts without waiting (the pool's own floor is the core count).</summary>
    public const int ThreadPoolFloor = 32;

    /// <summary>
    /// The test process runs dozens of test classes at once, and many of them block a pool thread on purpose: a display transfer
    /// that hangs, a tray that never answers, an open that takes seconds (the code under test puts that work on the pool, which is
    /// right for one app but not for fifty tests at once). The pool starts with one thread per core and adds about two a second
    /// after that, so on GitHub's 2-core runner work queued by an unrelated test waited for seconds, and a test that allowed 2 or
    /// 4 s for something to start failed (fix-ci-flaky-tests). Starting threads at once up to this floor removes that wait; it
    /// changes no timeout and nothing a test asserts.
    /// </summary>
    private static void RaiseThreadPoolFloor()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        if (workers < ThreadPoolFloor) ThreadPool.SetMinThreads(ThreadPoolFloor, io);
    }
}

/// <summary>
/// Virtual time for <see cref="AtomicFile"/>'s retry loop: <see cref="Wait"/> moves the clock forward instead of
/// sleeping and then calls <see cref="OnWait"/> with the number of the wait (1, 2, ...). A test uses that as the gate
/// where "the other program" finishes its write or lets go of the file, so the outcome never depends on scheduling.
/// The budget is one second of virtual time (20 waits of 50 ms), and running it out takes no real time.
/// </summary>
internal sealed class FakeRetryClock : RetryClock
{
    private TimeSpan _now;
    public int Waits { get; private set; }
    public Action<int>? OnWait { get; init; }
    public override TimeSpan Budget => TimeSpan.FromSeconds(1);
    public override long Start() => _now.Ticks;
    public override bool Expired(long start) => _now - TimeSpan.FromTicks(start) >= Budget;
    public override void Wait(TimeSpan delay)
    {
        _now += delay;
        Waits++;
        OnWait?.Invoke(Waits);
    }
}

/// <summary>
/// The real clock with a budget far beyond any scheduling delay, for tests where real threads race (a reader during
/// many saves). Waiting only happens while the other thread actually holds the file, so passing runs stay fast; what
/// those tests assert (never a missing or partial file, no lost save) does not depend on timing.
/// </summary>
internal sealed class LongBudgetClock : RetryClock
{
    public override TimeSpan Budget => TimeSpan.FromSeconds(30);
}

/// <summary>
/// A monotonic millisecond clock that only moves when the test says so. Pass <see cref="Now"/> as <c>nowMs</c> to the code under
/// test (the sensor pipe's server and client share one), so ages and timeouts depend on the test's steps, not on how busy the machine is.
/// </summary>
internal sealed class ManualClock
{
    private long _now = 1_000_000;   // any start; never 0, so "age" arithmetic never meets the default of an unset field
    public long Now() => Interlocked.Read(ref _now);
    public void Advance(int milliseconds) => Interlocked.Add(ref _now, milliseconds);
}

/// <summary>
/// Stands in for a loop's <c>Task.Delay</c> so the test decides when each pass of the loop runs (an explicit sync point instead of
/// racing the loop's rhythm). <see cref="Step"/> lets the loop past one wait and returns once it is waiting again, so that pass is done.
/// </summary>
internal sealed class StepGate
{
    private readonly SemaphoreSlim _go = new(0);
    private int _arrived;

    /// <summary>The delay to hand to the code under test.</summary>
    public Task Delay(TimeSpan _, CancellationToken ct) { Interlocked.Increment(ref _arrived); return _go.WaitAsync(ct); }

    /// <summary>How often the loop has reached a wait.</summary>
    public int Arrived => Volatile.Read(ref _arrived);

    /// <summary>True once the loop waits at its first delay (or a later one).</summary>
    public bool WaitUntilWaiting(int arrivals = 1) => SpinWait.SpinUntil(() => Arrived >= arrivals, TestWait.Generous);

    /// <summary>Runs exactly one pass of the loop: lets it past the wait it is in and waits until it reaches the next one.</summary>
    public void Step()
    {
        int n = Arrived;
        _go.Release();
        if (!SpinWait.SpinUntil(() => Arrived > n, TestWait.Generous)) throw new TimeoutException("the loop never came back to its wait");
    }
}

/// <summary>Deadlines for waits that are sync points, not part of what a test checks: long enough that only a real hang reaches them.</summary>
internal static class TestWait
{
    public static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);
    public const int GenerousMs = 30_000;

    /// <summary>Polls <paramref name="condition"/> until it holds or the (generous) deadline passes.</summary>
    public static async Task<bool> Until(Func<bool> condition, int milliseconds = GenerousMs)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until) { if (condition()) return true; await Task.Delay(20).ConfigureAwait(false); }
        return condition();
    }
}
