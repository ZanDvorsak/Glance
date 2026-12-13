namespace Glance.Core.Themes;

/// <summary>What is selected in the editor: a widget, and whether it is picked <see cref="Alone"/> inside its group (one
/// part of a ready-made widget) rather than standing for its whole group. <see cref="Alone"/> only means something for a
/// widget in a group of two or more on its page (<see cref="GroupScope.Normalize"/>).</summary>
public readonly record struct EditorPick(Widget Widget, bool Alone);

/// <summary>What the Group button above Layers (and Ctrl+G / Ctrl+Shift+G) does for the current selection.</summary>
public enum GroupAction { None, Group, Ungroup, TakeOut }

/// <summary>
/// The rules for picking a whole group or one part of it (design note <c>group-layers-ungroup</c>), kept out of the editor
/// so they can be tested. A press picks the whole group as before (<see cref="GroupOps.HitTest"/>); a double-click, Alt, or a
/// click on a member row in Layers picks one part alone; once inside a group, a click on another part of it stays inside;
/// a click in the group's empty space goes back to the whole group; Esc goes one level up.
/// </summary>
public static class GroupScope
{
    /// <summary>True when <paramref name="w"/> belongs to a group of two or more widgets on the page.</summary>
    public static bool InGroup(IEnumerable<Widget> page, Widget w) => !string.IsNullOrEmpty(w.Group) && GroupOps.Members(page, w).Count > 1;

    /// <summary>The pick with <see cref="EditorPick.Alone"/> dropped where it means nothing (no group, or a group of one).</summary>
    public static EditorPick Normalize(IEnumerable<Widget> page, EditorPick pick) =>
        pick.Alone && !InGroup(page, pick.Widget) ? pick with { Alone = false } : pick;

    /// <summary>The widgets a drag, the handles, the arrow keys, Delete and the typed fields act on: the part alone, or the
    /// whole group.</summary>
    public static List<Widget> Targets(IEnumerable<Widget> page, EditorPick pick) => LockRules.MoveSet(page, pick.Widget, pick.Alone);

    /// <summary>What a press at (<paramref name="x"/>, <paramref name="y"/>) picks, given what is picked now. Null when
    /// nothing is there (the editor then shows the screen's settings).</summary>
    public static EditorPick? Press(IReadOnlyList<Widget> page, float x, float y, EditorPick? current, bool alt, bool doubleClick)
    {
        var direct = GroupOps.HitTest(page, x, y, null, ignoreGroups: true)?.Widget;
        if (alt || doubleClick)
        {
            // Alt: direct hits only (as before), and the part under the pointer on its own; a double-click goes into the group
            if (direct is null) return alt ? null : Plain(page, x, y, current);
            return Normalize(page, new EditorPick(direct, true));
        }
        // inside a group, another part of the same group is picked alone too
        if (current is { Alone: true } cur && direct is not null && SameGroup(page, direct, cur.Widget))
            return new EditorPick(direct, true);
        return Plain(page, x, y, current);
    }

    private static EditorPick? Plain(IReadOnlyList<Widget> page, float x, float y, EditorPick? current) =>
        GroupOps.HitTest(page, x, y, current?.Widget) is { } hit ? new EditorPick(hit.Widget, false) : null;

    private static bool SameGroup(IEnumerable<Widget> page, Widget a, Widget b) =>
        !string.IsNullOrEmpty(a.Group) && a.Group == b.Group && InGroup(page, a);

    /// <summary>Esc: a part alone goes back to its whole group; a group or a single widget is let go.</summary>
    public static EditorPick? Escape(IEnumerable<Widget> page, EditorPick? current) =>
        current is { Alone: true } cur && InGroup(page, cur.Widget) ? cur with { Alone = false } : null;

    /// <summary>The status line after a pick, saying how to get into or out of a group; null for a widget not in a group.</summary>
    public static string? StatusText(IEnumerable<Widget> page, EditorPick pick)
    {
        if (!InGroup(page, pick.Widget)) return null;
        int n = GroupOps.Members(page, pick.Widget).Count;
        return pick.Alone
            ? $"Editing \"{pick.Widget.Name}\" on its own inside \"{pick.Widget.Group}\". Dragging, the handles, the arrow keys and X/Y act on it alone. Esc or a click outside goes back to the whole group."
            : $"Selected the group \"{pick.Widget.Group}\" ({n} widgets). Double-click a part, or click it in Layers, to move it on its own.";
    }

    /// <summary>The hint under the inspector's position fields; null for a widget not in a group.</summary>
    public static string? PositionHint(IEnumerable<Widget> page, EditorPick pick)
    {
        if (!InGroup(page, pick.Widget)) return null;
        int n = GroupOps.Members(page, pick.Widget).Count;
        return pick.Alone
            ? $"These numbers are \"{pick.Widget.Name}\" alone; the rest of {pick.Widget.Group} stays where it is. Esc goes back to the whole group."
            : $"These numbers are the outline of {pick.Widget.Group} ({n} widgets). Changing them moves or scales the whole group, as dragging it does. "
              + "To change one part on its own, double-click it on the screen or click it in Layers.";
    }

    /// <summary>
    /// What the Group button does now. Two or more widgets picked in Layers (other than exactly one whole group): Group.
    /// Otherwise a part picked alone: Take out of its group; a group: Ungroup; anything else: nothing.
    /// </summary>
    public static GroupAction ToolbarAction(IEnumerable<Widget> page, EditorPick? pick, IReadOnlyCollection<Widget> picked)
    {
        var list = page as IReadOnlyCollection<Widget> ?? page.ToList();
        if (picked.Count > 1)
        {
            var first = picked.First();
            bool oneWholeGroup = InGroup(list, first) && GroupOps.Members(list, first).Count == picked.Count
                && picked.All(w => w.Group == first.Group);
            if (!oneWholeGroup) return GroupAction.Group;
        }
        if (pick is not { } p || !InGroup(list, p.Widget)) return GroupAction.None;
        return p.Alone ? GroupAction.TakeOut : GroupAction.Ungroup;
    }
}
