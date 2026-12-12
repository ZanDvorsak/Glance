# Typed position and size for a group: a walkthrough

This walkthrough is for a mid-level developer. It explains why typing a width in the inspector resized one widget while
the mouse resized the whole group, and how the inspector's position fields now act on the group.

**The change:** branch `claude/group-typed-resize` on top of `main` `073a5e9` (0.4.1).
**Files:** new `src/Glance.Core/Themes/PositionFields.cs`; `src/Glance.App/Views/PropertiesPanel.cs` (`Position`,
`RefreshPosition`); one line in `src/Glance.App/MainWindow.cs` (`RenderPreview`); new `src/Glance.Tests/GroupTypedResizeTests.cs`.
**Review:** `docs/reviews/review-group-typed-resize.md`.

---

## 1. The report

The user selected a group on the canvas (a premade card: a Panel named "Card" plus labels, gauges and graphs, all with
Group "Group 1"). The selection box went round the whole group, and dragging its handles scaled all of it. Typing 230 into
Width in the inspector on the right resized only the Card panel. The rest of the group stayed as it was.

## 2. Two paths into the same widgets

**The mouse.** `MainWindow.SelectionBox()` asks `GroupOps.Members` for the selected widget's group. With two or more
members, the box is `GroupOps.Union(members)`: the rectangle around where the visible members were last drawn
(`Widget.LastBounds`, set by the renderer). A press on a handle creates a `GroupOps.Scaler` with that box. Each pointer move
turns the pointer position into a new outer rectangle with `GroupOps.DragRect`, and `Scaler.Apply` lays every member out
for it. The scaler always starts from the state it remembered, so dragging back and forth loses nothing.

**The inspector.** `PropertiesPanel.Show(theme, widget)` builds its rows by reflection on property names. `Position(box)`
added four `Num` rows bound to the selected widget's `X`, `Y`, `Width` and `Height`. Typing called
`PropertyInfo.SetValue(widget, value)` on that one widget. Nothing in that path knew about groups.

So the canvas treated a group as one object, and the inspector treated it as the one widget that happened to be selected.
That was true for all four fields. X and Y moved only that widget, and Width and Height resized only it. A text widget's
inspector had no Width or Height at all, though its group has a box.

## 3. What the fields mean now

A widget on its own keeps its own X, Y, Width and Height, exactly as before.

A widget in a group of two or more on its page shows **the group's outline**, the box drawn on the canvas, rounded to
whole pixels. The numbers match the selection box. Edits act on the whole group, the way the mouse does:

| Field | What a typed value does | Mouse equivalent |
|---|---|---|
| X, Y | moves every member by the same whole-pixel amount | dragging the group, or arrow keys |
| Width | keeps the left edge and scales the group to the new width | dragging the right handle |
| Height | keeps the top edge and scales the group to the new height | dragging the bottom handle |

Width and Height show for every kind of widget in a group, text included, because the group has a box. A hint under the
fields says which group they belong to, how many widgets it has, and that clearing Group edits the widget alone.

## 4. `PositionFields` (Core)

The logic lives in Core so it can be tested. The editor has no UI tests. One `PositionFields` is created for the selected
widget each time the inspector shows it.

- `IsGroup` and `Count` look the members up on every call. Typing a new Group in the inspector therefore switches the
  fields between widget and group without rebuilding the panel.
- `Get(field)` returns the widget's own value, or the outline's. The outline is `GroupOps.Union`. If nothing has been
  drawn yet, it falls back to the members' own rectangles.
- `Set(field, value)` works out the new outer rectangle and hands it to a `GroupOps.Scaler`. Width and Height go through
  `GroupOps.DragRect` with the right or bottom handle and the same 8 px floor as a drag. A typed width therefore produces
  exactly the rectangle that dragging the right handle to `left + width` would. X and Y offset the rectangle by
  `value - shown value`, a whole number, so every member moves by the same whole number of pixels.

There is no second resize implementation. A typed edit is a drag that jumps straight to its end.

### The typing problem, and runs

Avalonia's `NumericUpDown` updates `Value` while you type. Typing 250 into Width hands over 2, then 25, then 250. Scaling
each value from the previous result would be lossy. Width 2 squeezes the group to the 8 px floor, fonts clamp to 4 and
widths to 1, and scaling up from that state does not bring them back.

So a series of edits on one group is a **run**. It holds one `Scaler`, made from the group as it was before the first edit,
plus the outline asked for so far. Each edit changes that target rectangle and re-applies it from the start state, as a drag
does. `GroupTypedResizeTests.Typing_a_value_digit_by_digit_loses_nothing_on_the_way` checks that 2, 25, 250 ends exactly
where typing 250 at once does.

While a run is active, `Get` returns the run's target. The field then shows what was typed straight away, before the next
redraw has updated `LastBounds`. A second field in the same run builds on the first. Width then Height is one rectangle
applied from the start state, not two scalings.

A run must never undo changes made elsewhere. If the group was dragged, undone or edited in another field since the run
began, re-applying the old scaler would revert that change. The run therefore subscribes to each member's
`PropertyChanged`. Any change it did not make itself ends the run, and so does a change in the member list. The next edit
then starts from the group as it is. The inspector also ends the run when it shows another widget (`EndRun`, which also
drops the subscriptions).

Leaving a field does **not** end the run. The first version did, and the live check in section 8 caught the problem: UI
Automation's `SetValue` moves keyboard focus, so each handed-over value began a new run and 1, 10, 100 compounded. Real
keyboard typing keeps focus, but the rule bought nothing. A change made elsewhere already ends the run. Keeping it is also
lossless when someone types 2, leaves the field, and comes back to type 250. The only cost is cosmetic. While a run lasts,
the fields show the outline that was typed. If a sensor's text later grows a few pixels wider, the fields keep showing
the typed outline until the next edit of any other kind.

## 5. The inspector (`PropertiesPanel.Position`)

The four rows are built directly instead of through the reflection-based `Num`:

- A value change calls `fields.Set(name, value)` and raises `Edited`, unless `_suppress` is set because the panel is
  writing the value itself.
- A shared refresh writes `fields.Get(name)` into each box. It skips a box that has keyboard focus, so a number is never
  rewritten while it is being typed. Without this, typing "2" would show "8", the floor, under the cursor. Leaving the
  box runs the refresh. The refresh also shows or hides Width and Height and the group hint.
- The refresh runs when the selected widget raises `X`, `Y`, `Width` or `Height` (the existing `_updaters` hook). It also
  runs after every preview render: `MainWindow.RenderPreview` calls `_props.RefreshPosition()`. A group's outline
  changes without any property change on the selected widget. Another member moves, a sensor's text gets wider, or the
  redraw after a resize lands. The refresh is a page scan and four comparisons every 66 ms on the UI thread, with no
  I/O.

## 6. Undo

Undo needed no change. `MainWindow.OnModelChanged` restarts a 450 ms timer on every model change, and the burst becomes one
undo step when it fires. A typed value changes all the members in one synchronous call, so it is one step, like a drag. The
existing debounce applies to typing too: digits typed within 450 ms of each other become one step, as they always have for
a single widget. `One_typed_value_is_one_undo_step_for_the_whole_group` checks that one commit after a typed width, then
one undo, restores every member.

## 7. Tests (`GroupTypedResizeTests`)

The sample is a Panel "Card", a Text label and a Bar in "Group 1", plus a widget outside the group. It is rendered once so
every widget has its `LastBounds`, as in the editor.

- Width and Height match what the right and bottom handle drags produce, member by member, through the same `Scaler` and
  `DragRect`. The widget outside the group is untouched.
- The fields show the rounded outline whichever member is selected.
- X and Y move every member by the same amount and change no size, font or corner.
- Typing digit by digit loses nothing. A typed value reads back at once, and the next field builds on it.
- A change made elsewhere between two typed values (a canvas drag) is kept.
- One typed value is one undo step.
- A widget without a group, or one whose Group was just cleared, edits only itself.

Before the fix the class was first added with today's behaviour (the four fields set the selected widget only). Six of the
ten tests failed. The four that passed check things that were already true: the ungrouped case, undo, and the
digit-by-digit and "kept" cases, which hold trivially when nothing scales. All ten pass after the fix.

## 8. Checked in the running editor

The editor was started from the branch's build with `--dark --new`, from the Dashboard template (not one of the user's
themes), and driven by UI Automation only, with no mouse or keyboard input. Nothing was saved, and `settings.json` was
byte-identical afterwards.

- Selecting a grouped "Card" in the layers list showed X 320, Y 165, Width 150, Height 150, the group's box, and the hint
  ("outline of Video memory ring 1 (2 widgets)").
- Width set to 1, then 10, then 100: the box became 100 wide, the ring shrank with it, and the card's corner radius
  became 9.3 (14 x 100/150). The first build showed 0.9 here, the compounding bug described in section 4.
- X set to 40 moved the card and its ring together. One undo put the group back at X 320.

Not checked by hand: real keyboard typing (sending keystrokes would have gone to the user's desktop), the spinner
buttons, and the fields following a drag of the handles live. The review lists these.
