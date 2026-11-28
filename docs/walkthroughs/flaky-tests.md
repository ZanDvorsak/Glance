# Flaky tests: a walkthrough of the "tests fail under load" fix

This walkthrough is for a mid-level developer. It explains why about twenty tests passed on a quiet PC but failed when the machine
was busy (three of them on GitHub's CI runner), and the patterns that made them deterministic without making them check less.
It also covers the one real product bug the flaky tests found: a theme read that failed while a save replaced the file.

**The change:** branch `claude/fix-flaky-tests-8adfca`, commits `4e91259` (the `AtomicFile` fix) and `01a5442` (tests and small
internal hooks), on top of `main` `612633c` (2.0.0).
**Files:** `src/Glance.Core/Storage/AtomicFile.cs`; internal hooks in `Sensors/{PipeSensorClient,SensorPipeServer,SensorHub}.cs`,
`Display/{DisplayPusher,PusherSlot}.cs`, `Control/ControlPipeClient.cs`; the helpers in `src/Glance.Tests/TestTiming.cs`; and about
fifteen test files.
**Author's note (with every test, cause and measurement):** `docs/design/fix-flaky-tests.md`. **Independent review:** `docs/reviews/review-flaky-tests.md`.

---

## 1. Why a test fails only when the machine is busy

A test is flaky under load when it quietly assumes **how fast something happens**. On a quiet 16-core PC a pipe connects in a millisecond,
a thread starts at once and `Task.Delay(200)` takes about 200 ms. With several test suites and busy loops on the same cores (or on
GitHub's 4-vCPU runner), any of those can take a second or more, because the thread is simply not scheduled.

Every failure in this change was one of four shapes:

| Shape | Example before the fix | What load does to it |
|---|---|---|
| **A real clock inside the rule under test** | the sensor feed counts as stale 2 s after `Publish`, on `Environment.TickCount64` | a slow connect makes the first snapshot already "stale" when it arrives: "the client never received data" |
| **A sleep standing in for an event** | `await Task.Delay(300); // the old tray's connection is gone now` | after 300 ms it may not be gone yet |
| **A race between two loops** | a publisher on 200 ms delays vs. the hub's 1 s checks | one 2.1 s gap can cover two checks instead of one |
| **A stopwatch around more than the code under test** | `Assert.True(o.Took < 1 s)` around creating, running and joining a thread | the thread's own start-up and join are timed too |

The rule the fix follows: **a test may measure time only when time is the thing it checks.** Everywhere else, time is replaced by an
explicit step (a clock the test moves, a gate the test opens, a signal the code sends).

## 2. Pattern 1: a clock the test moves

The sensor pipe decides staleness by comparing "now" with when the service read the snapshot. Before, both ends used
`Environment.TickCount64` directly. Now each has an **internal** constructor that takes `Func<long> nowMs`; the public constructor passes
`null`, which means the real clock (`PipeSensorClient.cs`):

```csharp
internal PipeSensorClient(string? pipeName, TimeSpan? staleAfter, IEnumerable<SecurityIdentifier>? trustedOwners, Func<long>? nowMs)
{
    ...
    _now = nowMs ?? (() => Environment.TickCount64);
    Task.Run(Loop);
}

public bool HasData
{
    get { lock (_lock) return _snapshot.Count > 0 && _now() - _lastUpdateMs < _staleAfterMs; }
}
```

The test helper is tiny (`TestTiming.cs`):

```csharp
internal sealed class ManualClock
{
    private long _now = 1_000_000;   // never 0, so "age" arithmetic never meets the default of an unset field
    public long Now() => Interlocked.Read(ref _now);
    public void Advance(int milliseconds) => Interlocked.Add(ref _now, milliseconds);
}
```

Server and client **share one clock**. With a frozen clock, a snapshot's age is always 0 however long the machine takes to connect, so in
`A_client_receives_what_the_server_publishes_and_drops_it_when_the_server_stops` "no data" can only mean one thing: the client dropped the
snapshot because the server went away. That is exactly the rule the test is named after, and it is now the only way the last assert can pass.

When a test is *about* staleness, it moves the clock itself, so "stale" is a step, not a race (`SensorFeedTests.M8_the_hub_falls_back…`):

```csharp
Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/service"), TestWait.GenerousMs), "the service's feed never arrived");
clock.Advance(3000);   // the service's sensor loop hangs: no new snapshot for twice the stale time
Assert.True(await Eventually(() => hub.Snapshot.Any(s => s.Id == "/local"), TestWait.GenerousMs), "the hub kept showing the stalled service feed as live");
```

The tray's live-theme lease already had a clock parameter (`TrayLiveHost(..., Func<TimeSpan>? clock, ...)`); `Nit_status_from_the_editor_keeps_its_live_theme`
now uses it and calls `Expire()` itself after every `STATUS`, so a `STATUS` that did not renew the lease ends it for sure instead of only
when a timer tick happens to land:

```csharp
clock.Advance(0.4);   // two of these without a renewal outlast the 0.6 s lease
Assert.StartsWith("OK", await link.SendAsync(ControlCommand.Status));
tray.Host.Expire();
```

Note the test's `Clock` became thread safe (`Interlocked` on ticks): the tray's timer thread reads it while the test thread moves it.

Real-clock staleness is still covered by tests that did not flake (`SensorFeedTests.cs:117-140`), so production's default clock is not untested.

## 3. Pattern 2: a step gate instead of a loop's rhythm

`SensorHub` checks the feed once a second and switches to its own sensors only after **two** checks in a row disagree (`SwitchAfterChecks`,
review L4). The L4 test wants "a gap that is stale at exactly one check". With a real 1 s rhythm and real 2.1 s gaps, load could make one
gap cover two checks.

The hub now takes the delay it waits with as an internal parameter (`SensorHub.cs`, default `Task.Delay`):

```csharp
_checkDelay = checkDelay ?? Task.Delay;
...
try { await _checkDelay(CheckInterval, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
```

The test passes a `StepGate`, whose `Delay` blocks until the test calls `Step()`. `Step()` lets the loop run **one** pass and returns only
when the loop is back at its next wait, so the pass is finished:

```csharp
public Task Delay(TimeSpan _, CancellationToken ct) { Interlocked.Increment(ref _arrived); return _go.WaitAsync(ct); }

public void Step()
{
    int n = Arrived;
    _go.Release();
    if (!SpinWait.SpinUntil(() => Arrived > n, TestWait.Generous)) throw new TimeoutException("the loop never came back to its wait");
}
```

With a shared clock as well, the test reads like the scenario it describes:

```csharp
clock.Advance(2100);       // the service's loop is late: no new snapshot for 2.1 s (stale time 1.5 s)
Assert.False(pipe.HasData, "the gap is not stale, so the test proves nothing");
checks.Step();             // one check sees the stale feed
Publish();                 // the next snapshot comes before the following check
Assert.True(await Eventually(() => pipe.Sequence == published && pipe.HasData, TestWait.GenerousMs), "the snapshot after the gap never arrived");
checks.Step();             // and that check sees it live again
```

Two habits worth copying: the `Assert.False(pipe.HasData, "...proves nothing")` line guards the test's own setup, and the author's mutation
check (`SwitchAfterChecks = 1`) confirms the test still fails when the product rule breaks.

## 4. Pattern 3: signals instead of sleeps

A `Task.Delay` in a test usually means "by now, X has happened". Under load it has not. The fix is to make X observable and wait for it,
with a **generous** deadline that only a real hang reaches (`TestWait.Generous` = 30 s):

- **Sync points from the product.** `PipeSensorClient.AttemptsEnded` (internal) counts finished connection attempts, so "the squatted client
  got nothing" is checked only after it has really tried the pipe twice, not "after 1.5 s, which may have been zero tries".
- **Sync points from the fakes.** `FakeTray.ClosedConnections` replaces "`Task.Delay(300)`, the old connection is gone".
  `FakeDisplay.BlitGate` holds a transfer until the test opens it, so "a transfer is under way" is a state, not a duration.
- **Signals from inside the code under test.** In `M1_closing_while_an_open_is_still_running…` the old "started" event was set *before*
  `TryOpen`'s power check, so `Quit` could win and nothing opened. Now the opener signals from inside and waits for the test:

```csharp
var slot = new PusherSlot(power, () => { inOpen.Set(); finishOpen.Wait(TestWait.Generous); return opener.Open(); }) { QuickStop = TestWait.Generous };
_ = queue.Run(() => slot.TryOpen(out _));
Assert.True(inOpen.Wait(TestWait.Generous), "the open never started");

power.Handle(PowerEvent.Quit);
var exit = slot.ReleaseOnExit(queue);
Assert.False(exit.IsCompleted, "the exit blank did not wait for the open still running");
finishOpen.Set();
```

  The new `Assert.False(exit.IsCompleted, …)` checks the ordering directly, which the old version only implied.
- **"At once" without a clock.** `M5_a_closed_link_answers_at_once_with_no_reply` used a 500 ms stopwatch around an `await`, which also
  timed the thread pool's continuation. "At once" now means the task is already complete when `SendAsync` returns:

```csharp
var reply = link.SendAsync(ControlCommand.Status);
Assert.True(reply.IsCompleted, "a closed link queued the command instead of answering at once");
Assert.Null(await reply);
```

## 5. Pattern 4: time only what you mean, or record the number instead

Some rules really are about time: "a power-event blank never waits longer than Windows allows". A stopwatch over that also times the
scheduler, and once read 2.0 s on a 1.5 s budget. The fix records **the timeout the code asked for** through a new internal hook on
`DisplayPusher` (`null` in production, so `Stop` still calls `_task.Wait(timeout)`):

```csharp
internal Func<Task, TimeSpan, bool>? WaitForLoop { get; set; }
...
try { finished = WaitForLoop is { } wait ? wait(_task, timeout) : _task.Wait(timeout); }
```

```csharp
var asked = TimeSpan.MaxValue;
slot.Current!.WaitForLoop = (loop, timeout) => { asked = timeout; return loop.Wait(timeout); };
...
Assert.True(asked <= PowerBlank.OwnerBudgetFor(e), $"waited up to {asked.TotalMilliseconds} ms for a stuck transfer");
```

The wait is still real; only the assertion changed from "how long did it take" to "how long was it allowed to take". Because
`PowerBlank.Run` passes what is left of the budget after its lock wait, this still catches an owner that asks for too much
(the author's mutation "owner budget = Windows' budget + 1 s" fails both power tests).

Where a stopwatch stays, it is narrowed to the code under test (`TrayDisplayOpenerTests`): it now covers only the two `Start` calls, not
the UI-like thread's start-up and join, and a new check proves the open was still held by its gate when the UI thread finished.

For the editor's 800 ms pipe timeouts, tests that are about the reply (not the timeout) use a new internal overload,
`ControlPipeClient.Send(pipe, command, connectMs, replyMs)`. `UiThreadDeadlockTests` uses 6 s, still under its 8 s watchdog, so a real
deadlock still fails.

## 6. The product bug: a read during a save

`AtomicFile` saves by writing a temp file and renaming it over `theme.json` (POSIX rename, or `MoveFileEx`). Readers use
`ReadWithRetry`, which retried sharing violations and half-written JSON for 1 s but failed **at once** on "file not found" and
"access denied". Under load, `A_theme_reader_during_many_saves_never_sees_the_file_missing_or_partial` caught a reader seeing exactly those:
for a moment during the rename, Windows can show no file, or the old file "delete pending", which it reports as access denied.
In the product, that means the tray could fail to load a theme the editor was saving at the same moment.

The fix tries those two errors a few more times, but **not** for the whole budget, so a file that is really missing still fails fast
(the editor reads on its UI thread, review L3):

```csharp
public static T ReadWithRetry<T>(Func<T> read)
{
    int midReplace = 0;
    return Retry(read, ex => IsSharingOrLock(ex) || ex is JsonException || (MaybeMidReplace(ex) && ++midReplace <= MidReplaceRetries));
}

internal const int MidReplaceRetries = 3;
private static bool MaybeMidReplace(Exception ex) => ex is FileNotFoundException or UnauthorizedAccessException;
```

Details worth noticing:

- The counter is a local, so each read gets its own three tries, and only missing/denied errors use them up.
- `DirectoryNotFoundException` is not in the list, so a missing theme folder (first run) still fails at once.
- The worst case for a really missing file is 3 × 50 ms = 150 ms.

**Proof** (the project's "prove bugs" rule): the new tests use the fake `RetryClock`, so they are exact and fast.

```csharp
value = AtomicFile.ReadWithRetry(() => ++calls switch
{
    1 when seen == "missing" => throw new FileNotFoundException("mid-swap", "theme.json"),
    1 => throw new UnauthorizedAccessException("Access to the path 'theme.json' is denied."),
    _ => "the new file",
});
Assert.Equal("the new file", value);
Assert.Equal(1, fake.Waits);
```

With `ReadWithRetry` set back to the 612633c rule, these and the "really missing" test fail (4 failed, 38 passed in `AtomicSave*`);
on the branch all 42 pass. Two older guards changed on purpose and say why: `A_theme_read_of_a_missing_file_fails_at_once` now expects
3 short waits, and "access denied" left the "fails at once" list.

Still open (in the author's note): under very heavy load, a save's *rename* once stayed "access denied" for 30 s+, probably an antivirus or
indexer holding the file. That is the writer's side and is not fixed here.

## 7. How to check a de-flaked test is still a test

A flaky test is easy to "fix" by making it check nothing. This change used three checks you can reuse:

1. **Generous deadlines only on sync points.** A 30 s wait for "the snapshot arrived" is fine; it is not the rule under test. A 30 s wait on
   the thing being measured would be a loosened assert.
2. **Setup guards.** Lines like "the gap is not stale, so the test proves nothing" fail loudly if a rewrite makes the scenario impossible.
3. **Mutation checks.** Break the product rule on purpose and make sure the rewritten test fails. The author did this for every rewritten
   test (list in `docs/design/fix-flaky-tests.md`).

## 8. What the review found

Short version (details in `docs/reviews/review-flaky-tests.md`):

- The working-display power test takes its call count *after* cancelling the loop, which leaves a small race of its own (L1).
- With `QuickStop` made generous in the M1 test, nothing pins the 2 s default any more (L2).
- A few other tests still race the 800 ms pipe timeouts (L3), and the writer-side "access denied" stays open (L4).
- Nits: one test name ("fails at once") is no longer true, the 150 ms cost on the editor's UI thread for a missing theme, and a fake tray that
  is not disposed on failure.
