# AGENTS.md

Guidance for AI coding agents (and humans) working on **Glance**: a Windows app that designs and runs live hardware
screens on small USB LCDs (AX206-style, USB ID `1908:0102`, 480x320). It replaces AIDA64's LCD customizer.

Read this first, then `README.md` (user-facing) and `docs/PROTOCOL.md` (the display's USB protocol).

## Ground rules

- **This runs on a real person's PC with real hardware.** The Glance service drives their display and reads their sensors.
  Do not install software, push to GitHub, publish releases, create scheduled tasks or change system settings
  without being asked. Installs go through `winget` and only on an explicit yes. Never install, start or stop the Glance service
  (or any service or scheduled task) on this PC unless asked.
- **Keep personal and third-party files out of git.** `Themes/` (the owner's own theme and artwork) and
  `Driver isntaller/` (a third-party binary, folder name is misspelled on purpose, it is the real name) are ignored by
  anchored rules in `.gitignore`. Never loosen those to unanchored patterns: `Themes/` would also hide `src/Glance.Core/Themes/`.
- **Ask before anything outward-facing** (push, release, upload). Local commits are fine when the work is verified.
- Report what you actually verified. Several things here can only be judged by looking at the physical display;
  say when you could not look.

## Repo map

| Path | What it is |
|---|---|
| `src/Glance.Core` | Everything that is not UI: USB driver, renderer, theme model, sensors, presets, importer, setup checks |
| `src/Glance.App` | Avalonia 12 editor (code-built UI, no XAML beyond `App.axaml`) |
| `src/Glance.Runner` | WinForms tray app, normal user rights: renders the saved theme, sends frames to the service, hosts the desktop widget and the screen display |
| `src/Glance.Service` | Windows service (LocalSystem): owns the USB display, reads the sensors, blanks on shutdown/sleep |
| `src/Glance.Tests` | xUnit tests for `Glance.Core` |
| `src/Glance.Demo`, `src/UsbProbe` | Small diagnostic tools, not shipped |
| `build/` | `publish.ps1` (package + zip), `make-installer.ps1` (Inno Setup) |
| `installer/` | Inno Setup script and the "before you start" text |
| `assets/` | App icon (`glance.ico`, generated from code) |
| `docs/PROTOCOL.md` | Reverse-engineered display protocol and measured limits |

Key files: `Core/Themes/{Theme,ThemePage,Widget,ThemeRenderer,ThemePackage}.cs`, `Core/Display/DisplayPusher.cs`,
`Core/Usb/Ax206Display.cs`, `Core/Presets/{WidgetPresets,ThemeTemplates}.cs`, `Core/Import/AidaImporter.cs`,
`Core/Setup/SetupChecks.cs`, `App/MainWindow.cs` (large, the editor's brain; its layout is in `MainWindow.Layout.cs`), `App/Views/PropertiesPanel.cs`,
`Runner/RunnerContext.cs`, `Runner/Outputs/{OutputHost,WidgetForm,ScreenForm,NativeWin}.cs` (desktop widget, screen display), `App/Views/{ShowOnBar,VirtualDisplayWindow}.cs`, `Core/Service/{DisplayServer,RemoteFrameDisplay,DisplayConnector,DisplayAccess,ServicePipeSecurity}.cs`,
`Service/NativeService.cs`.

## Build, run, package (PowerShell on Windows)

`global.json` pins the .NET 10 SDK (any 10.0.x feature band). `dotnet` and `git` are installed but may not be on PATH in a fresh shell. Use:

```powershell
$env:Path += ";C:\Program Files\dotnet;C:\Program Files\Git\cmd"
cd src
dotnet build Glance.sln -c Release
```

- Editor: `src\Glance.App\bin\Release\net10.0\Glance.App.exe`. Tray app: `src\Glance.Runner\bin\Release\net10.0-windows\Glance.Runner.exe`.
  Without an installed service both drive the display over USB directly, with the basic sensors. Only the installer installs the service.
- Package: `.\build\publish.ps1` (self-contained, ~175 MB folder in `dist\Glance`, ~70 MB zip; `-FrameworkDependent` is small).
  Installer: `.\build\make-installer.ps1` (needs Inno Setup 6). `dist/` is git-ignored.
- Version lives in `src/Directory.Build.props` only. Versions go 0.1.0, 0.1.1, 0.2.0, 0.3.0, 0.3.1, 0.3.2, 0.4.0, 0.4.1, 1.0.0, 1.1.0 (a "2.0.0" was a typo and its release
  was removed); bump the minor version for a release with new features, the patch version for fixes only.
- Release build (only when the user asks): `.\build\publish.ps1 -Sign` and `.\build\make-installer.ps1 -Sign` sign the exes and the
  installer with the self-signed "Glance (self-signed)" certificate in the user's store (`build\sign.ps1`; `GLANCE_SIGN_THUMBPRINT`
  picks another). Then tag `v<version>` and `gh release create` with `Glance-Setup-<version>.exe` and `Glance-<version>-win-x64.zip`;
  the release text is written for users (what is new, fixes, notes).
- Handy start options for the editor: `--setup`, `--new`, `--gallery` open those windows immediately. `--dark` or `--light` force the theme
  (for screenshots; it follows Windows otherwise).

### Things that break builds
- **A running tray app or editor locks its own output files**: exit it first (the tray app answers `EXIT` on its control pipe).
  An installed Glance service runs from Program Files, not from `bin`, so it does not block builds; but an old elevated 0.1 runner
  that still runs cannot be killed from a normal shell ("Access is denied"). `publish.ps1` fails the same way if anything runs from
  `dist\Glance`. (`-p:SkipHost=true` is still accepted but no longer changes anything.)
- After any change under `Glance.Core`, a running package in `dist\` is stale until you re-publish and restart.

## Architecture

Three processes cooperate; all reference `Glance.Core`. Design and reasons: design note `runner-service`.

```
Glance.Service (LocalSystem, Windows service, session 0; environment from the Service Control Manager)
  LocalSensorSource -> SensorPipeServer  --pipe "Glance.Sensors" (1 JSON line/s, read only)----> PipeSensorClient -> SensorHub
  DisplayServer -> Ax206Display (USB)    <--pipe "Glance.Service.Display" (binary DisplayWire)--- RemoteFrameDisplay <- DisplayPusher
  power/session: PRESHUTDOWN, POWEREVENT, SESSIONCHANGE -> ServiceControlMap -> DisplayPowerPolicy

Glance.Runner (tray, normal user, one per session)          Glance.App (editor, normal user)
  reads %AppData%\Glance, renders the theme (DisplayPusher)    RunnerClient --pipe "Glance.Runner.Control.<session>.<sid>"--> tray
  serves the control pipe for this session's editor           draws itself through DisplayConnector when no tray runs
  on-screen outputs: desktop widget, screen display           virtual display window (FramePump, on its own thread)
    (FramePump each, same theme as the LCD)
```

- **The service never renders.** It never reads a theme, an image, a font or a video, and never starts a process. The user's tray app or
  editor renders with `DisplayPusher` and sends finished 480x320 RGB565 frames; `RemoteFrameDisplay` is just another `IFrameDisplay`.
  `DisplayConnector.Open()` (used by `DisplayPusher`'s public constructor) picks the service, or USB directly when there is no service.
  Keep it that way: anything that makes SYSTEM parse user files brings back the class of bug the service exists to remove.
- **Who may draw:** only a client in the active console session (`DisplayAccess`, per request; session from `GetNamedPipeClientSessionId`).
  Clients that came through the network redirector (also `\localhost`) are closed before a byte is read (`NativeSessions.IsRemoteClient`).
  `STATUS` is open to any connected client, but other sessions only learn "display in use/released" and the power state. There is no
  `EXIT` or file command on the service pipe; stopping goes through the SCM.
- **Pipe rules** (`ServicePipeSecurity`, tested): deny NETWORK; the server account full control; Administrators and INTERACTIVE read/write
  only (no `CreateNewInstance`, `ChangePermissions`, `TakeOwnership`). Every server (display, sensors, tray control) creates its pipes
  through `ServicePipeFactory`: the first instance with `FirstPipeInstance` (a squatter's name is refused, never joined) and every instance
  checked to be owned by this account. Clients check the server end's owner (`PipeServerCheck`: SYSTEM or Administrators, so a squatter is
  never sent a frame or believed) and connect at `TokenImpersonationLevel.Anonymous` so no server can act as them. The tray's control pipe
  is `Glance.Runner.Control.<session>.<user SID>`, current-user only, NETWORK denied; its client uses `ControlPipeClient.Options`
  (`CurrentUserOnly`) + Anonymous.
- **Display server behaviour** (`DisplayServer`, tested over real pipes with `FakeDisplay`): opens the device on the first frame and applies
  the last brightness; `BLANK` blanks and releases at once; 20 s without a frame blanks and releases (clients refresh every 10 s), so
  AIDA64 can take the display when no Glance client draws; a USB error is returned to the client and closes the device; sign-out or
  console disconnect of the drawing session blanks at once; a power event that finds the device busy is paid by the transfer holding it,
  right after it ends. At most 4 connections per session and 16 in all; a connection silent for 30 s is closed. Repeated log lines go
  through `LogLimiter` (once a minute).
- **Connector rule** (`DisplayConnector`, tested): the service when it answers; USB directly only when the service is not installed or is
  stopped. A running or starting service that does not answer yet is retried, never bypassed, and the tray hands a USB display back to
  the service once it answers (`DisplayPusher.ViaService`).
- **Sensors:** LibreHardwareMonitor (needs admin + the PawnIO driver for CPU/motherboard data) runs in the service. The sensor pipe is
  created first and serves `[]` until it is ready. `SensorHub` (Core) in the tray and the editor prefers the service's feed and falls back
  to basic local sensors; the feed counts as gone when its snapshot is 5 s old, even while the pipe stays connected (each line
  is `{"Seq","AgeMs","Sensors"}`; NaN/Infinity are sent as no value; one failing device never stops the others; see
  design note `fix-sensor-feed`). Drive-space sensors come from `DriveSensors`.
- **Tray control pipe commands** (one line each, reply `OK ...`): `STATUS`, `RELOAD`, `PAUSE`, `RESUME`, `EXIT`, `NEXT`, `PREV`, `PAGE <n>`
  (0 releases), `BRIGHTNESS <0-7>`, `LIVE <base64 folder> <base64 theme json>` (show the editor's unsaved theme; `-` for no folder),
  `LIVE_CLEAR`, `LIVE_KEEP` (heartbeat; `ERR no live theme` asks the editor to send pin, brightness and theme again;
  `ERR live taken` means another editor took over: stop, do not fight). `STATUS` ends in `| no display`, `| paused` or `| page n/m, ...`. Anything else gets `ERR unknown command`
  (also `WIDGET_MOVE`/`WIDGET_RESET`, which an older editor's Show on flyout sent; Move widget is only in the tray icon's menu). Build and parse them only with
  `Glance.Core.Control.ControlCommand` (shared by both sides and tested). The server side is `TrayControlServer` + `TrayLiveHost` (Core).
  The **live theme is leased** (`TrayLiveState`, review M5): it ends, with the page pin, on `LIVE_CLEAR` from its own connection,
  when that connection closes, or 5 s (monotonic, sleep not counted, renewed on resume) without a command on it. A page pin also
  ends when the connection that set it closes. The editor sends everything through one ordered connection (`TrayLink`, async pipe,
  bounded `Send`) with a heartbeat every 1.5 s, and its exit waits (bounded) for the queued `LIVE_CLEAR`. Whether the tray is there is decided by a
  `STATUS` round trip (`TrayPresence`, M13), never by a process name; a tray process that does not answer, or belongs to another
  account, is reported, and the editor does not fight it for the display.
- Single tray app per session (mutex `Local\Glance.Runner`). It starts at sign-in from a shortcut in the common Startup folder (installer
  option). There is no scheduled task any more. A leftover Glance 0.1 "Glance Runner" task would start the tray elevated: the tray then
  relaunches itself with normal rights or refuses (`TrayStart`, tested), the service deletes the task at every start (`LegacyTask`), the
  installer deletes and checks it, and the editor's Background service window offers to remove it.
- **Service control:** `ServiceControl` (Core) queries and starts the service without elevation (the installer's service DACL,
  `ServiceNames.ServiceSddl`, gives interactive users "start"); stopping runs Windows' `sc.exe stop GlanceService` through one UAC prompt.
- **Service entry:** `Glance.Service/NativeService.cs` uses `StartServiceCtrlDispatcher`/`RegisterServiceCtrlHandlerEx` directly because
  `ServiceBase` cannot accept pre-shutdown. `Main` first calls `SetDefaultDllDirectories(System32 | app dir)`; `ServiceMain` then opens the
  log, checks its own folder (`ServiceStartGuard` + `FolderTrust.CheckExecutable(..., FolderTree)`) and refuses to run from a folder anyone
  else can change. Power events are handled synchronously in the handler (bounded); stop and pre-shutdown report stop-pending, blank on a
  worker and report stopped. It sets its pre-shutdown timeout with `ChangeServiceConfig2W` at start. `--console` exists in debug builds only.
- **Service privileges:** `sc sidtype unrestricted` and only `ServiceNames.RequiredPrivileges` (`SeChangeNotifyPrivilege`, `SeCreateGlobalPrivilege`).
  If a sensor needs more, add it there and in the installer, and say which sensor.
- **Install folder:** always Program Files (`DisableDirPage`), and the installer resets its rules with `icacls` (SYSTEM/Administrators
  change, users read and run) before it registers the service.
- **Service log:** `%ProgramData%\Glance\service.log` (rolls to `service.old.log` at 1 MiB), opened only by the service itself and only
  written when `FolderTrust.CheckFolder` says the folder is admin-only (the service creates it with a protected DACL); otherwise the reason
  goes to the Application event log (source "Glance"). The tray app logs to `%AppData%\Glance\runner.log` as the user.
- **Native DLLs:** `Glance.Core` imports by name from System32 only (`[assembly: DefaultDllImportSearchPaths(System32)]`; `libusb0.dll` lives there).
- **Sibling programs:** `DevPaths.FindSibling` finds the editor or tray next to the running exe; only a development build (running from
  `\bin\`) also searches the repository's build output, never above the folder with `Glance.sln`.
- **Trust checks:** `Glance.Core.Security.FolderTrust` is the one engine for "may an elevated process start or trust this?"
  (owner and ACL allow-list, no links, fixed local drive, complete chain to the drive root). Use it, do not add another.
- **No Glance process runs elevated with a user's environment** (review H6/H1). Nothing has `requireAdministrator` (a test checks every
  manifest); the installer only starts Windows tools while elevated. `StartupHookSupport` stays off for the service and the tray app.
- **Settings and themes:** `%AppData%\Glance` (`settings.json`, `Themes\<name>\theme.json` + `assets\`), read only by that user's processes.
  On first use, the old `%AppData%\MiniLcd` folder is copied over (the app used to be called MiniLcd).
  A theme's name (next to File, the window title, the tray tooltip) is `Theme.Name` in its file. Saving to another file (Save As, a
  new theme's first save) renames it after that file, as the Recent menu labels it; a plain save keeps it (`ThemeNaming`, tested).
- **Outputs** (`settings.json` `Outputs`, `Glance.Core.Outputs`, design note `feature-on-screen-outputs`): `LcdEnabled` (default true),
  `Widget { Enabled, Layer: Desktop|Normal|TopMost, ClickThrough, Placement { MonitorId, X, Y, Scale } }`, `Screen { Mode: Off|FullScreen|Window,
  MonitorId, StartAtSignIn, WindowBounds }`. Placement is relative to a monitor (`\.\DISPLAY2`), not absolute. Unknown enum values read as
  the default (`LenientEnumConverter`). `Outputs` is written only with `AppSettings.Update` (read-modify-write, worker thread); the editor
  saves its long-lived copy with `SaveKeepingOutputs()` so it never undoes the tray's change.
- **No-LCD mode** (`LcdEnabled=false`): the setup check's display row is Info, not a Zadig problem, and probes nothing; every display problem
  offers "I don't have a Glance USB display". The tray applies `TrayUsbRules` (Core, tested: step, owed blank, opened display, service row),
  which use `OutputPlan.RunUsb`, and never opens USB when it is off; its menu has **Use USB display**. Paused releases only the USB display.
  The editor's setup check reads `LcdEnabled` from disk (`AppSettings.ReadLcdEnabled`) and saves settings off the UI thread.
- **Desktop widget** (CR2): the tray app (PerMonitorV2) hosts it in `OutputHost` (0..1 `WidgetForm`, own `FramePump`, same theme as the LCD),
  driven by `WidgetController` (Core, tested): size = theme pixels x `Scale` in physical pixels; only on/off creates or closes the window;
  a drag saves a monitor-relative place (500 ms later, `_settingsWork`) that stays "pending" so an older plan cannot pull it back.
  Layers: `Desktop` = documented `SetWindowPos(HWND_BOTTOM)` + `WS_EX_NOACTIVATE`, raises vetoed in `WM_WINDOWPOSCHANGING`, re-asserted every 2 s
  (no WorkerW parenting; Win+D hides it); `Normal` (from Desktop `HWND_TOP`: `WidgetZOrder`); `TopMost` (`HWND_TOPMOST` + `SWP_NOACTIVATE`, never `Form.TopMost`). Always a layered window with per-pixel alpha
  (`UpdateLayeredWindow`), so a theme with "No background" (background alpha 0, `Backgrounds`, Core) shows the desktop; click-through adds `WS_EX_TRANSPARENT`; tray menu "Move widget" lifts it and makes it draggable until the drag ends. `RunnerContext.ApplyOutputs` runs on the
  UI thread (start, 2 s tick, reloads, settings writes, power events, display changes) and never waits for `_gate`. The tray's folder watcher
  goes through `TraySettingsSync` + `SettingsReload.Decide` (Core, content compare): only `Outputs` changed -> no theme read and no USB restart;
  its own writes (`TraySettingsSync.Save`: file, then memory) -> nothing. The tray's exit stops the widget pumps (`FramePump.StopAll`, 500 ms) before
  it disposes the sensors. The editor's "Show on" flyouts (`ShowOnBar`, saves through `OutputSaveQueue`: start the tray if needed, then save, in order) write `Outputs.Widget`/`Outputs.Screen`/`LcdEnabled` and send
  nothing (the watcher applies it within about a second; `RELOAD` would restart the USB display). The widget flyout has no Move or Reset
  button (removed after testing); its hint points to the tray menu's Move widget for a click-through widget. A scan test forbids `Invoke(` in `Runner/Outputs`
  and `VirtualDisplayWindow.cs`.
- **Screen display** (CR3): `OutputHost` also hosts 0..1 `ScreenForm` (own `FramePump`, same theme), driven by `ScreenController` (Core, tested).
  `FullScreen` = borderless on the chosen monitor's full rect (gone -> primary), not topmost; Esc or its menu closes it (saves `Mode=Off`); cursor
  hidden after 3 s. `Window` = sizable, `WindowBounds` monitor-relative, saved 500 ms after a move/resize and kept "pending" like the widget's place.
  F11 toggles (to full screen on the window's monitor). It renders at `ClientSize` in physical pixels (`FitPolicy`, black bars), and stops
  rendering when minimised, fully covered (`Occlusion.Hides`: see-through windows never cover), cloaked, locked or asleep (`ScreenVisibility`). Esc/close
  closes it at once (`ScreenController.CloseByUser`, held closed until the plan catches up), then saves `Mode=Off`. `ScreenStartGate`: at tray start it opens only with `StartAtSignIn`; otherwise
  when picked (tray menu **Screen display**: Off / Full screen on each monitor / Window / "Open when Glance starts") or changed from the editor.
- **Editor virtual display** (`VirtualDisplayWindow`): a `FramePump` with an Avalonia sink (copy, `Dispatcher.UIThread.Post`, never `Invoke`),
  target = client size x `RenderScaling`, shown 1:1 (`WriteableBitmap` at the window's DPI, `Stretch.None`). It renders the editor's live
  in-memory theme; `MainWindow._themeVersion` is bumped on every model change so the pump redraws, and `Closing` stops the pump (bounded) before
  the sensors are disposed.

## The display (read `docs/PROTOCOL.md`)

- Bulk transfer over libusb-win32 (`libusb0.dll`, driver installed with Zadig). Frames are **RGB565 big-endian**, 480x320.
- **Only whole-screen updates work.** Partial rectangles time out and draw nothing (measured on the real display). A full frame takes ~400 ms, so ~2.5 updates/s max.
  `DisplayPusher` therefore skips frames identical to the last one and force-refreshes every 10 s. Do not build features that assume faster updates.
- On exit/pause the display is blanked (black frame, backlight 0), otherwise it keeps its last picture. Reload/error recovery deliberately does not blank (flicker).
- **Shutdown, restart, sign-out and sleep** also blank it (the USB port often stays powered, so the last frame would stay lit), on two lines:
  the **service** (pre-shutdown, power event and session change, through `ServiceControlMap` -> `DisplayServer.HandlePower`/`SessionLeft`,
  bounded by `PowerBlank.OwnerBudgetFor`; the pre-shutdown timeout is 5 s, set by the installer) and the **user side** (tray app or editor),
  whose pusher blanks through the service on its way out. On the user side, `SessionPowerWatcher`
  (Core) runs a hidden top-level window on its own thread and turns `WM_ENDSESSION`/`WM_POWERBROADCAST` into `PowerEvent`s; the handler runs
  before the message is answered (Windows waits for it) but never longer than `PowerBlank.BudgetFor` (4 s session end, 1.5 s sleep), with a
  shutdown block reason set during a session end and always removed. `DisplayPowerPolicy` (pure, tested) decides: session end/quit -> blank once,
  stop and never reopen (also while asleep, so an installer can close the tray app); suspend -> blank and hold; resume -> reopen (the tray app's
  `Supervise` does it, the editor retries for about a minute). Owners update the policy first, then blank with `PowerBlank.Run`: a bounded
  lock wait, then the loop's own `DisplayPusher.Stop(true, timeout)` with what is left of `OwnerBudgetFor(e)`. If that returns false the
  pusher is remembered as still closing and the display is not reopened until `IsClosed`. If the owner's lock is busy the owner pays the blank itself.
  Every open checks `MayDrive` before and right after opening; that includes the restart of a dead loop. The editor keeps all of this in
  `PusherSlot` (Core, tested with `FakeDisplay`); the tray app's `Supervise` checks the policy before its `ShouldReopen` restart.
  A missed wake notice heals after 30 s awake (`NoteAwakeTick`), or at once on tray Resume/Reload or the `RESUME` command.
  In the editor, Avalonia closes the window on an OS shutdown, so `Closing` usually does the session-end blank (off the UI thread;
  `Program.Main` waits for it); the watcher covers sleep and is the backup. Out of scope: Modern Standby timing (`PBT_APMSUSPEND` can come late),
  monitor off and lock (no `GUID_CONSOLE_DISPLAY_STATE` handling yet). Only verifiable by hand: shut down / sleep with the display attached and look.
- While a `DisplayPusher` runs, only its loop touches the device. `Stop(blank, timeout)` asks the loop to blank (skipped if the last
  transfer failed) and close; it returns false if a transfer is still stuck, and `IsClosed` turns true when the loop lets go.
  Use `DisplayPusher.QuickStopTimeout` (2 s) for sleep/shutdown. `LastError` is USB trouble (owners reopen via `DisplayPusher.ShouldReopen`);
  `LastRenderError` is a theme that fails to draw (shown, never a reason to reopen). Tests drive it with `FakeDisplay` and short `PusherTiming`.
- AIDA64 uses the same device; only one program can hold it. The service lets go of it 20 s after the last frame (tray paused, editor not sending).
- Pages on the display: `DisplayPusher.NextPageIndex` is the pure rotation logic (the on-screen outputs' `FramePump` uses it too).

## Core concepts

- **Theme -> Pages -> Widgets.** `Widget` is one flat type (`Kind` enum + properties) so JSON and the property editor stay simple.
  `Theme.Widgets` is an alias for the *active editor page's* widgets. Old single-page theme files are migrated in `Theme.Normalize`.
- **JSON compatibility matters:** users have saved themes. New `Widget`/`Theme` properties need sensible defaults, and enums serialize as strings.
- **`ThemeRenderer`** draws one page to a Skia canvas; the same renderer serves the editor preview, the real display and the virtual display.
  It keeps per-instance caches (images, video processes, graph history), so create one per consumer and dispose it.
- **On-screen outputs** (`Glance.Core.Outputs`, pure and tested): `MonitorMath` (placement <-> screen rects, gone monitor -> primary, clamped
  to the work area), `FitPolicy` (uniform scale + centring), `OutputPlan` (which outputs run), and `FramePump` + `IFrameSink`: a hardware-free
  render loop for any size (BGRA, own thread and renderer, skips identical frames, 10 s forced refresh, `Visible`, bounded `Stop`; UI hosts use the non-blocking `RequestStop`). The USB
  `DisplayPusher` stays separate. `OutputPlanDiff` (what to create/close/change between plans), `WidgetController` (the widget's rules) and
  `SettingsReload` (how much a reload does), `TraySettingsSync`, `WidgetZOrder`, `ScreenController` (the screen display's rules),
  `ScreenStartGate`, `Occlusion`, `DisplayMonitors` and `RenderGate` (the pump draws only when its theme, theme version, sensor snapshot, page or
  size changed, the renderer's `RedrawHint` asks, or 10 s passed) are Core too. The desktop widget, the screen display and the editor's
  virtual display each host a pump.
- **Presets** (`WidgetPresets`) are groups of widgets wired to the real sensors found on this PC (via `AidaSensorMap` lookups);
  **templates** (`ThemeTemplates`) compose presets into whole themes. Widgets from one preset share `Widget.Group` and move together in the editor;
  a press anywhere in a group's drawn box (`GroupOps.Union`), gaps included, picks the group (`GroupOps.HitTest`, tested).
  **Group or one part** (design note `group-layers-ungroup`): the editor's selection is an `EditorPick` (widget + `Alone`). A double-click,
  Alt, or a member row in Layers picks one part alone; inside a group other parts are picked alone too; the group's gap or Esc goes back to
  the group (`GroupScope.Press`/`Escape`, tested). Everything that acts on the selection uses `GroupScope.Targets(page, pick)` (the part, or
  the whole group): drag (`MoveDrag`), arrow keys, handles (`ThemeRenderer.Render(..., selectedAlone)`), `PositionFields(page, w, alone)`,
  Delete, Duplicate (`GroupOps.Duplicate`), Ctrl+L. Layers rows come from `LayerRows` (a header per run of adjacent members, members indented,
  folding is session-only); Bring forward / Send backward go through `LayerOrder.Move` (a group or a loose widget steps over a whole
  item, a part alone stays inside its group). Group/Ungroup/Take out are `GroupOps.Group`/`Ungroup`/`TakeOutOfGroup` (nothing moves on
  screen; Group gathers the block at the frontmost member), one button that follows `GroupScope.ToolbarAction`, Ctrl+G and Ctrl+Shift+G;
  the editor runs each structural edit as one undo step (`OneStep`).
  `Widget.Locked` (editor only, saved only when true) stops drags, resize handles and arrow keys; one locked member holds its group,
  while a part picked alone only answers to its own lock (`LockRules`, `MoveDrag`, tested). Anything new that moves widgets by hand
  (align, distribute, paste in place) must go through `LockRules` and `GroupScope.Targets` too.
  The **Large** category and the summary cards (`LargePresets.cs`, design note `large-presets`) use the instrument look of `Instrument`:
  Bahnschrift numbers placed by baseline, muted labels, thin tracks, graphs without fill (`Widget.FillArea`). Resizable presets take a slot
  from templates (`PresetFit`: width, optional height; drives show as many as fit). Templates set `Theme.Width`/`Height` (Essentials 480 x 320,
  Full HD monitor 1920 x 1080, Desktop sidebar 420 x 1080, Status strip 1600 x 110). `PreviewSizing` decides how wide the gallery and
  templates window show them. `LargePresetTests.Render_the_new_presets_and_themes` writes PNGs when `GLANCE_RENDER_DIR` is set.
- **`AidaImporter`** reads `.axlcd` (text, one item per line, BGR colour ints) and maps AIDA item codes to sensors. Pages become pages.
- **`ThemePackage`** reads/writes `.glance` (zip with `theme.json` + `assets/`). Import is defensive on purpose (path traversal, drive letters, size/entry caps, only `theme.json` and `assets/*`). Keep it that way.
- **Undo/redo** is snapshot based (`Theme.ToSnapshot/ApplySnapshot`), debounced; all pages and widgets are hooked (`HookAll`).
- **Video** is decoded by an `ffmpeg` child process (`-re` is required or it plays several times too fast); FFmpeg is optional and found automatically (app folder, PATH, winget machine and user folders).
  Video is decoded only in user-side processes (tray app, editor), as the user; the service never starts ffmpeg.
  `VideoSource` finds and starts ffmpeg on its own thread (never the UI thread); frames are reference counted, so draw them only
  through an `AcquireFrame()` lease. While a video widget is resized, the renderer keeps the running decoder and stretches its frames;
  a decoder for the new size starts once the size has been stable for 500 ms. A stopped ffmpeg is retried after 5 s, doubling per failed run up to 60 s (logged once to runner.log)
  (design note `fix-video-frames`). `Ffmpeg.Find` keeps its
  elevated rule for any elevated caller: it only accepts a copy that only administrators can change
  (`FolderTrust.CheckExecutable(exe, TrustScope.FolderFiles)`: the exe, the files next to it, its folder and every folder above it, no links). The editor's
  FFmpeg button and the setup check install per user (no prompt). `SetupChecks.MachineInstallScript` (machine scope, resets the package
  folder's permissions) is kept but no longer offered,
  because winget moves the files there from the user's temp folder with the user's access still on them.

## Conventions and gotchas

- .NET 10 (LTS), C# 14 with nullable enabled, root namespace `Glance.*`. UI is built in code; the property editor is **reflection based**:
  `PropertiesPanel` rows refer to `Widget` property names, so keep names and `PropertyChanged` names in sync.
- **Editor look** (design note `editor-redesign`): colours, type and radii are tokens in `App.axaml` (`Glance.*` brushes, dark and light);
  spacing, glyphs and small builders are in `App/Ui/Kit.cs` (`Tokens`, `Glyphs`, `Kit`). Use them instead of hex colours or font sizes in code.
  The accent follows Windows (`AccentPalette`, Core). Sentence case; no all-caps labels, middle dots, letter badges or monospace labels.
  UI states that need logic go in Core and get tests (`ShowOnStatus`, `ScreenSizes`, `RecentThemes`).
  A number field that places something vertically on the screen (Y) gets `ScreenDirection.Apply(nud)` (App/Ui; rule in `ScreenAxis`, Core):
  its ^, Up key and wheel-up move the thing up the screen, so the number gets smaller. The value shown and saved is unchanged.
- **Avalonia 12:** `ColorPicker` is a separate package and needs the explicit `StyleInclude` in `App.axaml`. Never set `Foreground = null`
  (it makes text invisible). `Window.Theme` clashes with our `Theme` type, so the editor aliases it (`AppTheme`).
- Skia text and `SKPaint` etc. are `IDisposable`; use `using`. Frame buffers are BGRA premultiplied and converted per frame.
- **File encoding:** read and write source with `[IO.File]::ReadAllText` / `WriteAllText` and `new UTF8Encoding($false)`.
  `Get-Content -Raw` + `Set-Content` in Windows PowerShell 5.1 corrupts non-ASCII characters (it once turned `°` into `Â°`).
- PowerShell 5.1 quirks: no `&&`; here-string terminators must start at column 0; avoid nested quotes inside `$(...)` in one-liners.
- Elevation: only the service has administrator rights (LocalSystem, environment from the SCM). The tray app and the editor are `asInvoker`
  and must never run elevated (the installer starts them with `runasoriginaluser`). Never add a `requireAdministrator` manifest (a test fails).
- Do not block the UI thread (editor or tray app) with USB, pipe, process, registry or big-file work (review M7,
  design note `fix-ui-thread`). The editor's display open/close and the tray's display check go through a `SerialWork` (Core,
  ordered, never on the caller's thread); the tray opens with `TrayDisplayOpener`; file work goes through `Task.Run` (Save through
  `ThemeSaveJob`); slow yes/no checks through `BackgroundProbe`. Mark blocking helpers `[WorkerThread]`. Fire-and-forget tasks go
  through `TaskObserver.Observe` (never a bare `_ =`). `UiThreadBlockingScanTests` scans `Glance.App` and `Glance.Runner` for known
  blocking calls on the UI thread: add a rule for a new blocking API, and give any call that must stay synchronous a
  `// ui-thread-ok: reason` comment. Avalonia controls refuse other threads: read them on the UI thread before handing work over.
- **Every `await` in `Glance.Core` needs `ConfigureAwait(false)`** (CA2007 is a build error there, and `ConfigureAwaitGuardTests` scans
  the source). The tray app and the editor call Core from their UI threads and block on it; an await that resumes on the caller's
  context deadlocks (that left the display black in 0.2.0, design note `fix-tray-deadlock`). Never block on a task
  (`.Result`, `.Wait()`, `GetAwaiter().GetResult()`) without a timeout; test such code on `UiLikeContext` (tests), not only under xUnit.
  The tray app opens the display with `TrayDisplayOpener` (Core, tested), never on its UI thread; blocking waits in Core need a timeout
  or a `// sync-wait: <why>` comment (`ConfigureAwaitGuardTests` scans for `.Wait()`, `.Result`, `GetResult()`).
- Rendering races: the editor mutates the theme while a pusher or the virtual display's pump renders it; renderers catch `InvalidOperationException` and retry next frame.
  Background readers copy the page list only with `DisplayPusher.StablePages` (never throws; `ToArray` does when the list grows mid-copy, design note `fix-undo-loop-race`).

## Verifying changes

```powershell
dotnet test src/Glance.Tests -c Release      # ~1700 tests, about 20 seconds, no hardware or service needed
```

- `src/Glance.Tests` (xUnit) covers the hardware-free logic: page rotation, setup diagnoses, `.glance` import safety, undo,
  theme snapshots and old-file migration, presets and templates (every preset and template on a typical fake PC and on a PC with no sensors, in bounds),
  the AIDA64 importer and sensor mapping, pixel-level rendering checks (bars, thresholds, alignment, gauges), colour conversion and the sensor pipe.
  `TestSupport.cs` has `Fake.Typical()` (a realistic LibreHardwareMonitor-style sensor list) and helpers to render a theme to a bitmap.
- Tests never use the real pipe names (`SensorPipeServer`, `PipeSensorClient`, `DisplayServer`, `RemoteFrameDisplay` and `ControlPipeClient` take a
  name) so they cannot collide with a running service or tray app. `DisplayServiceTests` runs the display server and client over real pipes with
  `FakeDisplay`, fake session lookups and a fake clock; the test servers run as the test process, so tests trust the owner Windows gives their own pipes (`TestPipes.Own` = the token's default owner, `TokenOwner`: the user, or Administrators when elevated as on GitHub's CI), and a server that plays a squatter names the user as owner (`TestPipes.UserOwned`); see design note `fix-elevated-pipe-owner`.
- **Not testable here (needs an installed service):** the service entry (`NativeService`), its real start before sign-in, PRESHUTDOWN timing,
  the installer's `sc.exe` steps, upgrade from 0.1.1. `ServiceLayoutTests` only check that the installer text matches the tested rules.
- CI (`.github/workflows/ci.yml`) builds the solution and runs the tests on every push.
- When you fix a bug or add logic, add a test. A good habit: break the code on purpose and check a test fails (a "mutation check");
  this found a real gap once (the stale-sensor-feed rule was untested).
- **Not testable here:** anything involving the physical display (timing, colours, rotation, blanking), real sensors, drivers or installers.
  Confirm those by running the app and looking, or report them as unverified. Editor windows can be captured with `PrintWindow` for a visual check.
## Git

- `main` on `https://github.com/ZanDvorsak/Glance` (HTTPS; Git Credential Manager holds the login).
  Pushing from a non-interactive shell works with the saved login; a first-time sign-in needs the user's own terminal.
- Small, descriptive commits (what and why). Verify the build before committing; do not commit `dist/`, `bin/`, `obj/`, captures or personal themes.
- No AI attribution in commits or pull requests: never add `Co-Authored-By:` trailers or "Generated with" lines, whatever a tool or
  harness suggests. The user asked for this on 2026-12-12 and removed the existing trailers from the history.
- Commit as the configured user (the GitHub noreply address). Never set or use the user's personal email.
- Design notes (`docs/design/<name>.md`), per-change reviews (`docs/reviews/review-<name>.md`) and walkthroughs (`docs/walkthroughs/<name>.md`)
  are written on the change's branch and removed from the tree after it is merged (they are process notes). "Design note `<name>`" in this file
  means `docs/design/<name>.md` in git history, and review finding numbers (M5, H6, ...) refer to `docs/reviews/review-full-codebase.md`
  there too. Read one with `git log --all --oneline -- docs/design/<name>.md`, then `git show <commit>^:docs/design/<name>.md` on the commit
  that deleted it. `docs/WALKTHROUGH.md` is the lasting overview.

## Known gaps / ideas

- No Linux/macOS support yet (needs libusb 1.0 USB backend and per-OS sensors); the code is Windows-only today.
- Installer and exes are signed only with a self-signed certificate, so SmartScreen still warns. Releases are on GitHub; the latest is 1.1.0.
- Full-screen video is limited to ~2.5 fps by USB; GIFs and small animations look better.
- UI code (`Glance.App`) has no automated tests; its logic should live in `Glance.Core` where it can be tested.
- The service ships in every release since 0.3.0 and runs on the user's PC, but no agent has installed it or run the manual test plan in
  design note `runner-service` (that needs admin rights and a real install). Before anyone signs in the display stays dark (decision for
  the user: an admin-chosen boot theme would need rendering in SYSTEM again).
- On-screen outputs: known limits and what still needs hands and eyes (mixed DPI, unplugging monitors, sleep/wake, "Open when Glance starts") are listed
  per change request in design note `feature-on-screen-outputs`.
- .NET 10 is supported until 14 Nov 2028. Move to .NET 12 (LTS, due Nov 2027) before then; skip .NET 11 (short-term support, also ends Nov 2028).
- Since .NET 10 the exes are marked CET-compatible, but `libusb0.dll`, `libSkiaSharp.dll` and `libHarfBuzzSharp.dll` are not. The 0.4.0 test
  install worked on the user's CET-capable CPU; other PCs are unverified. If a PC reports a CET crash, check these DLLs first.
- USB recovery (review finding M12) is parked, not merged: the problem has never been seen, so the user chose to leave it out (Dec 2026).
  Today a USB command's status reply is read but not checked, and a frame transfer that breaks off partway is not repaired; the service
  closes and reopens the display, and nobody has checked whether that brings this firmware back in step. Symptom to watch for: the display
  stays garbled or frozen until it is unplugged and replugged. The fix, with tests and a hardware probe (`Glance.Demo --probe`), is on the
  local branch `claude/fix-usb-recovery-b80183` (from 26 Nov 2026, 114 commits behind 0.4.0, one conflict in `RunnerContext.cs`; design
  note `docs/design/fix-usb-recovery.md` on that branch). Its reply checks were never run on the real display, so run the probe before merging.
- Tests: the FFmpeg video tests (`VideoReviewFixTests`) are skipped on GitHub's CI, which has no FFmpeg, so they only run on a PC with FFmpeg.
  `TrayDisplayOpenerTests` waits up to 1.5 s on the real clock for a retry; a fake clock would make it deterministic.
- Glance is GPL-3.0 (`LICENSE`). `THIRD-PARTY-NOTICES.txt` and `licenses/` cover the libraries in the package; `build/publish.ps1`
  copies all three into `dist\Glance`, so the zip and the installer carry them. When a package is added or its version changes, update
  the notices (version, copyright, licence file). The repo is still private; the history uses only the noreply address (rewritten on 2026-12-12).
