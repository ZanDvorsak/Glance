# Design: groups in Layers, Ungroup, and moving one part of a group

Branch `claude/group-layers-ungroup`. Request (the user's words, after adding "CPU overview" from More widgets):

- "the items on the left aren't showed as grouped, at least I can't tell if they are"
- "I can select them and only group them but I can't ungroup them"
- "I want to move for example one part of it, but currently it's impossible as the whole widget always moves"

## What was there

- `Widget.Group` (a name) ties widgets together. A press anywhere in a group's box picks the whole group (`GroupOps.HitTest`);
  the handles sit on the group's outline; X/Y/Width/Height act on the whole group (`PositionFields`).
- Layers was a flat list. A grouped row only had a small grid glyph on the right, the same glyph as the Group button.
- An Ungroup button did exist, but it was an icon-only button (a scissors-like glyph) next to the Group button. The user did not
  find it, so it counts as missing.
- Alt-drag and Alt+arrows moved one member, but nothing said so except a tooltip and the status line after adding a preset. Alt-click
  still drew the group's outline and handles, so it did not look like one part was selected.

## The model: what is selected

The editor now holds an `EditorPick` (Core): a widget and `Alone`.

| Pick | Meaning | Outline and handles | Drag, arrows, handles, X/Y/W/H | Delete, Duplicate, Ctrl+L |
|---|---|---|---|---|
| widget not in a group | as before | the widget | the widget | the widget |
| group (`Alone = false`) | the whole group | the group's outline | the whole group | the whole group |
| member alone (`Alone = true`) | one part inside its group | the part, plus a faint dashed outline of its group | the part only | the part only |

`Alone` only means something for a widget in a group of two or more on its page; `GroupScope.Normalize` drops it otherwise (a
group typed away in the inspector, ungroup, undo).

### Getting a member on its own (`GroupScope.Press`, tested)

- **Click it in Layers.** Member rows sit indented under their group's header row; clicking one picks it alone.
- **Double-click it on the screen.** The first click picks the group as before; the second picks the part directly under the pointer.
- **Alt-click or Alt-drag** (kept): picks the part directly under the pointer alone and drags it.
- **Once inside a group**, a click on another part of the same group picks that part alone (you stay inside the group), like
  design tools do.
- **Going back:** a click in the group's empty space (between parts) picks the whole group; a click on another widget or on empty
  canvas behaves as always (picks that, or nothing). **Esc** goes one level up: a part alone -> its whole group -> nothing.
- From the inspector: "Select whole group" and "Edit this part alone" buttons under Group.

Hints: the status line says what was picked and how to go in or out ("Selected the group ... Double-click a part, or click it in
Layers, to move it on its own." / "Editing ... on its own inside ... Esc or a click outside goes back to the whole group."), and the
inspector's position hint says the same thing for the numbers. The texts live in Core (`GroupScope.StatusText`, `PositionHint`).

### Locks

A locked widget never moves. For a member alone, only that member's own lock counts (`LockRules.MoveSet`/`ResizeBlocker` with
`alone`): a locked Card does not stop you moving the unlocked label inside the group on its own, the same rule Alt already had.
A locked member alone gets the lock badge and no handles. Group picks keep the old rule: one locked member holds the whole group.
Ctrl+L on a member alone locks or unlocks that member only; on a group, the whole group (as before). Ungroup and Take out of group
never move anything, so they are allowed on locked widgets and keep each widget's own `Locked`.

## Layers shows groups (`LayerRows`, tested)

- Front to back as before ("the top of the list is in front"). A run of adjacent widgets of one group gets a **header row**:
  a chevron (collapse/expand), the group glyph, the group's name and the member count; its members follow, indented.
- A group whose members are not next to each other (an old theme, or a Group typed by hand) shows one header per run, so the list
  never lies about what is in front.
- Collapsing is per editor session (not saved). A collapsed group whose member is selected alone opens again.
- Clicking a header picks the whole group (the current head stays if it is in that group, otherwise the frontmost member);
  clicking a member picks it alone. Ctrl/Shift+click picks several rows for Group; a header counts as all its members.
- Right-click on a row: Select whole group, Edit this part alone, Ungroup, Take out of group (whichever apply).

### Order (`LayerOrder.Move`, tested)

- Bring forward / Send backward on a **group** move the whole group past the next item; that item is a widget or a whole other
  group, never half of one. A split group is gathered back together on the way.
- On a **member alone** they move it within its group only; at the group's edge it stays, and the status line says to take it out
  of the group to move it further.
- On a **widget outside any group** they also step over whole groups, never into one.

## Group and Ungroup

- One toolbar button above Layers, with a label, that follows the selection (`GroupScope.ToolbarAction`, tested):
  **Group** (two or more rows picked), **Ungroup** (a group picked), **Take out** (a member alone). Disabled with an explaining
  tooltip when nothing applies.
- **Ctrl+G** groups, **Ctrl+Shift+G** ungroups (a member alone: takes it out). Neither key was used (checked `OnKeyDown` and the
  menus' gestures).
- `GroupOps.Group`: gives the picked widgets a new group name and gathers them in the list at the frontmost picked widget's place
  (as PowerPoint does), so the group is one block in Layers. Groups that lose all but one member are cleared.
- `GroupOps.Ungroup`: clears `Group` on every member of the picked widgets' groups. Positions, sizes, locks and order are untouched.
- `GroupOps.TakeOutOfGroup`: clears the member's `Group` and moves it to the nearer end of its group's block in the list (it stays
  in place if it is already at an end), so the group stays one block; when only one member would be left, that one is cleared too.
- Each is **one undo step**: the editor commits pending edits first, applies the change, and commits again.
- Delete and Duplicate follow the pick too: on a group they delete or duplicate the whole group (the copy gets a new group name);
  before, they quietly acted on whichever member happened to be the head. A delete that leaves a group with one member clears
  that name (`GroupOps.Delete`), and a copy of a widget outside groups gets no group, so no group appears by accident.

## Typed fields

`PositionFields(page, widget, alone)`: alone -> the member's own X/Y/Width/Height (text widgets keep only X/Y, as for any text);
group -> the group's outline as before. Y keeps `ScreenDirection.Apply`.

## Renderer

`ThemeRenderer.Render(..., selectedAlone)`: alone draws the member's dashed box and its own handles, with the group's outline thin
and dashed in amber around it so you can see you are inside a group.

## Not done / limits

- Nested groups (a group inside a group) are not supported; `Group` stays a single name.
- Renaming a group from its header (the name is still edited through any member's Group field).
- Drag and drop to reorder rows in Layers.
- The UI itself has no automated tests; the rules above are in Core with tests, and the editor was checked by hand (see the walkthrough).
