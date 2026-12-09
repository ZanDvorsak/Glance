using Glance.Core.Themes;

namespace Glance.Tests;

/// <summary>Which widget a press on the editor preview picks: a widget under the pointer, or else the group whose
/// drawn box holds the point (so a group without a full-size card can be dragged by its empty space).</summary>
public class GroupHitTests
{
    // Group "G": two 40 x 40 panels side by side with a 40 px gap between them; the group's box is 20..140 x 20..60.
    private static (Theme t, Widget left, Widget right) TwoPanelGroup()
    {
        var t = Fake.Canvas(400, 300);
        var left = new Widget { Kind = WidgetKind.Panel, X = 20, Y = 20, Width = 40, Height = 40, Group = "G" };
        var right = new Widget { Kind = WidgetKind.Panel, X = 100, Y = 20, Width = 40, Height = 40, Group = "G" };
        t.Widgets.Add(left); t.Widgets.Add(right);
        return (t, left, right);
    }

    private static void Draw(Theme t) { using var _ = Fake.Render(t, null); }   // gives every widget its LastBounds

    [Fact]
    public void A_widget_under_the_pointer_wins_topmost_first()
    {
        var t = Fake.Canvas(400, 300);
        var below = new Widget { Kind = WidgetKind.Panel, X = 10, Y = 10, Width = 100, Height = 100 };
        var above = new Widget { Kind = WidgetKind.Panel, X = 50, Y = 50, Width = 100, Height = 100 };
        t.Widgets.Add(below); t.Widgets.Add(above);
        Draw(t);

        Assert.Equal(new GroupOps.PressHit(above, true), GroupOps.HitTest(t.Widgets, 60, 60));
        Assert.Equal(new GroupOps.PressHit(below, true), GroupOps.HitTest(t.Widgets, 20, 20));
        Assert.Null(GroupOps.HitTest(t.Widgets, 300, 250));
    }

    [Fact]
    public void A_member_under_the_pointer_is_still_a_direct_hit()
    {
        var (t, left, right) = TwoPanelGroup();
        Draw(t);
        Assert.Equal(new GroupOps.PressHit(left, true), GroupOps.HitTest(t.Widgets, 30, 30));
        Assert.Equal(new GroupOps.PressHit(right, true), GroupOps.HitTest(t.Widgets, 110, 30));
    }

    [Fact]
    public void The_gap_inside_a_group_box_picks_the_group_with_its_topmost_member_as_head()
    {
        var (t, _, right) = TwoPanelGroup();
        Draw(t);
        Assert.Equal(new GroupOps.PressHit(right, false), GroupOps.HitTest(t.Widgets, 80, 40));
        Assert.Null(GroupOps.HitTest(t.Widgets, 80, 70));    // below the box
        Assert.Null(GroupOps.HitTest(t.Widgets, 150, 40));   // right of the box
    }

    [Fact]
    public void The_clickable_box_is_the_drawn_union_box()
    {
        // members on a diagonal, so two corners and the middle of every edge of the box are empty space
        var t = Fake.Canvas(400, 300);
        var a = new Widget { Kind = WidgetKind.Panel, X = 20, Y = 20, Width = 20, Height = 20, Group = "G" };
        var b = new Widget { Kind = WidgetKind.Panel, X = 120, Y = 80, Width = 20, Height = 20, Group = "G" };
        t.Widgets.Add(a); t.Widgets.Add(b);
        Draw(t);
        var box = GroupOps.Union(new[] { a, b });
        const float e = 0.5f;

        var inside = new[]
        {
            (box.Right - e, box.Top + e), (box.Left + e, box.Bottom - e),          // the two empty corners
            (box.MidX, box.Top + e), (box.MidX, box.Bottom - e),                    // top and bottom edges
            (box.Left + e, box.MidY), (box.Right - e, box.MidY),                    // left and right edges
        };
        foreach (var (x, y) in inside)
            Assert.Equal(new GroupOps.PressHit(b, false), GroupOps.HitTest(t.Widgets, x, y));

        var outside = new[] { (box.MidX, box.Top - e), (box.MidX, box.Bottom + e), (box.Left - e, box.MidY), (box.Right + e, box.MidY) };
        foreach (var (x, y) in outside)
            Assert.Null(GroupOps.HitTest(t.Widgets, x, y));
    }

    [Fact]
    public void A_lone_widget_in_the_gap_is_hit_directly_even_below_the_group()
    {
        var (t, _, _) = TwoPanelGroup();
        var lone = new Widget { Kind = WidgetKind.Panel, X = 70, Y = 30, Width = 20, Height = 20 };
        t.Widgets.Insert(0, lone);   // below both members
        Draw(t);
        Assert.Equal(new GroupOps.PressHit(lone, true), GroupOps.HitTest(t.Widgets, 80, 40));
    }

    [Fact]
    public void Overlapping_group_boxes_pick_the_group_with_the_highest_member()
    {
        var (t, _, _) = TwoPanelGroup();
        // group H spans 0..200 x 0..100 with its members in the corners, so its box covers G's gap
        var h1 = new Widget { Kind = WidgetKind.Panel, X = 0, Y = 0, Width = 10, Height = 10, Group = "H" };
        var h2 = new Widget { Kind = WidgetKind.Panel, X = 190, Y = 90, Width = 10, Height = 10, Group = "H" };
        t.Widgets.Insert(0, h1);     // H's lower member sits below G ...
        t.Widgets.Add(h2);           // ... but its top member is above G, so H is the topmost group
        Draw(t);
        Assert.Equal(new GroupOps.PressHit(h2, false), GroupOps.HitTest(t.Widgets, 80, 40));

        t.Widgets.Remove(h2); t.Widgets.Insert(1, h2);   // now both H members are below G: G wins
        Draw(t);
        Assert.Equal("G", GroupOps.HitTest(t.Widgets, 80, 40)!.Value.Widget.Group);
    }

    [Fact]
    public void The_selected_group_box_wins_over_other_group_boxes()
    {
        var (t, left, _) = TwoPanelGroup();
        var h1 = new Widget { Kind = WidgetKind.Panel, X = 0, Y = 0, Width = 10, Height = 10, Group = "H" };
        var h2 = new Widget { Kind = WidgetKind.Panel, X = 190, Y = 90, Width = 10, Height = 10, Group = "H" };
        t.Widgets.Add(h1); t.Widgets.Add(h2);   // H is above G
        Draw(t);
        // with G selected, its own drawn box keeps the press, and the selected member stays the head
        Assert.Equal(new GroupOps.PressHit(left, false), GroupOps.HitTest(t.Widgets, 80, 40, selected: left));
        // outside G's box H still answers
        Assert.Equal(new GroupOps.PressHit(h2, false), GroupOps.HitTest(t.Widgets, 150, 80, selected: left));
    }

    [Fact]
    public void Hidden_members_neither_extend_the_box_nor_become_the_head()
    {
        var (t, left, right) = TwoPanelGroup();
        var far = new Widget { Kind = WidgetKind.Panel, X = 300, Y = 200, Width = 20, Height = 20, Group = "G" };
        t.Widgets.Add(far);
        Draw(t);
        far.Visible = false;
        Assert.Null(GroupOps.HitTest(t.Widgets, 200, 100));                       // the hidden member's area is not in the box
        Assert.Equal(new GroupOps.PressHit(right, false), GroupOps.HitTest(t.Widgets, 80, 40));   // head is the topmost visible member

        right.Visible = false;   // one visible member left: no gap to click any more
        Assert.Null(GroupOps.HitTest(t.Widgets, 80, 40));
        Assert.Equal(new GroupOps.PressHit(left, true), GroupOps.HitTest(t.Widgets, 30, 30));
    }

    [Fact]
    public void A_hidden_selected_widget_does_not_claim_its_group_box()
    {
        var (t, left, right) = TwoPanelGroup();
        Draw(t);
        left.Visible = false; right.Visible = false;
        Assert.Null(GroupOps.HitTest(t.Widgets, 80, 40, selected: left));
    }

    [Fact]
    public void A_hidden_selected_member_gives_way_to_the_topmost_group()
    {
        var (t, _, _) = TwoPanelGroup();
        var hiddenMid = new Widget { Kind = WidgetKind.Panel, X = 70, Y = 25, Width = 10, Height = 10, Group = "G" };
        var h1 = new Widget { Kind = WidgetKind.Panel, X = 0, Y = 0, Width = 10, Height = 10, Group = "H" };
        var h2 = new Widget { Kind = WidgetKind.Panel, X = 190, Y = 90, Width = 10, Height = 10, Group = "H" };
        t.Widgets.Add(hiddenMid); t.Widgets.Add(h1); t.Widgets.Add(h2);   // H is above G
        Draw(t);
        hiddenMid.Visible = false;
        // G's box (from its visible members) still covers the gap, but a hidden selection draws no box, so it claims nothing
        Assert.Equal(new GroupOps.PressHit(h2, false), GroupOps.HitTest(t.Widgets, 80, 40, selected: hiddenMid));
    }

    [Fact]
    public void A_selection_from_another_page_is_never_the_head()
    {
        var (t, _, right) = TwoPanelGroup();
        Draw(t);
        var elsewhere = new Widget { Kind = WidgetKind.Panel, X = 20, Y = 20, Width = 40, Height = 40, Group = "G" };   // same group name, not on this page
        Assert.Equal(new GroupOps.PressHit(right, false), GroupOps.HitTest(t.Widgets, 80, 40, selected: elsewhere));
    }

    [Fact]
    public void Ignoring_groups_leaves_only_direct_hits()
    {
        var (t, left, _) = TwoPanelGroup();
        Draw(t);
        Assert.Null(GroupOps.HitTest(t.Widgets, 80, 40, selected: left, ignoreGroups: true));
        Assert.Equal(new GroupOps.PressHit(left, true), GroupOps.HitTest(t.Widgets, 30, 30, ignoreGroups: true));
    }
}
