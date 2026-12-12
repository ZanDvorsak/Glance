# Review: tests that fail on GitHub's 2-core runner (fix-ci-flaky-tests)

- **Verdict:** merge after one CI run on the branch. Root cause found and reproduced locally. The product changes are small and tested first, no test checks less than before, and the full suite is green under 16, 2 and 1 cores.
- **Base:** `main` `888e874`. **Branch:** `claude/fix-ci-flaky-tests`. Not pushed, so GitHub CI has not run it yet.
- **Build/tests:** build 0 errors.
  - Before the last small change (the re-send counter, below): 7 full runs passed, 1492/1492 each. Three ran on all 16 cores (~19 s), three with `DOTNET_PROCESSOR_COUNT=2` (~43 s) and one with `DOTNET_PROCESSOR_COUNT=1` (~74 s).
  - After it: 3 more green runs (see "Final runs").
- **Independent read:** a reviewer subagent read the diff without the author's notes and ran the affected classes. Its findings and what was done about each are listed below.

## Root cause

1. **The .NET thread pool.** It starts with one worker per core, then adds about 1–2 threads a second. On the 2-core runner, the many tests whose fakes block a pool thread on purpose made unrelated work wait.
   - Measured locally under 2 cores with a temporary sampler that queues a probe every 100 ms: waits of up to 0.9 s, recurring all through the run.
   - Two failing tests timed things that needed a pool thread: the FFmpeg `Task.Run(f.Reset).Wait(2 s)`, and the hub's `Task.Run` loop plus its `Task.Delay` wake-ups.
2. **xUnit 2.5.3's synchronization context.** It has as many threads as cores, and every `await` in an async test resumes on it. Synchronous tests that block hold those threads, so continuations queue.
   - That is why three-line async tests took 20–46 s on CI.
   - It is also why the hub test's `hw.Inside` poll ran after 48 s: by then the fake's 15 s wait had ended, and the flag was false again.
   - Verified: with `xUnit.MaxParallelThreads=16` under 2 cores the long durations vanished, and the hub test then failed in 4 s on the pool instead.
3. **Not flakes.** The four 28 Nov failures ran before `fix-elevated-pipe-owner` (`e94d9cf`, 20:20 +01) and the first `fix-flaky-tests` (`a40c781`, 22:40 +01). The runs were at 19:38 and 20:37 +01.
   - 46176*: "served by BUILTIN\Administrators" in `DisplayServiceTests`/`UiThread*Tests`.
   - 46182*: `SensorPipeTests`, L4 and M13, which that fix made deterministic.

## Changes

- **Product:**
  - `SensorHub` and `LocalSensorSource` run their blocking LibreHardwareMonitor loops on their own background threads.
  - `ControlPipeClient.Send` opens an asynchronous pipe and cancels its read at the reply timeout.
  - `PipeSensorClient` gains a test-only `LinesReceived` counter.
- **Test harness:** `TestTiming` raises the pool's minimum to 32 worker threads in the test process only.
- **Tests:**
  - Transient conditions are no longer polled against the real clock: a "blocked" signal replaces `hw.Inside`, and `ManualClock` replaces real-clock staleness in five `SensorFeedTests` and `A_connected_but_silent_sender_...`.
  - The FFmpeg test runs `Reset` on its own thread.
  - The T1 source scan accepts the asynchronous flag and still requires `Options` and `Anonymous`.

## Proof (tests first)

- `CI_the_hub_opens_and_reads_its_local_sensors_off_the_thread_pool` and `CI_the_service_reads_its_sensors_off_the_thread_pool` failed on the old code ("opened on a thread-pool thread", "updated on a thread-pool thread") and pass now.
- `PipeHangUpTests.The_control_client_hangs_up_when_the_tray_does_not_answer_in_time` failed on the old `ControlPipeClient` with "kept the connection open after it gave up" after 30 s, and passes now.
  - A scratch probe showed the same: on the old client the server never saw a hang-up; on the new one it saw it 0 ms after the 300 ms timeout.
  - The reviewer repeated both checks on an export of HEAD.
- Mutation: with the client ignoring the feed's `AgeMs`, `M8_a_feed_that_stops_changing...` and `M8_a_client_that_connects_after_the_feed_stalled...` fail.
- Pool sampler under 2 cores, full suite: without the floor, max wait 0.88 s, 8 and 15 samples over 500 ms in two runs. With the floor, 0 in both runs.

## Findings

- **Medium M1 (reviewer, partly disputed)** — `PipeSensorClient` also opens its pipe synchronously, so every connected client keeps a pool thread blocked in its read, and every client with no server spends about 1 s of every 2 in `ConnectAsync`, which runs on a pool thread (`PipeSensorClient.cs:63-67`).
  - The reviewer also said the token cannot cancel that read. That is not what I saw. A test that disposed a client stuck in its read passed on the old code: .NET cancels a pending synchronous pipe read when a token is passed. So this costs a pool thread but is not a hang.
  - Not changed here, because there is no failing test to show for it. → Follow-up: switch it to `PipeOptions.Asynchronous`, like `TrayLink`.
- **Medium M2 (reviewer)** — Short real-clock deadlines remain: `SensorFeedTests.cs` (5 s at three places), `LiveLeaseTests.cs:108`, `LiveLeaseReviewTests.cs:186-187`, `TrayDisplayOpenerTests.cs:229`, and `DisplayServiceTests.cs:286`/`DisplayServiceReviewTests.cs:181` (`BlitStarted.Wait(3000)`).
  - Assessment: every polled one checks a condition that stays true once reached. The helpers check once more after the deadline, so a late look still passes. The `Wait(3000)` calls block their own thread, and they wait for pool work, which the floor now serves at once.
  - None failed in 10 full runs, 5 of them under 2 or 1 cores. → Left as they are. Convert any of them to `TestWait.Generous` if one ever fails.
- **Low L1 (reviewer) — fixed** — `M8_a_feed_that_stops_changing...` could pass without any re-send arriving after the clock moved, which is the case it guards.
  - It now waits for a re-send using the new internal `PipeSensorClient.LinesReceived` counter.
  - Mutation check: it fails when a re-send counts as new data.
- **Low L2 (reviewer)** — The pool floor can hide blocking work that moves back onto the pool. Only the two `CI_` tests guard that directly.
  - The reviewer also suggested raising xUnit's `maxParallelThreads`. Not done: it adds CPU contention for the tests that time a UI-thread freeze (`< 150 ms`, `< 300 ms`), and with the transient polls fixed, the queueing only makes durations look long.
- **Low L3** — `ControlPipeClient.Send` can now take up to the reply timeout plus 1 s (the cancel grace).
  - No editor or tray code calls `Send` today (`TrayLink` replaced it), so only tests feel it, and the hang-up fix is latent too.
- **Nit N1** — `SensorHub.WaitForNextCheck` blocks with no timeout on the test hook's task. The only hook (`StepGate`) honours the token.
- **Nit N2** — The new `blocked.Wait(Generous)` calls run inside async tests, on one of xUnit's context threads. They are instant when the code works; a regression would hold that thread for up to 30 s.

## Kept

- `SensorHub.Dispose` still returns at once.
- `LocalSensorSource.Dispose` still waits at most `StopWait` (1 s), then marks the service closed.
- Both loops still own their sensors and close them only once no update can run.
- `Stopped` still completes when the loop lets go.
- The public constructors behave as before, apart from the thread.
- No new `await` was added in Core, and the new synchronous waits are bounded or carry a `// sync-wait:` comment.
- Every exception on the new raw threads is caught, so one can never end the editor, tray or service.

## Final runs (after L1's fix)

1492/1492 in 3 more full runs: one on all 16 cores (18.7 s) and two with `DOTNET_PROCESSOR_COUNT=2` (41.8 s and 41.7 s). That makes 10 green full runs in a row on this PC. GitHub CI has not run the branch, because it runs only on a push.
