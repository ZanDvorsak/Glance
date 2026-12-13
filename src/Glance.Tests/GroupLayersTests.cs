using System.Collections.ObjectModel;
using Glance.Core.Editing;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Tests;

/// <summary>Groups in Layers, Ungroup and moving one part of a group (design note group-layers-ungroup): what a press, a
/// double-click, Alt and Esc pick; what a drag, the handles, the arrow keys and typed values then move; locks; ungroup and
/// take-out keeping positions in one undo step; the Layers rows and how the order buttons treat groups.</summary>
public class GroupLayersTests
{
    // bottom to top: Lone, then group G (Card, Label, Value), then group H (Other A, Other B)
    private sealed record Page(Theme T, Widget Lone, Widget Card, Widget Label, Widget Value, Widget A, Widget B)
    {
        public ObservableCollection<Widget> W => T.Widgets;
    }

    private static Page Sample()
    {
        var t = Fake.Canvas(400, 300);
        var lone = new Widget { Kind = WidgetKind.Panel, Name = "Lone", X = 300, Y = 200, Width = 50, Height = 50 };
        var card = new Widget { Kind = WidgetKind.Panel, Name = "Card", X = 20, Y = 20, Width = 60, Height = 40, Group = "G" };
        var label = new Widget { Kind = WidgetKind.Text, Name = "Label", Text = "CPU", X = 100, Y = 30, FontSize = 20, Group = "G" };
        var value = new Widget { Kind = WidgetKind.Panel, Name = "Value", X = 200, Y = 30, Width = 40, Height = 20, Group = "G" };
        var a = new Widget { Kind = WidgetKind.Panel, Name = "Other A", X = 20, Y = 150, Width = 40, Height = 40, Group = "H" };
        var b = new Widget { Kind = WidgetKind.Panel, Name = "Other B", X = 80, Y = 150, Width = 40, Height = 40, Group = "H" };
        foreach (var w in new[] { lone, card, label, value, a, b }) t.Widgets.Add(w);
        using var bmp = Fake.Render(t, null);   // gives every widget its LastBounds
        return new Page(t, lone, card, label, value, a, b);
    }

    private static (float X, float Y) Mid(Widget w) => (w.LastBounds.MidX, w.LastBounds.MidY);
    private static EditorPick? Press(Page p, (float X, float Y) at, EditorPick? current = null, bool alt = false, bool dbl = false) =>
        GroupScope.Press(p.W, at.X, at.Y, current, alt, dbl);

    private static readonly (float, float) Gap = (90, 40);        // inside G's box, on none of its members
    private static readonly (float, float) Nowhere = (380, 10);   // empty canvas, outside every group

    private static string Names(IEnumerable<Widget> ws) => string.Join(",", ws.Select(w => w.Name));

    // ---- what a press picks -----------------------------------------------------------------------------------------

    [Fact]
    public void A_click_on_a_part_picks_the_whole_group()
    {
        var p = Sample();
        Assert.Equal(new EditorPick(p.Label, false), Press(p, Mid(p.Label)));
        Assert.Equal(new EditorPick(p.Label, false), Press(p, Gap, new EditorPick(p.Label, false)));   // the gap keeps the group
        Assert.Equal(new EditorPick(p.Lone, false), Press(p, Mid(p.Lone)));
        Assert.Null(Press(p, Nowhere));
    }

    [Fact]
    public void A_double_click_or_Alt_picks_the_part_under_the_pointer_on_its_own()
    {
        var p = Sample();
        Assert.Equal(new EditorPick(p.Value, true), Press(p, Mid(p.Value), new EditorPick(p.Value, false), dbl: true));
        Assert.Equal(new EditorPick(p.Label, true), Press(p, Mid(p.Label), alt: true));
        Assert.Null(Press(p, Gap, alt: true));                                   // Alt: direct hits only, as before
        Assert.Equal(new EditorPick(p.Lone, false), Press(p, Mid(p.Lone), dbl: true));   // not in a group: nothing to enter
    }

    [Fact]
    public void Inside_a_group_a_click_on_another_part_picks_that_part_alone()
    {
        var p = Sample();
        var inside = new EditorPick(p.Label, true);
        Assert.Equal(new EditorPick(p.Value, true), Press(p, Mid(p.Value), inside));
        Assert.Equal(new EditorPick(p.Card, true), Press(p, Mid(p.Card), inside));
    }

    [Fact]
    public void A_click_in_the_gap_outside_or_on_empty_canvas_leaves_the_part()
    {
        var p = Sample();
        var inside = new EditorPick(p.Label, true);
        Assert.Equal(new EditorPick(p.Label, false), Press(p, Gap, inside));     // back to the whole group
        Assert.Equal(new EditorPick(p.A, false), Press(p, Mid(p.A), inside));    // another group: picked as a group
        Assert.Equal(new EditorPick(p.Lone, false), Press(p, Mid(p.Lone), inside));
        Assert.Null(Press(p, Nowhere, inside));
    }

    [Fact]
    public void Esc_goes_one_level_up()
    {
        var p = Sample();
        Assert.Equal(new EditorPick(p.Label, false), GroupScope.Escape(p.W, new EditorPick(p.Label, true)));
        Assert.Null(GroupScope.Escape(p.W, new EditorPick(p.Label, false)));
        Assert.Null(GroupScope.Escape(p.W, new EditorPick(p.Lone, false)));
        Assert.Null(GroupScope.Escape(p.W, null));
    }

    [Fact]
    public void Alone_means_nothing_for_a_widget_outside_a_group()
    {
        var p = Sample();
        Assert.Equal(new EditorPick(p.Lone, false), GroupScope.Normalize(p.W, new EditorPick(p.Lone, true)));
        p.Label.Group = "";   // typed away in the inspector
        Assert.Equal(new EditorPick(p.Label, false), GroupScope.Normalize(p.W, new EditorPick(p.Label, true)));
        Assert.Equal(new EditorPick(p.Value, true), GroupScope.Normalize(p.W, new EditorPick(p.Value, true)));
    }

    [Fact]
    public void The_status_line_says_how_to_get_in_and_out_of_a_group()
    {
        var p = Sample();
        var group = GroupScope.StatusText(p.W, new EditorPick(p.Label, false));
        Assert.Contains("\"G\"", group);
        Assert.Contains("3 widgets", group);
        Assert.Contains("Double-click", group);
        var alone = GroupScope.StatusText(p.W, new EditorPick(p.Label, true));
        Assert.Contains("\"Label\"", alone);
        Assert.Contains("Esc", alone);
        Assert.Null(GroupScope.StatusText(p.W, new EditorPick(p.Lone, false)));
    }

    // ---- what a drag, the handles and the arrow keys move -------------------------------------------------------------

    [Fact]
    public void A_drag_moves_the_whole_group_or_only_the_part_picked_alone()
    {
        var p = Sample();
        Assert.Equal("Card,Label,Value", Names(GroupScope.Targets(p.W, new EditorPick(p.Label, false))));
        Assert.Equal("Label", Names(GroupScope.Targets(p.W, new EditorPick(p.Label, true))));

        var drag = MoveDrag.Start(p.W, p.Label, single: true, out _)!;
        drag.MoveHeadTo(110, 45);
        Assert.Equal((110.0, 45.0), (p.Label.X, p.Label.Y));
        Assert.Equal((20.0, 20.0), (p.Card.X, p.Card.Y));     // the rest of the group stays
        Assert.Equal((200.0, 30.0), (p.Value.X, p.Value.Y));
        Assert.Equal("G", p.Label.Group);                    // and it is still in the group
    }

    [Fact]
    public void A_locked_part_never_moves_but_an_unlocked_part_moves_alone_beside_a_locked_one()
    {
        var p = Sample();
        p.Card.Locked = true;
        // the group as a whole is held by its locked card
        Assert.Same(p.Card, LockRules.Blocker(GroupScope.Targets(p.W, new EditorPick(p.Label, false)), p.Label));
        Assert.Same(p.Card, LockRules.ResizeBlocker(p.W, p.Label, alone: false));
        // the label on its own is free: arrows, handles and drags work on it
        Assert.Null(LockRules.Nudge(p.W, p.Label, 5, 0, single: true));
        Assert.Equal(105, p.Label.X);
        Assert.Null(LockRules.ResizeBlocker(p.W, p.Label, alone: true));
        // the card on its own is locked: nothing moves it
        Assert.Same(p.Card, LockRules.Nudge(p.W, p.Card, 5, 0, single: true));
        Assert.Same(p.Card, LockRules.ResizeBlocker(p.W, p.Card, alone: true));
        Assert.Null(MoveDrag.Start(p.W, p.Card, single: true, out var blocker));
        Assert.Same(p.Card, blocker);
        Assert.Equal(20, p.Card.X);
    }

    [Fact]
    public void Ctrl_L_on_a_part_alone_locks_only_that_part()
    {
        var p = Sample();
        Assert.Equal("Label", Names(LockRules.ToggleTargets(p.W, new[] { p.Label }, alone: true)));
        Assert.Equal("Card,Label,Value", Names(LockRules.ToggleTargets(p.W, new[] { p.Label }, alone: false)));
    }

    [Fact]
    public void The_locked_explanation_points_to_moving_one_part_alone()
    {
        var p = Sample();
        Assert.Contains("double-click", LockRules.Explain(p.Card, p.Label));
    }

    [Fact]
    public void Typed_values_act_on_the_part_alone_or_on_the_whole_group()
    {
        var p = Sample();
        var alone = new PositionFields(p.W, p.Value, alone: true);
        Assert.False(alone.IsGroup);
        Assert.Equal(1, alone.Count);
        Assert.Equal(200, alone.Get("X"));
        Assert.Equal(40, alone.Get("Width"));
        alone.Set("X", 210); alone.Set("Y", 35); alone.Set("Width", 50); alone.Set("Height", 25);
        Assert.Equal((210.0, 35.0, 50.0, 25.0), (p.Value.X, p.Value.Y, p.Value.Width, p.Value.Height));
        Assert.Equal((20.0, 20.0, 60.0, 40.0), (p.Card.X, p.Card.Y, p.Card.Width, p.Card.Height));   // untouched
        Assert.Equal((100.0, 30.0), (p.Label.X, p.Label.Y));

        var group = new PositionFields(p.W, p.Value, alone: false);
        Assert.True(group.IsGroup);
        Assert.Equal(3, group.Count);
        group.Set("X", 30);   // the outline's left edge was the card's (20): everything moves by 10
        Assert.Equal(30, p.Card.X);
        Assert.Equal(110, p.Label.X);
        Assert.Equal(220, p.Value.X);
    }

    [Fact]
    public void The_handles_sit_on_the_part_alone_and_on_the_group_outline_otherwise()
    {
        var t = Fake.Canvas(200, 100);
        var a = new Widget { Kind = WidgetKind.Panel, X = 10, Y = 10, Width = 40, Height = 30, Color = "#FF000000", Group = "G" };
        var b = new Widget { Kind = WidgetKind.Panel, X = 120, Y = 50, Width = 40, Height = 30, Color = "#FF000000", Group = "G" };
        t.Widgets.Add(a); t.Widgets.Add(b);
        SKColor At(bool alone, int x, int y)
        {
            using var bmp = new SKBitmap(new SKImageInfo(t.Width, t.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bmp);
            using var r = new ThemeRenderer();
            r.Render(canvas, t, null, a, selectedAlone: alone);
            return bmp.GetPixel(x, y);
        }
        // a's bottom-right corner (50, 40) has a handle only when a is picked alone; the group's (160, 80) only for the group
        Assert.Equal(SKColors.White, At(true, 51, 41));
        Assert.NotEqual(SKColors.White, At(true, 161, 81));
        Assert.Equal(SKColors.White, At(false, 161, 81));
        Assert.NotEqual(SKColors.White, At(false, 51, 41));
    }

    // ---- ungroup, take out, group ---------------------------------------------------------------------------------------

    private static string Box(Widget w) => $"{w.X},{w.Y},{w.Width},{w.Height},{w.FontSize},{w.Locked}";

    [Fact]
    public void Ungroup_clears_the_group_keeps_everything_else_and_is_one_undo_step()
    {
        var p = Sample();
        p.Card.Locked = true;
        var before = p.W.Select(Box).ToList();
        var order = Names(p.W);
        var undo = new UndoManager(p.T.ToSnapshot());

        var changed = GroupOps.Ungroup(p.W, new[] { p.Label });
        undo.Commit(p.T.ToSnapshot());

        Assert.Equal("Card,Label,Value", Names(changed));
        Assert.All(new[] { p.Card, p.Label, p.Value }, w => Assert.Equal("", w.Group));
        Assert.Equal("H", p.A.Group);                       // other groups stay
        Assert.Equal(before, p.W.Select(Box).ToList());     // positions, sizes and locks kept
        Assert.Equal(order, Names(p.W));                    // order kept

        p.T.ApplySnapshot(undo.Undo()!);                    // one undo brings the group back
        Assert.All(p.T.Widgets.Skip(1).Take(3), w => Assert.Equal("G", w.Group));
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void Taking_a_part_out_keeps_its_place_on_screen_and_the_group_in_one_block()
    {
        var p = Sample();
        var before = Box(p.Label);
        var undo = new UndoManager(p.T.ToSnapshot());

        var changed = GroupOps.TakeOutOfGroup(p.W, p.Label);   // the middle one: goes to the nearer end of the block
        undo.Commit(p.T.ToSnapshot());

        Assert.Equal("Label", Names(changed));
        Assert.Equal("", p.Label.Group);
        Assert.Equal(before, Box(p.Label));
        Assert.Equal("G", p.Card.Group);
        Assert.Equal("G", p.Value.Group);
        var order = Names(p.W);
        Assert.True(order is "Lone,Label,Card,Value,Other A,Other B" or "Lone,Card,Value,Label,Other A,Other B", order);

        p.T.ApplySnapshot(undo.Undo()!);
        Assert.Equal("Lone,Card,Label,Value,Other A,Other B", Names(p.T.Widgets));
        Assert.Equal("G", p.T.Widgets[2].Group);
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void Taking_one_of_two_out_ends_the_group()
    {
        var p = Sample();
        var changed = GroupOps.TakeOutOfGroup(p.W, p.A);
        Assert.Equal("Other A,Other B", Names(changed));
        Assert.Equal("", p.A.Group);
        Assert.Equal("", p.B.Group);
        Assert.Equal((20.0, 150.0), (p.A.X, p.A.Y));
    }

    [Fact]
    public void Group_names_the_picked_widgets_and_gathers_them_at_the_frontmost()
    {
        var p = Sample();
        var name = GroupOps.Group(p.W, new[] { p.Lone, p.Value }, p.W.Select(w => w.Group));
        Assert.Equal("Group 1", name);
        Assert.Equal("Group 1", p.Lone.Group);
        Assert.Equal("Group 1", p.Value.Group);
        Assert.Equal("Card,Label,Lone,Value,Other A,Other B", Names(p.W));   // Lone joins Value's place, the rest keep theirs
        Assert.Equal((300.0, 200.0), (p.Lone.X, p.Lone.Y));
        Assert.Equal("G", p.Card.Group);
    }

    [Fact]
    public void A_group_left_with_one_member_after_grouping_is_cleared()
    {
        var p = Sample();
        GroupOps.Group(p.W, new[] { p.A, p.Lone }, p.W.Select(w => w.Group));
        Assert.Equal("", p.B.Group);   // H had A and B; A left
        Assert.Null(GroupOps.Group(p.W, new[] { p.Lone }, p.W.Select(w => w.Group)));   // one widget makes no group
    }

    [Fact]
    public void Delete_and_duplicate_take_the_whole_group_or_just_the_part()
    {
        var p = Sample();
        Assert.Equal("Card,Label,Value", Names(GroupScope.Targets(p.W, new EditorPick(p.Card, false))));

        var copies = GroupOps.Duplicate(p.W, new EditorPick(p.Label, false), p.W.Select(w => w.Group));
        Assert.Equal(3, copies.Count);
        Assert.All(copies, c => Assert.Equal(copies[0].Group, c.Group));
        Assert.NotEqual("G", copies[0].Group);
        Assert.Equal((30.0, 30.0), (copies[0].X, copies[0].Y));
        Assert.Equal("Lone,Card,Label,Value,Card copy,Label copy,Value copy,Other A,Other B", Names(p.W));   // right in front of the original

        var one = GroupOps.Duplicate(p.W, new EditorPick(p.Value, true), p.W.Select(w => w.Group));
        Assert.Single(one);
        Assert.Equal("G", one[0].Group);                     // a part copied alone stays in its group
        Assert.Equal(p.W.IndexOf(p.Value) + 1, p.W.IndexOf(one[0]));
    }

    [Fact]
    public void Deleting_one_of_two_ends_the_group_so_a_copy_of_the_other_makes_no_new_group()
    {
        var p = Sample();
        var gone = GroupOps.Delete(p.W, new EditorPick(p.A, true));
        Assert.Equal("Other A", Names(gone));
        Assert.DoesNotContain(p.A, p.W);
        Assert.Equal("", p.B.Group);                         // a group of one means nothing: cleared
        var copy = GroupOps.Duplicate(p.W, new EditorPick(p.B, false), p.W.Select(w => w.Group));
        Assert.Equal("", copy[0].Group);                     // so the copy and B are not grouped behind the user's back

        var whole = GroupOps.Delete(p.W, new EditorPick(p.Label, false));
        Assert.Equal("Card,Label,Value", Names(whole));
        Assert.Equal("Lone,Other B,Other B copy", Names(p.W));
    }

    [Fact]
    public void A_copy_of_a_widget_left_alone_with_a_stale_group_name_gets_no_group()
    {
        var p = Sample();
        p.Lone.Group = "Old";   // typed by hand, or left over: no other member
        var copy = GroupOps.Duplicate(p.W, new EditorPick(p.Lone, false), p.W.Select(w => w.Group));
        Assert.Equal("", copy[0].Group);
        Assert.Equal("Old", p.Lone.Group);
    }

    // ---- toolbar button ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_group_button_follows_the_selection()
    {
        var p = Sample();
        Assert.Equal(GroupAction.Group, GroupScope.ToolbarAction(p.W, null, new[] { p.Lone, p.A }));
        Assert.Equal(GroupAction.Ungroup, GroupScope.ToolbarAction(p.W, new EditorPick(p.Label, false), Array.Empty<Widget>()));
        Assert.Equal(GroupAction.Ungroup, GroupScope.ToolbarAction(p.W, new EditorPick(p.Label, false), new[] { p.Card, p.Label, p.Value }));
        Assert.Equal(GroupAction.TakeOut, GroupScope.ToolbarAction(p.W, new EditorPick(p.Label, true), new[] { p.Label }));
        Assert.Equal(GroupAction.None, GroupScope.ToolbarAction(p.W, new EditorPick(p.Lone, false), new[] { p.Lone }));
        Assert.Equal(GroupAction.None, GroupScope.ToolbarAction(p.W, null, Array.Empty<Widget>()));
    }

    // ---- Layers rows ------------------------------------------------------------------------------------------------

    private static string Rows(IEnumerable<LayerRow> rows) => string.Join("|", rows.Select(r =>
        r.Kind == LayerRowKind.Group ? $"[{r.Group} {r.Members.Count}{(r.Collapsed ? " closed" : "")}]" : (r.Indented ? "  " : "") + r.Widget!.Name));

    [Fact]
    public void Layers_shows_a_header_per_group_with_its_members_indented_front_to_back()
    {
        var p = Sample();
        Assert.Equal("[H 2]|  Other B|  Other A|[G 3]|  Value|  Label|  Card|Lone", Rows(LayerRows.Build(p.W)));
    }

    [Fact]
    public void A_group_split_by_another_widget_gets_a_header_per_run()
    {
        var p = Sample();
        p.W.Move(p.W.IndexOf(p.Lone), 1);   // Card, Lone, Label: Lone now sits between members of G
        Assert.Equal("[H 2]|  Other B|  Other A|[G 2]|  Value|  Label|Lone|[G 1]|  Card", Rows(LayerRows.Build(p.W)));
    }

    [Fact]
    public void A_widget_whose_group_has_no_other_member_is_a_plain_row()
    {
        var p = Sample();
        p.Lone.Group = "Solo";
        Assert.EndsWith("|Lone", Rows(LayerRows.Build(p.W)));
    }

    [Fact]
    public void A_collapsed_group_hides_its_members_unless_one_is_picked_alone()
    {
        var p = Sample();
        var closed = new HashSet<string> { "G" };
        Assert.Equal("[H 2]|  Other B|  Other A|[G 3 closed]|Lone", Rows(LayerRows.Build(p.W, closed)));
        Assert.Equal("[H 2]|  Other B|  Other A|[G 3]|  Value|  Label|  Card|Lone", Rows(LayerRows.Build(p.W, closed, new EditorPick(p.Label, true))));
        Assert.Equal("[H 2]|  Other B|  Other A|[G 3 closed]|Lone", Rows(LayerRows.Build(p.W, closed, new EditorPick(p.Label, false))));
    }

    [Fact]
    public void The_highlighted_row_is_the_header_for_a_group_and_the_member_for_a_part()
    {
        var p = Sample();
        var rows = LayerRows.Build(p.W);
        Assert.Equal(3, LayerRows.RowOf(rows, new EditorPick(p.Label, false)));   // [G 3]
        Assert.Equal(5, LayerRows.RowOf(rows, new EditorPick(p.Label, true)));    // Label
        Assert.Equal(7, LayerRows.RowOf(rows, new EditorPick(p.Lone, false)));
        Assert.Equal(-1, LayerRows.RowOf(rows, null));
    }

    [Fact]
    public void Clicking_a_header_picks_the_group_and_a_member_picks_it_alone()
    {
        var p = Sample();
        var rows = LayerRows.Build(p.W);
        Assert.Equal(new EditorPick(p.Value, false), LayerRows.PickFor(rows, 3, null));                       // frontmost member
        Assert.Equal(new EditorPick(p.Label, false), LayerRows.PickFor(rows, 3, new EditorPick(p.Label, true)));   // keeps the head
        Assert.Equal(new EditorPick(p.Card, true), LayerRows.PickFor(rows, 6, null));
        Assert.Equal(new EditorPick(p.Lone, false), LayerRows.PickFor(rows, 7, null));
    }

    [Fact]
    public void Several_rows_picked_for_Group_count_a_header_as_its_whole_group()
    {
        var p = Sample();
        var rows = LayerRows.Build(p.W);
        Assert.Equal("Lone,Card,Label,Value", Names(LayerRows.WidgetsOf(rows, new[] { 7, 3 }, p.W)));
        Assert.Equal("Lone,Other A,Other B", Names(LayerRows.WidgetsOf(rows, new[] { 7, 0, 1 }, p.W)));
    }

    // ---- order buttons ------------------------------------------------------------------------------------------------

    [Fact]
    public void A_group_moves_past_a_whole_group_or_one_widget_never_into_a_group()
    {
        var p = Sample();
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Label, false), +1));
        Assert.Equal("Lone,Other A,Other B,Card,Label,Value", Names(p.W));
        Assert.False(LayerOrder.Move(p.W, new EditorPick(p.Label, false), +1));   // already in front
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Card, false), -1));
        Assert.Equal("Lone,Card,Label,Value,Other A,Other B", Names(p.W));
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Card, false), -1));
        Assert.Equal("Card,Label,Value,Lone,Other A,Other B", Names(p.W));
    }

    [Fact]
    public void A_part_alone_moves_only_within_its_group()
    {
        var p = Sample();
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Card, true), +1));
        Assert.Equal("Lone,Label,Card,Value,Other A,Other B", Names(p.W));
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Card, true), +1));
        Assert.Equal("Lone,Label,Value,Card,Other A,Other B", Names(p.W));
        Assert.False(LayerOrder.Move(p.W, new EditorPick(p.Card, true), +1));   // the front of its group: it stays
        Assert.Equal("Lone,Label,Value,Card,Other A,Other B", Names(p.W));
    }

    [Fact]
    public void A_widget_outside_groups_steps_over_a_whole_group()
    {
        var p = Sample();
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Lone, false), +1));
        Assert.Equal("Card,Label,Value,Lone,Other A,Other B", Names(p.W));
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Lone, false), +1));
        Assert.Equal("Card,Label,Value,Other A,Other B,Lone", Names(p.W));
        Assert.False(LayerOrder.Move(p.W, new EditorPick(p.Lone, false), +1));
    }

    [Fact]
    public void Moving_a_split_group_brings_it_back_together()
    {
        var p = Sample();
        p.W.Move(p.W.IndexOf(p.Lone), 1);   // Card, Lone, Label, Value, A, B
        Assert.True(LayerOrder.Move(p.W, new EditorPick(p.Card, false), +1));
        Assert.Equal("Lone,Other A,Other B,Card,Label,Value", Names(p.W));
    }
}
