# Fix: tests that fail under load

Branch `claude/fix-flaky-tests-8adfca`, on `main` 612633c (2.0.0). CI (`windows-latest`, runs 46182135159 and 46182131726)
failed on three of these; the rest came from local load runs.

## How it was measured

- Machine: Windows 11, 16 logical cores. "Load" = several `dotnet test` runs at once plus CPU-busy loops (`while :; do :; done`).
- **Full suite, standard load** (4 suites at once + 8 busy loops): 2 × 32 runs on e64ba4c → **36 of 64 runs failed**.
- **Focused** (13 timing-heavy classes, 6 at once + 10 loops), 90 runs on 612633c → 20 failed.
- **Targeted** (the rarer ones, 8 at once + 12 loops), 160 runs on 612633c → 5 failed.
- **Power** (`PowerBlankTimingTests`, 8 at once + 16 loops), 120 runs on 612633c → 6 failed.
- After: the same four runs on this branch, same load; then 6 full runs at a lighter load and 3 normal runs (results below).
- Rates below are "failed runs / runs" in the run where the test showed up most; CI = failed on GitHub's runner.

## Per test

- **`SensorPipeTests.A_client_receives_…_drops_it_when_the_server_stops`** — before 28/64 full runs, CI both runs.
  - Cause: the 2 s stale time counts from `Publish`, on the real clock. A slow connect = "never received data" (26×);
    the stale time could also run out before the disconnect drop = `Assert.Empty` failed (2×).
  - Fix: server and client share a `ManualClock` that never moves (new internal `nowMs`), so "no data" can only come
    from the drop. Waits for arrival are generous (30 s).
- **`UiThreadReviewFixTests.M1_closing_while_an_open_is_still_running_…`** — before 5/64 full, 7/90 focused.
  - Cause: the test's "started" event fired before `TryOpen`'s power check; on a busy machine `Quit` came first and
    nothing opened ("collection was empty").
  - Fix: the open signals from inside itself and waits on a gate the test opens. New check: the exit task is not done
    while the open runs. `PusherSlot.QuickStop` (internal) is generous here; the 2 s budget is timed by `PowerBlankTimingTests`.
- **`SensorFeedTests.M8_new_snapshots_keep_the_feed_live`** — before 2/64 full, 7/90 focused.
  - Cause: publish loop on real-time 25 ms delays vs a 1.5 s stale time.
  - Fix: shared clock; 5 snapshots, each checked on arrival and again after `Advance(1000)`.
- **`DisplayServiceTests.The_sensor_client_ignores_a_feed_that_is_not_served_by_the_service`** — before 1/64, 4/90.
  - Cause: as above ("the trusting client never got data"). Also, "squatted client got nothing" after a fixed 1.5 s could
    pass without the client having tried at all.
  - Fix: shared frozen clock; waits until the squatted client has ended 2 attempts (new internal `AttemptsEnded`).
- **`LiveLeaseTests.Nit_status_from_the_editor_keeps_its_live_theme`** — before 0/64, 3/90.
  - Cause: a 600 ms real-time lease vs 150 ms gaps plus pipe round trips.
  - Fix: the lease runs on the test's `Clock` (+0.4 s per STATUS, 4 s in all), and the test calls `Expire()` after
    each STATUS, so a STATUS that did not renew ends the lease for sure.
- **`SensorFeedReviewTests.L4_a_short_gap_in_the_service_feed_does_not_open_the_local_sensors`** — before 1/90, CI 1.
  - Cause: a real-time publisher and 2.1 s gaps raced the hub's 1 s checks; under load one gap covered two checks.
  - Fix: shared clock plus a `StepGate` as the hub's check delay (new internal `SensorHub(…, checkDelay)`): each gap is
    stale at exactly one check.
- **`DisplayServiceReviewTests.M2_one_session_cannot_hold_more_than_its_share_of_connections`** — before 1/90.
  - Cause: each connection is counted on its own task, so under load the 5th could be counted before the 4th; and a 1.5 s close deadline.
  - Fix: a STATUS round trip after each of the first 4 connects (counted before read); generous wait for the 5th to
    close; idle timeout 10 min (not what this test is about).
- **`TrayDisplayOpenerTests.Starting_an_open_on_the_UI_thread_returns_at_once`** — before 1/64, 1/160.
  - Cause: the 1 s stopwatch also timed creating and joining the UI-like thread ("waited 1.1 s").
  - Fix: the stopwatch covers only the two `Start` calls (still < 1 s); new check that the open is still held by
    its gate when the UI thread is done.
- **`AtomicSaveReviewTests.A_theme_reader_during_many_saves_never_sees_the_file_missing_or_partial`** — before 1/64, 3/160.
  - Cause: **product bug.** While a save renames the new file over the old one (POSIX rename too), a reader opening the
    name can briefly get `FileNotFoundException` or "access denied" (old file delete pending). `ReadWithRetry` failed at
    once on both, so the tray could fail to load a theme the editor was saving.
  - Fix: `AtomicFile.ReadWithRetry` tries those two 3 more times, 50 ms apart (`MidReplaceRetries`). A really missing or
    unreadable file fails after 150 ms, not the 1 s budget (review L3).
  - Proof: new `A_read_that_meets_a_file_being_replaced_tries_again` (×2) and `A_file_that_is_really_missing_…` failed
    before the fix, pass after. Two old guards changed on purpose: `A_theme_read_of_a_missing_file_fails_at_once` (0 → 3
    short waits) and `N6_…` (access denied left its list). `docs/design/fix-atomic-saves.md` updated.
- **`VideoFrameTests.M9_frames_decoded_while_another_thread_draws_are_all_disposed`** — before 1/64, 1/160.
  - Cause: producer and decoder finished all 300 frames before the drawing thread borrowed one ("collection was empty").
  - Fix: the producer sends one frame, waits until the drawer holds it, then sends the rest.
- **`PowerBlankTimingTests.A_stalled_display_is_released_within_the_budget_…`** — before 0/64, 6/120 power (1.5–2.0 s on a 1.5 s budget).
- **`PowerBlankTimingTests.A_working_display_is_blanked_well_within_the_budget`** — before 1/64 (output lost), 0/280 since.
  - Cause: a stopwatch over real waits; the owner keeps 300 ms below Windows' budget, and a starved scheduler ate that.
  - Fix: new internal `DisplayPusher.WaitForLoop`. The tests record the timeout the owner asks for: ≤ `OwnerBudgetFor(e)`
    (stalled: the real wait still runs). Working display: the loop sends at most the frame under way, then blank, dispose.
- **`LiveLeaseTests.M13_the_probe_asks_the_tray_over_its_pipe`** — before CI 1 (807 ms), 0 locally.
  - Cause: the editor's 800 ms reply timeout.
  - Fix: new internal `ControlPipeClient.Send(pipe, command, connectMs, replyMs)`; 30 s here (the "silent tray" half keeps the real timeouts).
- **`UiThreadDeadlockTests.The_editors_tray_command_gets_its_reply_on_its_UI_thread`** — before: earlier CI, 0 locally.
  - Cause: the same 800 ms reply timeout with a tray that answers after 200 ms.
  - Fix: 6 s timeouts, still below the 8 s watchdog, so a deadlock still fails the test.
- **`LiveLeaseTests.M5_a_closed_link_answers_at_once_with_no_reply`** — before: earlier CI, 0 locally.
  - Cause: a 1 s `Close` budget and a 500 ms stopwatch around an await (thread-pool continuation).
  - Fix: generous `Close`; "at once" = the task is already complete when `SendAsync` returns.

### Found by the first after-run (32 full runs on this branch before these fixes)

- **`DisplayServiceTests.M1_the_sensor_server_reports_a_squatted_name_and_serves_once_it_is_gone`** — 12/32 there; 0/154 on main
  (by inspection a margin under 1 s: 2 s retry + 1 s client retry vs a 3 s stale time).
  - Cause: same as the sensor pipe test. The snapshot is published before the squatter leaves; the server retries the
    name every 2 s, so on arrival it was often older than the 3 s stale time.
  - Fix: shared frozen clock; generous waits.
- **`SensorFeedTests.M8_the_hub_falls_back_to_its_own_sensors_when_the_service_feed_stalls`** — 2/32 there.
  - Cause: same ("the service's feed never arrived": stale before it was shown).
  - Fix: shared clock; the test moves it 3 s to stall the feed, so stale-then-fallback is a step, not a race.
- **`LiveLeaseTests.M5_a_tray_that_does_not_answer_in_time_costs_one_timeout_and_the_link_recovers`** — 1/32, 1/90 focused.
  - Cause: the second (normal) command also had the 400 ms test timeout; the first was a 1.5 s sleep racing it.
  - Fix: the first command waits on a gate opened after the link gave up; the link keeps its real 5 s timeout.
- **`LiveLeaseTests.M5_the_link_reaches_a_tray_that_was_restarted`** — 1/32.
  - Cause: the editor's 1 s connect timeout to a tray that creates its pipe on its own task; a 300 ms sleep stood in for
    "the old connection is gone".
  - Fix: generous connect timeout; waits until the old tray has closed the connection (new `FakeTray.ClosedConnections`).
- **`DisplayLoopReviewTests.Stop_that_times_out_returns_false_and_the_loop_closes_the_display_after_its_transfer`** — 1/32.
  - Cause: a 1 s stopwatch around `Stop(100 ms)` ("took 1021 ms"), and a real 1.5 s transfer that a slow `Stop` could outlive.
  - Fix: the transfer waits on a gate (new `FakeDisplay.BlitGate`) opened after `Stop` returned; `WaitForLoop` shows it
    waited exactly the 100 ms it was given.
- **`VideoFrameTests.M9_ffmpeg_exiting_without_a_message_shows_an_error`** — 1/90 focused.
  - Cause: a 3 s deadline for the error to appear.
  - Fix: the error stays set, so the wait is generous (all `WaitFor` sync points in that file now wait up to 30 s).
- **`VideoFrameTests.With_real_ffmpeg_frames_keep_coming_and_are_freed`** — 2/2 in one overloaded round (a leftover run still going).
  - Cause: a 15 s deadline for 20 frames from the real ffmpeg (about 1.5 s at its real-time pace).
  - Fix: the generous default; the deadline only has to catch an ffmpeg that stopped.

## Mutation checks (each rewritten test fails when the product is broken on purpose)

- `SwitchAfterChecks = 1` → L4 fails. STATUS does not renew the lease → Nit_status fails. Client keeps the snapshot on
  disconnect → A_client_receives fails. `Publish` keeps the old time → M8_new_snapshots fails.
- `ReleaseOnExit` not queued → M1 fails. Per-session limit `>` → M2 fails. Closed link answers after 1.5 s → M5 fails.
  No owner check on the sensor pipe → The_sensor_client_ignores fails.
- `Start` sleeps 1.5 s, or waits for the open → Starting_an_open fails. Owner budget = Windows' budget + 1 s → both
  power tests fail. The loop sends one more frame before blanking → A_working_display fails.
- The link never retries a dead connection → M5_the_link_reaches… fails. `Stop` ignores its timeout → Stop_that_times_out
  fails. The hub never switches → M8_the_hub_falls_back fails.
- Log: `src/Glance.Tests/bin/flaky/mutations.log` (git-ignored, local only).

## Result after

- Standard load (4 suites + 8 loops): **32/32 full runs passed** (before: 36/64 failed).
- Focused: **0/90** failed (before 20/90). Power: **0/120** (before 6/120).
- Targeted: **1/160** (before 5/160): the open item below, not one of the fixed causes.
- Final build, light load (2 suites + 4 loops): **6/6 full runs passed**. Normal runs: **3/3 passed** (996 tests).
- Mutation checks above: every rewritten test still fails when its product rule is broken.

## Open

- **A save's rename stays "access denied" for 30 s+** (`A_theme_reader_during_many_saves_…`, writer side): 1/160 targeted runs
  at 8 suites + 12 busy loops, 6/96 with a 1000-save variant; never at the standard load. When stuck, `theme.json` opens
  fine, Restart Manager lists no process holding it, moving it away works at once, but replacing it still fails 150 s
  later. Suspected holder: antivirus or the indexer keeping a mapped view (not proven). Not chased further.
  The read retry above stays.

## Not changed

- `LiveSendTests.The_runners_reply_reaches_the_caller(STATUS)` uses the same 800 ms reply timeout but never failed here
  (0 in 64 full runs and 90 focused runs).
