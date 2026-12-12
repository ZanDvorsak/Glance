# Review: ^ on Y moves the widget up the screen (spinner-arrows)

- **Verdict:** ready to merge. It is small, the rule is tested in Core, and the editor was checked by hand: buttons, Up/Down keys,
  mouse wheel, and the enabled state at both ends of the range.
- **Base:** `main` `073a5e9` (0.4.1). **Branch:** `claude/spinner-arrows`. Not pushed.
- **Build/tests:** `Glance.App` builds with 0 errors and no new warnings. `dotnet test src/Glance.Tests -c Release`: 1501/1501 passed (18 s).

## The report and what it really was

The user said the arrows on the number fields were "up is down and down is up". Reproduced first on an unchanged build of main
(template Essentials, layer "CPU value", clicks sent as window messages, so the real pointer never moved):

| Field | ^ | v |
|---|---|---|
| Multiplier | 1 -> 2 | 2 -> 1 |
| X | 30 -> 31 | 31 -> 30 |
| Y | 51.1 -> 52.1 | 52.1 -> 51.1 |

The arrows changed the numbers correctly; the wheel and the Up/Down keys did the same. But Y counts pixels down from the top, so
^ moved the widget *down* the screen. The user confirmed that this was the complaint ("compared to the screen where items are
moving not the values") and asked for ^ to move the widget up.

## Change

- `Glance.Core/Editing/ScreenAxis.cs` (new, pure): `VerticalProperties` (`Y`), `IsVertical(property)`, `Step(up, vertical)` (+1 or -1)
  and `Buttons(canGrow, canShrink, vertical)` (which of ^ and v can act).
- `Glance.App/Ui/ScreenDirection.cs` (new): `ScreenDirection.Apply(nud)` gives a `NumericUpDown` a control theme based on Fluent's,
  whose template uses `ScreenVerticalSpinner` instead of `ButtonSpinner`. The spinner:
  - overrides `OnSpin`, so ^, the Up key and the wheel turned up ask the number to get smaller (and copies `Handled` back, so the
    wheel does not also scroll the properties panel);
  - re-enables its two buttons after each of `ButtonSpinner`'s three `SetButtonUsage` calls (template applied, valid directions
    changed, `AllowSpin` changed), so ^ stays enabled at Y's maximum and v at its minimum.
  - `NumericUpDown` still does the stepping, clamping, parsing and its own checks; the value shown and saved is unchanged.
- `PropertiesPanel.Num`: `if (ScreenAxis.IsVertical(prop)) ScreenDirection.Apply(nud);`.

**Fields changed:** only the widget's Y in "Position and size". Every number field was checked: X, Width, Height, Multiplier, Min, Max,
Thickness, Line width, Start angle, Sweep, History, Corner radius, Opacity, Warn at, Critical at, Size and the page duration. None
of them places something vertically. There is no shadow or offset Y and no line-end Y in the model (`Widget` has only `X` and `Y`).
Height makes the box taller, so ^ still means bigger there.

## Proof

- Tests first: `ScreenAxisTests` (9 cases) ran against a stub with today's behaviour (no vertical properties, ^ always +1) and
  3 failed (`Up_on_Y_moves_the_widget_up_the_screen`, `The_buttons_follow_the_direction_they_move_the_number`,
  `Every_vertical_property_is_a_widget_number`). All 9 pass with the rule.
- In the editor (worktree Release build, template Essentials, never the user's themes):
  - Y: ^ 50.1 -> 49.1 -> 48.1, v 48.1 -> 49.1. Up key 51.1 -> 50.1, Down key 50.1 -> 51.1. Wheel up 48.1 -> 47.1, wheel down 47.1 -> 48.1 -> 49.1.
  - Unchanged: X ^ 30 -> 31 and v back; Multiplier ^/v, keys and wheel 1 <-> 2.
  - At Y = 4000 (maximum): ^ enabled, v disabled; v did nothing; ^ went to 3999. X at 4000: ^ disabled, v enabled, as before.
  - Text that does not parse: both buttons disabled, as Fluent does.
  - The field looks the same as the others (screenshot compared).

## Findings

1. **Copied template (low).** `ScreenDirection.Build` repeats Fluent 12.2's `NumericUpDown` template (parts and bindings) because
   the spinner inside it cannot be swapped any other way. The other setters come from Fluent's theme (`BasedOn`). After an Avalonia
   upgrade, compare it with Fluent's `NumericUpDown.xaml` again. If it drifts, the Y field could look slightly different from the
   other number fields; nothing breaks.
2. **Empty field (low, pre-existing, mirrored).** With the text cleared, `NumericUpDown` sets the minimum on ^ and the maximum on v.
   On Y this is mirrored: ^ on an empty Y gives 4000 and v gives -2000. Typing a number is the usual way out; left as is.
3. **No automated test of the Avalonia wiring (medium).** `Glance.Tests` has no Avalonia or headless setup (AGENTS.md: the App has no
   tests). Adding `Avalonia.Headless` would be a new package, which needs the user's yes. The wiring was checked by hand instead (above).
   A headless test could raise `Spin` on a `NumericUpDown` with `ScreenDirection.Apply` and check the value goes down.
4. **`NumericUpDown.Spinned` reports the mirrored direction (nit).** For ^ on Y it says `Decrease`. Nothing in Glance subscribes to it.
5. **Merge with `claude/group-typed-resize` (note).** That branch builds its own `NumericUpDown`s for X, Y, Width and Height in
   `PropertiesPanel.Position` instead of calling `Num`. After both merge, its `Field` must call
   `if (ScreenAxis.IsVertical(name)) ScreenDirection.Apply(nud);`, or a group's Y goes back to the old direction. There is no textual
   conflict to remind whoever merges, because this branch only touches `Num`.
