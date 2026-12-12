# Design note: lock widgets

Request (user, testing 0.4.1): "add an option to lock an item, so you cant accidentaly move it anymore".

## Goal

A widget can be locked in the editor. Mouse drags, resize handles and arrow-key nudges then leave it in place. It can still
be selected (on the canvas and in Layers) and changed in the inspector. It renders and saves like any other widget.

## Model

`Widget.Locked` (bool, default false), an `[ObservableProperty]` like `Visible`, so it is part of undo snapshots, the live
theme sent to the tray app and the inspector's reflection rows without extra code.

- Saved with `[JsonIgnore(Condition = WhenWritingDefault)]`, so it appears in `theme.json` only when true. Themes without locks
  save exactly as before. An older Glance reading a theme with `"Locked": true` ignores the unknown property, because
  System.Text.Json skips unmapped members by default.
- A missing property reads as false, so old themes load unlocked. `Normalize` needs nothing: a bool cannot be null or out of range.
- `RemoveForeignPaths`, `Save` (atomic, via a snapshot copy), `ThemePackage.Export`/`Import` and `ApplySnapshot` all copy
  widgets through JSON, so the flag travels with them. Tests cover save/load, a second save over the old file, undo
  snapshots and a `.glance` round trip.
- The renderer, the tray app and the service never read it. The only renderer change is the editor's selection overlay (drawn
  only when a `selected` widget is passed, which only the editor does).

## Rules (`Glance.Core.Themes.LockRules`, tested)

1. **A move set with a locked widget does not move.** The set is what a drag or nudge would move: the widget's whole group,
   or only the widget with Alt (`MoveSet`). If any member is locked, nothing moves (`Blocker`). So **one locked member holds its
   whole group**, and a group never comes apart by accident. Alt still drags or nudges an *unlocked* member alone; Alt on a
   locked widget does nothing.
2. **Resize handles disappear** when the selected widget or any member of its group is locked (`ResizeBlocker`). A group is
   always resized as one (there is no Alt resize), so the group rule is the same as for moves.
3. **Typed values are not guarded.** Typing X, Y, Width, Height, font size and so on in the inspector is deliberate. This also
   means the parallel change on `claude/group-typed-resize` (typed X/Y/W/H acting on a whole group) needs no lock check.
4. **Drags.** The editor's inline drag code moved into `MoveDrag` (Core) so it can be tested: `Start` returns null, with the
   blocking widget, when the set holds a locked widget. A press on a locked widget therefore selects it and starts nothing.

Considered and rejected: letting a group drag carry its unlocked members and leave the locked one behind. That breaks the
group's layout silently, which is the kind of accident the lock is meant to stop.

## Turning it on and off

- **Inspector:** a **Locked** checkbox right after **Visible**.
- **Layers:** the list has no per-row controls today; `Visible` shows as a passive "hidden" mark. Locked follows that pattern:
  a lock mark in the row and ", locked (Ctrl+L unlocks it)" in its tooltip.
- **Ctrl+L** locks the layers selected in the list (or the selected widget), each together with its whole group, because a
  group moves as one. If everything targeted is locked already, it unlocks them (`ToggleTargets`, `Toggle`). It is not handled
  while a text box, number box or combo box has the focus, like the arrow keys.
- No layer-tools button: the row above Layers is full (six 32 px buttons in a 212 px column; a seventh would overflow).
- No context menu entry: neither the canvas nor the Layers list has a context menu.

## Feedback on the canvas

- A locked selection gets a small dark **lock badge** on the top-right corner of its box (the group's box for a group) instead of
  the eight or four white handles. The badge is pulled inside the screen at the edges (`LockBadgeRect`).
- The cursor over a locked widget or group is the arrow, not the move cursor, and there are no resize cursors.
- A press, a nudge or a refused drag puts the reason in the status bar, naming the locked widget
  (`LockRules.Explain`): "\"Card\" is locked, so its group stays where it is. Unlock it (Ctrl+L ...), or hold Alt ...".

## Other operations

| Operation | With a lock |
|---|---|
| Drag, Alt-drag, resize handles, arrow keys | Refused as above |
| Typed values in the inspector | Allowed |
| Select on canvas or in Layers | Allowed |
| Delete | Allowed: a deliberate command, undo brings it back. The request was about moving |
| Bring forward / send backward | Allowed: z-order, not position |
| Group / Ungroup | Allowed; grouping with a locked widget makes the new group held, ungrouping keeps each widget's own lock |
| Duplicate (one widget) | The copy is **unlocked**: it lands 10 px off and the next step is to move it into place |
| Duplicate page | Copies keep their locks: the page is copied in place, layout included |
| Align / distribute | Not in the editor today. `AGENTS.md` now says any such feature must go through `LockRules` |
| Copy / paste | Not in the editor today |

## Files

- `src/Glance.Core/Themes/Widget.cs`: the property.
- `src/Glance.Core/Themes/LockRules.cs`: `LockRules` and `MoveDrag` (new).
- `src/Glance.Core/Themes/ThemeRenderer.cs`: lock badge instead of handles.
- `src/Glance.App/MainWindow.cs`: press, drag, nudge, cursor, Ctrl+L, Duplicate.
- `src/Glance.App/MainWindow.Layout.cs`: Layers row mark and tooltip, shortcut list, drag reset on release.
- `src/Glance.App/Views/PropertiesPanel.cs`: the Locked row. `src/Glance.App/Ui/Kit.cs`: `Glyphs.Lock`.
- `src/Glance.Tests/LockTests.cs` (17 tests).
- `AGENTS.md`, `docs/TUTORIAL.md`, `docs/WALKTHROUGH.md`: one paragraph each.
