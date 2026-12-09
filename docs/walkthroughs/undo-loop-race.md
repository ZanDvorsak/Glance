# The undo/redo race in the display loop: a walkthrough

This walkthrough is for a mid-level developer. It explains a test that failed once on CI and passed on re-run, how the cause was found
without guessing, why one line of LINQ was the bug, and why the fix copies the page list by hand instead of locking the theme. It ends
with what the review found and five ways the change could be better.

**The change:** branch `claude/fix-undo-loop-race`, commit `b5912b0` (fix, tests, design note) and the review-fix commit after it, on top
of `main` `51486ed`.
**Files:** `src/Glance.Core/Display/DisplayPusher.cs`, `src/Glance.Core/Themes/ThemeRenderer.cs`, `src/Glance.Core/Themes/Theme.cs`
(comment), `src/Glance.Tests/UndoLoopRaceTests.cs` (new), `docs/design/fix-undo-loop-race.md` (new), `AGENTS.md`.
**Independent review:** `docs/reviews/review-undo-loop-race.md`. For the big picture (display loop, theme model, undo) read
`docs/WALKTHROUGH.md` sections 4.3, 4.4 and 4.8.

---

## 1. The problem

Glance's editor and its renderers share one `Theme` object. The editor changes it on the UI thread. Meanwhile a `DisplayPusher` (the USB
display) or a `FramePump` (desktop widget, screen display, the editor's virtual display) draws it on its own thread, several times a second.
Nothing locks the theme. The rule in AGENTS.md is that renderers tolerate this: a frame that trips over a change throws
`InvalidOperationException`, the loop drops that frame and draws the next one.

Undo and redo are the roughest edits. `Theme.ApplySnapshot` deserializes a JSON snapshot and pours it into the live theme, page by page:
it replaces the existing pages, adds pages if the snapshot has more, and removes them from the end if it has fewer. An earlier review
(display-loop, in git history) made it never empty the list, and made the loop draw from a copy of the list (`DisplayPusher.StablePages`)
instead of indexing the live one.

The test that guards this, `DisplayLoopReviewTests.Undo_redo_racing_a_fast_loop_never_faults_it`, flips a theme between 1 and 3 pages as
fast as it can for 2 s while a loop with no frame interval draws page 2. It checks that the loop's count of unexpected errors stays 0.
On 2026-12-09 it was 1, on one CI attempt out of four on the same code.

## 2. Finding the cause before fixing anything

A flaky race tempts you to add a retry or a longer wait. The aim here was to know which exception it was first.

- **Read the loop.** `DisplayPusher.Run` has two catches around drawing a frame: `InvalidOperationException` (expected, silent up to 10 in
  a row) and everything else (counted in `UnexpectedErrors`). So the CI failure was some other exception type, once.
- **List the candidates.** In the frame, only a few things read data the editor changes: `StablePages`, the page object, and the theme's
  size and background fields. Fresh pages from a snapshot are never changed after they are put in, and the size fields are always valid.
  That leaves the copy itself.
- **Look at the copy.** It was:

  ```csharp
  for (int attempt = 0; ; attempt++)
  {
      try
      {
          var copy = theme.Pages.ToArray();
          return Array.IndexOf(copy, null) < 0 ? copy : Array.FindAll(copy, p => p is not null);
      }
      catch (ArgumentException) when (attempt < 3) { /* the list grew while copying; try again */ }
  }
  ```

  So someone already knew the copy could throw, and retried three times. A fourth failure in a row escapes as `ArgumentException` and
  lands in the general catch: exactly one unexpected error.
- **Measure, do not assume.** Temporary counters in that `catch` (removed before the commit) and a loop of the test's exact setup gave:
  idle, 10 runs: 98,918 first-try failures, 177 second-try, 1 third-try. Under load (8 runners at once and 12 busy loops), 960 runs:
  2,140,331 / 3,707 / 6. The full four-in-a-row never came on this 16-core PC in 1,510 runs, but it was one step away about once per 140
  runs. A 4-vCPU CI runner, with the suite's other tests running in parallel, preempts threads far more often, and that is what makes
  several misses in a row possible.

## 3. Why `ToArray` throws here

`Enumerable.ToArray` on something that implements `ICollection<T>` does three steps:

```
int count = collection.Count;        // 1. how big?
var result = new T[count];           // 2. allocate
collection.CopyTo(result, 0);        // 3. List<T>.CopyTo -> Array.Copy(_items, 0, result, 0, _size)
```

Step 3 copies the list's size *now*, not the `count` from step 1. If the editor thread adds a page between 1 and 3, `_size` is bigger than
`result`, and `Array.Copy` throws `ArgumentException: Destination array was not long enough`. A shrink in between does not throw: the
tail of `result` stays `null`, which is why the old code filtered nulls. `ApplySnapshot` grows the list on every redo of a 1-page to
3-page theme, so in the test the window opens thousands of times a second. The retries only made it rarer.

## 4. The fix

```csharp
internal static ThemePage[] StablePages(IList<ThemePage>? pages)
{
    if (pages is null) return Array.Empty<ThemePage>();
    int count = pages.Count;
    var copy = new List<ThemePage>(count);
    for (int i = 0; i < count; i++)
    {
        ThemePage? page;
        try { page = pages[i]; }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException) { break; }
        if (page is not null) copy.Add(page);
    }
    return copy.ToArray();
}
```

- **Read the count once.** A page added later is simply not in this frame's copy; the next frame sees it. The loop cannot run away, because
  its bound never changes.
- **Copy one slot at a time.** `List<T>`'s indexer checks the index against the *current* size, so a slot that disappeared throws
  `ArgumentOutOfRangeException`, which ends the copy. Pages before it are valid page objects (old or new), so the frame can still draw.
- **Drop empty slots.** Same as before, for a page list a hand-edited file filled with nulls.
- **No retry.** Nothing left to retry, so the `attempt` counter went. The renderer's `try { StablePages } catch { empty }` in
  `CollectThemePictures` went too, because the call cannot throw any more.

For a moment the copy may mix old and new pages (page 0 from the redo, page 1 from before it), and an insert or delete in the middle of
the list can make one copy hold a page twice or miss one. That was true before as well, and it lasts one frame. The page that is drawn is
still a complete page object.

**Why not lock, or make `ApplySnapshot` atomic?** Undo is not the only writer. The editor adds, duplicates (`Insert`) and deletes pages
directly on the same `ObservableCollection` (`MainWindow.cs`), without a lock. Replacing the whole collection in one assignment would be atomic, but the editor's
page list is bound to that collection object and would stop updating. A reader that survives any writer covers all of them at once. The
proper fix, an immutable snapshot handed to background renderers, is a bigger change and stays on the list (section 6).

`StablePages(Theme)` now just calls `StablePages(theme.Pages)`. The new overload takes an `IList<ThemePage>`, which is what makes the
deterministic test possible.

## 5. The tests

You cannot make two threads collide on cue, so the main proof does not use two threads. `UndoLoopRaceTests.RacingList` is an
`IList<ThemePage>` over a `List<ThemePage>` whose `Count` getter returns the size and then changes the list, as if the editor's thread ran
right after the read. `CopyTo` forwards to the real `List<T>.CopyTo`, so the old code throws exactly the real exception.

| Test | Old code | Fixed code |
|---|---|---|
| `A_page_added_while_the_loop_copies_the_list_does_not_break_the_copy` | fails: `ArgumentException` at `List<T>.CopyTo` <- `EnumerableHelpers.ToArray` <- `StablePages` | passes; one `Count` read |
| `A_page_removed_while_the_loop_copies_the_list_leaves_no_empty_slot` | passes (nulls were filtered) | passes |
| `Null_slots_are_dropped` | passes | passes |
| `Copying_the_pages_of_a_theme_that_is_undone_and_redone_never_throws` (real `Theme`, 250 ms) | passes (4 misses in a row are too rare to catch) | passes |

To run the new tests against the old code, the overload was added first with the old body unchanged, the tests run, and only then the
body replaced. A mutation check went the other way: the fixed code with `throw` instead of `break` on a missing slot fails both the shrink
test and the real-theme stress test, so the stress test does exercise the shrink path of the real `List<T>`.

The original loop test stays as it was. It can only ever catch this race by luck; the deterministic test catches it every time.

## 6. What the review found

The independent review (`docs/reviews/review-undo-loop-race.md`) did not take the design note's word for the cause. It ruled out every
other exception the loop could count in this test: the pages have no widgets, both snapshots are 480x320, `Normalize` runs on the
deserialized copy before its pages reach the live list, and the page lookup reads the loop's private array. It traced the new copy
against every `List<T>` interleaving (shrink, `RemoveAt` clearing a slot, a replaced slot, a reallocation) and checked that it cannot
loop forever or come back empty under undo. It repeated both mutation checks and got the same results. The verdict was merge, with four
nits, all fixed:

- **N1:** a comment said the *renderer* retries on `InvalidOperationException`. The retry is in the loops (`DisplayPusher`, `FramePump`).
- **N2:** the comment and the note said the editor *moves* pages. It does not; it adds, duplicates (`Insert`) and deletes. Both now also
  say that an insert or delete in the middle can make one copy hold a page twice or miss one for a frame.
- **N3:** the note stated "CI preempts more, so it fails there" as fact. It is now called a likely explanation: the idle 16-core numbers
  show the race needs no preemption at all.
- **N4:** the real-`Theme` stress test kept two cores busy for 1 s next to timing-sensitive tests, without catching the old bug. It now
  runs 250 ms.

## 7. Self-review: five ways to improve the change

1. **Give background renderers an immutable snapshot.** The real fix for this whole class of bug is that the editor hands renderers a
   frozen copy of the theme (it already makes JSON snapshots for undo and for the tray's `LIVE` command) and swaps a reference. Then no
   renderer reads a list that another thread changes: not the page list, and not the widget lists either, which still rely on the
   `InvalidOperationException` retry.
2. **Scan for other `ToArray`/`ToList` over shared lists.** The same three-step copy hides anywhere a background thread does LINQ over a
   list the UI thread changes. A source-scan test like `UiThreadBlockingScanTests`, flagging `.Pages.` LINQ calls in `Glance.Core` outside
   `StablePages`, would stop the next one.
3. **Log the exception type of unexpected render errors.** CI only told us "1". If the loop kept the last unexpected exception (type and
   top frame) and the test printed it on failure, this bug would have been diagnosed from the CI log alone, without a loop under load.
4. **Make the original loop test report more.** `Undo_redo_racing_a_fast_loop_never_faults_it` asserts the error count first, so the
   message it would print (`LastRenderError`) is lost. Asserting with a message that includes `LastRenderError` costs nothing.
5. **Keep the measurement script.** The counters and the loop used here were thrown away, as asked. A small, documented script under
   `build/` (off by default, never in CI) that loops one test under load and counts a named catch would make the next rare race cheaper
   to measure.
