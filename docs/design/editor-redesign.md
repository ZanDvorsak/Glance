# Editor redesign

Screenshots: `docs/design/editor-redesign/after-*.png`, captured with PrintWindow from the Release build. No "before" shot is committed: the one taken showed the owner's own theme artwork; the old editor is `main` before this merge.
Start the editor with `--dark` or `--light` to force a theme.

## Layout
- **Top bar:** File and Help menus, the theme's name with its state (Not saved yet / Unsaved changes / Saved), Save, Undo and Redo,
  **Show edits live** (this was "Send to display"; the logic is unchanged), then **Show on** with three output buttons.
- **Show on** (`Views/ShowOnBar.cs`): each output button shows on/off and a short state. Click it for a flyout.
  - USB display: the `LcdEnabled` switch, brightness, "Keep showing the page you are editing", and Turn the display off.
  - Desktop widget: the on/off switch, the layer and click-through, with a hint that the tray icon's Move widget lets you drag it
    while click-through is on. The flyout first also had Move widget and Reset position buttons (tray commands `WIDGET_MOVE` and
    `WIDGET_RESET`); after testing they were removed as pointless (you drag the widget itself), together with the two commands.
    The tray icon's Desktop widget menu keeps Move widget and Reset position.
  - Full screen: Off, full screen on each monitor, or in a window, plus "Open when Glance starts".
  - Saves go through `AppSettings.Update` on a worker and never send `RELOAD` (the scan test now reads `ShowOnBar.cs`).
    If no tray app answers `STATUS`, turning an output on starts the tray first and waits for it, so `ScreenStartGate` sees the change.
  - `OutputsWindow` is gone; all of its options are in these flyouts.
- **Left column:** Add (icon and short name per widget type; tooltips give the full description), More widgets (the gallery),
  Layers (the list plus icon buttons with tooltips, and an empty state).
- **Centre:** page tabs (plus button and a "..." menu; right-click or double-click a tab to rename, duplicate or delete it),
  then page timing (shown from two pages on). The design sits on a neutral stage inside a frame that matches its output:
  an LCD module for small sizes, a monitor with a stand for big ones (`ScreenSizes.FrameFor`). Below it: size and zoom, then Preview window.
- **Right column:** one inspector. A selected widget shows its properties; with nothing selected it shows **Screen**
  (name, size presets including the connected monitors, background, No background). Sensor is a button that opens the **sensor picker** (`SensorPickerWindow`).
- **No background** sets the background colour's alpha to 0 (`Theme.NoBackground`, `Backgrounds`): the desktop widget shows the desktop
  through it (it is now always a per-pixel-alpha layered window), the editor shows a checkerboard, the USB display and full screen show black.
- **Status bar:** plain text. Last message, sensor source and count, USB display state, tray app state.
- Setup check, Background service and Keyboard shortcuts moved to the Help menu. FFmpeg install moved to a notice above the stage.
- Shortcuts: Ctrl+N, Ctrl+O, Ctrl+S, Ctrl+Shift+S (key bindings, they also work in text boxes), Ctrl+Z/Y, arrows, Delete as before.
- File > Open recent: up to 8 themes (`settings.json` `RecentThemes`, missing in old files = empty).

## Visual system
- Tokens live in one place: colours, type and radii in `App.axaml` (`Glance.*` brushes, dark and light), spacing, sizes and glyphs in `Ui/Kit.cs`
  (`Tokens`, `Glyphs`), helpers in `Kit` (text styles, icon buttons, surfaces, rows, status dots).
- Follows Windows light or dark. The accent is the Windows accent (`AccentPalette`, Core, tested for contrast), with a calm teal when there is none.
  Used for the primary action, the selected tab, checked chips and outputs that are on.
- Segoe UI Variable / Segoe UI at 13 px; title 20, subtitle 15, section 13 semibold, caption and hint 12. Numbers use tabular figures.
- Radius 4 for controls, 8 for flyouts and surfaces. Panels are told apart by tone, with no borders or shadows. No gradients.
- Sentence case and plain words. No all-caps labels, middle-dot strings, letter badges, arrows in buttons or monospace labels.
- Icons: Segoe Fluent Icons (Segoe MDL2 Assets on Windows 10). The Bar widget icon is drawn.

## Logic moved to Core (tested in `EditorRedesignTests`)
- `Appearance/AccentPalette` (accent shades, text contrast at least 4.5:1), `Outputs/ShowOnStatus` (button states, status bar lines,
  whether to start the tray), `Editing/ScreenSizes` (presets, monitor sizes, frame), `RecentThemes`, `UndoManager.HasUnsavedChanges`.
  `WIDGET_MOVE` and `WIDGET_RESET` are tested to be unknown commands now, so an older editor that still sends them gets `ERR unknown command`.

## Not verified
- The see-through desktop widget by eye: PrintWindow cannot capture a window drawn with UpdateLayeredWindow, so only its style, size and
  the log were checked.
- On the real tray app: starting the tray from a flyout (no tray ran during this work).
- With a high-contrast theme, on Windows 10 (MDL2 glyphs), and with a screen reader beyond the automation names.
- Whether the USB display shows edits live after the redesign: the logic is unchanged, but nobody looked at the display.
