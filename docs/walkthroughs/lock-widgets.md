# Walkthrough: lock widgets

How a lock travels from the checkbox to the canvas. Design and choices: `docs/design/lock-widgets.md`.

## 1. The flag

`Widget.Locked` sits next to `Visible` and `Group`:

```csharp
[ObservableProperty]
[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
private bool _locked;
```

Because it is an observable property, three things work without new code:

- the inspector's reflection row `Check("Locked", "Locked")` reads and writes it;
- `MainWindow.OnModelChanged` sees the change, so ticking it is one undo step and bumps `_themeVersion`;
- `ToSnapshot` carries it to undo, Save, `.glance` export and the live theme sent to the tray app.

`WhenWritingDefault` keeps `"Locked": false` out of `theme.json`, so unlocked themes are byte-for-byte what 0.4.1 wrote.

## 2. The rules

`LockRules` (Core) answers one question each time: "would this move or resize a locked widget?"

```csharp
public static List<Widget> MoveSet(IEnumerable<Widget> page, Widget head, bool single) =>
    single ? new List<Widget> { head } : GroupOps.Members(page, head);

public static Widget? Blocker(IEnumerable<Widget> set, Widget? head = null) =>
    head is { Locked: true } && set.Contains(head) ? head : set.FirstOrDefault(w => w.Locked);
```

`Blocker` returns the widget to name in the status bar: the pressed widget itself when it is locked, otherwise the first
locked member of its group. `ResizeBlocker` is `Blocker` over the group, because a group always resizes as one.
`Nudge` applies the same test and moves nothing when it fails.

## 3. Drags

The press handler used to build a list of `(widget, x, y)` and move them inline. That logic is now `MoveDrag` (Core), which
refuses to start on a locked set:

```csharp
_drag = MoveDrag.Start(_theme.Widgets, hit, alt, out var blocker);
if (blocker is not null) { _status.Text = LockRules.Explain(blocker, hit); return; }
_dragging = true;
```

The widget is already selected at this point, so selecting a locked widget still works. `_dragging` stays false, so pointer
moves only update the cursor. `MoveHeadTo` always measures from where the drag began, as the old code did.

Resize handles are skipped before the hit test, in both the press handler and `UpdateCursor`:

```csharp
if (_selected is not null && LockRules.ResizeBlocker(_theme.Widgets, _selected) is null) { /* handle hit test */ }
```

`UpdateCursor` also checks the move set under the pointer, so a locked widget or group shows the arrow, not the move cursor.

## 4. What you see

`ThemeRenderer.Render` draws the selection overlay only when the editor passes a selected widget. If `ResizeBlocker` finds a
lock, it draws `DrawLockBadge` (a dark rounded square with a white padlock, 14 theme pixels, centred on the box's top-right
corner and clamped to the screen) and returns before the handles. The widgets themselves are drawn exactly as before; a test
renders a theme locked and unlocked and compares the bytes.

In Layers, `RefreshLayers` adds `Glyphs.Lock` (U+E72E) to the row's marks, next to the group and hidden marks.

## 5. Ctrl+L

`ToggleLockSelected` takes the layers picked in the list (or the selected widget), widens them to whole groups with
`LockRules.ToggleTargets`, then `LockRules.Toggle` locks them all, or unlocks them all when every one was locked.

## 6. Duplicate

`DuplicateSelected` clears `Locked` on the copy. `Widget.Clone` itself keeps the flag, so **Duplicate page** keeps a page's locks.

## Tests

`src/Glance.Tests/LockTests.cs`: drags (locked widget, locked group member, Alt on an unlocked member, unlocked group),
nudges, resize blockers, the badge pixels and its clamping, Ctrl+L targets and toggling, typed values, status text, save/load
(only written when true; saving again over the old file), old themes, undo snapshots, `.glance` round trip, `Clone`, and
renderer output unchanged by locks.
