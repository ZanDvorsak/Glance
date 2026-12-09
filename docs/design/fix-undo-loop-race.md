# Fix: undo/redo racing the display loop

Branch `claude/fix-undo-loop-race`, on `main` 51486ed (0.3.0).

## Symptom

`DisplayLoopReviewTests.Undo_redo_racing_a_fast_loop_never_faults_it` failed on GitHub CI run 48331252544, attempt 1:
`Assert.Equal(0, p.UnexpectedErrors)` got 1. The re-run passed, and so did the two runs before it on the same code. The test swaps a
theme between 1 and 3 pages with `Theme.ApplySnapshot` for 2 s while a `DisplayPusher` renders with no frame interval, pinned to page 2.

## Cause

`DisplayPusher.StablePages` copied the page list with `theme.Pages.ToArray()`. For a collection, LINQ's `ToArray` reads `Count`,
allocates an array of that size, then calls `CopyTo`, which copies the list's *current* size (`List<T>.CopyTo` ->
`Array.Copy(_items, 0, array, 0, _size)`). If the editor's thread adds a page between the two (undo/redo growing 1 -> 3 pages), the
copy throws `ArgumentException` ("Destination array was not long enough"). The code retried 3 times. A 4th miss in a row escaped
`StablePages`, and the loop's general `catch` counted it as an unexpected render error. `FramePump` (desktop widget, screen display,
virtual display) uses the same `StablePages`; the renderer's picture list also calls it, inside its own catch.

## How it was found

Temporary counters in `StablePages` (removed) and a loop of the CI test's exact setup (2 s per run):

| Runs | Load | Test failures | Copy failed at try 1 / 2 / 3 |
|---|---|---|---|
| 60 | none | 0 | not counted |
| 480 | 8 runners at once + 12 busy loops | 0 | not counted |
| 10 | none | 0 | 98,918 / 177 / 1 |
| 960 | 8 runners at once + 12 busy loops | 0 | 2,140,331 / 3,707 / 6 |

So on this 16-core PC the copy failed about 2,200 (under load) to 9,900 (idle) times per 2 s run; a 3rd failure in a row came about
once per 140 runs, and a 4th (the CI failure) never in 1,510 runs here. Why CI hit it and this PC did not is a guess, not a
measurement: the idle row shows the race needs no preemption at all, but a 4-vCPU runner running the suite's other tests in parallel
likely stretches the window (a reader that loses its time slice inside the copy) often enough for four misses in a row. No stack trace of the escaping exception
was captured in the loop; the counts and the deterministic test below pin it.

## Fix

`StablePages(IList<ThemePage>)` reads `Count` once, then copies slot by slot. A slot that has gone away (`ArgumentOutOfRangeException`,
or `IndexOutOfRangeException` from another `IList`) ends the copy; empty slots are dropped; a page added after the count waits for the
next frame. It cannot throw because the list changed, so the 3-try retry is gone. The renderer's `try/catch` around it went too.

Why not make `ApplySnapshot` atomic: the editor also adds, duplicates (`Insert`) and deletes pages on the same `ObservableCollection`
without a lock, and replacing the collection object would break the editor's bindings to it. A reader that tolerates any writer covers
all of them. An `Insert` or `RemoveAt` in the middle can make one copy hold a page twice or miss one for a frame; harmless, and the
same as before.

LIMIT (unchanged): the copied pages are the live objects, so a page's widget list can still change while it is drawn; the loops'
`InvalidOperationException` retry covers that. An immutable snapshot for background renderers would remove both races.

## Proof

`UndoLoopRaceTests` (new). `StablePages` gained an `IList<ThemePage>` overload so a test can hand it a list that changes on cue.

- `A_page_added_while_the_loop_copies_the_list_does_not_break_the_copy`: a list that grows right after every `Count` read.
  **Before the fix (old `ToArray` + 3 retries, same overload): fails**, `System.ArgumentException : Destination array was not long
  enough` at `List<T>.CopyTo` <- `EnumerableHelpers.ToArray` <- `DisplayPusher.StablePages`. After: passes, one `Count` read.
- `A_page_removed_while_the_loop_copies_the_list_leaves_no_empty_slot`, `Null_slots_are_dropped`: pass before and after (guards).
- `Copying_the_pages_of_a_theme_that_is_undone_and_redone_never_throws`: the real `Theme` and `ApplySnapshot`, 250 ms tight loop
  (1 s in the first commit; shortened after review N4). Passed before the fix too: 4 misses in a row are too rare to catch this way.
  It is a guard for the real types.
- Mutation: the fix with `throw` instead of ending the copy on a missing slot -> the shrink test **and** the real-theme stress test fail.
- Only a loop can catch the original test's failure; its rate before was 0/1,510 runs here (1 failure in 4 CI attempts on this code). After the fix the
  path is gone: no long load runs were repeated (stopped on request), and the full suite passes.
