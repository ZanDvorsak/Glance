# Screen display: a walkthrough of on-screen outputs CR3

This walkthrough is for a mid-level developer. CR1 built the hardware-free `FramePump`, CR2 put one desktop widget on it in the
tray app. CR3 finishes the on-screen outputs with three pieces:

1. The pump **draws only when something it draws from changed** (review L4 of CR1: a static theme at 4K was drawn and hashed 10 times a second).
2. A **screen display** in the tray app: the theme full screen on a monitor you pick, or in a resizable window that remembers its place.
3. The editor's **virtual display** moves onto `FramePump`, drawn at the window's real pixels instead of stretched from 480x320.

**The change:** branch `claude/feature-screen-display-cr3`, commits `b2836e8` (render gate), `f244942` (Core rules), `4d45a17`
(tray and editor Outputs window), `1d18936` + `475a1c6` (virtual display and editor exit), `ad14229` (docs), on top of `main` `ff04a7c`.
**Files:** `src/Glance.Core/Outputs/{RenderGate,FramePump,ScreenController,ScreenStart,DisplayMonitors}.cs`,
`Core/Themes/{RedrawHint,ThemeRenderer}.cs`, `Runner/Outputs/{ScreenForm,OutputHost,NativeWin}.cs`, `Runner/RunnerContext.cs`,
`App/Views/{VirtualDisplayWindow,OutputsWindow}.cs`, `App/MainWindow.cs`; tests in `Glance.Tests/{RenderGateTests,ScreenDisplayTests}.cs`.
**Author's note:** `docs/design/feature-on-screen-outputs.md` ("What CR3 did"). **Independent review:** `docs/reviews/review-screen-display.md`.

---

## 1. The problem

A screen display is the desktop widget's big brother: the same theme, but on a whole 1080p or 4K monitor. Three things make it
harder than "a bigger widget":

- **Cost.** The CR1 pump rendered and hashed every 100 ms. At 3840x2160 that is a 33 MB bitmap, ten times a second, to find out
  that nothing changed. On a monitor that shows the theme all day, that was about 14 % of a core.
- **Windows behaviour.** Full screen must cover exactly one monitor (also on a 150 % monitor, also at negative coordinates left of
  the primary), survive unplugging, and still be a normal window you can leave with Esc. Window mode must remember its place like
  any app. Neither should draw when nobody can see it.
- **Two hosts.** The editor already had a "virtual display" with its own timer and renderer. It now uses the same pump, which
  means the editor's theme, edited in place on the UI thread, is drawn on another thread.

## 2. Technologies involved

### 2.1 Dirty checking ("draw only when an input changed")

A frame is a pure function of its inputs: the theme, the sensor values, the page, the target size, and time. If you can name every
input and compare it cheaply, you can skip the work when none changed. The trap is an input you forgot: the picture then
**freezes**. Time is the classic one (a clock, a GIF, a video), and so is anything mutated in place, because comparing a reference
to itself says "unchanged". CR3 solves the first with a **hint** the renderer returns ("I animate", "I change every N ms") and the
second with a **version number** the editor bumps on every edit. The frame hash from CR1 stays as a second filter, and a forced
redraw every 10 s is the safety net.

### 2.2 Full screen on Windows without "exclusive full screen"

A game takes a monitor in exclusive mode. A desktop app just makes a **borderless window exactly the size of the monitor**
(`FormBorderStyle.None`, `rcMonitor` from `GetMonitorInfo`, not the work area). It is not maximised (maximising a borderless window
fights the taskbar and multi-monitor rules) and not topmost (so Alt+Tab and other windows still work). Windows notices a foreground
window that covers a whole monitor and drops the taskbar behind it, but only while that window has the focus.

### 2.3 Per-monitor DPI (recap from CR2)

The tray app is PerMonitorV2, so every rectangle is in physical pixels. Moving a window to a monitor with another scale sends
`WM_GETDPISCALEDSIZE` (answer `TRUE` to keep the size) and `WM_DPICHANGED` with a suggested rectangle. A normal window takes the
suggestion; a full-screen one ignores it and re-covers its monitor.

### 2.4 Is my window visible? Z-order walk and DWM

Windows does not tell an app "you are fully covered". A cheap approximation: walk the z-order upwards from your window
(`GetWindow(GW_HWNDPREV)`), collect the rectangles of windows that really paint (visible, not minimised, not **cloaked** by DWM,
which is how Windows hides windows on other virtual desktops and suspended store apps), and subtract them from your client
rectangle. `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` gives the visible frame without the invisible resize borders that
`GetWindowRect` includes. Layered windows may be see-through, so they are left out.

### 2.5 Avalonia: `WriteableBitmap`, `RenderScaling`, `Dispatcher.UIThread.Post`

Avalonia lays out in device-independent units. `TopLevel.RenderScaling` (1.5 on a 150 % monitor) converts them to pixels. A
`WriteableBitmap` created at `96 * RenderScaling` DPI has a logical size equal to its pixel size divided by the scaling, so with
`Stretch.None` one bitmap pixel lands on one screen pixel. You write into it with `Lock()` (UI thread only) and then
`InvalidateVisual()`. Work from another thread goes through `Dispatcher.UIThread.Post` (queue and return); `Invoke` would wait for
the UI thread, which may itself be waiting for the pump to stop.

### 2.6 Monitor names: `QueryDisplayConfig`

`EnumDisplayMonitors` gives rectangles and GDI names (`\\.\DISPLAY2`). The name Windows shows in Settings ("DELL U2518D") comes from
the display configuration API: `QueryDisplayConfig` lists the active paths, and `DisplayConfigGetDeviceInfo` turns a path's source
into the GDI name and its target into the EDID friendly name.

## 3. High-level walkthrough

```
settings.json Outputs.Screen ──▶ OutputPlan.Decide ──▶ ScreenStartGate.Filter ──▶ OutputHost.Apply
  (tray menu / editor Outputs window /                     (start at sign-in)          │
   F11 / Esc / a move, all via _settingsWork)                                           ▼
                                                                ScreenController.Apply(plan, monitors, theme size)
                                                                  │ create once, then only differences:
                                                                  │ SetMode / SetBounds / SetRendering / Show
                                                                  ▼
                                                         ScreenForm (IScreenView, IFrameSink)
                                                           ├─ events: MoveEnded, ToggleRequested (F11), CloseRequested (Esc)
                                                           ├─ 500 ms check: Occlusion + minimised -> pump.Visible
                                                           └─ FramePump ── RenderGate.Due? ── ThemeRenderer (RedrawHint)
                                                                           └─ Present: copy + BeginInvoke(Invalidate) ── OnPaint 1:1

Editor: MainWindow._themeVersion++ on every edit ──▶ VirtualDisplayWindow (FramePump + Avalonia sink: copy + Post(Blit))
```

The rules that hold it together:

1. **Rules in Core, windows in the hosts.** `ScreenController`, `ScreenStartGate`, `Occlusion`, `RenderGate` and `MonitorLabels`
   are pure and tested with fakes. `ScreenForm` and `VirtualDisplayWindow` only do what they are told.
2. **Every user action goes through the settings.** F11, Esc, a move, the tray menu and the editor all write `Outputs.Screen`;
   the window changes when the new plan is applied. So the file and the window never disagree.
3. **A sink never waits for its UI thread.** It copies the frame, posts one paint, and returns (latest frame wins).
4. **Draw only when needed:** an input changed, the last frame animates or shows the time, or 10 s passed.

## 4. Code review

### 4.1 `RenderGate`: when a frame is due

```csharp
public bool Due(RenderInputs inputs, long nowMs, long wallMs)
{
    if (Interlocked.Exchange(ref _force, 0) != 0) return true;
    if (_last is not { } last || last != inputs) return true;
    if (_hint.Animating) return true;
    if (_hint.PeriodMs > 0 && Bucket(wallMs, _hint.PeriodMs) != Bucket(_lastWall, _hint.PeriodMs)) return true;
    return nowMs - _lastAt >= _forcedRefreshMs;
}
```

`RenderInputs` is a `readonly record struct` of theme, theme version, sensor snapshot, page and size, so `!=` compares all six
fields. Theme and snapshot are reference types, so they compare **by reference**: the tray gets a new `Theme` object for every
reload and live theme, and `SensorHub` publishes a new list. `Force` is the only member touched from other threads (`Wake`,
`Visible`), hence the `Interlocked.Exchange`.

The period check uses **wall-clock buckets**, not "500 ms since the last frame". A clock showing seconds must change when the
second turns over on the wall clock, not one second after whenever the last frame happened to be drawn.

Note what "snapshot changed" means in practice: `SensorHub.Merge` builds a new list every 500 ms, equal values or not. In the tray
and the editor the gate therefore opens at least twice a second. That costs a little (see the review) and also means a forgotten
input shows up within half a second instead of freezing.

### 4.2 `RedrawHint`: the renderer says what time does to its frame

```csharp
case WidgetKind.Graph: DrawGraph(canvas, w); NotePeriod(SensorHistory.SampleMs); break;
case WidgetKind.Clock: DrawText(canvas, w, SafeDate(w.Text)); NoteClock(w.Text); break;
...
// a picture waiting to be decoded again at a settled size, or a video waiting for its size to settle, needs more frames
if (_pendingVideos.Count > 0 || _images.Values.Any(e => e.Want != default)) _animating = true;
LastRedrawHint = new RedrawHint(_animating, _animating ? 0 : _periodMs);
```

and in `DrawImage`, `_animating = true` for every video (also while "Loading video..." shows) and for an animated GIF. A clock
whose format has `f`/`F` (fractions of a second) animates; any other clock has a 1000 ms period. Only **drawn** widgets set the
hint, so a hidden clock does not keep the pump busy. The renderer is the right owner: it is the only code that knows a picture is a
GIF or still being decoded at a new size.

### 4.3 The pump asks the gate

```csharp
_pageIndex = DisplayPusher.NextPageIndex(pages, theme.AutoRotate, _pageIndex, ref pageSince, now, _pinned, Interlocked.Exchange(ref _step, 0));
var page = pages[Math.Clamp(_pageIndex, 0, pages.Length - 1)];

var inputs = new RenderInputs(theme, version, snapshot, _pageIndex, w, h);
long wall = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
if (!_gate.Due(inputs, now, wall)) return null;
```

The page rotation runs **before** the gate, every tick, so auto-rotation is just another input (the page index changes). After a
successful draw the pump calls `_gate.Rendered(inputs, hint, ...)`; both `catch` blocks call `_gate.Failed()`, so a frame that threw
(for example the editor changing a collection mid-frame) is tried again. `Wake()` now means "draw even if nothing seems changed",
and becoming visible again forces a frame too.

### 4.4 `ScreenController`: the rules

Full screen is the whole monitor, with the primary as fallback:

```csharp
public static PixelRect TargetBounds(ScreenPlan plan, IReadOnlyList<MonitorInfo> monitors, (int W, int H) themeSize) =>
    plan.Mode == ScreenMode.FullScreen
        ? MonitorMath.FullScreenRect(plan.MonitorId, monitors) ?? new PixelRect(0, 0, 1920, 1080)
        : ResolveWindow(plan.MonitorId, plan.WindowBounds, monitors, themeSize);
```

A window's place is stored **relative to the monitor** that holds its centre, like the widget's. `ResolveWindow` shrinks a window
that no longer fits (with 16 px of slack, because a window's outer rectangle includes invisible resize borders) and moves it back
only when its title bar is not on any monitor. The "pending place" trick from CR2 is reused: a move is saved 500 ms later on a
worker, and until a plan carries it, a plan built from older settings is overridden:

```csharp
if (plan.Mode != ScreenMode.Window) _pending = null;
else if (Same(plan.MonitorId, _pending.MonitorId) && plan.WindowBounds == _pending.Bounds) _pending = null;
else plan = plan with { MonitorId = _pending.MonitorId, WindowBounds = _pending.Bounds };
```

F11 is a pure function, which is why it is easy to test:

```csharp
if (mode == ScreenMode.FullScreen) return new ScreenChoice(ScreenMode.Window, monitorId, null);
var place = CaptureWindow(windowNow, monitors);
return new ScreenChoice(ScreenMode.FullScreen, place.MonitorId, place.Bounds);
```

Going full screen saves the window's place in the same write, so F11 again brings the window back exactly where it was.

### 4.5 `ScreenStartGate`: "start at sign-in"

```csharp
Armed = atStart.StartAtSignIn || atStart.Mode == ScreenMode.Off;
...
if (!Armed && (now.Mode != _startMode || !string.Equals(now.MonitorId, _startMonitor, StringComparison.OrdinalIgnoreCase))) Armed = true;
return Armed ? plan : null;
```

The tray app starts at sign-in, so "at sign-in" means "at the tray's start". With the option off, a screen display that was on
stays closed until the user picks something in the tray menu (`Arm`) or a change of mode or monitor arrives from the editor. The
mode stays saved, so the next pick remembers full screen versus window. The first `Apply` never activates the window
(`activate: _applied`), so a display opened at sign-in does not steal the focus.

### 4.6 `ScreenForm`: window, sink and paint

The sink is the CR2 pattern: copy under a lock, at most one `BeginInvoke` in flight, `_closed` set in `Dispose` so a late frame is
dropped. The paint is 1:1 once the pump has caught up with a resize:

```csharp
g.CompositingMode = CompositingMode.SourceCopy;
bool exact = _bitmap.Width == client.Width && _bitmap.Height == client.Height;
g.InterpolationMode = exact ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
g.PixelOffsetMode = PixelOffsetMode.Half;
g.DrawImage(_bitmap, client, new Rectangle(0, 0, _bitmap.Width, _bitmap.Height), GraphicsUnit.Pixel);
```

The pump's target is `ClientSize`, which in a PerMonitorV2 process is physical pixels, and `FitPolicy` adds the black bars. So
text is drawn by Skia at the monitor's resolution, not scaled up from 480x320.

Mixed DPI in full screen:

```csharp
case NativeWin.WM_GETDPISCALEDSIZE when _mode == ScreenMode.FullScreen:
    Reply(ref m, 1);   // keep the size: it covers its monitor
    return;
case NativeWin.WM_DPICHANGED when _mode == ScreenMode.FullScreen:
    Reply(ref m, 0);   // not the suggested (rescaled) rectangle
    BeginInvoke(() => DpiChangedFullScreen?.Invoke());
    return;
```

`DpiChangedFullScreen` makes the controller re-send the monitor's rectangle. In Window mode the messages go to WinForms, which
applies the suggested rectangle like any app. Closing is routed through the settings: `OnFormClosing` cancels a user close and
raises `CloseRequested`, Esc does the same in full screen, and `OutputHost` saves `Mode = Off`; the window closes when that plan
arrives.

### 4.7 Occlusion

```csharp
if (!IsWindowVisible(h) || IsIconic(h)) continue;
if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
var ex = (long)GetWindowLongPtr(h, GWL_EXSTYLE);
if ((ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != 0) continue;
```

`Occlusion.IsFullyCovered` subtracts each rectangle from the remaining pieces of the client area (up to four pieces per cut) and
gives up as "not covered" past 256 pieces. Giving up on the side of drawing is deliberate: a wrong "covered" freezes the display,
a wrong "visible" only costs CPU. That is also why the rule that decides "opaque" matters most (see the review, L2).

### 4.8 `OutputHost` and the tray menu

`OutputHost.Apply` now drives both controllers from one plan and one monitor list. The screen form's pump joins `_pumps`, so the
tray's exit stops it with `FramePump.StopAll` (500 ms for all) on the worker before the sensors are disposed, the CR2 L4 rule.
The tray's **Screen display** submenu is rebuilt each time it opens, because monitors come and go; every pick arms the gate and
saves through `ChangeOutputs`, the generalised `ChangeWidget`.

### 4.9 The editor's virtual display

```csharp
Pump = new FramePump(_theme, sensors, TargetSize, this, themeVersion: themeVersion);
...
int w = Math.Max(0, (int)Math.Floor(ClientSize.Width * scale + 0.01));
int h = Math.Max(0, (int)Math.Floor(ClientSize.Height * scale + 0.01));
Interlocked.Exchange(ref _target, ((long)w << 32) | (uint)h);
```

The target is packed into one `long` so the pump thread reads width and height together. `Blit` runs on the UI thread, recreates
the `WriteableBitmap` when the size or DPI changes, and copies the latest frame into `Lock()`. The editor's theme is edited in
place, so `MainWindow` bumps a counter on every `PropertyChanged` and collection change, **before** the early return that skips
undo steps during a drag, so drags show live. At exit the pump is stopped on the same ordered queue as the exit blank, before the
hub:

```csharp
if (_virtual?.Pump is { } virtualPump)
    Observe(_displayWork.Run(() => { FramePump.StopAll(new[] { virtualPump }, TimeSpan.FromSeconds(1)); }), "Could not stop the virtual display");
Observe(_displayWork.Run(_hub.Dispose), "Could not stop the sensors");
```

## 5. Tests and proof

- `RenderGateTests` (15): the gate's rules with explicit clocks, the renderer's hints (sensor texts/bars none, clock 1 s or every
  tick, graph per sample, animated vs still picture) and the pump end to end with a counting renderer.
- `ScreenDisplayTests`: full-screen and window placement (negative coordinates, a gone monitor, too big, unreachable), the pending
  place, F11, the start gate, `Occlusion`, `MonitorLabels`, and `DisplayMonitors.Read` on this PC.
- Scan tests: no `Invoke(` in `Runner/Outputs` or `VirtualDisplayWindow.cs`; the editor's `Closing` stops the virtual pump before
  `_hub.Dispose`.
- CPU (author, re-measured in the review with a scratch bench): a static 8-sensor theme at 4K drops from ~14 % to ~2.5 % of a core.
- Not covered by tests: the video and "settling picture" hints, the editor's version bump, everything in `ScreenForm`, the
  occlusion window filter, and the 1:1 virtual display. The review's mutation table lists which mutations survive.

## 6. Self-review: five ways to improve the change

1. **Close at once, then save.** Esc and the close button only write `Mode = Off`; if that write fails, the full-screen window stays.
   Hide the view immediately (a local "closed" override, like the pending place) and let the plan confirm it (review L1).
2. **Be careful about "opaque".** Leave out windows with `WS_EX_NOREDIRECTIONBITMAP` or a window region as well, because they can
   be transparent, and add a manual check with common overlays. A wrong "covered" is the one way this change can freeze a screen (L2).
3. **Test the hints that only the real renderer gives.** A video widget with no FFmpeg ("Loading video...") and a picture whose box
   just changed size should both report `Animating`, and a frame that fails after a good one should be drawn again at the next tick; a test that bumps nothing on the editor's theme should show that the pump
   does not redraw, and a source scan can keep the version bump in `OnModelChanged` (L3).
4. **Make the sensor snapshot a real filter, and state the numbers with it.** Let `SensorHub` keep its previous list when the merged
   values are equal, or publish a sequence number, and re-measure at the hub's real 500 ms cadence (L4).
5. **Tidy the edges.** Treat every close reason except a session end like Esc, save the window's place on snaps
   (`WM_WINDOWPOSCHANGED`, debounced) and not only after a drag, dispose the virtual display's `WriteableBitmap` when it closes,
   and stop drawing while the form is cloaked or the session is locked.
