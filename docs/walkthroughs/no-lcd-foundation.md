# No-LCD foundation: a walkthrough of on-screen outputs CR1

This walkthrough is for a mid-level developer. It explains the first of three change requests that make Glance useful without the
AX206 USB display. CR1 adds no new window yet. It lays the ground that the desktop widget (CR2) and the screen display (CR3) will
stand on: a settings shape, pure placement and decision types, a render loop that needs no hardware, and a "no LCD" mode. In that
mode Glance stops nagging about Zadig and stops looking for the display.

**The change:** branch `claude/feature-no-lcd-foundation-19aefb`, commits `f6819be` (Core and tests) and `f3b766a` (tray, editor, docs),
on top of `main` `25b7078`.
**Files:** `src/Glance.Core/Outputs/{OutputSettings,MonitorMath,OutputPlan,FramePump}.cs`, `Core/Settings/AppSettings.cs`,
`Core/Setup/SetupChecks.cs`, `Runner/RunnerContext.cs`, `App/MainWindow.cs`, `App/Views/SetupWindow.cs`; tests in
`Glance.Tests/{NoLcdModeTests,OutputsTests,FramePumpTests}.cs`.
**Author's note:** `docs/design/feature-on-screen-outputs.md`. **Independent review:** `docs/reviews/review-no-lcd-foundation.md`.

---

## 1. The problem

Before this change, Glance assumed that every user owned the USB display:

- The first run of the editor opened the setup check when no display was found. The display row was a **Problem** with an
  "Install Zadig" button, so someone without the hardware was told to replace a USB driver for a device they do not have.
- The tray app tried to open the display every 2 s, for ever (through the service, or USB directly).
- The only way to see a theme was the display itself, or the editor's virtual display window.

CR1 fixes the first two and prepares the third.

## 2. Technologies involved

### 2.1 System.Text.Json converters, and which one wins

`settings.json` is read with `JsonSerializer.Deserialize<AppSettings>(text)` and default options. A converter can be attached in three
places, and the first one found wins: on the **property** (`[JsonConverter]`), in **`options.Converters`**, or on the **type**. CR1
puts `LenientEnumConverter<T>` on the enum types. That works here only because the settings options have no global
`JsonStringEnumConverter`. If someone adds one later, it silently takes over and an unknown name fails the file again.
`Enums_are_saved_as_strings_and_the_whole_shape_round_trips` and the "unknown enum" theory would catch that.

Unknown **properties** are ignored by default. That is what makes old and new files compatible in both directions: an old file
has no `Outputs` and reads as the defaults, and an old Glance ignores `Outputs` in a new file. An old Glance would drop it on its
next save, though.

### 2.2 Records: value equality and `with`

`OutputPlan`, `WidgetPlan`, `ScreenPlan` and `WidgetPlacement` are `record`s. `==` compares every property, recursively for nested
records. That gives the tray a cheap "did anything change?" check: build a new plan, compare it with the last one, and touch only
what differs. `WidgetPlacement` is a mutable record (its setters are public, for JSON), so the plan keeps a **copy** made with `with { }`.
A later edit to the settings object cannot change a plan that was already decided.

### 2.3 SkiaSharp: bitmaps, premultiplied BGRA, canvas transforms

An `SKBitmap` with `SKColorType.Bgra8888` and `SKAlphaType.Premul` is the native layout for Windows (GDI, WPF, Direct2D). Premultiplied
means each colour channel is already multiplied by alpha. `SKCanvas.Translate` and `Scale` change the matrix, so the renderer keeps
drawing in theme pixels while text and vectors come out sharp at any size. That is better than drawing at 480x320 and stretching the
bitmap. `Save`/`Restore` undo the matrix and the clip.

### 2.4 A dedicated thread with a bounded stop

`FramePump` owns one `Thread` (background, named). It sleeps on an `AutoResetEvent` with a timeout, so `Wake()` can cut the wait
short. It stops with `Thread.Join(timeout)`, never an untimed `Join()`. That follows the AGENTS.md rule "no untimed blocking waits".
A stuck frame makes `Stop` return false instead of hanging its caller.

### 2.5 `ref struct` as a lifetime contract

`PumpFrame` is a `readonly ref struct` holding a `ReadOnlySpan<byte>`. The compiler will not let a sink store it in a field, a
lambda or a task, so a sink cannot keep the pixels past `Present` by accident. The pump reuses that buffer for the next frame.

## 3. High-level walkthrough

```
settings.json ──Outputs──▶ AppSettings.Outputs (OutputSettings)
                               │
   DisplayPowerPolicy + paused ─┴──▶ OutputPlan.Decide ──▶ { RunUsb, Widget?, Screen? }
                                                             │
           tray SuperviseNow: RunUsb false → dispose pusher, never start TrayDisplayOpener
                                                             │ (CR2/CR3)
                             Widget/Screen plan ──▶ MonitorMath.Resolve ──▶ window rect
                                                 └▶ FramePump(theme, sensors, size, sink) ──▶ window pixels

SetupChecks.Run(ctx with LcdEnabled) ──▶ display row: Problem + "I don't have a Glance USB display"
                                         or, when off, Info + "I have a USB display"
editor SetupWindow button / tray menu checkbox ──▶ AppSettings.Update (worker thread) ──▶ settings.json
```

Three rules hold the design together:

1. **One writer path for `Outputs`.** The tray and the editor both change `LcdEnabled`. Both use `AppSettings.Update` (read the file now,
   change, save). The editor's long-lived copy is saved with `SaveKeepingOutputs`, which takes `Outputs` from disk, so the editor
   never undoes the tray's change.
2. **Decisions are pure.** `OutputPlan.Decide` and `SetupChecks.DiagnoseDisplay(..., lcdEnabled)` take facts and return values. That is
   what the proof tests drive.
3. **On-screen rendering is not the USB pusher.** `DisplayPusher` is shaped by a 400 ms, whole-frame, RGB565 device. `FramePump` is
   any size, BGRA, and has no device to blank or reopen. The two share only the page rotation (`DisplayPusher.NextPageIndex`).

## 4. Code review

### 4.1 Settings: defaults everywhere, and enums that cannot break the file

Every object property swaps `null` for a default in its setter (`OutputSettings.cs`):

```csharp
public bool LcdEnabled { get; set; } = true;
public WidgetOutputSettings Widget { get => _widget; set => _widget = value ?? new(); }
```

So `"Outputs": null`, `"Widget": null` and a missing `Outputs` all read as "LCD on, nothing else", and no caller needs a null check.
The enum converter returns the first declared value for anything it does not know:

```csharp
case JsonTokenType.String:
    var text = reader.GetString();
    return text is not null && !int.TryParse(text, out _) && Enum.TryParse<T>(text, ignoreCase: true, out var named) && Enum.IsDefined(named) ? named : default;
case JsonTokenType.Number:
    return reader.TryGetInt32(out var n) && Enum.IsDefined(typeof(T), n) ? (T)Enum.ToObject(typeof(T), n) : default;
default:
    reader.Skip();   // an object or array where a name belongs: skip all of it
    return default;
```

Two details matter. `Enum.TryParse` accepts `"7"` and returns `(T)7`, which is why numeric strings are refused first, and
`IsDefined` guards the rest. `reader.Skip()` is required for objects and arrays: a converter must leave the reader at the end of
the value it consumed, or the next property is read from the middle of `{...}`. The first declared value is also the property
default (`Desktop`, `Off`), so "unknown" and "missing" mean the same thing. One gap (review N2): a comma list such as
`"Desktop, TopMost"` parses as a flags combination.

`Update` is the read-modify-write (`AppSettings.cs`):

```csharp
var read = Read(path, log);
if (read.State == SettingsFileState.Unreadable) return false;
change(read.Settings);
return read.Settings.TrySave(path, log);
```

A file another program holds open is never replaced by defaults. That keeps the M1 rule of the atomic-saves work. The method is
`[WorkerThread]`, and a new `UiThreadBlockingScanTests` rule fails the build's tests if `AppSettings.Update(` appears on a UI path.

### 4.2 Placement: relative to a monitor, clamped to its work area

A widget remembers "320 px right of `\\.\DISPLAY2`'s top-left", not "x = 2240". If the user rearranges monitors in Windows, the
widget moves with its monitor. If that monitor is gone, `Find` falls back to the primary and keeps the offset, and the clamp
brings the window back on screen:

```csharp
private static int Clamp1D(long pos, int length, int areaStart, int areaLength)
{
    long lo, hi;
    if (length <= areaLength) { lo = areaStart; hi = (long)areaStart + areaLength - length; }
    else
    {
        int reach = Math.Min(MinReachable, Math.Min(length, areaLength));
        lo = (long)areaStart + reach - length;
        hi = (long)areaStart + areaLength - reach;
    }
    return (int)Math.Clamp(pos, lo, hi);
}
```

`Math.Clamp` throws if `lo > hi`, so check that it cannot happen. In the second branch, `lo - hi = 2*reach - length - areaLength`.
Since `reach <= length` and `reach <= areaLength`, that is never positive. The `long` arithmetic keeps negative coordinates (a
monitor left of the primary) and large offsets from overflowing. `Capture` is the inverse. It picks the monitor holding the
window's centre (or the nearest one) and stores the offset from that monitor's bounds.

### 4.3 Fit: one scale, centred

```csharp
if (target.W <= 0 || target.H <= 0) return new FitResult(0, 0, 0);
float tw = Math.Max(1, theme.W), th = Math.Max(1, theme.H);
float s = Math.Min(target.W / tw, target.H / th);
return new FitResult(s, (target.W - tw * s) / 2f, (target.H - th * s) / 2f);
```

This is the "contain" rule: the smaller of the two ratios, so the whole theme is visible, with bars on the longer side. The
theme size is guarded against zero, and an empty target returns a scale of 0 that the pump never uses (it returns earlier).

### 4.4 The plan

```csharp
if (facts.SessionEnding) return Nothing;
bool suspended = facts.Asleep;
bool runUsb = outputs.LcdEnabled && !facts.Paused && !facts.Asleep;
```

`RuntimeFacts.From(DisplayPowerPolicy, paused)` reads the existing power policy, so there is no second sleep/shutdown state
machine to keep in step. One product decision is encoded here. **Pause releases only the USB display**, because pause exists to
hand the device to AIDA64. A widget keeps drawing while paused.

### 4.5 FramePump: the loop

The renderer is created **on the pump's thread** and disposed in the same `finally` that frees the bitmap. That gives one
`ThemeRenderer` per consumer, disposed exactly once, even if the loop dies:

```csharp
private void Loop()
{
    IPageRenderer? renderer = null;
    SKBitmap? bitmap = null;
    try { renderer = _newRenderer(); Run(renderer, ref bitmap); }
    catch (Exception ex) { LastRenderError = Describe(ex); }
    finally
    {
        bitmap?.Dispose();
        try { renderer?.Dispose(); } catch { /* best effort */ }
    }
}
```

Each tick renders, hashes, and presents only when something changed, when the window was just shown again, or when the forced
refresh is due:

```csharp
if (_visibleChanged) { _visibleChanged = false; havePresented = false; }   // shown again: present the next frame whatever it is
if (_visible)
{
    ...
        var hash = Hash(frame);
        if (!havePresented || hash != lastHash || frameStart - lastPresentAt >= _timing.ForcedRefreshMs)
```

The exception filter is worth reading closely:

```csharp
catch (InvalidOperationException ex) when (ex is not ObjectDisposedException && ++invalidOps < _timing.InvalidOperationLimit)
```

The editor edits the theme while it is drawn, and a collection changed mid-enumeration throws `InvalidOperationException`. A few
in a row are normal and retried silently. The tenth falls through to the general `catch`, which reports it and backs off.
`ObjectDisposedException` derives from `InvalidOperationException`, so it is excluded explicitly: a disposed resource is a real bug,
not an edit race.

`Stop` is bounded and safe from any thread except the pump's own:

```csharp
if (thread is null) return true;
if (thread == Thread.CurrentThread) return false;   // a sink that stops its own pump: the loop ends after this frame
if (!thread.Join(timeout)) return false;
_wake.Dispose();   // the loop has ended; a late Wake() is ignored
return true;
```

The event is disposed only after a successful join, so the loop can never wait on a disposed handle. The other paths do not
dispose it (review L3). `Dispose()` is `Stop(2 s)`. A host that disposes a pump on its UI thread must not have a sink that waits
synchronously on that same UI thread (review L2).

### 4.6 Setup check

The display row has a new early exit that touches neither USB nor the registry:

```csharp
internal static CheckResult CheckDisplay(bool runnerRunning, bool lcdEnabled)
{
    if (!lcdEnabled) return NoUsbDisplayRow();
```

When the LCD is on, every **Problem** gets an alternative action. `CheckResult` gained `AltFixLabel`/`AltFix` with defaults, so
existing callers and tests did not change:

```csharp
var r = DiagnoseUsbDisplay(dllPresent, found, runnerRunning, openError, registered, driverService);
return r.Status == CheckStatus.Problem ? WithNoDisplayOption(r) : r;
```

The AIDA64 warning is skipped too when the LCD is off, because AIDA64 is no rival for a display the user does not have.

### 4.7 The tray app

All USB work starts in `SuperviseNow` on the tray's worker. The old `if (_paused)` became a plan decision:

```csharp
if (!OutputPlan.Decide(_settings, RuntimeFacts.From(_power, _paused)).RunUsb)
{
    DisposePusher();   // blanks it, if one is open: a display that is off should not keep a stale picture
    SetStatus(_settings.Outputs.LcdEnabled ? "Display paused" : UsbOffStatus);
    return;
}
```

Every path that could still touch the device is closed:

- **An open already running** (`TrayDisplayOpener`): `ITrayDisplayOwner.Paused` is now `_paused || !LcdEnabled`, so the result is blanked and closed.
- **The power-event fallback blank**: `PayOwedBlank` calls `DisplayConnector.TryBlank` only when `LcdEnabled` is true.
- **Quit**: `DisposePusher` with no pusher does nothing.

The menu checkbox flips at once on the UI thread and saves on the worker:

```csharp
private void SetLcdEnabled(bool on)
{
    _usbItem.Checked = on;
    if (!_quitting) Observe(_work.Run(() => SetLcdEnabledNow(on)));
}
```

`SetLcdEnabledNow` runs `AppSettings.Update`. If the save fails it resets the checkbox to the setting in use. If it works it changes
the in-memory setting under `_gate` and calls `SuperviseNow`, which closes or opens the display. The folder watcher's reload that
follows reads the same value and calls `SyncUsbItem`. The same reload carries a change made in the editor's setup window.

### 4.8 The editor

`SetLcdEnabledAsync` runs the save with `await Task.Run(...)`. The continuation returns to Avalonia's UI thread to update `_status`.
That is correct in `Glance.App`; the `ConfigureAwait(false)` rule applies to Core. Every `_settings.Save()` became
`SaveKeepingOutputs()`. That method reads the file, so those calls now read on the UI thread (review L1). The editor never reloads
`_settings`, so its setup check can show a stale `LcdEnabled` after the tray changes it (review M1).

## 5. Tests and proof

- `NoLcdModeTests` is the proof. With the decision code put back as on `main`, 5 of its 7 tests fail: the three "LCD off is not a
  problem" cases, the real `CheckDisplay` and `RunUsb`. On `main` itself it does not compile, because the types are new.
- `OutputsTests` covers old files, nulls, the round trip, seven bad enum values, scale, `Update`, "the editor's old copy does not
  switch the LCD back on", a locked file, all the `MonitorMath` and `FitPolicy` cases, and the plan.
- `FramePumpTests` uses a counting, failing or slow renderer (the internal `IPageRenderer` factory). It also runs the real
  `ThemeRenderer` at 1920x1280 and runs start/stop on `UiLikeContext`.
- Not covered: the tray wiring, the setup window's buttons, and anything visual. See the review's manual checks.

## 6. Self-review: five ways to improve the change

1. **Give the editor a fresh `LcdEnabled`.** `CurrentSetupContext` already runs on a worker. Read `AppSettings.Read().Settings.Outputs.LcdEnabled`
   there instead of the editor's long-lived copy, and add a test that a tray-side `Update` is seen by the next `SetupChecks.Run` context
   (M1).
2. **Make `Dispose` non-blocking for UI hosts.** Add a `StopAsync()` or a `Stop(TimeSpan.Zero)` pattern, and have the loop dispose its
   own `AutoResetEvent` in `finally`. A WinForms host in CR2 can then close a widget without a 2 s worst case. Add a test where the sink
   uses `UiLikeContext.Send` to reach the thread that disposes the pump (L2, L3).
3. **Pull the tray's USB rule into Core.** A small `TrayUsbGate` (or a method on `TrayDisplayOpener`) that answers "may I open / may I
   blank?" from the plan would let a `FakeDisplay` test assert that LCD off means zero opens and zero blanks across pause, resume,
   sleep and quit. Today that holds only by reading `RunnerContext` (L5).
4. **Skip work when nothing can have changed.** Hash a cheap key first (sensor snapshot sequence, theme version, page index, target
   size, the second for clocks) and render only when it changes or a GIF or video is on the page. This matters at full-screen sizes
   in CR3 (L4).
5. **Pixel-snap the fit.** Round `OffsetX/OffsetY`, and when the scale is close to an integer use the integer. Theme bitmaps then land
   on whole pixels and stay sharp. Clamp oversize targets with one factor for both axes so the frame keeps the window's shape (N1).
