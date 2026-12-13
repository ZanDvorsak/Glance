# Glance tutorial

A walk through the basics: design a screen, show it where you want it, and keep it running. You can follow along with a
Glance USB display or without one. Without one, Glance shows your theme as a desktop widget or on a monitor
(see [Use Glance without a USB display](#10-use-glance-without-a-usb-display)).

Glance has three parts that work together:

- **The editor** (`Glance.App.exe`): where you design themes. It runs with your normal rights.
- **The tray app** (`Glance.Runner.exe`): keeps your saved theme on show when the editor is closed: on the USB display, as a
  desktop widget and full screen. It runs with your normal rights and starts when you sign in.
- **The Glance service** (installed by the installer): a Windows service that owns the USB display and reads your hardware sensors.
  It is the only part with administrator rights, because Windows only lets administrators read CPU and motherboard sensors.
  It never opens your themes or files; the tray app and the editor send it finished pictures.

A portable copy (the zip) has no service: the tray app and the editor then drive the display directly, with the basic sensors only.

## 1. First start and the setup check

Start `Glance.App.exe`. On the first start Glance checks what it needs and opens the setup check if something is missing.
You can open it any time from **Help > Setup check...**.

![Setup check](images/01-setup-check.png)

| Item | What it means if it is not green |
|---|---|
| USB display | The display is not plugged in, uses another driver (it needs **libusb-win32**, install it with [Zadig](https://zadig.akeo.ie/)), or another program (AIDA64) is holding it. No USB display? Click **I don't have a Glance USB display**. |
| Sensor driver (PawnIO) | CPU and motherboard sensors cannot be read until [PawnIO](https://pawnio.eu/) is installed. |
| Hardware sensors | The Glance service is not running (or not installed), so only basic sensors are available (CPU temperature may show 0 °C). |
| Glance service | Stopped, not installed (portable copy), or running without the tray app; see [step 11](#11-keep-it-running-without-the-editor). |
| FFmpeg | Only needed for videos. Pictures and GIFs work without it. **Install FFmpeg** installs it for your user; no prompt needed. |

The page updates by itself, so you can plug in the display or install a driver and watch the dot turn green.

## 2. Start from a theme

Choose **File > New theme...** (Ctrl+N) to pick a starter theme. They are wired to the sensors found on *your* PC.

![New theme](images/02-new-theme.png)

Pick an accent colour and a card style at the top, then **Use this theme** under the one you like.
The first group is for the 480 × 320 display (**Essentials** shows CPU, GPU, memory and drive C in large figures); under
**For monitors and desktop widgets** are **Full HD monitor** (1920 × 1080, for full screen), **Desktop sidebar** (420 × 1080, a tall
widget for a screen edge) and **Status strip** (1600 × 110).

- The starter theme replaces what is in the editor at once, without asking, and Undo cannot bring it back.
  **File > Open...** does the same. Save your changes first. Your saved theme files are not touched.
- The new theme is not saved yet ("Not saved yet" under its name). The first time you click **Save** (Ctrl+S), Glance asks
  for a name and a place; it suggests your Glance themes folder. After that, Save writes to the same file.
- Saving also makes it the theme the tray app shows. The editor does not ask before it closes, so save first.

## 3. The editor at a glance

![Editor](images/03-editor.png)

- **Top bar**: the **File** and **Help** menus, the theme's name and whether it is saved, then **Save**, **Undo** and **Redo**.
  On the right: **Show edits live** and the **Show on** buttons (see [step 8](#8-show-on-where-your-theme-appears)).
- **Left**: **Add** has a button for each widget type (Text, Sensor, Clock, Bar, Gauge, Graph, Picture, Panel).
  **More widgets...** opens the gallery of ready-made widgets. **Layers** lists the widgets on this page; the top of the list is in front.
  A group shows as a bold row with its name and the number of parts, with its parts indented under it.
- **Middle**: the page tabs, then your design in a frame like the screen it is for. Below it are the size, the **Zoom** and the
  **Preview window** button.
- **Right**: the inspector. It shows the selected widget's settings. With nothing selected it shows **Screen**: the theme's
  name, size and background. Click beside the design, or on empty space outside every group, to get back to **Screen**.
- **Status bar**: the last message on the left. On the right: where the sensors come from, what the USB display shows, and whether the tray app runs.

Glance follows Windows' light or dark mode and its accent colour. The window needs at least 1280 × 680 pixels.

![Editor in light mode](images/03-editor-light.png)

## 4. Select, move, resize and edit

![Selected widget and its settings](images/04-selected-widget.png)

- Click a widget on the stage or in **Layers** to select it. Drag it to move it, drag a handle to resize it, and use the arrow
  keys to nudge it (Shift moves 10 px).
- The inspector shows its settings: name, content, the sensor it shows, position and size, text style and colours.
  Bars, gauges and graphs also have a min and max.
- **Fonts**: pick any installed font from the **Font** list, with **Bold** and **Italic**. To use a font that is not installed,
  click **Use a font file...** and choose a `.ttf`, `.otf` or `.ttc`. The file is copied into the theme's `assets` folder when you
  save and goes into `.glance` exports, so the theme looks the same on another PC. Clear the **Font file** box to go back to the
  installed font. Bold and italic on a font file are simulated, so for a real bold style pick that style's own font file.
- **Colour thresholds** change the colour with the value (for example amber at 75 and red at 90 for temperatures).
- Widgets that came from the same ready-made widget share a **Group**. A group moves and resizes as one: click any part and an
  outline with handles appears around the whole group. Drag from anywhere inside that outline, the empty space between parts
  included, to move the group. Dragging a handle scales every part, text and thickness included
  (hold **Shift** to keep the shape). The X, Y, width and height in the inspector are the group's outline.
- **Groups in Layers**: each group is a bold row with its name and how many parts it has; its parts are indented under it.
  Click the group's row to select the whole group. Click the arrow in front of it to fold the parts away or show them again.

  ![Layers with groups, two of them folded](images/15-layers-groups.png)

- **Move one part of a group**: double-click the part on the stage, or click it in **Layers**. Only that part gets the
  handles, and a thin dotted outline shows the group it belongs to. Dragging, the handles, the arrow keys and the X and Y
  fields now change that part alone; it stays in its group. Click another part of the same group to switch to it. Press
  **Esc**, or click outside the group, to go back to the whole group. **Edit this part alone** and **Whole group** under
  **Group** in the inspector do the same. Holding **Alt** while dragging a part still works too.

  ![One part of a group selected on its own](images/16-group-part-alone.png)

- **Group and ungroup**: the button at the right end of the Layers buttons follows what is selected.
  - Ctrl+click or Shift+click two or more layers (a group's row counts as all its parts), then click **Group** or press
    **Ctrl+G**. The parts move together in the list, next to the front one.
  - Select a group, then click **Ungroup** or press **Ctrl+Shift+G**. Every part becomes a widget of its own; nothing moves.
  - Select one part on its own, then click **Take out** or press **Ctrl+Shift+G**. That part leaves its group and stays where
    it is; the rest stay grouped.
  - Right-click a row in **Layers** for the same choices. **Ctrl+Z** undoes each of them in one step.
- **Lock** a widget so it cannot be moved by accident: tick **Locked** under **Visible** in the inspector, or press **Ctrl+L**
  (that locks or unlocks the whole group, or only the part when one part is selected on its own). A locked widget shows a lock
  badge instead of handles and a lock in **Layers**; dragging it, its handles and the arrow keys leave it in place, and one
  locked part holds its whole group. An unlocked part selected on its own still moves alone. You can still select it, change it in the inspector (typing a new X or width works), or delete it.
  **Duplicate** makes an unlocked copy.
- The buttons above **Layers** bring the selected widget forward, send it backward, duplicate and delete it, then group or
  ungroup. They act on what is selected: a whole group moves past the next widget or group in the list, is duplicated as a new
  group and is deleted as a whole; a part selected on its own moves only among the parts of its group. Hover over a button to
  see what it does.
- **Undo** and **Redo** (Ctrl+Z, Ctrl+Y) cover everything, including page changes. **Help > Keyboard shortcuts** lists the rest.

## 5. Choose a sensor

Select a widget that shows a value (Sensor, Bar, Gauge or Graph), then click the button next to **Sensor** in the inspector. It reads **Choose sensor...**, or the name of the sensor already chosen.
The sensor picker opens:

![Sensor picker](images/05-sensor-picker.png)

- There are a few hundred sensors, so narrow the list. The **Group** chips (CPU, GPU, Motherboard, Memory, Storage, Drives,
  Network) and the **Type** chips (Temperature, Load, Clock, Fan, ...) filter it. The numbers say how many sensors each has on your PC.
- The search box matches names and hardware (try `fan`, `nct` or `core #3`).
- The values are live. Double-click a sensor, or select it and click **Use this sensor**.

## 6. Add widgets

Click a button under **Add** to put a new widget on the page. **Picture** asks for a file first: a picture, an animated GIF
or a video (video needs FFmpeg). A picture keeps its own size (shrunk if it is bigger than the screen); a video fills the
whole screen. To use one as a background, see [step 7](#7-pages-screen-size-and-background).

**More widgets...** has ready-made cards, gauges, rings and graphs for temperatures, utilization and system info.

![More widgets](images/06-gallery.png)

Pick an accent and a card style, filter by kind with the **Show** chips, then **Add to screen**. The widgets are wired to your
sensors and added as a group you can move or restyle. **Large** has bigger readouts for a monitor or a desktop widget (560 px
wide CPU and GPU readouts, memory, every drive, network, all cores, a big clock, and a 1600 px status strip).

Temperature widgets turn amber at 75 °C and red at 90 °C, whatever accent you picked. So on a warm PC they can look amber in the
gallery even though the accent is blue. You can change both levels, or turn them off, under **Colour thresholds** in the inspector.

## 7. Pages, screen size and background

- **Pages**: the tabs above the stage. **+** adds a page. Double-click a tab to rename it. Right-click a tab, or use the
  **...** button, to rename, duplicate or delete the page.
- With two pages or more, **Rotate pages** switches pages by itself, and **This page** sets how many seconds the page is shown.
- **Size**: click beside the design (or on empty space outside every group) to see **Screen** in the inspector. **Preset** has the usual display sizes and
  your own monitors; **Width** and **Height** set any size. Widgets keep their places when the size changes.
  The USB display is always 480 × 320: a theme of another size is shrunk to fit it, with black bars.

![Size presets](images/07-size-presets.png)

- **Background**: the **Colour** under **Screen**. For a picture, GIF or video behind everything, add a **Picture** widget.
  For a still picture, set its **X** and **Y** to 0 and its **Width** and **Height** to the screen's under **Position and size**.
  Then click **Send backward** (the down arrow above **Layers**) until it is at the bottom of the list.
  The USB display updates only about 2.5 times a second, so video looks choppy there; GIFs and small animations look better.
- **Save** (Ctrl+S) keeps your changes and makes this the theme the tray app shows (see [step 2](#2-start-from-a-theme)).

## 8. Show on: where your theme appears

The **Show on** buttons at the top right say where your theme is shown and what each output is doing.
Click one for its options.

**USB display**: the small Glance LCD. The switch turns it on or off for Glance. **Brightness** sets the backlight,
**Keep showing the page you are editing** stops the display rotating pages while you edit. **Turn the display off** turns it
black and pauses the tray app, so it stays black after you close the editor. To turn it back on, pick **Resume display** in the
tray icon's menu, or turn on **Show edits live**.

![USB display options](images/08-show-on-usb.png)

**Desktop widget**: your theme in a small window on the desktop. Turn it on with the switch, then drag it where you want it.

![Desktop widget options](images/09-show-on-widget.png)

- **Layer**: **On the desktop, behind other windows**, **Normal window**, or **Always on top of other windows**.
- **Click-through**: clicks go to the window below the widget. To move the widget while click-through is on, right-click the
  Glance tray icon, choose **Desktop widget > Move widget**, then drag it.
- The tray icon's **Desktop widget** menu has the same choices, worded a little differently (**Show widget**, **Layer**,
  **Click-through**), plus **Move widget** and **Reset position**, which puts the widget back in the middle of the main monitor.

**Full screen**: your theme on a whole monitor, or in a window you can size.

![Full screen options](images/10-show-on-full-screen.png)

- Pick **Full screen on** a monitor, **In a window**, or **Off**.
- **Open when Glance starts** opens it again whenever the tray app starts, for example after you sign in.
- F11 switches between full screen and a window. Esc closes full screen. Space shows the next page. Right-click it for a menu.

The tray app draws the desktop widget and full screen, so they stay on after you close the editor. If the tray app is not
running, turning one on starts it.

**Show edits live** shows your unsaved changes while you edit: on the USB display, and on the desktop widget and full screen
when the tray app runs. Turn it off to go back to the saved theme; **Save** keeps your changes.

## 9. No background

Under **Screen > Background**, **No background** makes the background see-through. The editor shows a checkerboard there.

![No background](images/11-no-background.png)

The desktop widget then shows your desktop through it, so only the widgets float on the desktop. The USB display and full
screen show black where the background would be.

## 10. Use Glance without a USB display

Glance works without the USB display:

1. In the setup check, click **I don't have a Glance USB display**. Glance stops looking for the display, and no driver is needed.
   (The **USB display** switch under **Show on** and **Use USB display** in the tray menu do the same.)
2. Design your theme and **Save** it.
3. Turn on **Desktop widget** or **Full screen** under **Show on**.

The tray app keeps them on after you close the editor. The installer sets it to start when you sign in.

## 11. Keep it running without the editor

Open **Help > Background service and tray app...**:

![Background service and tray app](images/12-service.png)

- **Glance service**: whether it runs, and what the display is doing. **Start the service** needs no prompt.
  **Stop the service** asks Windows for permission, because stopping it turns the display and sensors off for whoever is at the PC.
- **Tray app**: keeps your saved theme on show, even with the editor closed. The installer sets it to start when you sign in
  (turn that off in Task Manager > Startup apps). **Start the tray app** and **Stop the tray app** do it now.
- When the tray app exits or pauses, the USB display turns black. The service also turns the display off when Windows shuts down,
  restarts or goes to sleep, and when you sign out; your theme comes back after the PC wakes up.
- If Glance 0.1's "start at sign-in" task is still set up, the window offers to remove it.
- On a PC with several users, the display shows the theme of the person at the screen (the console session).
  Before anyone signs in the display stays dark.

Right-click the Glance tray icon for its menu: **Pause display**, **Use USB display**, **Desktop widget**, **Screen display**
(full screen), **Next page**, **Previous page**, **Reload theme** and **Open editor**.

## 12. Preview window

**Preview window** (below the stage) opens your theme in its own window, live, the way the outputs show it.
It works without a USB display, which is handy for demos.

![Preview window](images/13-preview-window.png)

Space or Right shows the next page, Left the previous one. F11 or a double-click switches to full screen, and Esc leaves it.

## 13. Open, import, export and share

![File menu](images/14-file-menu.png)

- **File > Open...** (Ctrl+O) opens a theme (`.json`) or a shared `.glance` file. **Open recent** lists the last themes you opened.
- **Save as...** (Ctrl+Shift+S) saves a copy under a new name.
- **Import an AIDA64 theme...** reads an `.axlcd` theme, shows a preview of the result and what was mapped, and only then imports it.
  Unknown items are skipped and listed.
- **Export to share (.glance file)...** packs a theme with its pictures, videos and fonts into one `.glance` file. Open it on another
  PC to get the same theme. You can also pass a `.glance` or `theme.json` path to `Glance.App.exe` to open it directly.

## Troubleshooting

- **The display stays black or shows nothing**: open **Help > Setup check...**. Close AIDA64 (only one program can use the display)
  and make sure the driver is libusb-win32. Check that **Show on > USB display** is switched on.
- **The display stays lit after shutting down the PC**: the Glance service turns it off when Windows shuts down, restarts, signs out or
  sleeps, and the tray app (or the editor, while it shows edits live) does too. If it is still lit, check the service log,
  `%ProgramData%\Glance\service.log`, for a line like `Windows SessionEnding: BlankAndStop`, and `runner.log` in your Glance folder
  (the tray app's log). Some PCs keep USB powered when off; turning that off in the BIOS/UEFI also works. Locking the PC or letting
  the monitor turn off does not turn the display off, and on laptops with Modern Standby it can stay lit for a while after the screen
  goes dark, until Windows really goes to sleep.
- **The display stays black after the PC wakes up**: the tray app reopens it within a few seconds, and on its own after about 30 s even if
  Windows did not report the wake-up. To bring it back at once, use **Reload theme** or **Resume display** in the tray menu. If the display
  itself did not come back, unplug and replug it. The editor (when it shows edits live without the tray app) keeps trying for about a minute.
- **The tray menu says "Another user is at the console"**: on a PC with several signed-in users, only the person at the screen
  (the console session) can use the display. Switch back to your session and it shows your theme again.
- **CPU temperature is 0 °C or sensors are missing**: the Glance service is not running (or this is a portable copy without it), or PawnIO
  is not installed. Start the service from **Help > Background service and tray app...**, or install Glance with the installer.
- **AIDA64 cannot open the display**: pause or stop the Glance tray app, and turn off **Show edits live** in the editor. The service lets
  go of the display about 20 seconds after it stops receiving pictures.
- **The desktop widget or full screen does not appear**: they are drawn by the tray app. Check the status bar says the tray app is
  running, or start it from **Help > Background service and tray app...**.
- **I can't grab the desktop widget**: click-through is on. Use **Desktop widget > Move widget** in the tray icon's menu, or turn
  click-through off under **Show on > Desktop widget**.
- **Updates look slow on the USB display**: it accepts about 2.5 full frames per second, so fast animation is not possible. Glance skips frames that did not change.
- **Colours look wrong on the USB display**: report it with your display model; Glance sends RGB565 big-endian frames, which this display family expects.
