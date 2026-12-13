# Review: groups in Layers, Ungroup, and moving one part

Branch `claude/group-layers-ungroup`. Design: `docs/design/group-layers-ungroup.md`.

Two passes: an independent read-only review of the new Core files and the changed editor code (by an agent not told the
author's reasoning; it could not run git or the build), then the author's own pass while driving the editor. Findings, what
was done, and why.

## Fixed

| # | Finding | Fix |
|---|---|---|
| 1 | **Bug.** The fold arrow on a group did nothing while one of its parts was picked alone: the alone pick keeps its group open, so the first click only recorded the fold and the second undid it. | Folding a group whose part is picked alone now selects the whole group, then folds (`MainWindow.Layout.cs`, `GroupRow`). Checked in the editor: one click folds "CPU overview 1" and the status line says the group is selected. |
| 2 | **Risk.** After editing the Group field while a part was picked alone, the editor normalised `_alone` but the inspector kept its own copy, so the inspector, the canvas and the editor could disagree. | The editor no longer changes `_alone` on a Group edit; every user of the pick normalises it where it matters (`GroupScope.InGroup`, `Targets`, the renderer), so all three agree. A widget whose group is typed away behaves as a single widget either way. |
| 3 | **Risk.** Deleting one part of a two-part group left the other with a group name of its own; Duplicate on it then made a two-widget group the user never asked for. | `GroupOps.Delete` (new, Core) clears a group left with one member; `GroupOps.Duplicate` gives the copy no group when the source is not in a group of two or more. Tests: `Deleting_one_of_two_ends_the_group_so_a_copy_of_the_other_makes_no_new_group`, `A_copy_of_a_widget_left_alone_with_a_stale_group_name_gets_no_group` (written first; they failed to build until `Delete` existed). |
| 4 | **Risk.** Ungroup used the editor's head widget, which could be a different group from the one highlighted by Ctrl+clicking member rows in Layers. | With several rows picked, Ungroup acts on the group those rows make up. |
| 5 | **Risk.** `RefreshLayers` set its re-entry flag without `try/finally`; an exception in a row builder would have left Layers deaf to clicks. | `try/finally`. |
| 7 | **Nit.** The "last pick" used to decide whether to show the group hint survived page switches and undo, so the hint could be skipped for a same-named group on another page. | Reset on page switch, set after undo/redo. |
| 10 | **Nit.** Literal sizes (indent 22, font size 12) where AGENTS.md asks for tokens. | `Tokens.S5` indent, the `caption` text class. The button's height of 32 matches the icon buttons beside it. |

## Not changed (with reasons)

- **4b. Delete, Duplicate and the order buttons act on the selection, not on several Ctrl+clicked rows.** That was already
  so before this change (they acted on one widget); multi-row Ctrl+click exists to pick rows for Group and Ctrl+L. Making
  every button multi-row is a separate feature.
- **6. A group split across the list cannot be gathered at the very front or back** (Bring forward at the front does
  nothing). Splits only come from old themes or a Group typed by hand; one step back and forward gathers it. Also no status
  line when a group or loose widget is already at the end: the button simply does nothing, as before.
- **7b. Folded groups are remembered by name for the session**, across pages and themes. Harmless (a same-named group
  elsewhere also starts folded) and not saved.
- **8. Ctrl+Shift+G with several rows picked** says "Select a group first". Accurate enough: several rows are a Group
  selection.
- **9. Clicking the second header of a split group** keeps the head in the first run, so the highlight moves to the first
  header after the next refresh. Both headers stand for the same group; cosmetic.
- **Context-menu handlers rebuild the list** while their row's menu is closing. Checked by reading: the menu has already
  raised Click, and the rebuild replaces items only; the "Ungroup" path was exercised through the toolbar button and undo.

## Observations from driving the editor

- **Small parts are mostly handle.** CLOCK is about 45 x 14 theme pixels; a press within about 6 px of a corner grabs the
  resize handle, so a drag started near the edge scales the text instead of moving it. This is how handles always worked,
  but picking small parts alone makes it more common. Possible follow-up: hide handles on boxes smaller than a few handle
  sizes, or start a resize only after the pointer moves outward.
- **A group picked from its header shows the frontmost part's settings** in the inspector (for CPU overview, the load bar),
  with the group's outline in the position fields. Same as clicking a group on the stage before this change. A real "group"
  inspector would be a follow-up.
- **Pre-existing: `Widget.Clone` copies event subscribers** (`MemberwiseClone` copies the `PropertyChanged` delegate), so a
  copy notifies the original's listeners too. Harmless today (extra undo-timer restarts); Duplicate of a whole group now
  copies several widgets at once. Worth clearing in `Clone`.

## Checked and found correct (independent pass)

Locks with `alone` (a locked part never moves; Ungroup and Take out allowed on locked widgets); `TakeOutOfGroup` index
arithmetic; `LayerOrder.Move`/`Apply`; `GroupOps.Group` placement (nothing lost or duplicated); every structural edit is one
undo step through `OneStep`; undo/redo re-normalise `_alone`; page switches clear the pick; `_layerRows` and the list's items
are rebuilt together; no new UI-thread blocking calls.

## Verification

`dotnet test src/Glance.Tests -c Release`: 1697 passed, 0 failed. Editor checks: see the walkthrough.
