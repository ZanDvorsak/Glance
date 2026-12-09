# Tutorial and screenshots for the redesigned editor: a walkthrough

This walkthrough is for a mid-level developer. It explains why the tutorial and the README were rewritten after the editor redesign,
how the new screenshots were taken from a running Avalonia app without touching the user's settings, and what to watch for the next
time the editor changes.

**The change:** branch `claude/tutorial-screenshots`: `d193387` (tutorial, README, new screenshots), `ad3af3e` (main merged in, with
the removal of Move widget and Reset position from the editor), `4aaf157` (the Desktop widget flyout shot), then the fixes after this
branch's own review.
**Main files:** `docs/TUTORIAL.md`, `README.md`, `docs/images/*.png` (all replaced).
**Independent review:** `docs/reviews/review-tutorial-screenshots.md`. For the editor itself read `docs/design/editor-redesign.md`;
for the big picture, `docs/WALKTHROUGH.md`.

---

## 1. The problem

The editor redesign moved almost everything, and the user guide did not follow:

- **The text described an editor that no longer exists.** A top bar of buttons (New, Open, Import AIDA64, backlight, Display off,
  Send to display), a sensor list at the bottom right with filter chips, "Setup check" and "Background service" in the status bar,
  "Widget & screen", and a "Virtual display" button. All of these moved or were renamed: File and Help menus, a sensor picker window,
  the Show on flyouts, Show edits live, the Preview window.
- **The pictures were all of the old editor**, including the README's hero image, so the first thing a visitor saw was out of date.
- **New features had no guide at all**: the Show on bar (USB display, desktop widget, full screen), using Glance with no USB display,
  "No background", size presets, File > Open recent.
- The README still pointed people to "Widget & screen" and said there were about 610 tests (there are 1338).

The brief: rewrite the tutorial for the editor as it is, keep its numbered structure where it still fits, add sections for Show on,
working without a USB display and No background, replace every screenshot, and change nothing on the user's PC while doing it.

## 2. Technologies involved

### 2.1 PrintWindow and the visible frame

`PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT)` asks a window to draw itself into a bitmap, even if it is covered by other windows.
That matters here: the user was working at the PC, so a screen grab (BitBlt from the screen) would have caught whatever was on top.
`PW_RENDERFULLCONTENT` (flag 2) is needed for windows drawn with DirectComposition or Direct3D; Avalonia's Skia output is captured with it.

`GetWindowRect` includes the invisible resize borders Windows 10 and 11 add around a window. Capturing that rectangle leaves a strip of
black or garbage on three sides. `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` returns the frame you actually see, so each capture
is cropped to it:

```csharp
RECT wr; GetWindowRect(h, out wr);
RECT fr; DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out fr, Marshal.SizeOf(typeof(RECT)));
var crop = new Rectangle(fr.L - wr.L, fr.T - wr.T, fr.R - fr.L, fr.B - fr.T);
```

### 2.2 Flyouts are separate windows

An Avalonia `Flyout`, `MenuFlyout`, a menu or a combo box's drop-down is a popup: on Windows it is its own top-level window owned by the
process, not part of the main window's bitmap. `PrintWindow` on the main window therefore never shows an open flyout. The capture
helper enumerates the process's visible top-level windows (`EnumWindows` returns them front to back) and draws every other window over the
main capture at its offset. That is how the Show on, File menu and size preset shots show the popup in place.

The editor's main window is "the largest visible window of the process"; dialogs such as the sensor picker, the gallery or the setup check
are captured on their own.

### 2.3 Driving the editor with UI Automation

Clicking with `SendInput` would move the user's real mouse. Instead, the helper uses UI Automation (`System.Windows.Automation`), which
Avalonia supports through its automation peers:

- Buttons support `InvokePattern`. A `Button` with a `Flyout` opens it on Invoke, and a second Invoke closes it again
  (posting Esc to the popup closed only some of them).
- List items (Layers, the sensor list) support `SelectionItemPattern`; check boxes and the sensor picker's chips support `TogglePattern`;
  menus and combo boxes support `ExpandCollapsePattern`.
- Names come from `AutomationProperties.SetName` in the editor, which is why the output buttons are found as `USB display:*`
  (their name includes the state, for example "USB display: on, Saved theme").
- A check box and its label can share a name ("No background" is both a `Text` and a `CheckBox`). Filter by `ControlType` first.

## 3. High-level walkthrough

1. **Worktree and build.** The user runs Glance from the main checkout, whose `bin` is locked. The work happened in
   `.claude/worktrees/tutorial-screenshots`, built there, and the editor ran from that worktree's `bin`.
2. **Protect the user's state.** `%AppData%\Glance\settings.json` was copied before the first run and compared after each editor exit:
   unchanged every time. The editor saves its settings on close (`SaveKeepingOutputs`), but with nothing saved, opened or toggled it writes
   the same content back. No Show on option was toggled, no theme was saved, and the user's editor and tray app were left running.
3. **Use a built-in template.** The editor opens the user's last theme at start. Starting it with `--new` opens the templates window first,
   and "Overview + history" replaces the theme in memory only. It has two pages, so the page tabs and page timing show.
4. **Size and theme.** `SetWindowPos` sets the main window to about 1280 × 800 on the primary monitor (100 % scaling, so pixels equal
   logical units). `--dark` and `--light` force the theme.
5. **Capture**, then crop the flyout, menu and No background shots to the part that matters, and renumber the files in the tutorial's order.
6. **Rewrite the text** from the code, not from memory: menu headers, labels and tooltips were read from `MainWindow.Layout.cs`,
   `ShowOnBar.cs`, `PropertiesPanel.cs`, `SetupWindow.cs` and the tray's `RunnerContext.cs`.
7. **Check links** (every `](...)` in both files resolves, every `#anchor` matches a heading, no image is unused), then look at each image.
8. **Wait for the parallel change.** The Desktop widget flyout lost its Move widget and Reset position buttons on another branch.
   Its shot was taken only after that branch was merged into main and main into this branch.

## 4. Code review

There is no program code in this change. The parts worth a look are the tutorial's structure and the choices behind the screenshots.

### 4.1 The tutorial's new structure

| Section | What changed |
|---|---|
| 1. First start and the setup check | Opened from **Help**; the USB row now offers "I don't have a Glance USB display" |
| 2. Start from a theme | **File > New theme...** (Ctrl+N); that it replaces the editor's theme; Save and its first-time dialog |
| 3. The editor at a glance | Top bar, Add and Layers, the framed stage, the inspector and **Screen**, the status bar; light and dark |
| 4. Select, move, resize and edit | The inspector instead of a properties panel; the layer tool buttons are icons now |
| 5. Choose a sensor | The sensor picker window, opened from the inspector's **Sensor** button |
| 6. Add widgets | The **Add** buttons, Picture (and video as a background), **More widgets...** |
| 7. Pages, screen size and background | Page tabs and their menu, Rotate pages, size presets, a picture as background |
| 8. Show on | New: the three outputs, the desktop widget's layers and click-through, full screen keys, Show edits live |
| 9. No background | New |
| 10. Use Glance without a USB display | New, three steps |
| 11. Keep it running without the editor | From **Help**, plus the tray menu's items |
| 12. Preview window | Was "Virtual display" |
| 13. Open, import, export and share | The File menu |

Two facts in the text came from reading the code rather than the old tutorial:

- **Background pictures are widgets now.** The **Screen** inspector has only a colour and No background (`PropertiesPanel.cs`). A video
  added with **Add > Picture** fills the whole screen (`AddWidgetAsync` in `MainWindow.cs`); a picture keeps its own size, scaled to fit.
  The tutorial says to move it to the bottom of Layers to use it as a background.
- **The editor does not ask before closing** with unsaved changes (`Closing` in `MainWindow.cs` only refuses while a file operation runs).
  The tutorial says to save first.

### 4.2 Screenshot choices

- **One template throughout** (Overview + history), so the pictures read as one story, and none of the user's own artwork shows.
- **Dark by default, one light shot** of the editor, since the editor follows Windows.
- **Crops for flyouts and menus.** A full 1280-pixel window for a 340-pixel flyout makes the flyout hard to find. The crops keep the
  Show on bar in view so a reader can see which button opened what.
- **Sizes.** The largest image is 1282 × 800 and about 125 KB; the old set had several at 240 KB.
- **What the pictures show of this PC.** Sensor names (the CPU and GPU models) and monitor names appear in the sensor picker and the
  Full screen flyout. The old tutorial showed the same kind of detail; nothing personal (themes, paths, user names) is in any shot.

## 5. Tests and proof

- `dotnet test src/Glance.Tests -c Release`: 1338/1338 pass (a docs change; run for the README's test count).
- Link check: a shell loop over every `](...)` in `README.md` and `docs/TUTORIAL.md` (files exist), every `](#...)` (a heading with that
  slug exists), and every file in `docs/images/` (used somewhere).
- `settings.json` byte-compared before and after every editor run.
- Every image opened and looked at before committing.

## 6. What the review found

An independent reviewer (no code changes) checked every step against the source and a running editor of its own, with the same rules:
a built-in template, no Show on toggles, `settings.json` compared before and after (unchanged). It found no wrong step. Its findings
were gaps that would trip a first-time user:

- **M1:** picking a starter theme (or File > Open) replaces the editor's theme without asking, and Undo cannot bring it back. The old
  sentence "Your current theme is not touched until you save over it" was true only for the file. Step 2 now says so, and Save moved
  into step 2, with the Save dialog that appears the first time (L3).
- **M2:** **Turn the display off** also pauses the tray app (it sends `PAUSE`), so the display stays black after the editor closes.
  The tutorial now says how to get it back. The editor's own status text still says "Send to display", the old name for Show edits
  live; that is app code and left as a follow-up.
- **L1, L2, L4, N1-N3:** double-click on a page tab only renames; a still picture is not full screen, and "move it to the bottom"
  means clicking Send backward; other sizes are shrunk onto the 480 × 320 display; the sensor button's real label; the tray menu's
  wording; the README layout table.
- **N4:** small app-text mismatches (the font-file hint, the Blank template's description, "Overview + history" against
  "Overview and history"), left as follow-ups.

The lesson: reading labels from the code catches wrong names, but not what a click *does* to your work. M1 and M2 are both about side
effects, and both came from following the code one step further than the label.

## 7. Self-review: ways to improve the change

1. **Keep the capture script in the repo.** The helper (PrintWindow, DWM frame, popup compositing, UI Automation) lives outside the
   repo. A `build/capture-screenshots.ps1` that starts the editor with a template and writes every shot would make the next update one
   command, and shots would stay consistent. It would also need a way to run without the user's real `settings.json`, for example a
   settings-folder override for the editor, which Glance does not have today (`AppSettings.Folder` is always `%AppData%\Glance`).
2. **A docs check in CI.** The link and anchor loop could run in CI, so a renamed image or heading fails the build.
3. **Fewer machine-specific details in shots.** The sensor picker and Full screen flyout show this PC's CPU, GPU and monitor names.
   That is harmless here, but a capture on a clean test PC (or the `Fake.Typical()` sensor list, if the editor could be fed one) would
   look the same for every reader.
4. **One desktop shot of the widget itself.** PrintWindow cannot capture the layered desktop widget (`UpdateLayeredWindow`), so the
   tutorial shows the editor's checkerboard for No background, not the widget on a desktop. A screen grab with a plain wallpaper would
   show readers what they get.
5. **Fix the app texts the review found** (M2, N4), so the tutorial and the editor use the same names everywhere.
