using Glance.Core.Editing;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Tests;

/// <summary>
/// The inspector's X, Y, Width and Height while a widget of a group is selected (bug: typing Width resized only the
/// selected widget while the mouse resized the whole group). They act on the group's outline, the box the editor draws.
/// </summary>
public class GroupTypedResizeTests
{
    private sealed record Sample(Theme Theme, Widget Card, Widget Label, Widget Bar, Widget Lone)
    {
        public Widget[] Members => new[] { Card, Label, Bar };
        public SKRect Box => GroupOps.Union(Members);
    }

    private static Sample Make()
    {
        var t = Fake.Canvas(480, 320);
        var card = new Widget { Kind = WidgetKind.Panel, Name = "Card", X = 20, Y = 20, Width = 100, Height = 60, CornerRadius = 10, Group = "Group 1" };
        var label = new Widget { Kind = WidgetKind.Text, Text = "CPU", X = 30, Y = 30, FontSize = 20, Group = "Group 1" };
        var bar = new Widget { Kind = WidgetKind.Bar, X = 20, Y = 90, Width = 100, Height = 10, Group = "Group 1" };
        var lone = new Widget { Kind = WidgetKind.Panel, X = 300, Y = 200, Width = 50, Height = 50 };
        t.Widgets.Add(card); t.Widgets.Add(label); t.Widgets.Add(bar); t.Widgets.Add(lone);
        using var bmp = Fake.Render(t, null);   // gives every widget its LastBounds, as the editor's preview does
        return new Sample(t, card, label, bar, lone);
    }

    private static (double, double, double, double, double, double) State(Widget w) => (w.X, w.Y, w.Width, w.Height, w.FontSize, w.CornerRadius);

    /// <summary>What dragging one of the group box's handles to <paramref name="px"/>, <paramref name="py"/> does.</summary>
    private static Sample Dragged(Handle handle, double px, double py)
    {
        var s = Make();
        new GroupOps.Scaler(s.Members, s.Box).Apply(GroupOps.DragRect(s.Box, handle, px, py, false, 8));
        return s;
    }

    [Fact]
    public void Typing_width_scales_the_whole_group_like_dragging_the_right_handle()
    {
        var s = Make();
        var box = s.Box;
        new PositionFields(s.Theme.Widgets, s.Card).Set("Width", 200);

        var expected = Dragged(Handle.Right, box.Left + 200, 0);
        Assert.Equal(State(expected.Card), State(s.Card));
        Assert.Equal(State(expected.Label), State(s.Label));
        Assert.Equal(State(expected.Bar), State(s.Bar));
        Assert.Equal(200, s.Bar.Width);   // not just the selected card: the bar under it grows too
        Assert.Equal((300, 200, 50, 50), (s.Lone.X, s.Lone.Y, s.Lone.Width, s.Lone.Height));   // widgets outside the group stay
    }

    [Fact]
    public void Typing_height_scales_the_whole_group_like_dragging_the_bottom_handle()
    {
        var s = Make();
        var box = s.Box;
        new PositionFields(s.Theme.Widgets, s.Card).Set("Height", 160);

        var expected = Dragged(Handle.Bottom, 0, box.Top + 160);
        Assert.Equal(State(expected.Card), State(s.Card));
        Assert.Equal(State(expected.Label), State(s.Label));
        Assert.Equal(State(expected.Bar), State(s.Bar));
    }

    [Fact]
    public void The_fields_show_the_group_outline()
    {
        var s = Make();
        var box = s.Box;
        var f = new PositionFields(s.Theme.Widgets, s.Label);   // whichever member is selected, the numbers are the group's
        Assert.Equal(Math.Round(box.Left), f.Get("X"));
        Assert.Equal(Math.Round(box.Top), f.Get("Y"));
        Assert.Equal(Math.Round(box.Width), f.Get("Width"));
        Assert.Equal(Math.Round(box.Height), f.Get("Height"));
        Assert.True(f.IsGroup);
    }

    [Fact]
    public void Typing_x_or_y_moves_every_member_by_the_same_amount()
    {
        var s = Make();
        var f = new PositionFields(s.Theme.Widgets, s.Card);
        var before = s.Members.Select(State).ToArray();
        f.Set("X", f.Get("X") + 15);
        f.Set("Y", f.Get("Y") - 7);

        var after = s.Members.Select(State).ToArray();
        for (int i = 0; i < before.Length; i++)
        {
            Assert.Equal(before[i].Item1 + 15, after[i].Item1);
            Assert.Equal(before[i].Item2 - 7, after[i].Item2);
            Assert.Equal((before[i].Item3, before[i].Item4, before[i].Item5, before[i].Item6), (after[i].Item3, after[i].Item4, after[i].Item5, after[i].Item6));
        }
        Assert.Equal((300, 200), (s.Lone.X, s.Lone.Y));
    }

    [Fact]
    public void Typing_a_value_digit_by_digit_loses_nothing_on_the_way()
    {
        // the number box hands over 2, then 25, then 250 while the user types; 2 squeezes the group to its minimum,
        // and building 250 from that squeezed state would leave fonts and corners wrong
        var once = Make();
        new PositionFields(once.Theme.Widgets, once.Card).Set("Width", 250);

        var typed = Make();
        var f = new PositionFields(typed.Theme.Widgets, typed.Card);
        f.Set("Width", 2);
        using (Fake.Render(typed.Theme, null)) { }   // the preview redraws in between
        f.Set("Width", 25);
        f.Set("Width", 250);

        foreach (var (a, b) in once.Members.Zip(typed.Members)) Assert.Equal(State(a), State(b));
    }

    [Fact]
    public void A_typed_value_reads_back_at_once_and_the_next_field_builds_on_it()
    {
        var s = Make();
        var box = s.Box;
        var f = new PositionFields(s.Theme.Widgets, s.Card);
        f.Set("Width", 200);
        Assert.Equal(200, f.Get("Width"));   // before any redraw: the box on screen has not caught up yet
        f.Set("Height", 160);
        Assert.Equal((200, 160), (f.Get("Width"), f.Get("Height")));

        var expected = Make();
        new GroupOps.Scaler(expected.Members, expected.Box).Apply(new SKRect(box.Left, box.Top, box.Left + 200, box.Top + 160));
        foreach (var (a, b) in expected.Members.Zip(s.Members)) Assert.Equal(State(a), State(b));
    }

    [Fact]
    public void A_change_made_elsewhere_between_two_typed_values_is_kept()
    {
        var s = Make();
        var f = new PositionFields(s.Theme.Widgets, s.Card);
        f.Set("Width", 200);
        using (Fake.Render(s.Theme, null)) { }
        foreach (var w in s.Members) w.X += 40;   // the group is dragged on the canvas
        using (Fake.Render(s.Theme, null)) { }

        f.Set("Height", 160);
        Assert.Equal(60, s.Card.X);                    // the drag is not undone
        Assert.Equal(200, s.Card.Width);               // nor the earlier typed width
        Assert.Equal(f.Get("X"), Math.Round(s.Box.Left));
    }

    [Fact]
    public void One_typed_value_is_one_undo_step_for_the_whole_group()
    {
        var s = Make();
        var start = s.Theme.ToSnapshot();
        var undo = new UndoManager(start);
        new PositionFields(s.Theme.Widgets, s.Card).Set("Width", 200);   // one synchronous change: the editor's 450 ms commit makes it one step
        Assert.True(undo.Commit(s.Theme.ToSnapshot()));
        Assert.Equal(start, undo.Undo());
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void A_widget_without_a_group_still_edits_only_itself()
    {
        var s = Make();
        var f = new PositionFields(s.Theme.Widgets, s.Lone);
        Assert.False(f.IsGroup);
        Assert.Equal((300, 200, 50, 50), (f.Get("X"), f.Get("Y"), f.Get("Width"), f.Get("Height")));
        f.Set("Width", 80); f.Set("X", 310);
        Assert.Equal((310, 200, 80, 50), (s.Lone.X, s.Lone.Y, s.Lone.Width, s.Lone.Height));
        Assert.Equal(100, s.Card.Width);
    }

    [Fact]
    public void Clearing_the_group_makes_the_fields_edit_the_widget_alone()
    {
        var s = Make();
        var f = new PositionFields(s.Theme.Widgets, s.Card);
        Assert.True(f.IsGroup);
        s.Card.Group = "";
        Assert.False(f.IsGroup);
        f.Set("Width", 150);
        Assert.Equal(150, s.Card.Width);
        Assert.Equal(100, s.Bar.Width);
    }
}
