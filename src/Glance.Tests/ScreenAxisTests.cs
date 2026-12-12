using System.Reflection;
using Glance.Core.Editing;
using Glance.Core.Themes;

namespace Glance.Tests;

/// <summary>
/// Which way a number field's ^ and v (and the Up/Down keys and the mouse wheel) change its number. For a number that places
/// something vertically on the screen, ^ must move it up the screen, so the number (pixels from the top) gets smaller.
/// </summary>
public class ScreenAxisTests
{
    [Fact]
    public void Up_on_Y_moves_the_widget_up_the_screen()
    {
        var vertical = ScreenAxis.IsVertical(nameof(Widget.Y));
        Assert.True(vertical);
        Assert.Equal(-1, ScreenAxis.Step(up: true, vertical));    // ^, Up key, wheel up: Y smaller, the widget goes up
        Assert.Equal(+1, ScreenAxis.Step(up: false, vertical));   // v, Down key, wheel down: Y bigger, the widget goes down
    }

    [Theory]
    [InlineData(nameof(Widget.X))]
    [InlineData(nameof(Widget.Width))]
    [InlineData(nameof(Widget.Height))]
    [InlineData(nameof(Widget.Multiplier))]
    [InlineData(nameof(Widget.FontSize))]
    [InlineData(nameof(Widget.StartAngle))]
    public void Other_numbers_keep_up_meaning_bigger(string property)
    {
        var vertical = ScreenAxis.IsVertical(property);
        Assert.False(vertical);
        Assert.Equal(+1, ScreenAxis.Step(up: true, vertical));
        Assert.Equal(-1, ScreenAxis.Step(up: false, vertical));
    }

    [Fact]
    public void The_buttons_follow_the_direction_they_move_the_number()
    {
        // Y at its maximum: it can only get smaller, which is ^ (up the screen); v would go past the end
        Assert.Equal((true, false), ScreenAxis.Buttons(canGrow: false, canShrink: true, vertical: true));
        // Y at its minimum: only v (down the screen) can act
        Assert.Equal((false, true), ScreenAxis.Buttons(canGrow: true, canShrink: false, vertical: true));
        // any other number at its maximum: ^ would go past the end, v can act
        Assert.Equal((false, true), ScreenAxis.Buttons(canGrow: false, canShrink: true, vertical: false));
        Assert.Equal((true, true), ScreenAxis.Buttons(canGrow: true, canShrink: true, vertical: true));
        Assert.Equal((false, false), ScreenAxis.Buttons(canGrow: false, canShrink: false, vertical: true));
    }

    [Fact]
    public void Every_vertical_property_is_a_widget_number()
    {
        Assert.NotEmpty(ScreenAxis.VerticalProperties);
        foreach (var name in ScreenAxis.VerticalProperties)
            Assert.Equal(typeof(double), typeof(Widget).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.PropertyType);
    }
}
