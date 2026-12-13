namespace Glance.Core.Themes;

public enum LayerRowKind { Widget, Group }

/// <summary>One row of the Layers list: a widget, or the header of a run of adjacent widgets of one group.
/// <see cref="Members"/> is the header's run, front to back (empty for a widget row); <see cref="Indented"/> marks a member
/// under its header.</summary>
public sealed record LayerRow(LayerRowKind Kind, Widget? Widget, string Group, IReadOnlyList<Widget> Members, bool Indented, bool Collapsed);

/// <summary>
/// The rows of the Layers list (design note <c>group-layers-ungroup</c>): front to back, the top of the list in front.
/// Adjacent widgets of one group (two or more members on the page) get a header row and follow it indented. A group whose
/// members are not next to each other gets one header per run, so the list never misstates what is in front.
/// </summary>
public static class LayerRows
{
    /// <param name="collapsed">Groups whose members are hidden under their header (the editor's own state, not saved).</param>
    /// <param name="keepOpen">A part picked alone keeps its group open, so its row can be shown.</param>
    public static List<LayerRow> Build(IReadOnlyList<Widget> page, IReadOnlySet<string>? collapsed = null, EditorPick? keepOpen = null)
    {
        var rows = new List<LayerRow>();
        var front = page.Reverse().ToList();
        string? open = keepOpen is { Alone: true } k ? k.Widget.Group : null;
        for (int i = 0; i < front.Count;)
        {
            var w = front[i];
            if (!GroupScope.InGroup(page, w)) { rows.Add(new LayerRow(LayerRowKind.Widget, w, "", Array.Empty<Widget>(), false, false)); i++; continue; }
            int end = i;
            while (end < front.Count && front[end].Group == w.Group) end++;
            var run = front.GetRange(i, end - i);
            bool shut = collapsed?.Contains(w.Group) == true && w.Group != open;
            rows.Add(new LayerRow(LayerRowKind.Group, null, w.Group, run, false, shut));
            if (!shut) rows.AddRange(run.Select(m => new LayerRow(LayerRowKind.Widget, m, m.Group, Array.Empty<Widget>(), true, false)));
            i = end;
        }
        return rows;
    }

    /// <summary>The row to highlight: the header of the run holding a group's head, or the widget's own row (a part alone,
    /// or a widget outside groups). -1 when nothing is picked or the row is not shown.</summary>
    public static int RowOf(IReadOnlyList<LayerRow> rows, EditorPick? pick)
    {
        if (pick is not { } p) return -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Kind == LayerRowKind.Group && !p.Alone && r.Members.Contains(p.Widget)) return i;
            if (r.Kind == LayerRowKind.Widget && ReferenceEquals(r.Widget, p.Widget) && (p.Alone || !r.Indented)) return i;
        }
        return -1;
    }

    /// <summary>What a click on row <paramref name="index"/> picks: a header picks its whole group (the current head stays
    /// when it is in that group, else the run's frontmost member); a member row picks that member alone.</summary>
    public static EditorPick? PickFor(IReadOnlyList<LayerRow> rows, int index, EditorPick? current)
    {
        if (index < 0 || index >= rows.Count) return null;
        var r = rows[index];
        if (r.Kind == LayerRowKind.Group)
        {
            var head = current is { } c && c.Widget.Group == r.Group && !string.IsNullOrEmpty(r.Group) ? c.Widget : r.Members[0];
            return new EditorPick(head, false);
        }
        return new EditorPick(r.Widget!, r.Indented);
    }

    /// <summary>The widgets behind several picked rows (Ctrl/Shift+click for Group): a header counts as its whole group.
    /// In page order, without repeats.</summary>
    public static List<Widget> WidgetsOf(IReadOnlyList<LayerRow> rows, IEnumerable<int> indexes, IReadOnlyList<Widget> page)
    {
        var set = new HashSet<Widget>(ReferenceEqualityComparer.Instance);
        foreach (var i in indexes)
        {
            if (i < 0 || i >= rows.Count) continue;
            var r = rows[i];
            if (r.Kind == LayerRowKind.Group) foreach (var m in GroupOps.Members(page, r.Members[0])) set.Add(m);
            else set.Add(r.Widget!);
        }
        return page.Where(set.Contains).ToList();
    }
}

/// <summary>
/// Bring forward / Send backward with groups (design note <c>group-layers-ungroup</c>). A group, or a widget outside groups,
/// moves past the next item in that direction, where an item is a widget or a whole run of another group, so nothing lands
/// inside another group; a split group is gathered on the way. A part picked alone moves within its group only.
/// </summary>
public static class LayerOrder
{
    /// <summary>Moves the pick one step (<paramref name="dir"/> +1 forward, -1 backward). False when it cannot move.</summary>
    public static bool Move(IList<Widget> page, EditorPick pick, int dir)
    {
        if (dir == 0 || !page.Contains(pick.Widget)) return false;
        pick = GroupScope.Normalize(page, pick);
        if (pick.Alone)
        {
            int i = page.IndexOf(pick.Widget), j = i + Math.Sign(dir);
            if (j < 0 || j >= page.Count || page[j].Group != pick.Widget.Group) return false;
            var order = page.ToList();
            (order[i], order[j]) = (order[j], order[i]);
            Apply(page, order);
            return true;
        }

        var block = GroupOps.Members(page, pick.Widget).OrderBy(page.IndexOf).ToList();
        var rest = page.Where(w => !block.Contains(w)).ToList();
        int insertAt;
        if (dir > 0)
        {
            int f = page.IndexOf(block[^1]);
            if (f + 1 >= page.Count) return false;
            var unit = Unit(page, f + 1, +1);
            insertAt = rest.IndexOf(unit) + 1;
        }
        else
        {
            int b = page.IndexOf(block[0]);
            if (b == 0) return false;
            var unit = Unit(page, b - 1, -1);
            insertAt = rest.IndexOf(unit);
        }
        rest.InsertRange(insertAt, block);
        Apply(page, rest);
        return true;
    }

    /// <summary>The far end of the item starting at <paramref name="at"/> going in <paramref name="step"/>: the widget itself,
    /// or the last widget of its group's run.</summary>
    private static Widget Unit(IList<Widget> page, int at, int step)
    {
        var w = page[at];
        if (!GroupScope.InGroup(page, w)) return w;
        int k = at;
        while (k + step >= 0 && k + step < page.Count && page[k + step].Group == w.Group) k += step;
        return page[k];
    }

    /// <summary>Puts the page in <paramref name="order"/> with moves (an ObservableCollection) so widgets are not re-added.</summary>
    internal static void Apply(IList<Widget> page, IReadOnlyList<Widget> order)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (ReferenceEquals(page[i], order[i])) continue;
            int from = page.IndexOf(order[i]);
            if (page is System.Collections.ObjectModel.ObservableCollection<Widget> oc) oc.Move(from, i);
            else { var w = page[from]; page.RemoveAt(from); page.Insert(i, w); }
        }
    }
}
