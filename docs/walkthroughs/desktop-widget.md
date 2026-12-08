# Desktop widget: a walkthrough of on-screen outputs CR2

This walkthrough is for a mid-level developer. CR1 laid the ground for showing a Glance theme without the USB display: settings,
placement maths, `OutputPlan` and the hardware-free `FramePump`. CR2 builds the first real on-screen output on top of that: **one
desktop widget**, a small borderless window hosted by the tray app. It shows the same theme as the LCD, can sit on the desktop,
as a normal window or always on top, can let clicks pass through, and remembers its place per monitor.

**The change:** branch `claude/feature-desktop-widget-cr2`, commits `7e5c792` (Core rules and tests), `203d93e` (tray, editor),
`07615f5` (docs), on top of `main` `dad1e2f`.
**Files:** `src/Glance.Core/Outputs/{OutputPlanDiff,WidgetController}.cs`, `Core/Settings/SettingsReload.cs`,
`Runner/Outputs/{NativeWin,WidgetForm,OutputHost}.cs`, `Runner/RunnerContext.cs`, `Runner/Glance.Runner.csproj`,
`App/Views/OutputsWindow.cs`; tests in `Glance.Tests/DesktopWidgetTests.cs`.
**Author's note:** `docs/design/feature-on-screen-outputs.md` ("What CR2 did"). **Independent review:** `docs/reviews/review-desktop-widget.md`.

---

## 1. The problem

After CR1, someone without the AX206 display could tell Glance "no LCD", but there was still nothing to look at except the
editor. CR2 answers "show my theme on the desktop". That sounds like "open a window and draw into it", but a desktop widget has to
get several fiddly things right:

- It must not behave like an app window: not in the taskbar or Alt+Tab, no title bar, it never steals the focus, and it stays
  "on the desktop" if asked.
- Its size is in **pixels of the theme** (480x320 for an LCD theme) and must stay so on a 150 % monitor. The tray app was not DPI
  aware per monitor, so Windows would have scaled it up and blurred it.
- Its place must survive a restart, a monitor that is unplugged, and a monitor layout that changes.
- Saving that place writes `settings.json`, and the tray app **watches** that file. Before CR2 every change made it reload in
  full and restart the USB display. A widget saving its place after every drag would have restarted the LCD each time.

## 2. Technologies involved

### 2.1 Win32 window styles

A window has two style words: `GWL_STYLE` (border, caption, system menu) and `GWL_EXSTYLE` (extended). WinForms builds them in
`CreateParams` when it creates the handle. After that you change them with `SetWindowLongPtr`, and then call `SetWindowPos(...,
SWP_FRAMECHANGED)` so Windows takes the cached frame data into account. The extended styles CR2 uses:

| Style | Effect |
|---|---|
| `WS_EX_TOOLWINDOW` | Not in the taskbar or Alt+Tab |
| `WS_EX_NOACTIVATE` | Clicking it does not make it the foreground window |
| `WS_EX_TOPMOST` | Above every window that is not topmost (set through `SetWindowPos(HWND_TOPMOST)`) |
| `WS_EX_LAYERED` | Composed by DWM from a separate surface; draws **nothing** until `SetLayeredWindowAttributes` or `UpdateLayeredWindow` |
| `WS_EX_TRANSPARENT` | With `WS_EX_LAYERED`: mouse hit tests go through it ("click-through") |

### 2.2 Z-order

Top-level windows sit in one stacked list. Topmost windows come first, then normal ones, with the desktop at the very back.
`SetWindowPos(hwnd, insertAfter, ...)` moves a window in that list. `HWND_TOP` puts it first among its band, `HWND_BOTTOM` last
(and removes "topmost"), `HWND_TOPMOST` first among the topmost windows, and `HWND_NOTOPMOST` takes it out of the topmost band
(and does nothing to a window that is not topmost). `SWP_NOACTIVATE` matters: without it, `SetWindowPos` may activate the window,
which is how WinForms' `Form.TopMost` steals the focus.

Before any move, Windows sends `WM_WINDOWPOSCHANGING` with a pointer to a `WINDOWPOS`. The window can rewrite it, for example
change `hwndInsertAfter`, and Windows uses the rewritten values. That is how CR2 keeps a "desktop" widget at the bottom whoever
tries to raise it.

There are two well-known ways to make a widget sit "on the desktop". One is to parent the window into Explorer's `WorkerW`, the
window behind the desktop icons. It is undocumented and breaks across Windows builds. The other is to stay a normal top-level
window and keep it at `HWND_BOTTOM`. CR2 takes the documented one and accepts its cost: Win+D ("show desktop") hides it like any
other window.

### 2.3 Dragging a borderless window: `WM_NCHITTEST`

For every mouse move or click Windows asks the window "what is at this point?" (`WM_NCHITTEST`). If the answer is `HTCAPTION`,
Windows treats the point as a title bar and runs its own move loop when the user drags. That is a drag with no code. The loop
ends with `WM_EXITSIZEMOVE`. A "caption" also maximises on double-click (`WM_NCLBUTTONDBLCLK`), so that has to be swallowed.

### 2.4 DPI awareness, PerMonitorV2

A process that is not DPI aware gets bitmap-stretched by Windows on any monitor above 100 %. A *system aware* process is crisp
only at the primary monitor's scale. A **PerMonitorV2** process sees real physical pixels everywhere: `Screen.Bounds`,
`GetMonitorInfo` and window rectangles are all in device pixels. When its window moves to a monitor with another DPI, Windows sends:

1. `WM_GETDPISCALEDSIZE`: "what size do you want at the new DPI?". Answer `TRUE` with the size left as it is, and the size stays.
2. `WM_DPICHANGED` with a suggested rectangle, which a normal app applies to scale itself. A widget with a fixed pixel size ignores it.

In .NET 8 WinForms the mode is set by `<ApplicationHighDpiMode>` in the project. `ApplicationConfiguration.Initialize()` applies it,
for the whole process. Without it, .NET 8 defaults to system aware.

### 2.5 Content comparison as a "did I write this?" guard

`FileSystemWatcher` cannot tell who changed a file. A common trick is "ignore events for N ms after my own write", but it is racy
and swallows an outside edit made in that window. CR2 compares **content** instead. It reads the file and compares it with what
the tray has in memory. If they are equal, there is nothing to do, whoever wrote it.

## 3. High-level walkthrough

```
settings.json ─┐                      tray menu / drag / Reset ──▶ ChangeWidget ──▶ _settingsWork: AppSettings.Update, then same change in memory
               │ FileSystemWatcher                                                         │
               ▼                                                                           ▼
   ReloadNow (worker) ── SettingsReload.Decide ──▶ Nothing | OutputsOnly | Full     PostApplyOutputs
                                                        │            │                    │
                                                        │            └─ swap _settings, SuperviseNow (USB keeps running)
                                                        ▼
 UI thread: ApplyOutputs (start, 2 s tick, reloads, writes, power, display changes)
    OutputPlan.Decide(settings, RuntimeFacts) ──▶ OutputHost.Apply ──▶ WidgetController.Apply(plan, monitors, theme size)
                                                                         │  diff only: layer / click-through / bounds / rendering
                                                                         ▼
                                                               WidgetForm (IWidgetView, IFrameSink)
                                                                 └─ FramePump (own thread, own ThemeRenderer) ── Present ──▶ copy + BeginInvoke(Invalidate)
```

Four rules hold it together:

1. **Rules in Core, Win32 in the Runner.** `WidgetController` decides everything (create/close, bounds, layer, what a drag means)
   against an `IWidgetView` interface, so 20 tests drive it with a fake view. `WidgetForm` only does what it is told.
2. **Only on/off creates or closes the window.** A move, a new layer, click-through, sleep and a new theme size all change the
   existing window. `OutputPlanDiff` says what changed.
3. **The UI thread never waits.** File writes go to `_settingsWork`, a `SerialWork` of their own, so they never queue behind a stuck
   USB transfer on `_work`. The pump is stopped with `RequestStop()`, and frames arrive by `BeginInvoke`.
4. **The tray's own writes do not reload the tray.** `SettingsReload.Decide` compares the file with memory.

## 4. Code review

### 4.1 The plan diff

```csharp
public static WidgetChange Widget(WidgetPlan? before, WidgetPlan? after) => (before, after) switch
{
    (null, null) => default,
    (null, not null) => new WidgetChange(WindowStep.Create, false, false, false, false),
    (not null, null) => new WidgetChange(WindowStep.Destroy, false, false, false, false),
    _ => new WidgetChange(WindowStep.Keep, before!.Layer != after!.Layer, before.ClickThrough != after.ClickThrough,
        before.Placement != after.Placement, before.Suspended != after.Suspended),
};
```

A tuple switch over two nullable records reads like a truth table. `WidgetPlacement` is a record, so `!=` compares monitor, X, Y
and scale by value. The theme is not in the plan at all. A new theme is just what the pump draws next, never a reason to recreate
anything.

### 4.2 `WidgetController`: send only differences, and hold the user's drag

The controller remembers what the view shows now and calls the view only when a value differs:

```csharp
var layer = _moving ? WidgetLayer.TopMost : plan.Layer;
bool through = !_moving && plan.ClickThrough;
if (_layer != layer) { view.SetLayer(layer); _layer = layer; }
if (_clickThrough != through) { view.SetClickThrough(through); _clickThrough = through; }
...
var bounds = MonitorMath.Resolve(plan.Placement, WindowSize(_themeSize, plan.Placement.Scale), _monitors);
if (_bounds != bounds) { view.SetBounds(bounds); _bounds = bounds; }
```

"Move widget" is a temporary override (`_moving`) on top of the plan, not a settings change. That is why a 2 s tick in between
does not undo it.

The subtle part is the **pending placement**. A drag is saved 500 ms later on a worker. In between, the 2 s tick builds a plan from
the settings in memory, which still hold the old place. Applied as it is, that plan would yank the widget back. So:

```csharp
if (plan is not null && _pending is not null)
{
    if (plan.Placement == _pending) _pending = null;          // the settings file has it now
    else plan = plan with { Placement = _pending };           // not yet: stay where the user put it
}
```

A failed save calls `PlacementNotSaved`, which drops the pending place so the saved settings decide again. Without that, a broken
file would leave the widget "pinned" until restart.

A drag is captured, clamped and captured again, so the saved value is where the widget really ends up:

```csharp
var first = MonitorMath.Capture(actual, _monitors, scale);
var clamped = MonitorMath.Resolve(first, (actual.Width, actual.Height), _monitors);
var placement = MonitorMath.Capture(clamped, _monitors, scale);
```

`Capture` picks the monitor that holds the window's centre and stores the offset from that monitor's top-left. That is why
`Dragging_to_a_monitor_with_another_DPI_keeps_the_physical_size_and_round_trips` holds across a 100 %/150 % layout with negative
coordinates.

### 4.3 `WidgetForm`: styles at creation and later

At creation, everything goes in through `CreateParams`:

```csharp
cp.ExStyle |= NativeWin.WS_EX_TOOLWINDOW;   // not in Alt+Tab
if (_layer == WidgetLayer.Desktop) cp.ExStyle |= NativeWin.WS_EX_NOACTIVATE;
if (_layer == WidgetLayer.TopMost) cp.ExStyle |= NativeWin.WS_EX_TOPMOST;
if (_clickThrough) cp.ExStyle |= NativeWin.WS_EX_LAYERED | NativeWin.WS_EX_TRANSPARENT;
```

Later changes go through `NativeWin.ChangeExStyle` (`SetWindowLongPtr` + `SWP_FRAMECHANGED`) and one `SetWindowPos` for the layer:

```csharp
// not Form.TopMost: its SetWindowPos has no SWP_NOACTIVATE and would take the focus. HWND_BOTTOM also ends "topmost".
var after = layer switch { WidgetLayer.TopMost => NativeWin.HWND_TOPMOST, WidgetLayer.Desktop => NativeWin.HWND_BOTTOM, _ => NativeWin.HWND_NOTOPMOST };
NativeWin.SetWindowPos(Handle, after, 0, 0, 0, 0, NativeWin.SWP_NOMOVE | NativeWin.SWP_NOSIZE | NativeWin.SWP_NOACTIVATE | NativeWin.SWP_NOOWNERZORDER);
```

Note the order in `SetLayer`: `_layer` is set **before** the `SetWindowPos`. The `WM_WINDOWPOSCHANGING` veto below checks
`_layer`, so leaving `Desktop` for `TopMost` is not itself vetoed. One gap (review L1): `HWND_NOTOPMOST` does nothing to a window
that is not topmost, so going from `Desktop` to `Normal` leaves the widget at the bottom.

### 4.4 `WidgetForm`: the messages

```csharp
case NativeWin.WM_NCHITTEST:
    Reply(ref m, NativeWin.HTCAPTION);   // drag by the whole surface (a click-through window gets no hit tests)
    return;
case NativeWin.WM_WINDOWPOSCHANGING when _layer == WidgetLayer.Desktop:
    var pos = Marshal.PtrToStructure<NativeWin.WINDOWPOS>(m.LParam);
    if ((pos.flags & NativeWin.SWP_NOZORDER) == 0 && pos.hwndInsertAfter != NativeWin.HWND_BOTTOM)
    {
        pos.hwndInsertAfter = NativeWin.HWND_BOTTOM;   // veto every raise
        Marshal.StructureToPtr(pos, m.LParam, false);
    }
    break;
case NativeWin.WM_GETDPISCALEDSIZE:
    Reply(ref m, 1);   // "computed": the size Windows passed in (the current one) stays
    return;
case NativeWin.WM_DPICHANGED:
    Reply(ref m, 0);     // do not take the suggested (rescaled) rectangle: the physical size stays
    BeginInvoke(() => DpiChangedKeepingSize?.Invoke());
    return;
```

The veto only touches z-order requests (`SWP_NOZORDER` clear). Moves and resizes carry `SWP_NOZORDER` or no new z-order, so a
drag still moves the window. `break` (not `return`) passes the rewritten struct on to `DefWindowProc`. The DPI handlers skip
`base.WndProc` on purpose: WinForms would rescale the form. `WM_EXITSIZEMOVE` calls `base` first and then reports the final
`Bounds`, which become `WidgetController.Moved`.

The Desktop layer is defended three times: `WS_EX_NOACTIVATE` + `MA_NOACTIVATE` so a click does not activate it, the
`WM_WINDOWPOSCHANGING` veto, and `KeepLayer()` (another `HWND_BOTTOM`) on activation and every 2 s tick.

### 4.5 `WidgetForm` as an `IFrameSink`

The pump calls `Present` on its own thread. The frame is only valid during the call (CR1's `ref struct` contract), so it is copied
under a lock. At most one paint request is in flight at a time:

```csharp
lock (_frameLock)
{
    if (_closed) return;
    if (_pixels is null || _pixels.Length != row * h) _pixels = new byte[row * h];
    if (frame.RowBytes == row) frame.Pixels[..(row * h)].CopyTo(_pixels);
    ...
}
if (Interlocked.Exchange(ref _invalidatePosted, 1) != 0) return;   // a paint is already on its way
try { BeginInvoke(_invalidate); }
catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { Volatile.Write(ref _invalidatePosted, 0); }   // closing
```

This is "latest frame wins": if the UI thread is slow, newer frames overwrite `_pixels`, and the one pending `Invalidate` paints
whatever is newest. `_invalidate` clears the flag **before** it invalidates, so a frame that arrives during the paint posts a fresh
request. `OnPaint` copies `_pixels` into a reused `Format32bppPArgb` bitmap under the same lock. It is the same premultiplied BGRA
layout, so the copy is a plain `Marshal.Copy`. `Dispose` sets `_closed` under the lock, so a late `Present` drops its frame. The pump
is stopped with `RequestStop()`, never `Dispose()`. A `pump-stop` scan rule in `UiThreadBlockingScanTests` enforces that.

### 4.6 `SettingsReload`: the self-write guard

```csharp
if (explicitRequest) return ReloadKind.Full;
if (changedFiles.Count == 0) return ReloadKind.Nothing;   // an earlier reload already took these changes
if (!changedFiles.All(f => SamePath(f, settingsFile))) return ReloadKind.Full;   // a theme file changed
if (read.State != SettingsFileState.Loaded) return ReloadKind.Full;
var (sameRest, sameOutputs) = Compare(current, read.Settings);
return !sameRest ? ReloadKind.Full : sameOutputs ? ReloadKind.Nothing : ReloadKind.OutputsOnly;
```

`Compare` serialises both settings to JSON nodes, takes `Outputs` out, and compares the two parts as strings. The tray applies its
own change in memory right after `AppSettings.Update` succeeds:

```csharp
if (AppSettings.Update(s => change(s.Outputs.Widget), Log)) change(Volatile.Read(ref _settings).Outputs.Widget);
```

So when the watcher's debounced reload (700 ms) reads the file, it equals memory and nothing happens. An outside edit is never
lost, because any byte of difference is seen. A race just turns into one `OutputsOnly` reload that swaps in the file's settings.
The watcher handler records `e.FullPath`, and with `AtomicFile` that is the `Renamed` event for the final name. The temporary files
end in `.tmp`, so they do not match `*.json`.

### 4.7 `RunnerContext` and `OutputHost`

`ApplyOutputs` runs on the UI thread and reads only the settings reference and the power policy, which has its own lock. It never
takes `_gate`, which a stuck transfer can hold for 18 s:

```csharp
var settings = Volatile.Read(ref _settings);
_outputs.Apply(OutputPlan.Decide(settings, RuntimeFacts.From(_power, _paused)));
SyncWidgetMenu(settings.Outputs.Widget);
```

Power events post it: sleep sets the pump's `Visible = false` and keeps the window, and wake draws again at once. `Quit` disposes
`OutputHost` first. That flushes a place still waiting for its 500 ms, and quitting then waits at most 1 s for that save.
`OutputHost` listens to `SystemEvents.DisplaySettingsChanged` (re-resolve on plug, unplug or layout change) and builds
`MonitorInfo` from `Screen.AllScreens`, which is in physical pixels now that the process is PerMonitorV2.

### 4.8 The editor

`OutputsWindow` reads the settings and probes the tray on a worker (`Task.Run`). It saves each option with `AppSettings.Update` on
its own `SerialWork`, in order, and then posts `RELOAD`. That last step is a full reload, which restarts the USB display (review L2).
The watcher alone would apply the change as `OutputsOnly`.

## 5. Tests and proof

- `OutputPlanDiffTests` (5), `WidgetControllerTests` (20, fake `IWidgetView` that records calls in order), `SettingsReloadTests`
  (12, including real files written with `AppSettings.Update` and `SaveKeepingOutputs`).
- Mutation checks, repeated in the review: a placement change that recreates the window (3 fail), no pending place (1), reload
  always full (4), outputs edits treated as "nothing" (2), theme files ignored (1), no clamp after a drag (1), no diffing (6),
  `_pump.Dispose()` in the form (scan rule).
- Not covered: everything in `Runner` (styles, messages, z-order, the sink, the reload wiring). The review found three mutations
  there that the full suite does not notice (L3). See its manual checks.

## 6. Self-review: five ways to improve the change

1. **Fix the Desktop to Normal switch.** Use `HWND_TOP | SWP_NOACTIVATE` when leaving `Desktop`, and keep `HWND_NOTOPMOST` only for
   leaving `TopMost`. Write the layer-to-`insertAfter` choice as a pure function in Core so the "from, to" table is tested (L1).
2. **Stop restarting the LCD for widget options.** Drop the editor's `RELOAD` after an outputs-only save, or add an `OUTPUTS` command
   that runs the `OutputsOnly` path. The watcher already does the right thing (L2).
3. **Pull the reload wiring into Core.** A `TrayReloadState` that collects watcher paths and the explicit flag, and returns a
   `ReloadKind` and the settings to use, could be tested with a temp folder and a real `FileSystemWatcher`. Add a scan rule that
   forbids `Invoke(` in `Runner/Outputs`, so the sink contract is guarded too (L3).
4. **Let the pump finish before quitting.** Have `OutputHost.Dispose` return its pumps and `Stop(500 ms)` them in the `_work` exit
   job, before `_sensors.Dispose()`. That is the same rule the USB opener already follows (L4).
5. **Tidy the window plumbing.** Set the layered alpha before `SWP_FRAMECHANGED`, drop `ShowInTaskbar = false` (it gives the form a
   hidden owner, and `WS_EX_TOOLWINDOW` already keeps it off the taskbar), and use or remove `MonitorInfo.Dpi`. Also match a gone
   `\\.\DISPLAYn` by its old bounds before falling back to the primary (N1-N3).
