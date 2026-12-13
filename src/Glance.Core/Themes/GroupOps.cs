using SkiaSharp;

namespace Glance.Core.Themes;

/// <summary>Widgets that share a <see cref="Widget.Group"/> move and resize together. This holds the logic for that,
/// kept out of the editor so it can be tested.</summary>
public static class GroupOps
{
    /// <summary>The widgets that go with <paramref name="w"/>: everything sharing its group, or just itself when it has none.</summary>
    public static List<Widget> Members(IEnumerable<Widget> page, Widget w)
    {
        if (string.IsNullOrEmpty(w.Group)) return new List<Widget> { w };
        var list = page.Where(x => x.Group == w.Group).ToList();
        if (!list.Contains(w)) list.Add(w);
        return list;
    }

    /// <summary>The rectangle around the visible members (from where they were last drawn); empty when none was drawn.</summary>
    public static SKRect Union(IEnumerable<Widget> members)
    {
        bool any = false;
        SKRect u = default;
        foreach (var m in members)
        {
            var b = m.LastBounds;
            if (!m.Visible || (b.Width <= 0 && b.Height <= 0)) continue;
            u = any ? SKRect.Union(u, b) : b;
            any = true;
        }
        return u;
    }

    /// <summary>What a press on the preview picked: <see cref="Widget"/> is the one to select and drag by;
    /// <see cref="OnWidget"/> is false when the point was in a group's box but on none of its members.</summary>
    public readonly record struct PressHit(Widget Widget, bool OnWidget);

    /// <summary>What a press at (<paramref name="x"/>, <paramref name="y"/>) picks on a page (widgets bottom to top).
    /// A visible widget under the point wins, topmost first. Otherwise the point may lie in a group's box (the same
    /// <see cref="Union"/> the editor draws around a selected group), in the empty space between members: the selected
    /// widget's group keeps such a press (its box is the one on screen) and stays the head; otherwise the group with the
    /// highest visible member wins, and that member is the head. <paramref name="ignoreGroups"/> (Alt in the editor)
    /// leaves only direct hits. Null when nothing is there.</summary>
    public static PressHit? HitTest(IReadOnlyList<Widget> page, float x, float y, Widget? selected = null, bool ignoreGroups = false)
    {
        for (int i = page.Count - 1; i >= 0; i--)
        {
            var w = page[i];
            if (w.Visible && w.LastBounds.Contains(x, y)) return new PressHit(w, true);
        }
        if (ignoreGroups) return null;

        if (selected is { Visible: true } && !string.IsNullOrEmpty(selected.Group) && page.Contains(selected)
            && GroupBox(page, selected.Group).Contains(x, y))
            return new PressHit(selected, false);

        var seen = new HashSet<string>();
        for (int i = page.Count - 1; i >= 0; i--)
        {
            var w = page[i];
            if (!w.Visible || string.IsNullOrEmpty(w.Group) || !seen.Add(w.Group)) continue;
            if (GroupBox(page, w.Group).Contains(x, y)) return new PressHit(w, false);
        }
        return null;
    }

    private static SKRect GroupBox(IReadOnlyList<Widget> page, string group) => Union(page.Where(w => w.Group == group));

    /// <summary>A name for a new group that no widget on the given pages uses yet.</summary>
    public static string NewGroupName(IEnumerable<string> existing)
    {
        var used = existing.ToHashSet();
        int n = 1;
        while (used.Contains($"Group {n}")) n++;
        return $"Group {n}";
    }

    /// <summary>
    /// Ctrl+G: gives the <paramref name="picked"/> widgets a new group name (not in <paramref name="usedNames"/>) and gathers
    /// them in the list at the frontmost picked widget's place, keeping their order, so the group is one block in Layers.
    /// Groups left with a single member are cleared. Returns the new name, or null (and changes nothing) for fewer than two.
    /// </summary>
    public static string? Group(IList<Widget> page, IEnumerable<Widget> picked, IEnumerable<string> usedNames)
    {
        var block = page.Where(picked.Contains).ToList();
        if (block.Count < 2) return null;
        var name = NewGroupName(usedNames);
        var oldGroups = block.Select(w => w.Group).Where(g => !string.IsNullOrEmpty(g)).Distinct().ToList();
        int front = page.IndexOf(block[^1]);
        int at = page.Take(front).Count(w => !block.Contains(w));   // the non-members behind the frontmost stay behind
        var order = page.Where(w => !block.Contains(w)).ToList();
        order.InsertRange(at, block);
        LayerOrder.Apply(page, order);
        foreach (var w in block) w.Group = name;
        foreach (var g in oldGroups) ClearIfLonely(page, g);
        return name;
    }

    /// <summary>Ctrl+Shift+G on a group: clears <see cref="Widget.Group"/> on every member of the picked widgets' groups.
    /// Nothing moves: positions, sizes, locks and order stay. Returns the widgets that changed, in page order.</summary>
    public static List<Widget> Ungroup(IList<Widget> page, IEnumerable<Widget> picked)
    {
        var groups = picked.Select(w => w.Group).Where(g => !string.IsNullOrEmpty(g)).ToHashSet();
        var changed = page.Where(w => groups.Contains(w.Group)).ToList();
        foreach (var w in changed) w.Group = "";
        return changed;
    }

    /// <summary>
    /// Takes one member out of its group, keeping its place on the screen. In the list it moves to the nearer end of its
    /// group's block (it stays when it is at an end already), so the group stays in one piece in Layers. When only one
    /// member would be left, that one is cleared too. Returns the widgets that changed, in page order.
    /// </summary>
    public static List<Widget> TakeOutOfGroup(IList<Widget> page, Widget w)
    {
        if (string.IsNullOrEmpty(w.Group)) return new List<Widget>();
        var group = w.Group;
        int i = page.IndexOf(w), lo = i, hi = i;
        while (lo - 1 >= 0 && page[lo - 1].Group == group) lo--;
        while (hi + 1 < page.Count && page[hi + 1].Group == group) hi++;
        if (i != lo && i != hi)
        {
            var order = page.ToList();
            order.RemoveAt(i);
            order.Insert(hi - i <= i - lo ? hi : lo, w);   // nearer end; the front on a tie
            LayerOrder.Apply(page, order);
        }
        w.Group = "";
        var changed = new List<Widget> { w };
        changed.AddRange(ClearIfLonely(page, group));
        return page.Where(changed.Contains).ToList();
    }

    /// <summary>Duplicate: a group picked as a whole is copied as a new group (a new name) right in front of the original;
    /// a single widget, or a part picked alone (the copy stays in that group), is copied right in front of itself. Copies
    /// are 10 px down and right, and unlocked. Returns the copies.</summary>
    public static List<Widget> Duplicate(IList<Widget> page, EditorPick pick, IEnumerable<string> usedNames)
    {
        var source = GroupScope.Targets(page, pick).OrderBy(page.IndexOf).ToList();
        string? group = source.Count > 1 ? Unique(pick.Widget.Group + " copy", usedNames)
            : GroupScope.InGroup(page, pick.Widget) ? null   // a part copied alone stays in its group
            : "";                                             // a leftover group name must not pair the copy with the original
        var copies = source.Select(s =>
        {
            var c = s.Clone();
            c.X += 10; c.Y += 10;
            c.Locked = false;   // the copy lands 10 px off, and the next thing to do with it is move it into place
            if (group is not null) c.Group = group;
            return c;
        }).ToList();
        int at = page.IndexOf(source[^1]) + 1;
        for (int k = 0; k < copies.Count; k++) page.Insert(at + k, copies[k]);
        return copies;
    }

    /// <summary>Delete: removes the widget, the whole group when a group is picked, or one part picked alone. A group left
    /// with a single member is cleared, so a later copy of that widget does not make a new group with it. Returns what was
    /// removed, in page order.</summary>
    public static List<Widget> Delete(IList<Widget> page, EditorPick pick)
    {
        var gone = GroupScope.Targets(page, pick).OrderBy(page.IndexOf).ToList();
        foreach (var w in gone) page.Remove(w);
        foreach (var g in gone.Select(w => w.Group).Where(g => !string.IsNullOrEmpty(g)).Distinct()) ClearIfLonely(page, g);
        return gone;
    }

    private static string Unique(string name, IEnumerable<string> used)
    {
        var set = used.ToHashSet();
        if (!set.Contains(name)) return name;
        int n = 2;
        while (set.Contains($"{name} {n}")) n++;
        return $"{name} {n}";
    }

    /// <summary>Clears a group name that only one widget on the page still has (a group of one means nothing).</summary>
    private static List<Widget> ClearIfLonely(IList<Widget> page, string group)
    {
        var left = page.Where(x => x.Group == group).ToList();
        if (left.Count != 1) return new List<Widget>();
        left[0].Group = "";
        return left;
    }

    /// <summary>Scales a set of widgets as one object. Created when a resize starts (it remembers how things were);
    /// <see cref="Apply"/> then lays the widgets out for the new outer rectangle, always starting from the remembered state,
    /// so dragging back and forth does not accumulate rounding errors.</summary>
    public sealed class Scaler
    {
        private sealed record Start(Widget W, double X, double Y, double Width, double Height, double FontSize, double Thickness, double CornerRadius);

        private readonly List<Start> _start;
        private readonly SKRect _box;

        public Scaler(IEnumerable<Widget> members, SKRect startBox)
        {
            _box = startBox;
            _start = members.Select(w => new Start(w, w.X, w.Y, w.Width, w.Height, w.FontSize, w.Thickness, w.CornerRadius)).ToList();
        }

        public void Apply(SKRect target)
        {
            double sx = _box.Width > 0 ? target.Width / _box.Width : 1;
            double sy = _box.Height > 0 ? target.Height / _box.Height : 1;
            double s = Math.Min(sx, sy);   // text, line and corner sizes follow the smaller factor so nothing overflows

            foreach (var st in _start)
            {
                var w = st.W;
                w.X = Math.Round(target.Left + (st.X - _box.Left) * sx);
                w.Y = Math.Round(target.Top + (st.Y - _box.Top) * sy);
                if (Handles.IsFree(w))
                {
                    w.Width = Math.Max(1, Math.Round(st.Width * sx));
                    w.Height = Math.Max(1, Math.Round(st.Height * sy));
                }
                if (w.Kind is WidgetKind.Text or WidgetKind.Sensor or WidgetKind.Clock or WidgetKind.Gauge)
                    w.FontSize = Math.Clamp(Math.Round(st.FontSize * s, 1), 4, 400);
                if (w.Kind == WidgetKind.Gauge) w.Thickness = Math.Max(1, Math.Round(st.Thickness * s, 1));
                if (w.Kind is WidgetKind.Panel or WidgetKind.Bar) w.CornerRadius = Math.Max(0, Math.Round(st.CornerRadius * s, 1));
            }
        }
    }

    /// <summary>The rectangle a free-form resize drag produces: the dragged edges follow the pointer, the others stay, and
    /// <paramref name="keepAspect"/> holds the ratio on corners.</summary>
    public static SKRect DragRect(SKRect start, Handle handle, double px, double py, bool keepAspect, double min = 2)
    {
        bool left = handle is Handle.TopLeft or Handle.Left or Handle.BottomLeft;
        bool right = handle is Handle.TopRight or Handle.Right or Handle.BottomRight;
        bool top = handle is Handle.TopLeft or Handle.Top or Handle.TopRight;
        bool bottom = handle is Handle.BottomLeft or Handle.Bottom or Handle.BottomRight;

        double l = start.Left, t = start.Top, rt = start.Right, b = start.Bottom;
        if (left) l = Math.Min(px, rt - min);
        if (right) rt = Math.Max(px, l + min);
        if (top) t = Math.Min(py, b - min);
        if (bottom) b = Math.Max(py, t + min);
        bool corner = (left || right) && (top || bottom);
        if (keepAspect && corner && start.Height > 0)
        {
            double ratio = start.Width / start.Height, nw = rt - l, nh = b - t;
            if (nw / nh > ratio) nw = nh * ratio; else nh = nw / ratio;
            if (left) l = rt - nw; else rt = l + nw;
            if (top) t = b - nh; else b = t + nh;
        }
        return new SKRect((float)l, (float)t, (float)rt, (float)b);
    }
}
