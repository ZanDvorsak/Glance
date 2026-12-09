# Review: undo loop race

- **Verdict:** merge. The nits below are optional. The root cause holds for this test, and I found it by elimination, not from the note. In `Undo_redo_racing_a_fast_loop_never_faults_it` (`DisplayLoopReviewTests.cs:149`):
  - The pages have no widgets, and both snapshots are 480x320.
  - `Normalize` runs on the deserialized copy before any of its pages reach the live list (`Theme.cs:266-279`).
  - `NextPageIndex` and `pages[...]` read the loop's private array (`DisplayPusher.cs:228-229`).
  - The renderer's own `StablePages` call sat inside a catch-all in the old `CollectThemePictures`.

  So the only throw that could reach the general catch (`DisplayPusher.cs:249`) was `Run`'s `StablePages` (`:218`). The old `ToArray` throws only when the list grows. When it shrinks it copies fewer pages and leaves nulls, which were dropped, and a set-item swap is harmless. The list keeps capacity 4 for 3 pages, so there is no reallocation race. The retry count is right too: `when (attempt < 3)` means 4 tries, so a 4th miss escapes.

  The new `StablePages` (`DisplayPusher.cs:163-178`) handles every `List<T>` interleaving I traced:
  - The list shrinks: the indexer checks the current `_size` and throws `ArgumentOutOfRangeException`, which ends the copy.
  - `RemoveAt` clears the freed slot after `_size--`: the read returns null, which is dropped.
  - A slot is replaced: the read returns the old page or the new one.
  - `Grow` stores the new array before `_size`. Under weak ordering a stale array read gives `IndexOutOfRangeException`, which is also caught.

  It reads `Count` once, so it cannot loop forever. It is never empty under `ApplySnapshot`, because slot 0 is only replaced, never removed. Only a writer that empties the list could make it empty, and none does (`DeletePage` keeps one page, `MainWindow.cs:227`).

  The other callers are still right. `FramePump.RenderFrame` (`FramePump.cs:346`) is unchanged apart from the throw that is now gone. In `ThemeRenderer.CollectThemePictures` (`:780`) the call cannot throw any more: a null `Pages` now gives an empty copy instead of a `NullReferenceException`, and the widget loop keeps its own catch.

  No other background reader copies `theme.Pages`, so `AGENTS.md:283` is accurate. `TrayLiveState.cs:62` fills a new `Theme`, `ThemePackage` and `ThemeSaveJob` work on copies, and `VirtualDisplayWindow.cs:138` runs on the UI thread.

  The note's numbers check out. 98,918 misses / 10 runs ≈ 9,900 per run, and 2,140,331 / 960 ≈ 2,230. Third misses: 7 in the 970 counted runs ≈ 1 in 139. Runs in all: 60+480+10+960 = 1,510. CI: 1 failure in 4 attempts.

  Project rules hold. The new files are UTF-8 without BOM and ASCII only. The Core changes add no `await`.
- **Build/tests:** Release build has 0 errors. The 197 warnings are all old, and none is on a changed line. 1342/1342 tests pass (21 s). After the mutations, the focused run (`UndoLoopRaceTests|DisplayLoopReviewTests`) passes 13/13
- **Proof (before → after):**
  - Mutation 1: the old `ToArray` + 3-retry body in the new `IList` overload. `A_page_added_while_the_loop_copies_the_list_does_not_break_the_copy` fails with `System.ArgumentException : Destination array was not long enough` at `List`1.CopyTo` ← `EnumerableHelpers.ToArray` ← `DisplayPusher.StablePages`, exactly as the note says. The other 12 pass, including the real-`Theme` stress test and the CI test, so only the `RacingList` test catches the old bug. The `RacingList` is faithful for growth, because its `CopyTo` is the real `List<T>.CopyTo`
  - Mutation 2: `throw` instead of `break` on a missing slot. Three tests fail: the shrink test, the stress test (21,257 of 1,935,306 copies threw `ArgumentOutOfRangeException`) and `Undo_redo_racing_a_fast_loop_never_faults_it`
  - Both mutations were undone with `git checkout`, and the file was compared byte for byte with a copy taken before (`cmp`: identical). The binaries were rebuilt afterwards

## Findings
- **Nit N1** — `DisplayPusher.cs:150-151` says "the renderer's `InvalidOperationException` retry covers that". The renderer has no such retry. The retry is in the loops (`DisplayPusher.cs:245`, `FramePump.cs:315`), which is what the design note says (`fix-undo-loop-race.md:45`) → "the loops' `InvalidOperationException` retry"
- **Nit N2** — `DisplayPusher.cs:148` ("adding, deleting and moving pages") and `fix-undo-loop-race.md:42` ("adds, deletes and moves pages") describe a move the editor does not do. It only has `Pages.Add`/`Insert`/`RemoveAt` (`MainWindow.cs:211`, `:221`, `:229`); the `Move` at `:898` is for widgets → drop "moving"/"moves". You could add that an `Insert`/`RemoveAt` in the middle can make one copy hold a page twice or miss one for a frame (harmless, and the same as before)
- **Nit N3** — `fix-undo-loop-race.md:32-33`: "needs the reader to lose its time slice ... which a 4-vCPU CI runner ... makes far more likely" is presented as fact. It is a guess. The idle row (98,918 first-try misses in 10 runs on 16 cores) shows the race happens with no preemption at all → call it a likely explanation, not a measurement
- **Nit N4** — `UndoLoopRaceTests.cs:88-129`: the stress test keeps two cores busy for 1 s while xUnit runs the timing-sensitive tests in parallel. It does not catch the old bug (mutation 1), and the shrink test already catches what it catches (mutation 2) → shorten it to ~250 ms (it still does ~480k copies), or keep it and accept the cost knowingly

## Fixes after review
- **N1 fixed:** the `StablePages(Theme)` comment now says "the loops' `InvalidOperationException` retry"
- **N2 fixed:** checked `MainWindow.cs` (pages: only `Add` :211, `Insert` :221, `RemoveAt` :229). The comment and the design note say
  "adding, duplicating and deleting pages"; both now add that an insert or delete in the middle can make one copy hold a page twice or
  miss one for a frame. The walkthrough says the same
- **N3 fixed:** the design note calls the CI-vs-this-PC difference a likely explanation, not a measurement, and cites the idle row
- **N4 fixed:** the real-`Theme` stress test runs 250 ms instead of 1 s; its comment says it is a guard, not the proof, and why it is short
- **Walkthrough:** `docs/walkthroughs/undo-loop-race.md` (untracked during the review) is committed with these fixes
- After the fixes: Release build 0 errors, 1342/1342 tests pass (20 s). No long load runs were repeated (stopped on request)
