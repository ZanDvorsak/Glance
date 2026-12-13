using SkiaSharp;

namespace Glance.Core.Themes;

/// <summary>
/// The inspector's "Position and size" fields (X, Y, Width, Height) for the selected widget, kept out of the editor so it
/// can be tested. A widget on its own shows and edits its own values. A widget in a group (two or more widgets sharing
/// <see cref="Widget.Group"/>) shows the group's outline, the box the editor draws and puts its handles on
/// (<see cref="GroupOps.Union"/>), and an edit acts on the whole group the way the mouse does: X and Y move every member
/// by the same amount, Width scales the group like dragging the right handle, Height like dragging the bottom one
/// (<see cref="GroupOps.DragRect"/> and <see cref="GroupOps.Scaler"/>). A part of a group picked alone (design note
/// <c>group-layers-ungroup</c>) shows and edits its own values, like a widget on its own.
/// </summary>
/// <remarks>
/// The number box hands over every value while the user types (2, 25, 250). A run of edits on the same group therefore
/// scales from the state before the first one, through one <see cref="GroupOps.Scaler"/>, so a squeezed step on the way
/// leaves nothing behind. The run ends when anything else changes a member (a drag, undo, another field) or the group's
/// members change, or when the inspector shows another widget (<see cref="EndRun"/>); the next edit then starts from the
/// group as it is.
/// </remarks>
public sealed class PositionFields
{
    public static readonly string[] Names = { "X", "Y", "Width", "Height" };

    /// <summary>The smallest outline a typed width or height gives a group; the same floor as a handle drag.</summary>
    private const double MinGroupSize = 8;

    private readonly IList<Widget> _page;
    private readonly Widget _selected;
    private readonly bool _alone;
    private Run? _run;

    public PositionFields(IList<Widget> page, Widget selected, bool alone = false)
    {
        _page = page;
        _selected = selected;
        _alone = alone;
    }

    /// <summary>True when the selected widget belongs to a group of two or more on its page (checked on every call, so
    /// it follows a Group typed in the inspector).</summary>
    public bool IsGroup => Members().Count > 1;

    /// <summary>How many widgets the fields act on.</summary>
    public int Count => Members().Count;

    /// <summary>The value to show: the widget's own, or the group outline's in whole pixels.</summary>
    public double Get(string field)
    {
        Check(field);
        var members = Members();
        if (members.Count < 2) return Own(field);
        var r = CurrentRun(members)?.Target ?? Outline(members);
        return field switch
        {
            "X" => Math.Round(r.Left),
            "Y" => Math.Round(r.Top),
            "Width" => Math.Round(r.Width),
            _ => Math.Round(r.Height),
        };
    }

    /// <summary>Applies a typed value: to the widget alone, or to the whole group as described on the class.</summary>
    public void Set(string field, double value)
    {
        Check(field);
        var members = Members();
        if (members.Count < 2) { SetOwn(field, value); return; }

        var run = CurrentRun(members) ?? (_run = new Run(members, Outline(members)));
        var t = run.Target;
        // moves are whole-pixel steps from the value on show, so every member moves by exactly the same amount
        t = field switch
        {
            "X" => Offset(t, value - Math.Round(t.Left), 0),
            "Y" => Offset(t, 0, value - Math.Round(t.Top)),
            "Width" => GroupOps.DragRect(t, Handle.Right, t.Left + value, 0, false, MinGroupSize),
            _ => GroupOps.DragRect(t, Handle.Bottom, 0, t.Top + value, false, MinGroupSize),
        };
        run.Apply(t);
    }

    private List<Widget> Members() => LockRules.MoveSet(_page, _selected, _alone);

    private Run? CurrentRun(List<Widget> members)
    {
        if (_run is null) return null;
        if (_run.StillHolds(members)) return _run;
        _run.Detach();
        _run = null;
        return null;
    }

    /// <summary>Ends the current run of typed edits (the inspector moves on to another widget) and stops watching its
    /// members; the next edit starts from the group as it is then.</summary>
    public void EndRun()
    {
        _run?.Detach();
        _run = null;
    }

    /// <summary>The box the editor draws around the group. Before anything has been drawn (no bounds yet) it falls back
    /// to the members' own rectangles.</summary>
    private static SKRect Outline(List<Widget> members)
    {
        var u = GroupOps.Union(members);
        if (u.Width > 0 || u.Height > 0) return u;
        var rects = members.Select(w => new SKRect((float)w.X, (float)w.Y, (float)(w.X + w.Width), (float)(w.Y + w.Height))).ToList();
        return rects.Skip(1).Aggregate(rects[0], SKRect.Union);
    }

    private static SKRect Offset(SKRect r, double dx, double dy) =>
        new((float)(r.Left + dx), (float)(r.Top + dy), (float)(r.Right + dx), (float)(r.Bottom + dy));

    private static void Check(string field)
    {
        if (Array.IndexOf(Names, field) < 0) throw new ArgumentException("Not a position field: " + field, nameof(field));
    }

    private double Own(string field) => field switch
    {
        "X" => _selected.X, "Y" => _selected.Y, "Width" => _selected.Width, _ => _selected.Height,
    };

    private void SetOwn(string field, double value)
    {
        switch (field)
        {
            case "X": _selected.X = value; break;
            case "Y": _selected.Y = value; break;
            case "Width": _selected.Width = value; break;
            default: _selected.Height = value; break;
        }
    }

    /// <summary>A run of typed edits on one group: the scaler made at its start and the outline asked for so far. It
    /// watches the members, and any change it did not make itself (a drag, undo, another field, a new text) ends it.</summary>
    private sealed class Run
    {
        private readonly List<Widget> _members;
        private readonly GroupOps.Scaler _scaler;
        private bool _applying, _broken;

        public SKRect Target { get; private set; }

        public Run(List<Widget> members, SKRect start)
        {
            _members = members;
            _scaler = new GroupOps.Scaler(members, start);
            Target = start;
            foreach (var w in _members) w.PropertyChanged += OnChanged;
        }

        public void Apply(SKRect target)
        {
            _applying = true;
            try { _scaler.Apply(target); }
            finally { _applying = false; }
            Target = target;
        }

        public bool StillHolds(List<Widget> members) =>
            !_broken && members.Count == _members.Count && members.All(_members.Contains);

        public void Detach()
        {
            _broken = true;
            foreach (var w in _members) w.PropertyChanged -= OnChanged;
        }

        private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!_applying) Detach();
        }
    }
}
