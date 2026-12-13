namespace Glance.Core.Themes;

/// <summary>
/// What <see cref="Widget.Locked"/> means in the editor, kept out of the editor so it can be tested (design note
/// <c>lock-widgets</c>). A locked widget stays where it is: drags, resize handles and arrow-key nudges leave it alone.
/// A move or resize that would carry a locked widget along (because it is in the same group) is refused as a whole, so
/// a group never comes apart by accident: one locked member holds the whole group. A part picked alone (double-click, a member row in Layers, or Alt;
/// design note <c>group-layers-ungroup</c>) only answers to its own lock, so an unlocked part still moves on its own. Values typed in the properties panel are deliberate and are not affected.
/// </summary>
public static class LockRules
{
    /// <summary>The widgets a drag or nudge of <paramref name="head"/> moves: its whole group, or only itself when
    /// <paramref name="single"/> (Alt in the editor).</summary>
    public static List<Widget> MoveSet(IEnumerable<Widget> page, Widget head, bool single) =>
        single ? new List<Widget> { head } : GroupOps.Members(page, head);

    /// <summary>The locked widget that stops this set from moving (<paramref name="head"/> first when it is locked itself),
    /// or null when the set may move.</summary>
    public static Widget? Blocker(IEnumerable<Widget> set, Widget? head = null) =>
        head is { Locked: true } && set.Contains(head) ? head : set.FirstOrDefault(w => w.Locked);

    /// <summary>The locked widget that keeps the resize handles of <paramref name="selected"/> away (it or a member of its
    /// group: a group is resized as one; only itself when picked <paramref name="alone"/>), or null when it may be resized.</summary>
    public static Widget? ResizeBlocker(IEnumerable<Widget> page, Widget selected, bool alone = false) =>
        Blocker(MoveSet(page, selected, alone), selected);

    /// <summary>Moves <paramref name="head"/> (and its group unless <paramref name="single"/>) by (dx, dy), unless a
    /// widget in that set is locked. Returns the locked widget that refused it, or null when everything moved.</summary>
    public static Widget? Nudge(IEnumerable<Widget> page, Widget head, double dx, double dy, bool single)
    {
        var set = MoveSet(page, head, single);
        if (Blocker(set, head) is { } blocker) return blocker;
        foreach (var w in set) { w.X += dx; w.Y += dy; }
        return null;
    }

    /// <summary>The status line after a drag, resize or nudge was refused.</summary>
    public static string Explain(Widget blocker, Widget head) => ReferenceEquals(blocker, head)
        ? $"\"{head.Name}\" is locked, so it stays where it is. Untick Locked in the properties, or press Ctrl+L, to move or resize it."
        : $"\"{blocker.Name}\" is locked, so its group stays where it is. Unlock it (Ctrl+L), or double-click one unlocked part (or click it in Layers) to move it alone.";

    /// <summary>What Ctrl+L locks or unlocks for the widgets picked in the editor: each of them and the rest of its group
    /// (a group moves as one, so it locks as one), or only the picked widgets when a part is picked <paramref name="alone"/>.
    /// In page order, without repeats; widgets not on the page are left out.</summary>
    public static List<Widget> ToggleTargets(IReadOnlyList<Widget> page, IEnumerable<Widget> picked, bool alone = false)
    {
        var set = new HashSet<Widget>(ReferenceEqualityComparer.Instance);
        foreach (var p in picked) foreach (var m in MoveSet(page, p, alone)) set.Add(m);
        return page.Where(set.Contains).ToList();
    }

    /// <summary>Locks every target when any of them is unlocked, otherwise unlocks them all. Returns the new state
    /// (false for an empty list, which changes nothing).</summary>
    public static bool Toggle(IReadOnlyCollection<Widget> targets)
    {
        if (targets.Count == 0) return false;
        bool lockThem = targets.Any(w => !w.Locked);
        foreach (var w in targets) w.Locked = lockThem;
        return lockThem;
    }
}

/// <summary>
/// One drag on the preview: <see cref="Start"/> on the press, <see cref="MoveHeadTo"/> on every pointer move. The other
/// members keep their offsets to the head, always measured from where the drag began, so nothing drifts. A drag that
/// would move a locked widget never starts.
/// </summary>
public sealed class MoveDrag
{
    private readonly List<(Widget W, double X, double Y)> _start;
    private readonly Widget _head;

    private MoveDrag(Widget head, List<Widget> members)
    {
        _head = head;
        _start = members.Select(w => (w, w.X, w.Y)).ToList();
    }

    /// <summary>The widgets this drag moves.</summary>
    public IReadOnlyList<Widget> Members => _start.Select(s => s.W).ToList();

    /// <summary>A drag of <paramref name="head"/> (with its group unless <paramref name="single"/>), or null with the
    /// locked widget that refused it in <paramref name="blocker"/>.</summary>
    public static MoveDrag? Start(IEnumerable<Widget> page, Widget head, bool single, out Widget? blocker)
    {
        var set = LockRules.MoveSet(page, head, single);
        blocker = LockRules.Blocker(set, head);
        return blocker is null ? new MoveDrag(head, set) : null;
    }

    /// <summary>Puts the head at (x, y) and moves the other members by the same amount.</summary>
    public void MoveHeadTo(double x, double y)
    {
        var head = _start.First(s => ReferenceEquals(s.W, _head));
        double dx = x - head.X, dy = y - head.Y;
        foreach (var (w, sx, sy) in _start) { w.X = sx + dx; w.Y = sy + dy; }
    }
}
