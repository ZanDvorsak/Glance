# Review: lock widgets

Branch `claude/lock-widgets`, from `main` at 0.4.1 (`073a5e9`). Design: `docs/design/lock-widgets.md`.

## What was built

- `Widget.Locked`, saved only when true.
- `LockRules` and `MoveDrag` in Core: a drag, resize or nudge that would move a locked widget is refused; one locked member
  holds its whole group; Alt still moves an unlocked member alone.
- Editor: **Locked** checkbox after **Visible**; lock mark and tooltip in Layers; **Ctrl+L** locks or unlocks the selection
  with whole groups; lock badge instead of handles; arrow cursor over locked things; status bar text that names the locked widget;
  Duplicate makes an unlocked copy.

## Choices (the brief left these open)

| Question | Choice | Why |
|---|---|---|
| Group with a locked member | The whole group is held (drag, nudge, resize) | Simple and predictable; moving the rest would break the group's layout, which is the accident to prevent |
| Alt on a group member | Moves an unlocked member alone; never a locked one | Keeps the existing Alt escape hatch without weakening the lock |
| Typed X/Y/Width/Height | Allowed | Deliberate; the brief says so. The parallel typed group resize needs no lock check either |
| Delete | Allowed | A deliberate command with undo; the request was about moving |
| Z-order, group, ungroup | Allowed | They do not move anything |
| Duplicate one widget | Copy unlocked | It lands 10 px off and is meant to be moved |
| Duplicate page | Copies keep their locks | The page is copied in place |
| Align / distribute | Nothing to change: the editor has neither | `AGENTS.md` now requires any future one to use `LockRules` |
| Copy / paste, context menus | Nothing to change: the editor has none | |
| Layers control | A passive lock mark, like the hidden mark | The list has no per-row controls; the tool row is full (a seventh 32 px button would overflow the 212 px column) |
| Saved form | `"Locked": true` only when locked | Unlocked themes stay byte-identical to 0.4.1's; older versions ignore the unknown property |

## Self-review findings

1. **Fixed while writing: line endings.** The first edits rewrote six files with LF; they were put back to CRLF before
   committing, so the diff shows only real changes.
2. **Accepted: status text on every press of a locked widget.** Clicking a locked widget just to select it also shows "is locked,
   so it stays where it is". It explains why a drag will not work, which is the point; it is the passive status bar, not a dialog.
3. **Accepted: lock state hides in a group.** If member B is locked and you select member A, A's checkbox is unticked although
   the group cannot move. The badge is on the group box, the status text names B, and Ctrl+L on any member toggles the whole
   group. Showing "held by B" in the inspector was left out to keep the inspector rows simple.
4. **Checked: undo.** A lock toggle is one undo step (it goes through `OnModelChanged`). Refused drags do not create an undo step,
   because `_dragging` never becomes true and the release only commits when the snapshot changed (`UndoManager.Commit`).
5. **Checked: UI thread.** No new blocking work; `UiThreadBlockingScanTests` and `ConfigureAwaitGuardTests` pass.
6. **Checked: live theme to an older tray.** A live theme with `"Locked": true` sent to an installed 0.4.1 tray app deserializes
   fine: `Theme`'s JSON options do not reject unknown members.
7. **Conflict risk with `claude/group-typed-resize`.** Its commit `f312473` (typed X/Y/W/H on a group) touches
   `PropertiesPanel.cs` and one line of `MainWindow.cs`. `git merge-tree` reports no conflicts with this branch. The combined
   build was not tested; by design the two do not interact, since typed values are not guarded by the lock.

## Verification

- `dotnet build src/Glance.sln -c Release`: succeeds (warnings are the existing CA1416 and one existing CS8602).
- `dotnet test src/Glance.Tests -c Release`: **1509 passed, 0 failed** (17 new in `LockTests`).
- Mutation check: making `LockRules.Blocker` always return null fails 5 lock tests (drag, group drag, nudge, resize, badge).
- Ran the editor from this branch's build (`--dark --new`, template "Overview and history", not the user's themes), selected the
  "GPU temp" layer through UI Automation and ticked **Locked**. The screenshot shows the ticked box, the lock mark in Layers, and
  the group outline with the lock badge and no handles. `settings.json` was byte-identical afterwards; nothing was saved.

## Not verified

- A real mouse drag, a handle drag, arrow keys and Ctrl+L in the running editor. They were not driven, to avoid synthetic mouse
  and keyboard input on the user's desktop. The editor calls the same Core code the tests cover (`MoveDrag.Start`,
  `LockRules.ResizeBlocker`, `LockRules.Nudge`, `LockRules.Toggle`), but the wiring itself was only read, not exercised.
- The light theme look of the badge (it is a dark badge with a blue edge, so it should read on both).
