# Removing Move widget and Reset position from the editor: a walkthrough

This walkthrough is for a mid-level developer. It explains why two buttons came out of the editor's Desktop widget flyout, what else
went with them (two control-pipe commands, a reply, a thread-safe mirror and two glyphs), what stayed on purpose, and how an older
editor that still sends the removed commands is kept safe. It ends with what the review found and five ways the change could be better.

**The change:** branch `claude/remove-widget-move`, commit `92757dc` (removal) and the review-fix commit after it, on top of `main` `6c49e00`.
**Files:** `src/Glance.App/Views/ShowOnBar.cs`, `src/Glance.App/Ui/Kit.cs`, `src/Glance.Core/Control/ControlCommand.cs`,
`src/Glance.Runner/RunnerContext.cs`, `src/Glance.Runner/Outputs/OutputHost.cs`, `src/Glance.Tests/EditorRedesignTests.cs`,
`AGENTS.md`, `docs/design/editor-redesign.md`, `docs/design/editor-redesign/after-flyout-widget-{dark,light}.png`.
**Independent review:** `docs/reviews/review-remove-widget-move.md`. For the big picture (tray app, control pipe, outputs) read
`docs/WALKTHROUGH.md`.

---

## 1. The problem

The editor redesign put the desktop widget's options in a flyout under **Show on > Desktop widget**: the on/off switch, the layer,
click-through, and two buttons, **Move widget** and **Reset position**. The user tested them and found them pointless:

- The widget is a window on the desktop. You move it by dragging it. A button in another window that says "now drag it" adds a step.
- Reset position is rarely needed, and the tray icon's menu already has it.

The one case where dragging does not work is **click-through**: the widget's window has `WS_EX_TRANSPARENT`, so the mouse goes to the window
below and the widget cannot be grabbed. The tray icon's **Desktop widget > Move widget** exists for exactly that. It lifts the widget above
other windows and makes it clickable until the next drag ends (`WidgetController.BeginMove`, with a 60 s timeout in `OutputHost`).
So the buttons go, but the flyout must tell people where Move widget still lives.

## 2. How the buttons worked

The editor does not own the widget's window. The tray app (`Glance.Runner`) does, so the buttons were commands on the tray's control pipe:

```
editor  ShowOnBar.SendWidgetCommandAsync(ControlCommand.WidgetMove)
          -> RunnerClient.SendAsync -> pipe "Glance.Runner.Control.<session>.<sid>" -> "WIDGET_MOVE\n"
tray    TrayControlServer (pipe thread) -> TrayLiveHost.ExecuteLine -> ControlCommand.TryParse
          -> RunnerContext.ExecuteOther: case ControlVerb.WidgetMove
               if (!_outputs.WidgetShownForOtherThreads) return "ERR widget off";
               _ui.BeginInvoke(() => _outputs.BeginMove());  return "OK";
```

Two details made this more code than it looks:

- **The pipe thread never waits for the UI thread** (AGENTS.md, review M7). But "is the widget shown?" is UI state. The redesign's review
  (its L1) added `OutputHost.WidgetShownForOtherThreads`, a `volatile bool` mirror set at the end of every `Apply`, so the pipe thread could
  answer `ERR widget off` from the real window instead of from the settings. That mirror existed only for `WIDGET_MOVE`.
- **The editor had four replies to explain:** `OK`, `ERR widget off` (with two wordings, depending on whether the setting was on yet),
  no answer, and any other `ERR` (an older tray that did not know the command: "use the tray icon's menu").

## 3. The change

**Editor flyout** (`ShowOnBar.cs`). The two buttons and `SendWidgetCommandAsync` are gone. Under the click-through box there is now a hint:

```csharp
var clickThroughHint = Kit.Text("With click-through on, pick Move widget in the tray icon's Desktop widget menu, then drag the widget.", "hint");
var clickThrough = new StackPanel { Spacing = 2, Children = { _clickThrough, clickThroughHint } };
return new Control[] { layers, clickThrough };
```

- The flyout's description still says "Drag it to move it", so the normal case is covered at the top and the exception sits next to the
  control that causes it.
- The check box and its hint share a small stack (2 px apart), so the flyout's 12 px item spacing (`Tokens.S3`) does not push the hint away
  from what it explains. The row where the buttons were is simply gone; nothing else moved. Compare
  `docs/design/editor-redesign/after-flyout-widget-dark.png` and `after-flyout-widget-light.png` (both retaken) with `git show main:` of the same files.
- `_widgetMessage` stays: every widget option's save error (`Save(_widgetMessage, ...)`) and "Starting the Glance tray app..." still use it.
- `Glyphs.Move` and `Glyphs.Reset` in `Ui/Kit.cs` had no other user, so they went too.

**Wire format** (`ControlCommand.cs`). `ControlVerb.WidgetMove`/`WidgetReset`, their entries in the word table, the two factory properties,
`WidgetOffReply` and the doc comment's mention are removed. `TryParse` looks words up in that table, so `WIDGET_MOVE` is now simply an
unknown word.

**Tray** (`RunnerContext.cs`, `OutputHost.cs`). The two `case` branches in `ExecuteOther` and the `WidgetShownForOtherThreads` mirror
(field, property, and the two lines that set it) are removed. Kept, unchanged: the tray menu's `_moveItem` and Reset position item,
`OutputHost.BeginMove`/`ResetPosition` and `WidgetController.BeginMove`, which those menu items call on the UI thread.

## 4. Old editors and the tests

An editor built before this change still has the buttons. If it runs against a newer tray app, it sends `WIDGET_MOVE`. What happens now:

```
TrayLiveHost.ExecuteLine("WIDGET_MOVE", ...)
  ControlCommand.TryParse -> false, error "unknown command"
  return "ERR unknown command"          // ExecuteOther is never called, nothing is posted to the UI thread
```

That old editor reads any non-`OK` reply that is not `ERR widget off` as "this tray app is older than the editor. Use the tray icon's menu",
which happens to be the right advice. Nothing throws on either side.

`EditorRedesignTests.The_removed_widget_commands_are_unknown` (replaces the two `InlineData` rows that checked the wire words) checks both
halves for `WIDGET_MOVE` and `widget_reset` (case does not matter on the wire):

- `ControlCommand.TryParse` returns false with `"unknown command"` and no command.
- A real `TrayLiveHost` answers `ERR unknown command` and never calls the tray's handler.

`ControlCommandTests.Every_verb_has_a_wire_word_and_round_trips` walks `Enum.GetValues<ControlVerb>()` and finds each verb's factory by
reflection. Removing the enum members and the properties together keeps it green; removing only one of them would fail it, which is the point
of that test. `UiThreadBlockingScanTests` also still passes: the change removes UI code and adds none that blocks.

**Results:** build 0 errors; the full suite is 1338/1338 green (Release).

## 5. What the review found

The independent review (`docs/reviews/review-remove-widget-move.md`) found the removal complete and correct: no removed name is left in
code, nothing that stayed lost its last user, the tray menu's Move widget and Reset position are untouched, and the reflection test over
`ControlVerb` still passes. It also noticed that an old editor, on `ERR unknown command`, says "this tray app is older than the editor",
which is wrong here (the editor is the older one) but leads to the right advice. It raised four points, all fixed:

- **L1:** `after-flyout-widget-light.png` still showed the removed buttons. It was retaken with `--light`, like the dark shot.
- **N1:** AGENTS.md said moving the widget was "in the tray icon's menu only", but you move it by dragging. It now says Move widget is only
  in the tray icon's menu.
- **N2:** in "then drag it", the nearest thing "it" can mean is the menu. The hint now ends "then drag the widget". Both screenshots were
  taken again after this, so they show the final text.
- **N3:** this walkthrough was not committed yet when the review ran. It is committed with the fixes.

## 6. Self-review: five ways to improve the change

1. **Say it in the tray too.** The tray menu's click-through tooltip already says "Use Move widget to drag it", but a tooltip is easy to
   miss. A one-time balloon when click-through is turned on ("Use Move widget in this menu to drag it") would reach people who never open
   the editor's flyout.
2. **Make dragging possible without the menu.** A modifier (hold Ctrl over the widget to make it grabbable) would remove the need for
   Move widget altogether. It needs a low-level mouse hook or polling, since a click-through window gets no mouse messages, so it is a
   design decision, not a quick change.
3. **Version the control pipe.** Old editors are safe here only because every non-`OK` reply happens to lead to sensible advice. A
   `STATUS` field with a protocol version would let an editor hide features the tray does not have, instead of learning from an error.
4. **Test the flyout's text, not only the pipe.** The hint is a string in `ShowOnBar.cs`. If the tray menu item is ever renamed, nothing
   fails. A shared constant (or a Core table of menu labels) used by both the tray menu and the hint would keep them in step.
5. **Script the screenshots.** Both widget flyout shots were retaken by a throwaway script (start the editor with `--dark`/`--light --new`,
   pick a template and open the flyout through UI Automation, then `PrintWindow` the main window and the flyout's popup window and paint the
   popup on top). Checked into `build/`, it would let every change that touches the editor regenerate all of
   `docs/design/editor-redesign/` instead of leaving stale pictures behind.
