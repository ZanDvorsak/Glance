# Review: typed X, Y, Width and Height act on a selected group (group-typed-resize)

- **Verdict:** ready to merge once the user has typed into the fields by hand (section 4). The bug is fixed in Core with
  tests written first, and the existing resize code is reused. A live check in the editor caught one real problem, which
  is fixed and re-checked.
- **Base:** `main` `073a5e9` (0.4.1). **Branch:** `claude/group-typed-resize`. Not pushed or merged.
- **Build/tests:** solution builds, 0 errors. Full suite 1502/1502 passed (1492 before plus 10 new), run after the final
  change.
- **Independent read:** a reviewer subagent read the diff and the drag, undo and render paths. It found no bug it was
  confident about. Its low-confidence notes are listed below.

## The bug

A group (widgets sharing `Widget.Group`) is one object on the canvas. Its box is `GroupOps.Union` and its handles scale
every member through `GroupOps.Scaler`. The inspector's position rows were reflection-bound to the selected widget's own
`X`/`Y`/`Width`/`Height`, so typing moved or resized that one widget. All four fields had this bug. Text, Sensor and
Clock widgets in a group had no Width or Height row at all.

## Changes

- **`Core/Themes/PositionFields.cs` (new).** The four fields for the selected widget. On its own, a widget shows and edits
  its own values. In a group of two or more, the fields show the group's outline, rounded. X and Y move every member by
  the same whole-pixel amount. Width and Height go through `GroupOps.DragRect` (right or bottom handle, the drag's 8 px
  floor) and `GroupOps.Scaler`. There is no second resize implementation.
  - **Runs.** `NumericUpDown` hands over every value while the user types (2, 25, 250). Edits in a row on one group share
    one `Scaler` made before the first edit, so a squeezed step leaves nothing behind. A run ends on any member change it
    did not make (it watches `PropertyChanged`), on a change in the member list, or on `EndRun`, which the panel calls
    when it shows another widget.
- **`App/Views/PropertiesPanel.cs`.** `Position` builds its four rows on `PositionFields`. A box with keyboard focus is
  never rewritten. Width and Height show for every kind in a group. A hint names the group and its size and says how to
  edit one widget alone. `RefreshPosition()` updates the rows.
- **`App/MainWindow.cs`.** `RenderPreview` calls `_props.RefreshPosition()` after each render (66 ms). The outline comes
  from `LastBounds`, which changes without a property change on the selected widget. This is in-memory work only: a page
  scan and four comparisons.
- **Undo:** unchanged. A typed value changes all members in one synchronous call, so the existing 450 ms debounce makes it
  one step, like a drag.

## Proof

- **Tests first:** `GroupTypedResizeTests` was added with `PositionFields` holding the old behaviour (fields set the
  selected widget only). 6 of 10 failed: width, height, x/y, outline, read-back and cleared group. The 4 that passed check
  behaviour that was already right (ungrouped widget, undo), or hold trivially when nothing scales (digit by digit,
  change kept). All 10 pass after the fix.
- **Mutation checks**, each caught by the new tests:
  - A run never continuing fails digit-by-digit and read-back.
  - A run breaking on its own changes fails the same two.
  - A run never breaking fails the "change made elsewhere is kept" test.
- **Live editor** (branch build, `--dark --new`, Dashboard template, UI Automation only, nothing saved, `settings.json`
  byte-identical):
  - The fields showed the group's 150 x 150 box and the hint.
  - Width 1, 10, 100 scaled the card and its ring, and the corner radius became 9.3 (14 x 100/150).
  - X 40 moved both widgets.
  - One undo restored X.

## Findings

- **Fixed, found in the live check.** The first build ended a run when a position field lost focus. UI Automation's
  `SetValue` moves focus, so 1, 10, 100 compounded: corner radius 0.9 instead of 9.3, and a squeezed ring.
  - Real typing keeps focus, so users would rarely have hit this. Still, the rule bought nothing: a change made
    elsewhere already ends a run, and keeping the run across focus is also lossless for "type 2, leave, come back, type
    250". Removed, and re-checked live.
- **Low (cosmetic).** While a run lasts, the fields show the typed outline, not the drawn box. If a member's text later
  changes width without a property change (a sensor value growing), they can differ by a few pixels until the next edit
  of any other kind or a new selection. Accepted.
- **Low (pre-existing, reviewer about 15%).** `(decimal)fields.Get(...)` throws on NaN or infinity. That would need a
  corrupt widget value or non-finite `LastBounds`. The old `Num` row had the same exposure (`Convert.ToDecimal`). Not
  changed.
- **Low (cosmetic, reviewer).** A fractional typed X such as 100.5 moves by a fractional amount, and the field then shows
  the rounded value. The box steps by 1, so this needs typing a decimal. Accepted.
- **Note.** Digits typed more than 450 ms apart become separate undo steps. This is the same debounce as for every other
  field and for a single widget. The live check showed it: its UI Automation calls were slow, so 10 and 100 were two
  steps.

## Hand check for the user (not done here)

1. Select a premade card group and click into Width. Select all, type a new width at normal speed, and press Tab. The
   group should scale like dragging the right handle, and one Ctrl+Z should undo it.
2. Use the up and down spinner buttons on Width and X.
3. Drag a group's handle, and drag the group itself, and watch X, Y, Width and Height follow live.
4. Type a new name into Group, or clear it: the fields should switch between the group's outline and the widget's own
   values. For a Text widget, Width and Height should disappear when the Group is cleared.
