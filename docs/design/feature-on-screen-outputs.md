# On-screen outputs (no USB display needed)

Goal: Glance is useful without the AX206 LCD. The theme can also show as a desktop widget or on a monitor.
All outputs show the **same theme as the LCD**: the tray's `RunnerContext.Current` (the editor's leased live theme, else settings `LastTheme`).

## Plan: 3 change requests, in order

- **CR1 (this one): Core foundation + "no LCD" mode.** Settings, pure placement/fit/plan types, `FramePump`; no Zadig nag, tray stops polling USB.
- **CR2: one desktop widget, hosted in the tray app** (WinForms). Borderless at the theme's pixel size x `Scale`, draggable.
  Layer per user choice: `Desktop` (documented `SetWindowPos(HWND_BOTTOM)` re-asserted, not WorkerW parenting), `Normal`, `TopMost`.
  Optional click-through. Tray becomes PerMonitorV2 DPI aware. Only one widget.
- **CR3: screen display.** Full screen on a chosen monitor (remembered, starts at sign-in) or a resizable window, rendered at target size.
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
- `Screen.StartAtSignIn` is stored but not in `OutputPlan` yet (CR3 decides how sign-in start is known).
- The editor's own "Send to display" (no tray running) still opens USB when asked; no-LCD mode only stops automatic USB use.
- **Pump cost (review L4, for CR3):** every 100 ms the pump renders and hashes the whole target even when nothing changed (4K is ~33 MB, 10 times a second). Measure CPU in CR3; if high, tick slower for large targets or skip rendering while the sensor snapshot and theme are unchanged.
- **Lenient settings are enums only:** a wrong type for a bool or number (`"LcdEnabled": "no"`) still moves the whole settings.json aside as WrongContent.
- **UI hosts stop pumps with `RequestStop()`** (never waits); a sink must not `Invoke` onto the thread that stops the pump.
