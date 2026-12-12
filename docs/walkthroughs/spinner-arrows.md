# Spinner arrows: a walkthrough of "^ on Y moves the widget up"

This walkthrough is for a mid-level developer. It explains why the editor's Y field felt backwards, and how one shared helper makes
its ^ button, the Up key and the mouse wheel move the widget up the screen without changing the number Glance stores.

**The change:** branch `claude/spinner-arrows` on top of `main` `073a5e9`.
**Files:** `src/Glance.Core/Editing/ScreenAxis.cs` (new), `src/Glance.App/Ui/ScreenDirection.cs` (new),
`src/Glance.App/Views/PropertiesPanel.cs` (one line), `src/Glance.Tests/ScreenAxisTests.cs` (new), and a line in `AGENTS.md`.
**Review:** `docs/reviews/review-spinner-arrows.md`.

---

## 1. The report

"Up is down and down is up" on the number fields, with a screenshot of Multiplier, X and Y. Running the unchanged editor showed
that every field did what its arrow says to the *number*: ^ made it bigger, v smaller, and the Up/Down keys and the wheel agreed.
The surprise was on the screen. Glance, like Skia and most graphics code, puts y = 0 at the top and counts down. A bigger Y is
lower on the screen, so pressing ^ on Y moved the widget down. The user confirmed that the problem was the movement, not the value.

So the fix is about direction, not data: Y stays "pixels from the top" in the field, in `theme.json` and in the renderer. Only the
controls that nudge it are mirrored.

## 2. The rule, in Core

`ScreenAxis` is a tiny pure class, so it can be tested without any UI:

```csharp
public static IReadOnlyList<string> VerticalProperties { get; } = ["Y"];
public static bool IsVertical(string property) => VerticalProperties.Contains(property);
public static int Step(bool up, bool vertical) => up != vertical ? +1 : -1;
public static (bool Up, bool Down) Buttons(bool canGrow, bool canShrink, bool vertical) =>
    vertical ? (canShrink, canGrow) : (canGrow, canShrink);
```

`up` means ^, the Up key or the wheel turned up. For a normal field, up is +1. For a vertical one it is -1: the number gets
smaller and the widget rises. `Buttons` answers "which arrow can still do something?". At Y's maximum the number can only shrink,
and shrinking is now ^, so ^ must stay enabled and v must be disabled.

Every number field in the panel was checked for something that moves vertically. Only Y does: there is no shadow offset or line end
in the model, and Height changes size, where ^ = taller still reads right.

## 3. Where Avalonia decides the direction

A `NumericUpDown` has no idea about arrows. Its template holds a `ButtonSpinner` (`PART_Spinner`) and a `TextBox`. The spinner turns
every kind of input into one routed event, `Spin`, with a direction:

- `PART_IncreaseButton` click: `Increase`; `PART_DecreaseButton` click: `Decrease`.
- Up key: `Increase`; Down key: `Decrease` (`ButtonSpinner.OnKeyDown`).
- Wheel: `Increase` when turned up (`ButtonSpinner.OnPointerWheelChanged`).

All three go through the spinner's `OnSpin`, which first checks `ValidSpinDirection` (set by the `NumericUpDown`: `Increase` while the
value is below its maximum, `Decrease` while above its minimum) and then raises `Spin`. The `NumericUpDown` listens and adds or
subtracts `Increment`. The spinner also enables each button from the same flags.

That gives one place that sees every input: `OnSpin`. Flipping the direction there flips buttons, keys and wheel together, and the
`NumericUpDown`'s own checks then line up by themselves. ^ asks for `Decrease`, which is valid while Y is above its minimum, and
`NumericUpDown` subtracts. Only the buttons' enabled state still follows the unflipped flags, so it needs correcting.

## 4. The App side: `ScreenDirection`

`OnSpin` is protected and the spinner is created by the template, so the fix needs a spinner subclass *and* a template that uses it:

```csharp
internal sealed class ScreenVerticalSpinner : ButtonSpinner
{
    protected override Type StyleKeyOverride => typeof(ButtonSpinner);   // keep Fluent's look

    protected override void OnSpin(SpinEventArgs e)
    {
        var bigger = ScreenAxis.Step(up: e.Direction == SpinDirection.Increase, vertical: true) > 0;
        var mirrored = new SpinEventArgs(SpinEvent, bigger ? SpinDirection.Increase : SpinDirection.Decrease, e.UsingMouseWheel);
        base.OnSpin(mirrored);
        e.Handled = mirrored.Handled;   // the wheel reads this; without it the panel would scroll as well
    }
    // + OnApplyTemplate / OnValidSpinDirectionChanged / OnAllowSpinChanged: base first, then SetButtons() with ScreenAxis.Buttons
}
```

`ButtonSpinner` sets the buttons' `IsEnabled` in exactly three overridable places. The subclass lets each one run, then sets the
buttons again from `ScreenAxis.Buttons`. Because the result depends only on the spinner's current flags, it is right whatever order
or values the `NumericUpDown` writes. When the text does not parse, the flags are `None` and both buttons stay disabled, as in Fluent.

`ScreenDirection.Apply(nud)` sets a `ControlTheme` that is `BasedOn` Fluent's `NumericUpDown` theme (colours, padding, corner radius)
and replaces only `Template` with a code copy of Fluent 12.2's template: `DataValidationErrors` > `ScreenVerticalSpinner`
(`PART_Spinner`) > `TextBox` (`PART_TextBox`), with the same template bindings. The theme is built once and shared.

In the properties panel it is one line in `Num`:

```csharp
if (ScreenAxis.IsVertical(prop)) ScreenDirection.Apply(nud);   // Y: ^ moves the widget up the screen
```

Any other code that builds a Y field, for example the group position fields on `claude/group-typed-resize`, should make the same call.

## 5. How it was checked

- `ScreenAxisTests` first ran against a stub with the old behaviour and failed (3 of 9), then passed with the rule.
- In the editor (Essentials template, a new theme): ^ on Y went 50.1 -> 49.1, v back; Up/Down keys and the wheel the same way;
  X and Multiplier unchanged. At Y = 4000, ^ was enabled and v disabled, and ^ went to 3999.
- Full suite: 1501 passed.

What is not covered automatically: the Avalonia wiring itself. The test project has no Avalonia headless setup, and adding one is a
new package (needs the user's yes). If one is added later, a test can build a `NumericUpDown`, call `ScreenDirection.Apply`, press the
increase button and check that the value goes down.
