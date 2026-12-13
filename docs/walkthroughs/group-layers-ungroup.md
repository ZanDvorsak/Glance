# Walkthrough: groups in Layers, Ungroup, and moving one part

Branch `claude/group-layers-ungroup`. Design: `docs/design/group-layers-ungroup.md`. Review: `docs/reviews/review-group-layers-ungroup.md`.

## What the user asked

After adding "CPU overview" from More widgets: Layers did not show that its eight widgets belong together, there was no
Ungroup they could find, and they could not move one part (the whole card always moved).

## What changed, by file

### Core (all tested in `GroupLayersTests`, 33 tests)

- `Themes/GroupScope.cs` (new)
  - `EditorPick(Widget, Alone)`: what the editor has selected. `Alone` = one part of a group on its own.
  - `Press`: the canvas rules. A click picks the whole group (unchanged); a double-click or Alt picks the part under the
    pointer alone; inside a group a click on another part stays inside; the gap, another widget or empty canvas leave it.
  - `Escape` (part -> group -> nothing), `Normalize` (drops `Alone` where there is no group), `Targets` (what drag, arrows,
    handles, Delete and the fields act on), `ToolbarAction` (Group / Ungroup / Take out / None), and the status and
    inspector hint texts.
- `Themes/LayerRows.cs` (new)
  - `LayerRows.Build`: front-to-back rows; a header per run of adjacent members of a group, members indented, folding.
    `RowOf` (which row to highlight), `PickFor` (what a click on a row picks), `WidgetsOf` (several rows for Group; a header
    counts as its whole group).
  - `LayerOrder.Move`: Bring forward / Send backward. Groups and loose widgets step over whole items; a part alone moves only
    inside its group.
- `Themes/GroupOps.cs`: `Group` (new name, gathers the block at the frontmost picked widget, clears groups left with one
  member), `Ungroup`, `TakeOutOfGroup` (to the nearer end of the block; a group of two ends), `Duplicate` (a whole group
  becomes a new group "<name> copy"; a copy of a widget outside groups gets no group), `Delete` (clears a group left with
  one member; added after the review).
- `Themes/LockRules.cs`: `ResizeBlocker` and `ToggleTargets` take `alone`; the "locked" status line now points to
  double-clicking an unlocked part instead of Alt.
- `Themes/PositionFields.cs`: `alone` makes X/Y/Width/Height the part's own values.
- `Themes/ThemeRenderer.cs`: `selectedAlone` puts the handles on the part and draws the group's outline thin and dotted.

### Editor

- `MainWindow.cs`
  - `_alone` next to `_selected`; `CurrentPick`. `SelectWidget(w, alone, fromList)` normalises, refreshes Layers, shows the
    inspector, updates the Group button and puts the group hint in the status line when the pick enters or leaves a group.
  - `OnPreviewPressed` uses `GroupScope.Press` with `e.ClickCount >= 2` for the double-click; drags, handles, `Nudge` and the
    cursor use the pick.
  - `RunGroupAction` (button, Ctrl+G, Ctrl+Shift+G, inspector and context menu), `UpdateGroupButton`, `OneStep` (commit
    pending edits, change, commit: one undo step). Delete, Duplicate and the order buttons act on the pick.
  - `OnKeyDown`: Ctrl+G, Ctrl+Shift+G (neither was used before; checked the key handler and the menus' gestures) and Esc.
- `MainWindow.Layout.cs`: `RefreshLayers` builds rows from `LayerRows`; `GroupRow` (chevron, glyph, bold name, count, lock
  if any member is locked, context menu) and `WidgetRow` (indented under a header, context menu for parts). One labelled
  Group/Ungroup/Take out button at the right end of the Layers buttons (the old icon-only Group and Ungroup buttons are
  gone). The list's selection maps through `LayerRows.PickFor`. Shortcuts list updated.
- `Views/PropertiesPanel.cs`: `Show(theme, w, alone)`; buttons under Group ("Edit this part alone" + "Ungroup", or "Whole
  group" + "Take out of group"); the position hint comes from `GroupScope.PositionHint`.
- `Ui/Kit.cs`: `Glyphs.ChevronRight`.

### Docs

`docs/TUTORIAL.md` (groups in Layers, moving one part, group and ungroup, Ctrl+L on a part, the order buttons) with two new
screenshots `docs/images/15-layers-groups.png` and `16-group-part-alone.png`; `AGENTS.md` (the rules above, test count).

## How it was checked

- `dotnet test src/Glance.Tests -c Release`: 1697 passed, 0 failed (1664 before, plus 33 new).
- Tests were written first and failed to build until the Core types existed. Mutation check: making the resize blocker
  ignore `alone`, and removing the "stay inside the group" press rule, each made a new test fail; both were restored.
- The editor (Release build from this worktree) was started with `--dark --new`, the **Gaming** template was picked (it has
  the same "CPU overview" group the user added), and it was driven with UI Automation only (no mouse or keyboard input):
  - Layers showed header rows for the four groups with counts and indented parts; folding the two gauge groups worked.
  - Clicking the "CPU overview 1" header selected the whole group: outline and handles around the card, the button read
    **Ungroup**, the inspector showed "Edit this part alone" and "Ungroup", the status line explained double-click.
  - Clicking the "CLOCK" row selected that part alone: handles on CLOCK only, the group's dotted outline around the card,
    X/Y showed CLOCK's own values with the "alone" hint, the button read **Take out**, the status line explained Esc.
  - First run showed the button's label cut off by the 32 px icon-button style; fixed (quiet style, moved to the end) and
    checked again.
  - Canvas, driven by window messages posted to the editor's own window (no real mouse or keyboard input, no focus change):
    one click on CLOCK selected the group "CPU overview 1"; a double-click selected CLOCK alone (status line and X/Y = 136/228
    confirmed it); dragging from the middle of CLOCK moved it to 156/237 with its size unchanged at 11, while the group's
    outline stayed at X 8, Y 166, width 262; Esc went back to the whole group. The toolbar's Ungroup removed the
    "CPU overview 1" header and one Undo brought it back.
  - A first try pressed 5 px from CLOCK's corner, which is on its resize handle, so the "drag" scaled the text instead.
    That is how handles have always worked; it is noted in the review because small parts are mostly handle.
  - The editor was stopped by its process id after each run; nothing was saved, and `%AppData%\Glance\settings.json` had the
    same SHA-256 before and after.
- **Not checked by hand**: the arrow keys, Ctrl+G / Ctrl+Shift+G (modifier keys cannot be posted reliably), the right-click
  menus and folding by mouse. Their rules are covered by the Core tests; the wiring is a few lines each in `MainWindow.cs`.

## Try it

1. Add **CPU overview** from **More widgets**. Layers shows "CPU overview 1" in bold with 8 parts under it.
2. Double-click **CLOCK** on the stage (or click it in Layers). Drag it, nudge it with the arrow keys, or type a new X.
   Only CLOCK moves.
3. Press **Esc**: the whole card is selected again. Drag it: everything moves together.
4. With the card selected, press **Ctrl+Shift+G** (or click **Ungroup**): the eight widgets are separate, nothing moved.
   **Ctrl+Z** puts the group back in one step.
