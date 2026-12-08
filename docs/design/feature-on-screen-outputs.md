# On-screen outputs (no USB display needed)

Goal: Glance is useful without the AX206 LCD. The theme can also show as a desktop widget or on a monitor.
All outputs show the **same theme as the LCD**: the tray's `RunnerContext.Current` (the editor's leased live theme, else settings `LastTheme`).

## Plan: 3 change requests, in order

- **CR1 (this one): Core foundation + "no LCD" mode.** Settings, pure placement/fit/plan types, `FramePump`; no Zadig nag, tray stops polling USB.
- **CR2 (done, see "What CR2 did"): one desktop widget, hosted in the tray app** (WinForms). Borderless at the theme's pixel size x `Scale`, draggable.
  Layer per user choice: `Desktop` (documented `SetWindowPos(HWND_BOTTOM)` re-asserted, not WorkerW parenting), `Normal`, `TopMost`.
  Optional click-through. Tray becomes PerMonitorV2 DPI aware. Only one widget.
- **CR3 (done, see "What CR3 did"): screen display.** Full screen on a chosen monitor (remembered, starts at sign-in) or a resizable window, rendered at target size.
  The editor's `VirtualDisplayWindow` moves onto `FramePump`.

## What CR1 did

- `AppSettings.Outputs` (`Glance.Core.Outputs.OutputSettings`): `LcdEnabled`, `Widget { Enabled, Layer, ClickThrough, Placement { MonitorId, X, Y, Scale } }`,
  `Screen { Mode, MonitorId, StartAtSignIn, WindowBounds }`.
  - Old files load as "LCD on, nothing else". `null` objects read as defaults. Enums are strings; unknown names/numbers read as the first value (`LenientEnumConverter`).
  - Bad `Scale` (0, negative, huge) reads as 1 or clamps to 0.1..10.
  - Placement is relative to the monitor's top-left plus its device id (`\\.\DISPLAY2`), not absolute.
- **Writing `Outputs`:** only through `AppSettings.Update(change)` (read the file now, change, save; refuses to replace an unreadable file).
  The editor saves its long-lived copy with `SaveKeepingOutputs()`, which takes `Outputs` from disk, so it never undoes the tray's change.
- `MonitorInfo`, `MonitorMath.Resolve / Capture / FullScreenRect / Find`: gone monitor -> primary (keeps the offset); fits -> fully inside the
  work area; too big -> at least 48 px reachable; negative coordinates work.
- `FitPolicy.Compute`: uniform scale + centring offset; 0/negative theme size counts as 1; empty target -> scale 0.
- `OutputPlan.Decide(settings, RuntimeFacts)` -> `{ RunUsb, Widget?, Screen? }`, value equality, theme not an input.
  `RuntimeFacts.From(DisplayPowerPolicy, paused)` (no second power state machine).
  - Session ending -> nothing. Asleep -> no USB, on-screen `Suspended`. `LcdEnabled=false` -> never USB.
  - **Decision:** Paused releases the USB display only (pause exists to hand the device to AIDA64); on-screen outputs keep drawing.
- `FramePump` + `IFrameSink` (`PumpFrame`: BGRA premultiplied, valid only during `Present`).
  - Own thread, own renderer (created on that thread, disposed once when the loop ends), reused bitmap (reallocated on size change).
  - Canvas transform with `FitPolicy` (text stays crisp), black bars; pages via `DisplayPusher.NextPageIndex`, `Next/Prev/PinnedPage`.
  - Skips a frame whose 64-bit hash equals the last; forced refresh every 10 s; `Visible=false` renders nothing; shown again -> presents at once.
  - `InvalidOperationException` retried silently (up to 10 in a row); other errors -> `LastRenderError`, back off, keep running; sink errors -> `LastPresentError`.
  - `Stop(timeout)` = `Thread.Join(timeout)`, false if a frame is stuck; no untimed waits. Not used by any UI yet.
- **No-LCD mode (user-visible):**
  - Setup check: with `LcdEnabled=false` the display row is **Info** "No USB display: ... on-screen only", fix button "I have a USB display";
    no USB or registry probing, no AIDA64 warning. Every display **Problem** now also offers "I don't have a Glance USB display".
  - Editor: the setup window's buttons save the setting off the UI thread (`SetLcdEnabledAsync`). First run still opens the setup check
    when no display is found (that is where the choice is offered, next to "Install Zadig"); once chosen, nothing needs attention.
  - Tray: `SuperviseNow` asks `OutputPlan.RunUsb`; off -> pusher disposed (blanked), opener never started, status
    "USB display off: on-screen only". An open that finishes meanwhile is discarded (`ITrayDisplayOwner.Paused` also covers "off").
    The power-event fallback blank (`DisplayConnector.TryBlank`) is skipped too. Menu checkbox **Use USB display** saves through
    `AppSettings.Update` on the tray's worker, applies at once; reload (folder watcher) re-syncs the checkbox.

## Tests

- `NoLcdModeTests` (proof, written first). On the unchanged decision code (stub) it failed 5/7:
  `DiagnoseDisplay(..., lcdEnabled:false)` -> `Problem` (Zadig) for "no driver" and "unplugged"; `CheckDisplay(lcdEnabled:false)` -> `Warning`
  (it probed the real, busy display on the dev PC); `OutputPlan.RunUsb` -> `True`. After: all pass.
- `OutputSettingsTests` (old file, nulls, round trip, 7 bad enum values, scale, `Update`, editor copy does not undo the tray, locked file not replaced).
- `MonitorMathTests`, `FitPolicyTests`, `OutputPlanTests` (session end, asleep, paused, value equality, theme change, later edits, power facts, alt fix).
- `FramePumpTests` (17): size/fit/bars, reallocation, identical skip, sensor change, forced refresh, `Visible`, render error recovery,
  mid-edit retry, sink error, no theme/pages/empty target, pages, bounded stop + single dispose, never-started, two pumps, real renderer at
  1920x1280, `UiLikeContext` (nothing posted). Mutation check: presenting every frame / ignoring `Visible` fails 3 tests.
- Guard: new `UiThreadBlockingScanTests` rule `settings-update` (`AppSettings.Update` never on a UI thread).
- Full suite: 1071 passed, 3 runs. After the review fixes: 1096 passed, 3 runs (`NoLcdReviewFixTests`, `FramePumpReviewFixTests`; `TrayUsbRules` holds the tray's USB rules).

## Not verified here (needs hands/eyes)

- The tray menu checkbox and status text, and the setup window's new buttons: built, not clicked (no UI automation here).
- A PC with no display at all: first run without the setup check popping up after choosing "I don't have...".
- Switching the LCD off while it shows a frame: should blank it (code path tested only through the existing pusher stop).

## Known limits / for CR2-CR3

- The editor saves settings with `SaveKeepingOutputs` in `Task.Run` (review L1); its setup check reads `LcdEnabled` from disk (review M1).
- Two programs calling `Update` at the same instant: last writer wins (small window).
- `Screen.StartAtSignIn`: decided in CR3 by `ScreenStartGate` in the tray (not in `OutputPlan`).
- The editor's own "Send to display" (no tray running) still opens USB when asked; no-LCD mode only stops automatic USB use.
- **Pump cost (review L4):** fixed in CR3 (`RenderGate`, numbers in "What CR3 did").
- **Lenient settings are enums only:** a wrong type for a bool or number (`"LcdEnabled": "no"`) still moves the whole settings.json aside as WrongContent.
- **UI hosts stop pumps with `RequestStop()`** (never waits); a sink must not `Invoke` onto the thread that stops the pump.

## What CR2 did (desktop widget in the tray app)

- **DPI:** the tray is PerMonitorV2 (`ApplicationHighDpiMode` in `Glance.Runner.csproj`, applied by `ApplicationConfiguration.Initialize`).
- **Core, tested** (`DesktopWidgetTests.cs`):
  - `OutputPlanDiff.Widget/Screen`: `Create` / `Destroy` / `Keep` + what changed. Only "widget on/off" creates or closes the window.
  - `WidgetController` + `IWidgetView`: the widget's rules apart from WinForms.
    - Size = theme `Width/Height` x `Placement.Scale`, physical pixels (same on every DPI), 1..`FramePump.MaxSide`.
    - Placement, layer, click-through, sleep and a new theme size change the existing window; only differences reach the view.
    - Drag ends -> `Capture`, clamp into the work area of the monitor holding its centre, capture again -> saved place.
    - The dragged place is **pending** until a plan carries it: a tick built from settings not saved yet does not pull it back; a failed save drops it.
    - "Move widget": TopMost + not click-through + blue border until the next drag ends (or 60 s). "Reset position": centred on the primary work area.
  - `SettingsReload.Decide` (content compare, the self-write guard): a watcher reload where only settings.json changed and only `Outputs` differ ->
    `OutputsOnly` (no theme read, the USB display keeps running); equal to memory -> `Nothing` (the tray's own writes); theme files, another
    setting, an unreadable/damaged file or an explicit reload (menu, `RELOAD`, locked file) -> `Full` (the old behaviour).
    Side effect: the tray's own "Use USB display" save no longer restarts the display through the watcher.
  - TraySettingsSync (review L3): the files the watcher reported, whether a reload was asked for (Ask), the read + decision (Next), and
    Save (the file with AppSettings.Update, then the same change in memory). RunnerContext only wires it. Tested against a temp folder.
  - WidgetZOrder.For(from, to) (review L1): the SetWindowPos step for a layer change. Normal from Desktop is HWND_TOP (HWND_NOTOPMOST
    does not move a window that is not topmost); Normal from TopMost is HWND_NOTOPMOST.
  - FramePump.StopAll(pumps, budget) (review L4): asks all, then waits within one budget for all.
- **Runner** (`Runner/Outputs/`): `NativeWin` (System32 P/Invoke), `WidgetForm`, `OutputHost`.
  - `WidgetForm`: borderless, `WS_EX_TOOLWINDOW` without `WS_EX_APPWINDOW` (not `ShowInTaskbar=false`, which adds a hidden owner window; review N2), shown without activation, opaque, double-buffered.
    `IFrameSink`: copies the frame under a lock, one `BeginInvoke(Invalidate)` at a time (latest frame wins), never `Invoke`.
  - Drag: `WM_NCHITTEST` -> `HTCAPTION`; `WM_EXITSIZEMOVE` -> place saved 500 ms later. Caption double-click and Alt+F4 are ignored.
  - DPI: `WM_GETDPISCALEDSIZE` answered "same size", `WM_DPICHANGED`'s suggested rectangle ignored, then re-clamped.
  - Layers: `Desktop` = `SetWindowPos(HWND_BOTTOM, NOMOVE|NOSIZE|NOACTIVATE)` + `WS_EX_NOACTIVATE` + `MA_NOACTIVATE` + every raise turned into
    `HWND_BOTTOM` in `WM_WINDOWPOSCHANGING`, re-asserted on activation (`WA_ACTIVE`/`WA_CLICKACTIVE` only, review N4) and every 2 s tick. No WorkerW parenting. `TopMost` uses
    `HWND_TOPMOST` with `SWP_NOACTIVATE` (not `Form.TopMost`, which takes the focus); the step for each change is `WidgetZOrder`. Click-through = `WS_EX_LAYERED|WS_EX_TRANSPARENT`, alpha 255 set before the frame redraw (review N1).
  - `OutputHost`: one `FramePump` per widget (own renderer), theme `() => Current` (editor's leased live theme, else saved), tray `SensorHub`.
    Monitors from `Screen.AllScreens` (DPI not read: sizes are physical pixels; review N3). `SystemEvents.DisplaySettingsChanged` -> re-apply. Screen display: CR3 seam (logged only).
  - `RunnerContext.ApplyOutputs` (UI thread, never waits for `_gate`): plan from the settings reference + `RuntimeFacts.From(_power, _paused)`.
    Called at start, every 2 s, after reloads and settings writes, on power events (sleep -> pump `Visible=false`, window kept; wake -> drawn at once).
    Quit/session end: `OutputHost.Dispose` (pump `RequestStop`, pending place flushed, bounded 1 s wait for that save); the exit job on `_work`
    first stops the widgets' pumps (`FramePump.StopAll`, 500 ms for all), before the sensors are disposed (review L4).
  - Settings writes (menu, drag) run on `_settingsWork`, a `SerialWork` of their own (never behind a stuck USB transfer on `_work`):
    `TraySettingsSync.Save` (file, then memory), then `ApplyOutputs`. While such a save is pending, the 2 s tick does not resync the
    submenu's ticks (review N4).
  - Tray menu **Desktop widget**: Show widget, Layer (On desktop / Normal window / Always on top), Click-through, Move widget, Reset position.
- **Editor:** status bar button **Desktop widget** -> `OutputsWindow` (show, layer, click-through). Saves with `AppSettings.Update` on its own
  `SerialWork` and sends nothing: the tray's watcher applies it as `OutputsOnly` within about a second, without a USB restart (review L2).

## CR2 tests and checks

- `OutputPlanDiffTests` (5), `WidgetControllerTests` (20), `SettingsReloadTests` (12). New scan rule `pump-stop`.
- Mutation checks, each caught: placement change recreates (3 fail), no pending place (1), reload always full (4), pump stopped with
  `Dispose` in `WidgetForm` (scan rule), drag not clamped (1).
- Full suite: 1134 passed, 3 runs. Release build 0 errors.
- After the review (`review-desktop-widget.md` (in git history)): `WidgetZOrderTests` (8), `TraySettingsSyncTests` (7), `StopAll` (2), scan tests
  `Invoke(` in `Runner/Outputs` (2) and no `RELOAD` from `OutputsWindow` (1). Full suite 1154 passed, 3 runs.
- **By eye** (a scratch harness drove the built `OutputHost`/`WidgetForm`; the installed tray was running, so the built tray app was not started):
  widget drawn crisp at 1x and 1.5x (`PrintWindow`); Desktop layer directly above the desktop window, `TOOLWINDOW` + `NOACTIVATE`, never foreground;
  TopMost + click-through styles set; theme 320x240 resized the window; `WM_EXITSIZEMOVE` saved a monitor-relative place and the older plan did not
  pull it back; on a 125 % monitor it kept its physical size and offset; switched off -> window gone.

## CR2: not verified here (needs hands/eyes)

- The real tray app with the widget (the installed tray was running), its menu at PerMonitorV2, the editor's `OutputsWindow`.
- A real mouse drag across monitors (`WM_DPICHANGED` during the move loop), clicks passing through, Win+D, sleep/wake, unplugging a monitor.

## CR2 known limits

- Win+D ("show desktop") hides the Desktop-layer widget like other windows until a window is restored (accepted).
- Opaque only (per-pixel alpha is a follow-up). No UI for `Scale` (settings.json only).
- A live theme's new size is picked up at the next 2 s tick; the pump still renders 10 times a second when nothing changed (L4, CR3).
- The place is keyed on the monitor's device name (`\\.\DISPLAYn`). Windows can renumber monitors after a driver update or a re-plug; the
  widget then lands on another monitor (or the primary, if the name is gone) at the same offset, until it is dragged again.

## What CR3 did (screen display, virtual display, pump cost)

- **Pump cost (review L4), `RenderGate` + `RedrawHint` (Core, tested):** the pump draws only when an input changed: theme (reference or
  `themeVersion`), sensor snapshot, page, target size, a forced `Wake`/visible change, a failed frame, the 10 s forced refresh, or the
  renderer's hint (`ThemeRenderer.LastRedrawHint`: video, GIF, a clock with fractions, a picture still loading -> every tick; a clock -> on
  the wall-clock second; a graph -> per sample). The frame hash stays as the second filter.
- **CPU, % of one core, one pump, 8 sensors + 8 bars** (scratch bench, Release, mean of 2 runs of 10-15 s). Corrected after the review
  (L4): the first table was measured with a new sensor list every 1 s, but `SensorHub` makes a new list every 500 ms, so it was optimistic.
  Now measured at that real rhythm (values change every 1 s, a list every 500 ms):

  | Case | No gate (before CR3) | Gate, new list every 500 ms (CR3 as reviewed) | Gate + equal list kept (L4 fix) |
  |---|---|---|---|
  | static 1080p | 3.2 | 1.8 | 1.8 (1.5-2.0, noise) |
  | static 4K | 13.6 | 3.5 | 2.0 |
  | animated 1080p (clock + graph) | 4.7 | 2.5 | 2.0 |
  | animated 4K | 15.5 | 6.8 | 4.8 |
  | idle (no target) | 0.3-0.5 | 0.4 | 0.4-0.8 |

  The reviewer measured 4K static at 3.6 % for the middle column (matches). Static frames presented: 1 per second in all gated columns.

- **Core, tested** (`ScreenDisplayTests.cs`):
  - `ScreenController` + `IScreenView`: the screen display's rules apart from WinForms (like `WidgetController`).
    - FullScreen = `MonitorMath.FullScreenRect` of the chosen monitor (gone -> primary). Window = `WindowBounds` relative to its monitor;
      none -> 60 % of the work area, centred; too big -> shrunk (16 px slack for invisible borders); unreachable title bar -> moved onto the monitor.
    - A moved/resized window is saved 500 ms later (a drag at its end; Win+Arrow and Snap once they settle, review N3) and stays **pending** until a plan carries it (same rule as the widget).
    - F11 (`ToggleTarget`): Window -> FullScreen on the monitor holding the window's centre; FullScreen -> Window on the same monitor.
    - Sleep -> `SetRendering(false)`, window kept.
  - `ScreenStartGate`: at tray start the screen display opens only if `StartAtSignIn` is on; otherwise it waits until the mode or monitor
    is changed (tray menu or editor) or picked in the tray menu.
  - `Occlusion.IsFullyCovered` (rect subtraction): a window covered by opaque windows stops rendering (`Visible=false`), like minimised.
  - `MonitorLabels` / `DisplayMonitors.Read`: "Full screen on DELL U2518D (2560 x 1440)" (friendly names from `QueryDisplayConfig`).
- **Runner:** `ScreenForm` (`IFrameSink`, copies under a lock, one `BeginInvoke` at a time, never `Invoke`).
  - FullScreen: borderless on the monitor's full rect, not topmost, not maximised; cursor hidden after 3 s idle; Esc or the right-click
    menu "Close screen display" (also Task Manager, review N2) -> the window closes at once, then `Mode=Off` is saved; a failed save keeps it closed and says so in a tray balloon (review L1). Window: sizable, title "Glance screen display". F11 or double-click toggles.
    Space/Right/PageDown next page, Left/PageUp previous.
  - Draws the pump's frame 1:1 at `ClientSize` (physical px, black bars from `FitPolicy`). Minimised, fully covered, cloaked (another virtual desktop) or locked -> pump `Visible=false` (`ScreenVisibility`, review N5).
  - `OutputHost` hosts 0..1 `ScreenForm` next to the widget: same plan diff, power events, `DisplaySettingsChanged` re-resolve, saves on
    `_settingsWork` via `TraySettingsSync.Save` (self-write guard), pumps stopped with `StopAll` before the sensors are disposed.
  - Tray menu **Screen display**: Off / Full screen on <each monitor> / Window / "Open when Glance starts" (rebuilt each time it opens; was "Start at sign-in", review N5: it applies to every tray start).
- **Editor:** the status bar button is now **Widget & screen** (`OutputsWindow`): the widget options plus the screen choices and "Open when Glance starts" (was Start at
  sign-in). Same rules as CR2: `AppSettings.Update` on a `SerialWork`, no `RELOAD`.
- **Editor virtual display** (`VirtualDisplayWindow`): on `FramePump` with an Avalonia sink. Target = client size x `RenderScaling`,
  `WriteableBitmap` at 96 x scaling DPI, `Stretch.None`, no interpolation (1:1). Frames go to the UI thread with `Dispatcher.UIThread.Post`.
  `MainWindow` bumps `_themeVersion` on every model change (also during drags) so in-place edits redraw; it stops the pump (bounded 1 s)
  before it disposes the sensors. The no-`Invoke(` scan rule now also covers this file.

## CR3 tests and checks

- `RenderGateTests` (15): 8 failed against a stub gate first. `ScreenDisplayTests` (29). FramePump tests updated (a frame with no changed
  input is no longer drawn again).
- Mutation checks, each caught: gate ignores changed inputs (4 fail), no forced refresh (1), ignores "animating" (2), ignores the
  clock/graph period (1);
  `Dispatcher.UIThread.Invoke` in `VirtualDisplayWindow` (scan rule).
- `M1_the_editor_hands_its_exit_blank...` now also checks the virtual pump is stopped before the hub is disposed (fails with `RequestStop` only).
- Full suite: 1198 passed, 3 runs. Release build 0 errors.
- **By eye** (scratch harnesses, `PrintWindow`; the installed tray app was running, so the built tray and editor were not started):
  `OutputHost` + `ScreenForm` in Window mode at 900x600 and resized to 500x700: crisp text, black bars, clock ticking. `VirtualDisplayWindow`
  alone: crisp at 960x640 and 600x800, an in-place edit with a version bump showed within 0.6 s, ~2 frames/s with a ticking clock, pump
  stopped within the 1 s budget.
- **After the review** (`review-screen-display.md` (in git history), "Fixes after review"): 18 new tests (`ScreenReviewFixTests`, hint, pump,
  scan and hub tests); each fails with its fix or rule removed. Full suite 1216 passed, 3 runs. Release build 0 errors.
  The window-only fixes (N2 close reasons, N3 snap moves, N5 cloaked/locked wiring) were built, not run.

## CR3: not verified here (needs hands/eyes)

- The real tray menu and full screen on each monitor, Esc, F11, cursor hiding, window size/place remembered across restarts.
- Mixed DPI (all monitors here are 100 %), unplugging a monitor, sleep/wake, "Open when Glance starts", live theme edits reaching the tray's screen display.
- Esc with settings.json locked (closes, balloon), Task Manager "End task" on the window, Win+Arrow / Snap then restart (place kept), a see-through overlay over the display (keeps drawing), another virtual desktop and Win+L (stops drawing, resumes).

## CR3 known limits

- "Open when Glance starts" (`StartAtSignIn`) lives in the tray's memory and applies to every tray start (sign-in, restart, update): picking in the editor exactly the mode and monitor already saved does not open it (use the tray menu).
- Full screen and window share `MonitorId`: picking full screen on another monitor, then Window, opens the window on that monitor at the saved offset.
- Occlusion counts only visible, uncloaked windows that cannot be see-through (not layered, click-through, DirectComposition or region-clipped; review L2) and is checked every 500 ms. A see-through overlay never stops drawing; a window that is really opaque but uses one of those styles does not count as covering (a wasted frame, never a frozen screen).
- Full screen is not topmost (review N1, kept on purpose): on the monitor with the taskbar, Windows keeps the taskbar on top while another window has the focus; click the display (or press F11 twice) to hide it again.
- The editor's virtual display renders the live theme objects on the pump's thread: an edit mid-frame is retried next tick
  (`InvalidOperationException`) or after a 1 s back-off (other errors).
- Monitors are keyed on `\\.\DISPLAYn` (same limit as the widget).
