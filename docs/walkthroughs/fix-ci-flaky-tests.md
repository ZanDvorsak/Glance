# CI flaky tests: a walkthrough of the "two threads are not enough" fix

This walkthrough is for a mid-level developer. It explains why the suite passed on a 16-core PC but failed now and then on
GitHub's 2-core runner, on commits that only changed docs, each time on a different test, and what was changed so it does not.

**The change:** branch `claude/fix-ci-flaky-tests` on top of `main` `888e874`.
**Files:** `src/Glance.Core/Sensors/{SensorHub,LocalSensorSource}.cs`, `src/Glance.Core/Control/ControlPipeClient.cs`;
`src/Glance.Tests/TestTiming.cs` (the pool floor), the new `PipeHangUpTests.cs`, and `SensorFeedTests.cs`, `SensorFeedReviewTests.cs`,
`FfmpegReviewFixTests.cs`, `ImporterAndRendererTests.cs`, `ReviewFixTests.cs`.
**Review:** `docs/reviews/review-fix-ci-flaky-tests.md`.

---

## 1. What the CI logs showed

Seven of the last 32 runs failed. Four of them are not flakes at all: the 28 Nov runs ran before two fixes merged later that day
(`fix-elevated-pipe-owner`, so `DisplayServiceTests`/`UiThread*Tests` refused the elevated runner's own pipes, and the first
`fix-flaky-tests`). The other three are the real problem:

| Run | Test | Message |
|---|---|---|
| 48340654868, 48910064956 | `FfmpegLookupTests.Rejected_handlers_run_outside_the_lookup_lock` | `Reset()` on another thread was blocked |
| 48906883974 | `SensorFeedReviewTests.Nit_disposing_the_hub_never_waits_for_its_local_sensors` | the hub never started reading (after 48 s, with a 4 s deadline) |

The same logs have a second symptom: tests that do almost nothing took 20 to 46 s. `UiThreadReviewFixTests.L1_a_task_that_succeeds_does_not_call_the_handler`
is three lines: `Task.Run(() => { })`, `await` it, `await Task.Delay(50)`. It took 30 s.

## 2. Two thread budgets, both starting at two

Running the suite locally with `DOTNET_PROCESSOR_COUNT=2` (the runtime then believes it has 2 cores, like the runner) reproduces both
symptoms. Two separate limits are involved.

**The .NET thread pool** starts with one worker thread per core and, once all of them are busy, adds roughly one or two threads a
second. Work queued while it is full waits. A temporary sampler (a thread that queued a tiny item every 100 ms and measured how long it
waited) showed waits of up to 0.9 s, again and again, all through the run. Many tests block a pool thread *on purpose*: a fake display
transfer that hangs, a tray that never answers, a sensor update that takes seconds. The code under test runs that work on the pool,
which is fine for one app with a handful of such jobs, but the test process runs dozens of test classes at once.

**xUnit's own threads.** xUnit 2.5.3 runs tests on a synchronization context with as many threads as cores (`maxParallelThreads`).
Every `await` in an async test resumes on that context. A synchronous test that blocks (a spin-wait, a `Thread.Sleep`, a `.Wait()`)
holds one of the two threads, and every other test's continuation queues behind it. That is the 30 s "three-line" test: it was not
slow, it was waiting for its turn. Raising xUnit's threads to 16 under 2 cores made those durations vanish, and made the hub test fail in
4 s instead: more tests at once meant less pool for each. Neither limit alone explains the failures.

## 3. How each failure happened

**The FFmpeg test** started `Reset` with `Task.Run` and gave it 2 s. With the pool full, the item did not start within 2 s, so the test
reported a lock problem that did not exist.

**The hub test** blocked the hub's first local update on an event (at most 15 s) and polled `hw.Inside` with a 4 s deadline. The hub's
local loop ran on the pool (`Task.Run`, then `Task.Delay`, whose wake-up is also a pool item), so it started late; the test's poll was an
`await` loop, so its continuations queued behind blocking tests. When the poll finally looked, 48 s later, the fake's 15 s wait had
ended and `Inside` was false again.

## 4. The fixes

### 4.1 The test process gets enough pool threads (`TestTiming.cs`)

The module initializer raises the pool's minimum to 32 worker threads (`ThreadPool.SetMinThreads`). Below that number the pool starts
a thread at once instead of waiting; above it, it grows as before. No timeout and no assertion changes. With it, the sampler measured
no wait at all over full runs under 2 cores. This is the fix for the many tests whose fakes block the pool by design.

### 4.2 Blocking sensor loops get their own threads (product)

`SensorHub`'s local loop opens and reads LibreHardwareMonitor in the editor and the tray app; `LocalSensorSource`'s loop reads it every
second in the service. Both block (opening takes seconds, and an update can hang, review L3), and both ran on the pool. Now each runs on
its own background thread, and waits between checks with `_cts.Token.WaitHandle.WaitOne(interval)`, which needs neither a pool thread
nor a timer to wake up:

```csharp
private bool WaitForNextCheck(TimeSpan delay)
{
    if (_checkDelay is null) return !_cts.Token.WaitHandle.WaitOne(delay);
    try { _checkDelay(delay, _cts.Token).GetAwaiter().GetResult(); return true; }   // sync-wait: a test's gate, released by the test; this is the loop's own thread
    catch (OperationCanceledException) { return false; }
}
```

What stays the same: `Dispose` still returns at once (hub) or waits at most `StopWait` (service source); the loop still owns the sensors
and closes them on its way out, never during an update; `Stopped` still completes when the loop has let go (now a
`TaskCompletionSource`). New: an exception that escapes the loop body is caught, because on a raw thread it would end the process.

Tests first: `CI_the_hub_opens_and_reads_its_local_sensors_off_the_thread_pool` and `CI_the_service_reads_its_sensors_off_the_thread_pool`
record `Thread.CurrentThread.IsThreadPoolThread` inside the fake open/update; both failed before the change.

### 4.3 `ControlPipeClient.Send` really stops waiting (product)

The client opened its pipe without `PipeOptions.Asynchronous` and read with `ReadLineAsync()` and no token. On a synchronous pipe that
is a blocking read on a pool thread, which closing the pipe does not end. So after `Send` gave up (reply timeout), the read kept a pool
thread and the connection, one of the tray's four, until the tray answered. A scratch probe showed it: old client, the server never saw
the hang-up; new client (asynchronous pipe, token that fires at the reply timeout), the server saw it 0 ms after the timeout.
`PipeHangUpTests.The_control_client_hangs_up_when_the_tray_does_not_answer_in_time` failed before and passes now. No editor or tray
code calls `Send` today (`TrayLink` replaced it), so this was latent; tests still use it.

`PipeSensorClient` also uses a synchronous pipe, but it passes a token, and .NET cancels a pending synchronous pipe read when the token
fires (a probe test passed on the old code), so it was left alone.

### 4.4 Tests that waited for something transient

A poll with a deadline is safe when its condition, once true, stays true: a late look still sees it. It is not safe when the condition
holds only for a while. Under thread contention, those were the remaining traps:

- `hw.Inside` (true only while the fake update blocks): replaced by a `blocked` event the fake sets before it waits, in
  `SensorFeedReviewTests` (L3, the hub dispose test) and `SensorFeedTests` (the three shutdown-order tests). The fakes now wait
  `TestWait.Generous` instead of 10 to 15 s, so a slow test can no longer outlive the "slow update" it is about.
- `client.HasData` on the real clock (true only for the stale time, 0.8 to 5 s): the five `SensorFeedTests` M8 tests and
  `A_connected_but_silent_sender_is_reported_as_stale` now use the `ManualClock` the earlier fix introduced. Where a test needs the feed
  to go stale, it moves the clock (`clock.Advance(3500)`) instead of sleeping, and the stall test then waits until the server's next
  re-send has actually arrived (`PipeSensorClient.LinesReceived`, internal), because that re-send is what must not count as new.
  A mutation check (client ignores the feed's age) still fails two of them.
- The FFmpeg test runs `Reset` on its own thread and joins it for `TestWait.Generous`. If `Reset` really waited for the lock it would
  never return, so a long wait still tells the two cases apart.

## 5. What was not changed, and why

- **xUnit's thread count.** Raising it shortens the run but adds CPU contention on two cores for the tests that time a UI-thread
  freeze; with the transient polls fixed, the queueing only makes tests look slow. The durations in the log are therefore not a sign of
  slow code.
- **Other short wall-clock windows** (for example `LiveLeaseTests`' 3 s lease window, `TrayDisplayOpenerTests`' 1.5 s retry) poll
  conditions that stay true or use synchronous spins, so a late look is still correct.
- **`TrayLink`, `RemoteFrameDisplay`, `TrayDisplayOpener`** still block a pool thread while they wait, bounded by their timeouts. One of
  each per app is fine; the floor covers the test process.

## 6. How to check it yourself

```powershell
$env:DOTNET_PROCESSOR_COUNT = "2"; dotnet test src/Glance.Tests -c Release; Remove-Item Env:DOTNET_PROCESSOR_COUNT
```

To see the pool wait, comment out `RaiseThreadPoolFloor()` and run the hub and FFmpeg tests in the full suite under 2 cores; the slowest
tests' durations (console logger, `verbosity=normal`) show the xUnit queueing.
