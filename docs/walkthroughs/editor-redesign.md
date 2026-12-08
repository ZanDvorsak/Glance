# Editor redesign: a walkthrough

This walkthrough is for a mid-level developer. It explains why the Glance editor was redesigned, how the new layout is built in code with
Avalonia 12, where the visual tokens live, how the "Show on" bar replaced the old Outputs window, and two features that came out of testing
the redesign with the user: new text that is readable on light pages, and a desktop widget with no background.

**The change:** branch `claude/feature-editor-redesign-380c5f`: `d6ab216` (Core), `cbd5793` (editor), `5e6f2a1` (docs and screenshots),
`8f25f9d` (text colour on light pages), `c046e3d` (No background), `bc63bd4` + `db1aa37` (main's named-colour fix merged in, review M1 of
that fix), then the fixes after this branch's own review.
**Main files:** `src/Glance.App/MainWindow.Layout.cs` (new), `MainWindow.cs`, `Views/ShowOnBar.cs` (new), `Views/SensorPickerWindow.cs` (new),
`Views/PropertiesPanel.cs`, `Ui/Kit.cs` (new), `App.axaml`; Core: `Appearance/AccentPalette.cs`, `Outputs/ShowOnStatus.cs`,
`Editing/ScreenSizes.cs`, `Themes/Backgrounds.cs`; tray: `Runner/Outputs/WidgetForm.cs`, `NativeWin.cs`; tests: `EditorRedesignTests.cs`.
**Design notes and screenshots:** `docs/design/editor-redesign.md`, `docs/design/editor-redesign/after-*.png`.
**Independent review:** `docs/reviews/review-editor-redesign.md`. For the big picture read `docs/WALKTHROUGH.md`.

---

## 1. The problem

The editor had grown one feature at a time, and it showed:

- **Too many places to look.** A top bar of ten buttons and a slider, a page bar with its own buttons, a theme panel and a sensor browser stacked on
  the right, and a status bar with four more buttons ("Setup check", "Widget & screen", "Background service", the display state).
- **The outputs were hidden.** Since CR2 and CR3, a theme can show on the USB display, as a desktop widget and full screen. Their settings
  lived in a separate "Widget & screen" window opened from the status bar, so you could not see at a glance where your design was showing.
- **A dated look.** All-caps labels, middle dots as separators, letter badges ("T", "S", "B") for widget kinds, a fixed blue that ignored
  the Windows accent, and dark colours only (the app forced the dark theme).

The brief: put the outputs on top ("Show on"), one inspector on the right, the design framed like the thing it will show on, a File menu,
light and dark following Windows, and no feature lost. Theme files and settings had to stay compatible.

## 2. Technologies involved

### 2.1 Avalonia UI built in code

Glance builds its UI in C#, not XAML (`App.axaml` only holds styles). The layout is ordinary object construction:

```csharp
var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{Tokens.LeftColumn},*,{Tokens.RightColumn}") };
body.Children.Add(BuildLeft());   // Add + Layers; the centre and the inspector go in columns 1 and 2
```

The upside is that layout code can use loops, helpers and the compiler. The downside is that a 1500-line `MainWindow.cs` is hard to read,
so the layout moved to a second file of the same `partial class` (`MainWindow.Layout.cs`), and the behaviour stayed in `MainWindow.cs`.

### 2.2 Theme resources and `GetResourceObservable`

Colours live in `App.axaml` as brushes under `ThemeDictionaries` (`Dark` and `Light`). A control in code cannot just read
`Application.Current.Resources["Glance.Text2"]` once: the value changes when Windows switches between light and dark. `Kit.Res` binds instead:

```csharp
control.Bind(TextBlock.ForegroundProperty, control.GetResourceObservable("Glance.Text2"));
```

### 2.3 The Windows accent

Avalonia reports the accent colour through its platform settings. `AccentPalette` (Core) turns one colour into shades, and moves accent text
until it has at least 4.5:1 contrast with the panel colour (the WCAG AA rule for normal text). With no accent it uses a calm teal.

### 2.4 Layered windows (for "No background")

A normal window is opaque: whatever it paints covers the screen. A **layered** window (`WS_EX_LAYERED`) is composed by Windows from a bitmap
you give it with `UpdateLayeredWindow`, and each pixel's alpha says how much of the desktop shows through. Pixels with alpha 0 also let
mouse clicks through. The bitmap must be 32-bit BGRA with **premultiplied** alpha, which is exactly what Glance's `FramePump` already produces.

## 3. High-level walkthrough

```
┌ File  Help   Theme name / Saved   [Save] [Undo] [Redo]     [Show edits live]   Show on: [USB display ▾] [Desktop widget ▾] [Full screen ▾] ┐
├────────────┬───────────────────────────────────────────────────────────────┬──────────────────────────┤
│ Add        │ Page 1  Page 2  +  …                  Rotate pages  This page │ Inspector                │
│ (8 kinds)  │                                                               │  widget selected:        │
│ More       │        ┌──────── LCD module or monitor frame ────────┐        │   its properties         │
│ widgets…   │        │            the design, live                 │        │  nothing selected:       │
│            │        └─────────────────────────────────────────────┘        │   "Screen" (size, bg)    │
│ Layers     │                                                               │  Sensor: Choose… opens   │
│ (tools)    │ 480 × 320 px, shown at 127%   Zoom          Preview window    │   the sensor picker      │
├────────────┴───────────────────────────────────────────────────────────────┴──────────────────────────┤
│ last message                                Sensors: …    USB display: …    Tray app: …              │
└──────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

- **Top bar:** File (New, Open, Open recent, Save as, Import AIDA64, Export) and Help (Setup check, Background service, Keyboard shortcuts).
  Save, Undo and Redo stay visible. "Show edits live" is the old "Send to display" toggle, renamed.
- **Show on:** one button per output with on/off and a one-line state ("Saved theme", "Always on top", "Off"). Each opens a flyout with that
  output's options. Nothing is sent to the tray: the flyouts write `settings.json`, and the tray's folder watcher applies it.
- **Centre:** page tabs, the design inside a frame that matches its output (`ScreenSizes.FrameFor`: up to 1024 × 600 an LCD module, bigger a
  monitor on a stand), and a strip with size, zoom and the preview window.
- **Right:** one inspector. The sensor browser that used to take half the column is now a dialog (`SensorPickerWindow`).
- **Status bar:** plain text only.

## 4. Code review

### 4.1 Tokens in two places

- `App.axaml`: the `Glance.*` brushes for both themes (backgrounds, three text levels, divider, warn/error/ok, the bezel), the type ramp and
  radii (4 for controls, 8 for flyouts and surfaces).
- `Ui/Kit.cs`: `Tokens` (spacing on a 4 px grid, sizes), `Glyphs` (Segoe Fluent Icons code points, with MDL2 fallbacks on Windows 10) and
  `Kit`, small builders such as `Kit.Text(text, "caption")`, `Kit.IconButton(glyph, tooltip, action)`, `Kit.Surface(child)` and
  `Kit.Dot(tone)`. A rule in AGENTS.md says to use them instead of hex colours or font sizes in code.

Every secondary window (setup check, background service, gallery, templates, import preview, reports, preview window) was moved onto the
same builders, so they change with light/dark and the accent too.

### 4.2 Logic that moved to Core

The App has no tests (it would need a UI test harness), so anything with a rule in it went to Core:

| Core type | What it decides |
|---|---|
| `ShowOnStatus` | Each output button's on/off, state text and tone; the status-bar lines; `ShouldStartTray(turnsSomethingOn, tray)` |
| `TrayDisplayStatus.Parse` | The tray's `STATUS` reply: does it hold the display, which page of how many |
| `ScreenSizes` | Size presets (Glance display, small and wide LCDs, HD, Full HD, each connected monitor) and the frame kind |
| `RecentThemes` | File > Open recent: newest first, no duplicates (case ignored), at most 8 |
| `UndoManager.HasUnsavedChanges` | "Not saved yet / Unsaved changes / Saved" next to the theme name |
| `AccentPalette` | Accent shades and contrast |

`EditorRedesignTests` covers all of them.

### 4.3 The Show on flyouts

`ShowOnBar` replaced `OutputsWindow`. Two rules from the earlier change requests had to survive:

1. **Never `RELOAD` for an output change.** `RELOAD` restarts the USB display (a visible flicker). The flyout writes `Outputs` with
   `AppSettings.Update` (read-modify-write, on a worker through a `SerialWork`), and the tray's `SettingsReload.Decide` sees "only Outputs
   changed". The scan test that guarded this in `OutputsWindow.cs` now reads `ShowOnBar.cs`.
2. **Never block the UI thread.** Reading monitors and settings runs in `Task.Run`; every fire-and-forget task goes through
   `TaskObserver.Observe`.

A new behaviour: turning an output on when no tray app runs starts it first, waits until it answers `STATUS`, and only then saves.
The whole sequence is one step of `OutputSaveQueue` (Core), a `SerialWork` that runs one change at a time:

```csharp
return _work.Run(() =>
{
    var start = TrayStart.NotNeeded;
    if (turnsOn && ShowOnStatus.ShouldStartTray(true, _probe()))   // asked again here, so a second "on" does not start a second tray
    {
        starting?.Invoke();
        start = !_launch() ? TrayStart.NotFound
              : _waitForTray() == TrayState.Answering ? TrayStart.Started
              : TrayStart.NoAnswer;
    }
    return new OutputSaveResult(start, save());
});
```

Two orders matter here:

- **Tray first, then save**, because of `ScreenStartGate` (CR3). A tray that starts reads the full-screen setting as "how it was at start",
  and opens the screen only when it changes later or with "Open when Glance starts". Saving after the tray answers makes the editor's
  choice a change.
- **One change after another.** The first version waited for the tray *outside* the queue and queued only the save. A change made during
  that wait (switching the widget straight back off) was then saved first and overwritten by the older "on". The review caught this (M1).
  `OutputSaveQueueTests` puts a slow tray start between two changes and checks that they are saved in order.

Two tray commands are new, `WIDGET_MOVE` and `WIDGET_RESET`, so the widget flyout can do what the tray menu's "Move widget" and "Reset
position" do. They are built and parsed only with `ControlCommand` (tested), and an older tray that answers anything but `OK` gets a message
that points to the tray menu instead.

### 4.4 New text that is readable on a light page

Found while testing: a new Text widget is white, so on a white page it was invisible. `Widget.CreateFor(page, theme, kind)` replaces
`Widget.Create` in the editor's Add buttons:

```csharp
var bg = string.IsNullOrWhiteSpace(page.BackgroundColor) ? theme.BackgroundColor : page.BackgroundColor!;   // as ThemeRenderer draws it
if (!IsLightBackground(bg)) return w;
if (kind is WidgetKind.Text or WidgetKind.Sensor or WidgetKind.Clock) w.Color = "#FF000000";
if (kind == WidgetKind.Gauge) w.TextColor = "#FF000000";
if (kind is WidgetKind.Bar or WidgetKind.Gauge or WidgetKind.Graph) w.BackColor = "#33000000";
```

"Light" is decided by contrast, not by a brightness threshold: black wins when `(L + 0.05) / 0.05 > 1.05 / (L + 0.05)`, where `L` is the WCAG
relative luminance. Mid grey (`#808080`) therefore gets black text (5.3:1 against 3.9:1). A background that is mostly see-through counts as
dark, because the USB display draws it over black. Existing widgets are not touched.

### 4.5 No background

The user set the background's opacity to 0 and the desktop widget still showed a black rectangle. Two things were missing.

**The option.** `Theme.NoBackground` is a computed property over `BackgroundColor`'s alpha, so nothing new is saved and old files load as before:

```csharp
[JsonIgnore]
public bool NoBackground
{
    get => Backgrounds.IsNone(BackgroundColor);
    set { var c = Backgrounds.WithNone(BackgroundColor, value); if (c != BackgroundColor) BackgroundColor = c; }
}
partial void OnBackgroundColorChanged(string value) => OnPropertyChanged(nameof(NoBackground));
```

`WithNone` keeps the RGB part (`#FF123456` → `#00123456` → `#FF123456`), so switching it off brings the old colour back. The
`OnBackgroundColorChanged` hook tells the reflection-based inspector to refresh the checkbox when the colour picker changes the alpha. The
editor shows a checkerboard behind a see-through design (`SetStageBackdrop`).

**The window.** `WidgetForm` used to paint frames in `OnPaint` onto an opaque window. It is now always a layered window:

- `Redraw()` (UI thread) draws the latest frame into a window-sized 32-bit DIB (`CreateDIBSection`, top-down) through a GDI+ `Bitmap` that
  wraps the same memory, then calls `UpdateLayeredWindow(..., ULW_ALPHA)`. Frames come from the pump thread as before; the sink copies them
  and posts one redraw (latest wins).
- When the window was just resized and the pump has not drawn at the new size yet, the old frame is stretched, as `OnPaint` did.
- Click-through now only toggles `WS_EX_TRANSPARENT`. `SetLayeredWindowAttributes` is gone: a window that has used it cannot use
  `UpdateLayeredWindow` until its layered bit is reset.
- Pixels with alpha 0 let clicks through, so a see-through widget can be dragged only by what it draws. While "Move widget" is on, the
  surface is first filled with a faint accent tint (alpha `0x40`), so the whole rectangle can be grabbed.

The USB display, full screen and the preview window have nothing behind them and still show black there.

### 4.6 Merging main's named-colour fix (review M1 of that fix)

`main` gained `ColorText` while this branch was open: Avalonia's `Color.ToString()` writes names ("White", "Transparent"), and older editor
builds saved them. This branch's two new readers, `Backgrounds.TryParse` and `Widget.IsLightBackground`, read hex only, so after the merge a
theme saved as `"White"` would have counted as dark, and "No background" on it would have switched back to black. Both now read through
`ColorText.TryParse`, like the renderer.

## 5. Tests and proof

- **Core rules:** `EditorRedesignTests.cs` (accent contrast, Show on states and lines, `TrayDisplayStatus.Parse`, screen sizes and frames,
  recent themes, unsaved state, `WIDGET_MOVE`/`WIDGET_RESET` round trips, text colour on light pages, No background, page backgrounds and
  named backgrounds).
- **Failing first:** the text-colour tests did not compile before `CreateFor` existed; with the rule removed 5 of them fail. The No background
  tests failed before `Backgrounds` existed. `NamedBackgroundTests`: 5 of 7 failed before the `ColorText` change.
- **Render check:** a theme with No background renders alpha 0 in the page area and 255 on a panel.
- **Scans still green:** UI-thread blocking (with the `RELOAD` rule moved to `ShowOnBar.cs`), `ConfigureAwait`, manifests.
- **By eye:** screenshots of every main state, flyout and secondary window, dark and light, at 1280 × 800 and 1920 × 1080, captured with
  `PrintWindow` from the Release build.
- **Not proven by a machine:** the see-through desktop widget itself (`PrintWindow` cannot capture an `UpdateLayeredWindow` window; its
  style, size and log were checked), Move widget / Reset position against a running tray, starting the tray from a flyout, the physical LCD,
  high contrast and Windows 10 icons.

## 6. What the review found

The independent review (`docs/reviews/review-editor-redesign.md`) read the whole branch, ran a mutation check, and confirmed that no
feature was lost and the JSON stays compatible. It found the layered widget window sound: the frame and the surface share one pixel
format, GDI objects are freed in order, and nothing still waits for `WM_PAINT`. It raised four points, all fixed:

- **M1, saves out of order:** see 4.3. The tray start, the wait and the save are now one queued step (`OutputSaveQueue`).
- **L1, "Move widget" promised a drag that did not come:** the tray answered `OK` when the *settings* said the widget was on, even if the
  window did not exist yet. It now answers from a volatile copy of "the window exists", which the UI thread updates where it creates or
  closes the window. The pipe thread reads that copy and never waits for the UI thread.
- **L2, a paused tray showed "Not connected":** `STATUS` now says `| paused`, and the editor shows "Paused".
- **N1, two `STATUS` round trips a second:** `RunnerClient.Probe` keeps the display part of the reply it already gets.

## 7. Self-review: five ways to improve the change

1. **Test the layout, not only its rules.** The App still has no tests. Avalonia has a headless test platform; a few tests that build
   `MainWindow`, select a widget and check the inspector would catch broken wiring that the Core tests cannot see.
2. **Make the widget window testable.** `WidgetForm.Redraw` mixes "what to draw" (frame, stretch, tint, border) with GDI calls. Moving the
   composition into a small Core function that fills a pixel buffer would let a test check the tint and the stretch, leaving only
   `UpdateLayeredWindow` untested.
3. **One colour type in Core.** Colour text is now read by `ColorText` (renderer), `Backgrounds`/`Argb` (new rules) and Avalonia's parser
   (the picker). A single `ThemeColor` value type with one parser and one formatter would stop the next reader from repeating M1.
4. **Per-page No background.** The switch works on the theme's background. A page with its own background colour overrides it, and the
   editor has no control for page backgrounds, so such a page (from an import or a hand edit) cannot be made see-through in the UI.
5. **Split `MainWindow` further.** The layout file helps, but `MainWindow.cs` still holds drag, resize, undo, file and display code. The page
   bar and the stage could become their own controls with small interfaces, which would also make item 1 easier.
