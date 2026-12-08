# Review: remove widget move

- **Verdict:** merge after L1. The removal is complete and correct. The editor flyout's Move widget and Reset position buttons, `SendWidgetCommandAsync`, `ControlVerb.WidgetMove`/`WidgetReset` with their word-table entries and factories, `WidgetOffReply` (`ERR widget off`), `OutputHost.WidgetShownForOtherThreads` with its mirror field and the two lines that set it, the two `ExecuteOther` cases and `Glyphs.Move`/`Glyphs.Reset` are all gone. A grep of the tree (bin/obj excluded) finds none of these names in code. The only hits are the docs that explain the removal and the new test. Kept as asked: the tray menu's Move widget and Reset position (`RunnerContext.cs:597-606`), `OutputHost.BeginMove`/`ResetPosition` and `WidgetController.BeginMove`. `_widgetMessage`, `Kit.Button`, `RunnerClient.SendAsync` and `Tokens.S2` still have users, so nothing is left dead. `ShowOnBar.cs` never imported `Glance.Core.Control`, so no using is left unused. `ExecuteOther` still ends in `default: return "ERR unknown command"`. `LiveKeepAlive` and `TrayPresence` only send `LIVE_KEEP` and `STATUS`, so the removal does not touch them
- **Build/tests:** Release build has 0 errors. The 197 warnings are all old, and none is in a changed file. 1338/1338 tests pass (~21 s) on this PC
- **Proof (before → after):**
  - Flyout. Before (`git show main:docs/design/editor-redesign/after-flyout-widget-dark.png`): Layer, the click-through check box, then a row with **Move widget** and **Reset position**, then the tray note. After (`docs/design/editor-redesign/after-flyout-widget-dark.png`): the button row is gone. Right under the check box, 2 px away, is the hint "With click-through on, pick Move widget in the tray icon's Desktop widget menu, then drag it." The description still says "Drag it to move it." Spacing to the divider is the flyout's normal `Tokens.S3`, and nothing else moved. The wording keeps the style rules: sentence case, no all-caps or middle dots, and it uses the tray's real names (submenu "Desktop widget", item "Move widget", `RunnerContext.cs:41`, `:577`)
  - Pipe. Before: `WIDGET_MOVE` → `OK` or `ERR widget off`, `WIDGET_RESET` → `OK`, both posted to the tray's UI thread. After: `TrayLiveHost.ExecuteLine` → `ControlCommand.TryParse` fails → `ERR unknown command`. The tray's handler is never called and nothing is posted. `EditorRedesignTests.The_removed_widget_commands_are_unknown` (`WIDGET_MOVE`, `widget_reset`) checks both the parse and a real `TrayLiveHost` reply. An older editor reads that reply through its "not OK" branch and tells the user to use the tray icon's menu (it calls the tray "older", which is wrong but harmless). Nothing throws
  - `ControlCommandTests.Every_verb_has_a_wire_word_and_round_trips` finds each verb's factory by reflection. It still passes because the enum members and the properties went together
  - The flyout and the tray menu are UI code with no tests. I judged them by reading the code and the screenshots, and did not run the editor or the tray app

## Findings
- **Low L1** — `docs/design/editor-redesign/after-flyout-widget-light.png` still shows the removed **Move widget** / **Reset position** row. `editor-redesign.md:3` presents `after-*.png` as the current editor, so the screenshot set now contradicts the doc and the dark shot → retake the light widget flyout (`--light`) like the dark one, or delete it
- **Nit N1** — `AGENTS.md:117` "moving the widget is in the tray icon's menu only" is not true: you move it by dragging it, and the flyout says so → "Move widget is only in the tray icon's menu"
- **Nit N2** — In the hint (`ShowOnBar.cs:184`), the nearest thing "it" can mean in "then drag it" is the menu → "..., then drag the widget."
- **Nit N3** — `docs/walkthroughs/remove-widget-move.md` is untracked, so it is not in the commit under review. Its facts match the change, and its own point 5 already names L1 → commit it with the fixes and fill in its section 5

## Fixes after review
- **L1 fixed:** `after-flyout-widget-light.png` retaken with `--light` (template "Overview + history"), like the dark one. Both shots were
  taken again after N2, so they show the final hint text
- **N1 fixed:** `AGENTS.md` now says "Move widget is only in the tray icon's menu"
- **N2 fixed:** the hint ends "then drag the widget." (`ShowOnBar.cs`)
- **N3 fixed:** the walkthrough is committed with these fixes, its section 5 filled in
- After the fixes: Release build 0 errors, 1338/1338 tests pass; no editor from this worktree left running
