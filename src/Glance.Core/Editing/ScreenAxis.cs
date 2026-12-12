namespace Glance.Core.Editing;

/// <summary>
/// Which way a number field's ^ and v (and the Up/Down keys and the mouse wheel in it) change its number. Normally ^ makes the
/// number bigger. A number that places something vertically on the screen counts pixels down from the top, so a bigger number
/// is lower on the screen; for those, ^ moves the thing up the screen and makes the number smaller. The number shown and saved
/// stays the same; only the direction of the controls is mirrored. Pure, so the rule can be tested; the editor applies it with
/// <c>ScreenDirection</c> (Glance.App/Ui).
/// </summary>
public static class ScreenAxis
{
    /// <summary>The widget properties that place something vertically on the screen (pixels from the top).</summary>
    public static IReadOnlyList<string> VerticalProperties { get; } = ["Y"];

    /// <summary>Whether the number field for this widget property moves something up or down the screen.</summary>
    public static bool IsVertical(string property) => VerticalProperties.Contains(property);

    /// <summary>
    /// How a spin changes the number: +1 for bigger, -1 for smaller. <paramref name="up"/> is ^, the Up key or the wheel
    /// turned up; <paramref name="vertical"/> is a field that places something vertically on the screen.
    /// </summary>
    public static int Step(bool up, bool vertical) => up != vertical ? +1 : -1;

    /// <summary>
    /// Which of ^ and v can act, given whether the number can still grow and shrink (not at its maximum or minimum, a valid
    /// number typed, not read-only).
    /// </summary>
    public static (bool Up, bool Down) Buttons(bool canGrow, bool canShrink, bool vertical) =>
        vertical ? (canShrink, canGrow) : (canGrow, canShrink);
}
