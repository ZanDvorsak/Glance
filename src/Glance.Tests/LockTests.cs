using System.Text.Json.Nodes;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Tests;

/// <summary>Locked widgets (design note lock-widgets): drags, resize handles and arrow keys leave them in place, a locked
/// member holds its whole group, and the flag survives saving, undo and .glance files while the renderer ignores it.</summary>
public class LockTests
{
    private static (Theme theme, Widget card, Widget label, Widget lone) Sample()
    {
        var t = Fake.Canvas(400, 300);
        var card = new Widget { Kind = WidgetKind.Panel, Name = "Card", X = 20, Y = 20, Width = 100, Height = 60, Group = "G" };
        var label = new Widget { Kind = WidgetKind.Text, Name = "Label", Text = "CPU", X = 30, Y = 30, FontSize = 20, Group = "G" };
        var lone = new Widget { Kind = WidgetKind.Panel, Name = "Lone", X = 300, Y = 200, Width = 50, Height = 50 };
        t.Widgets.Add(card); t.Widgets.Add(label); t.Widgets.Add(lone);
        using var bmp = Fake.Render(t, null);   // gives every widget its LastBounds
        return (t, card, label, lone);
    }

    private static (double, double) At(Widget w) => (w.X, w.Y);

    // ---- drag -----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_drag_never_starts_on_a_locked_widget()
    {
        var (t, _, _, lone) = Sample();
        lone.Locked = true;
        Assert.Null(MoveDrag.Start(t.Widgets, lone, single: false, out var blocker));
        Assert.Same(lone, blocker);
        Assert.Null(MoveDrag.Start(t.Widgets, lone, single: true, out blocker));   // Alt does not get round it
        Assert.Same(lone, blocker);
        Assert.Equal((300.0, 200.0), At(lone));
    }

    [Fact]
    public void One_locked_member_holds_the_whole_group_but_Alt_still_moves_an_unlocked_member_alone()
    {
        var (t, card, label, _) = Sample();
        card.Locked = true;

        Assert.Null(MoveDrag.Start(t.Widgets, label, single: false, out var blocker));
        Assert.Same(card, blocker);

        var alone = MoveDrag.Start(t.Widgets, label, single: true, out blocker);
        Assert.Null(blocker);
        Assert.Equal(new[] { label }, alone!.Members);
        alone.MoveHeadTo(100, 100);
        Assert.Equal((100.0, 100.0), At(label));
        Assert.Equal((20.0, 20.0), At(card));
    }

    [Fact]
    public void An_unlocked_group_drag_moves_every_member_by_the_same_amount()
    {
        var (t, card, label, lone) = Sample();
        var drag = MoveDrag.Start(t.Widgets, label, single: false, out var blocker)!;
        Assert.Null(blocker);
        drag.MoveHeadTo(40, 35);   // the label moves by (+10, +5)
        drag.MoveHeadTo(50, 45);   // measured from the start each time: (+20, +15) in all
        Assert.Equal((50.0, 45.0), At(label));
        Assert.Equal((40.0, 35.0), At(card));
        Assert.Equal((300.0, 200.0), At(lone));
    }

    // ---- nudge ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Arrow_keys_leave_a_locked_widget_and_its_group_in_place()
    {
        var (t, card, label, lone) = Sample();
        lone.Locked = true;
        Assert.Same(lone, LockRules.Nudge(t.Widgets, lone, 10, 0, single: false));
        Assert.Same(lone, LockRules.Nudge(t.Widgets, lone, 0, 1, single: true));
        Assert.Equal((300.0, 200.0), At(lone));

        card.Locked = true;
        Assert.Same(card, LockRules.Nudge(t.Widgets, label, 1, 1, single: false));
        Assert.Equal((30.0, 30.0), At(label));
        Assert.Equal((20.0, 20.0), At(card));

        Assert.Null(LockRules.Nudge(t.Widgets, label, 1, 1, single: true));   // Alt: the unlocked label alone
        Assert.Equal((31.0, 31.0), At(label));
        Assert.Equal((20.0, 20.0), At(card));
    }

    [Fact]
    public void Arrow_keys_still_move_unlocked_widgets_with_their_group()
    {
        var (t, card, label, _) = Sample();
        Assert.Null(LockRules.Nudge(t.Widgets, label, -10, 5, single: false));
        Assert.Equal((20.0, 35.0), At(label));
        Assert.Equal((10.0, 25.0), At(card));
    }

    // ---- resize ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_locked_widget_or_a_group_with_one_has_no_resize_handles()
    {
        var (t, card, label, lone) = Sample();
        Assert.Null(LockRules.ResizeBlocker(t.Widgets, lone));
        Assert.Null(LockRules.ResizeBlocker(t.Widgets, label));
        lone.Locked = true;
        card.Locked = true;
        Assert.Same(lone, LockRules.ResizeBlocker(t.Widgets, lone));
        Assert.Same(card, LockRules.ResizeBlocker(t.Widgets, label));   // the group is resized as one, so it is held
        Assert.Same(card, LockRules.ResizeBlocker(t.Widgets, card));
    }

    private static SKColor RenderSelected(Theme t, Widget selected, int x, int y)
    {
        using var bmp = new SKBitmap(new SKImageInfo(t.Width, t.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        using var r = new ThemeRenderer();
        r.Render(canvas, t, null, selected);
        return bmp.GetPixel(x, y);
    }

    [Fact]
    public void The_editor_draws_a_lock_badge_instead_of_handles_on_a_locked_selection()
    {
        var t = Fake.Canvas(100, 100);
        var w = new Widget { Kind = WidgetKind.Panel, X = 20, Y = 20, Width = 60, Height = 40, Color = "#FF000000" };
        t.Widgets.Add(w);

        // just outside the bottom-right corner: inside the handle, outside the outline
        Assert.Equal(SKColors.White, RenderSelected(t, w, 81, 61));
        var badge = ThemeRenderer.LockBadgeRect(new SKRect(20, 20, 80, 60), 100, 100);
        var inBadge = (x: (int)badge.Left + 2, y: (int)badge.Top + 2);
        Assert.Equal(SKColors.Black, RenderSelected(t, w, inBadge.x, inBadge.y));

        w.Locked = true;
        Assert.Equal(SKColors.Black, RenderSelected(t, w, 81, 61));   // no handle
        var c = RenderSelected(t, w, inBadge.x, inBadge.y);
        Assert.InRange((int)c.Red, 0x18, 0x28);   // the badge's dark fill
    }

    [Fact]
    public void The_lock_badge_stays_on_screen_at_the_edges()
    {
        var r = ThemeRenderer.LockBadgeRect(new SKRect(400, 0, 480, 40), 480, 320);
        Assert.True(r.Left >= 0 && r.Top >= 0 && r.Right <= 480 && r.Bottom <= 320);
        Assert.Equal(ThemeRenderer.LockBadgeSize, r.Width);
    }

    // ---- lock and unlock ------------------------------------------------------------------------------------------

    [Fact]
    public void Ctrl_L_locks_whole_groups_and_unlocks_only_when_everything_is_locked()
    {
        var (t, card, label, lone) = Sample();
        var targets = LockRules.ToggleTargets(t.Widgets, new[] { label });
        Assert.Equal(new[] { card, label }, targets);

        lone.Locked = true;
        var both = LockRules.ToggleTargets(t.Widgets, new[] { lone, card, label });
        Assert.Equal(new[] { card, label, lone }, both);   // page order, no repeats
        Assert.True(LockRules.Toggle(both));               // some were unlocked: lock them all
        Assert.True(card.Locked && label.Locked && lone.Locked);
        Assert.False(LockRules.Toggle(both));              // all locked: unlock them all
        Assert.False(card.Locked || label.Locked || lone.Locked);
        Assert.False(LockRules.Toggle(Array.Empty<Widget>()));
    }

    [Fact]
    public void Typed_values_still_change_a_locked_widget()
    {
        var w = new Widget { Kind = WidgetKind.Panel, X = 5, Y = 5, Locked = true };
        w.X = 50; w.Width = 70;   // the properties panel sets the model directly; the lock only guards drags and keys
        Assert.Equal(50, w.X);
        Assert.Equal(70, w.Width);
    }

    [Fact]
    public void The_status_text_names_the_widget_that_holds_the_move()
    {
        var (_, card, label, _) = Sample();
        Assert.Contains("\"Card\" is locked, so it stays", LockRules.Explain(card, card));
        Assert.Contains("\"Card\" is locked, so its group stays", LockRules.Explain(card, label));
    }

    // ---- saving -----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_lock_survives_save_and_load_and_is_only_written_when_set()
    {
        using var dir = new TempDir();
        var (t, card, _, lone) = Sample();
        lone.Locked = true;
        var file = dir.Combine("t", "theme.json");
        t.Save(file);

        var json = JsonNode.Parse(File.ReadAllText(file))!;
        var widgets = json["Pages"]![0]!["Widgets"]!.AsArray();
        Assert.Equal(true, (bool)widgets[2]!["Locked"]!);
        Assert.Null(widgets[0]!["Locked"]);   // unlocked widgets save as they always did

        var back = Theme.Load(file);
        Assert.Equal(new[] { false, false, true }, back.Widgets.Select(w => w.Locked));

        lone.Locked = false; card.Locked = true;
        t.Save(file);   // saving again (atomically, over the old file) keeps the new state
        Assert.Equal(new[] { true, false, false }, Theme.Load(file).Widgets.Select(w => w.Locked));
    }

    [Fact]
    public void Old_themes_without_the_property_load_unlocked()
    {
        using var dir = new TempDir();
        var file = dir.Combine("theme.json");
        File.WriteAllText(file, """
            { "Name": "old", "Pages": [ { "Name": "Page 1", "Widgets": [ { "Kind": "Panel", "X": 1, "Y": 2 }, { "Kind": "Text", "Text": "a" } ] } ] }
            """);
        var t = Theme.Load(file);
        Assert.Equal(2, t.Widgets.Count);
        Assert.All(t.Widgets, w => Assert.False(w.Locked));
    }

    [Fact]
    public void Undo_snapshots_keep_the_lock()
    {
        var (t, _, _, lone) = Sample();
        lone.Locked = true;
        var locked = t.ToSnapshot();
        lone.Locked = false;
        var unlocked = t.ToSnapshot();

        t.ApplySnapshot(locked);
        Assert.True(t.Widgets.Single(w => w.Name == "Lone").Locked);
        t.ApplySnapshot(unlocked);
        Assert.False(t.Widgets.Single(w => w.Name == "Lone").Locked);
    }

    [Fact]
    public void Glance_export_and_import_keep_the_lock()
    {
        using var dir = new TempDir();
        var (t, _, label, _) = Sample();
        label.Locked = true;
        var package = dir.Combine("share.glance");
        ThemePackage.Export(t, package);
        var back = Theme.Load(ThemePackage.Import(package, dir.Combine("in")));
        Assert.Equal(new[] { false, true, false }, back.Widgets.Select(w => w.Locked));
    }

    [Fact]
    public void A_cloned_widget_keeps_the_lock_so_a_duplicated_page_stays_locked()
    {
        var w = new Widget { Kind = WidgetKind.Panel, Locked = true };
        Assert.True(w.Clone().Locked);   // the editor's Duplicate (one widget) unlocks its copy itself
    }

    [Fact]
    public void The_renderer_draws_a_locked_widget_exactly_like_an_unlocked_one()
    {
        var (t, _, _, _) = Sample();
        using var before = Fake.Render(t, null);
        foreach (var w in t.Widgets) w.Locked = true;
        using var after = Fake.Render(t, null);
        Assert.Equal(before.Bytes, after.Bytes);
    }
}
