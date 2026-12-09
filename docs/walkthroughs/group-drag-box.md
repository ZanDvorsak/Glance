# Dragging a group by its box: a walkthrough

This walkthrough is for a mid-level developer. It explains why a group of widgets could only be dragged by one of its parts, how the
editor now decides what a press on the preview picks, why that decision lives in Core, and how it was checked by hand with real mouse
input. It ends with what the review found and five ways the change could be better.

**The change:** branch `claude/group-drag-box`, commit `b0ea357` (fix and tests) and the docs/review commit after it, on top of `main` `f94747b`.
**Files:** `src/Glance.Core/Themes/GroupOps.cs`, `src/Glance.App/MainWindow.cs`, `src/Glance.App/MainWindow.Layout.cs`,
`src/Glance.Tests/GroupHitTests.cs`, `docs/TUTORIAL.md`, `AGENTS.md`.
**Independent review:** `docs/reviews/review-group-drag-box.md`. For groups in general (members, the scaler, resize handles) read
section 4.9 of `docs/WALKTHROUGH.md`.

---

## 1. The problem

The user's words: "When items are grouped and i want to drag it around, i have to click on a specific thing in the group instead of just
the whole square of items."

Widgets that share a `Widget.Group` string belong together: a ready-made widget from the gallery, or layers grouped with the Group button.
When one of them is selected, the renderer draws an amber outline around the whole group with resize handles on it. That outline invites
you to grab it anywhere. But the press handler only looked at each widget's own rectangle:

```csharp
var hit = _theme.Widgets.Reverse().FirstOrDefault(w => w.Visible && w.LastBounds.Contains((float)p.X, (float)p.Y));
if (hit is null) { SelectWidget(null); return; }
```

The space between members belongs to no widget, so a press there found nothing, cleared the selection and started no drag. Many groups
are mostly space: the Large presets (for example **Network**: two labels, two big numbers, two graphs with a gap down the middle), any
gallery widget with **Card style: None** (no full-size panel behind it), and the user's own groups. With a card, the panel is a member that
covers the whole box, which is why the bug did not show on the default Glass style.

## 2. The rule

What should a press pick? Four cases, in order:

1. **A widget under the pointer**, topmost first. Unchanged, so clicking a part still selects that part (the properties panel shows it)
   and **Alt** still drags just that part.
2. **The selected group's box.** If the point is in the empty space of the box that is on screen right now, that group keeps the press,
   and the selected member stays selected. This matters when two group boxes overlap: the outline the user sees is the one they mean.
3. **Any other group's box.** The group with the highest visible member wins (it is the one drawn on top), and that member becomes the
   selected widget and the drag head.
4. **Nothing.** The selection clears, as before.

With **Alt** held, only case 1 applies. Alt means "treat parts as single widgets", so a press in a gap with Alt picks nothing.

Resize handles are checked before all of this, as before, so a handle on the edge of a box still resizes.

The box is the same one the renderer draws: `GroupOps.Union`, which joins the `LastBounds` of the **visible** members and skips members
that were never drawn. A hidden member therefore neither extends the clickable area nor becomes the head.

## 3. The code

**Core** (`GroupOps.cs`). The rule is a pure function over a page's widgets, so it can be tested without a window:

```csharp
public readonly record struct PressHit(Widget Widget, bool OnWidget);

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
```

- The second loop walks the page from the top. The first visible widget it meets of each group is that group's highest visible member,
  so "topmost group" and "head" come out of the same step, and each group's box is computed once (`seen`).
- `page.Contains(selected)` guards against a selection that is not on this page (the editor's `_theme.Widgets` is the active page only).
- `selected is { Visible: true }` matches the renderer, which draws no outline for a hidden selection.
- A group with one visible member has a box equal to that member's bounds, which the first loop already tested, so it never answers as a
  gap hit.

**Editor** (`MainWindow.cs`). The press handler swaps its one-line lookup for the Core call and keeps everything after it:

```csharp
bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
var hit = GroupOps.HitTest(_theme.Widgets, (float)p.X, (float)p.Y, _selected, ignoreGroups: alt)?.Widget;
if (hit is null) { SelectWidget(null); return; }
if (!ReferenceEquals(hit, _selected)) SelectWidget(hit);
_dragging = true;
_dragOffset = new Point(p.X - hit.X, p.Y - hit.Y);
var moveGroup = !alt && !string.IsNullOrEmpty(hit.Group);
```

The drag itself did not change. `_dragMembers` remembers every member's start position, the head is the selected widget, and each move
shifts all members by the head's offset. Because the head is a real member, a gap press needs no special case: the offset from the head's
`X`/`Y` to the pointer is simply larger than usual.

**Cursor.** `UpdateCursor` used to show resize cursors on handles and the arrow everywhere else. It now asks the same `HitTest` (with the
current Alt state; see "Alt and the cursor" below) and shows the move cursor over anything a press would drag: a widget, or the empty space of a group's box. Handles
still win. The check runs on pointer moves when no drag is in progress; it is two passes over a page of a few dozen widgets, with a
`Union` per group, which is cheap next to the 15 fps preview render.

## 4. Tests and the hand check

`GroupHitTests` (12 tests) builds groups, renders them once with `Fake.Render` so every widget has the `LastBounds` the editor would see,
and checks: topmost direct hits; members still hit directly; a gap picks the group with its topmost member as head; the clickable area
is exactly `GroupOps.Union` (members on a diagonal, so the empty corners and the middle of every edge are gap hits, and a point just
outside each edge is nothing); a lone widget sitting in a gap wins over the group even when it is below it; overlapping boxes pick the
group with the highest member, and flip when that member moves down; the selected group keeps its own box; a hidden selected member or a
selection from another page claims nothing; hidden members neither extend the box nor become the head; `ignoreGroups` leaves only
direct hits. The first ten were written against a stub returning `null`: 9 of 10 failed (the "hidden selection" test passed by accident,
since it expects `null`). Six mutations of `HitTest` (no selected-group preference, groups walked bottom-up, hidden members ranked, the
box shrunk by 5 px, the selection's `Visible` check dropped, the `page.Contains` check dropped) each fail at least one test.

**Results:** build 0 errors; full suite 1488/1488 green (Release).

**By hand**, with the editor built in the worktree (`--dark --new`), UI Automation and real mouse input (`SetCursorPos` + `mouse_event`):

1. Template **Blank**, then **More widgets...**, **Card style: None**, **Large**, **Add Network**.
2. Pressed on empty canvas to clear the selection. Hovering the gap between the two halves showed the move cursor; outside the box, the
   arrow.
3. Pressed in that gap with nothing selected and dragged 16 x 64 screen pixels (10 x 40 theme pixels at 160%). The whole group moved and
   was selected; the head was **Upload graph** (the top layer), at X 286, Y 197.
4. Pressed in the gap of the now-selected group and dragged back. Every part returned; Upload graph at X 296, Y 157 again.
5. Closed the editor without saving. No theme file changed; its normal exit rewrote `settings.json` with the values it had read.

6. After the review fixes, on a rebuilt editor: hovering the gap without moving, the cursor was Move, Arrow while Alt was held, and Move
   again on release. The gap drag still moved the whole group (Upload graph to X 286, Y 197).

A press with Alt in a gap was not tried by hand; `Ignoring_groups_leaves_only_direct_hits` covers the rule and the editor passes the
modifier straight through.

**Alt and the cursor.** The cursor depends on Alt, but Avalonia only reports modifiers with pointer events. So the editor remembers the
last pointer position over the preview (`_hoverPoint`, cleared when the pointer leaves) and refreshes the cursor when Alt goes down or up.
It listens with `handledEventsToo: true`, because Alt can be taken by menu access keys before it bubbles to the window:

```csharp
AddHandler(KeyDownEvent, (_, e) => OnAltKey(e, true), RoutingStrategies.Bubble, handledEventsToo: true);
AddHandler(KeyUpEvent, (_, e) => OnAltKey(e, false), RoutingStrategies.Bubble, handledEventsToo: true);
```

## 5. What the review found

The independent review (`docs/reviews/review-group-drag-box.md`) found no bug in the code. It traced the paths after a press (drag head,
`_dragMembers`, arrow-key nudge, one undo step per drag, groups of one, other pages) and checked that the clickable box is the one the
renderer draws. It ran mutations: three were caught, three survived, and those three became its two Low findings. All points were handled:

- **L1:** the box-edge test only probed the centre of the box for real, because its "just inside" corners sat on the panels. It now uses
  a diagonal group with empty corners and probes all four edges from inside and outside.
- **L2:** the `Visible` check on the selection and the `page.Contains` guard had no test. Two tests were added; both mutations now fail.
- **N1:** pressing or releasing Alt without moving the mouse left a stale cursor. Fixed as described above and checked by hand.
- **N2:** `PressHit.OnWidget` is not read by the editor. Kept: the tests use it to tell a gap hit from a direct hit.
- **N3:** the tutorial said "click an empty part of the stage" to get back to **Screen**, which is no longer true inside an unselected
  group's (undrawn) box. It now says "beside the design, or on empty space outside every group". The review also pointed out that this
  is the one visible behaviour change beyond the brief: only the move cursor tells you a group is there.
- **N4:** the docs were not committed when the review ran; they are committed with the fixes.

The review also noticed, outside this change, that the Network Large preset added to a 480 x 320 page runs past the right edge (X 296 +
width 240), so its box is cut off at the canvas.

## 6. Self-review: five ways to improve the change

1. **One hit-test for the whole press.** The handle check (`Handles.HitTest` on `SelectionBox()`) and the widget/group check are two calls
   in two places, and `UpdateCursor` repeats both. A single Core function returning "handle X", "widget", "group gap" or "nothing" would let
   the press handler and the cursor share one answer and one test.
2. **Use `OnWidget`.** `PressHit.OnWidget` is returned but the editor ignores it. A status-bar hint ("Moving the whole group; hold Alt on a
   part to move just that part") on a gap press would teach Alt to people who never read the tutorial.
3. **Cache group boxes per frame.** The cursor check recomputes every group's `Union` on each pointer move. Fine for a few dozen widgets;
   if pages ever hold hundreds (all-cores presets on big monitors come close), the renderer could hand the editor the boxes it already
   computed.
4. **Marquee selection.** Today a press in empty canvas only clears the selection. Dragging a rectangle there to select several layers (and
   then Group) is the natural next step, and the hit-test's "nothing" result is where it would start.
5. **Script the hand check.** The UI Automation and mouse steps above were a throwaway script. Checked into `build/` (start, add a preset,
   drag, read X/Y from the properties panel, exit), it would turn this kind of editor change into a repeatable smoke test.
