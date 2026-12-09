# Large presets and starter themes

Premade widgets and starter themes for monitors and desktop widgets, plus a readable four-card theme for the USB display.
Code: `Core/Presets/LargePresets.cs` (`Instrument`, the Large and summary presets), `ThemeTemplates.cs` (the new themes),
`PreviewSizing.cs` (how big the gallery and the templates window show them). Tests: `Tests/LargePresetTests.cs`.

Renders in `docs/design/large-presets/`, drawn by the Core renderer on the fake typical PC with drives C, D and E
(`LargePresetTests.Render_the_new_presets_and_themes`; set `GLANCE_RENDER_DIR`, and `GLANCE_RENDER_PANEL=None` for the
card-less look). `window-*.png` are PrintWindow captures of the editor's gallery (Large) and templates window, with this PC's real sensors.

## Look: an instrument panel
The numbers carry the design; everything else steps back.

| Token | Value | Used for |
|---|---|---|
| Number face | Bahnschrift, regular weight | Sensor values, clocks, drive letters |
| Label face | Segoe UI, 15 px (14 in narrow readouts, 12 for core numbers) | Headings and row labels, sentence case |
| Background | `#FF000000` | Every new theme |
| Label colour | `#FF8B95A7` muted steel | Labels, the date, "of 930 GB", "12,0 GB free" |
| Value colour | `#FFF2F4F7` | Numbers |
| Track | `#FF1F2630` | Bar tracks, graph grid lines, the strip's hairlines |
| Accent | the gallery's accent (`PresetOptions.Accent`) | Bar fills and graph lines |
| Bars | 6 px, fully rounded; core bars at most 14 px wide | |
| Graphs | 2 px line, 120 s history, no fill (`Widget.FillArea = false`) | |
| Thresholds | temperatures 75/90, loads 80/95, video memory and drives 85/95 | as the existing presets |

- **Bahnschrift** is the DIN-style face that ships with Windows 10 and later. Where it is missing, Skia's Windows font manager
  hands back its default face (Segoe UI), so the numbers stay legible, only narrower. A test checks that a missing family draws
  exactly like the default face and that Bahnschrift, when installed, is really used. The renderer has no fallback hook of its own,
  and none was added: comparing the returned family name would break legacy names such as "Segoe UI Semibold" in imported themes.
- **Baselines.** Text widgets are placed by their top edge, so mixed sizes never line up by eye. `Instrument` places text by its
  baseline instead, from measured metrics (Bahnschrift: baseline 0.794 em below the top, capitals 0.71 em; Segoe UI: 1.079 and 0.70).
  A card's heading has its capitals at the padding; the readouts' first row lines up with the heading, their third row sits on the
  hero temperature's baseline; the strip's label and value are centred as one block.
- **No gradients.** Graphs used to always shade the area under the line with a fading gradient. `Widget.FillArea` (default on, so
  saved themes are unchanged; the property panel shows it as "Fill under the line") lets the large presets draw the line alone.
- **Card style** follows the gallery like every other preset: Glass, Solid, or None (the widgets sit straight on the black background).
- Units come from the sensors: the CPU clock is shown in GHz (`0.00`), the GPU clock in MHz, network in MB/s (`0.00`).
  Decimal separators follow the PC's culture, as everywhere in Glance.

## Presets
Category **Large** (gallery order), laid out from (0,0) at 560 px wide unless noted:

| Preset | Size | Contents |
|---|---|---|
| CPU readout | 560 × 260 | temperature (100 px), load, clock, package power, 2-minute load graph |
| GPU readout | 560 × 260 | the same with video memory (GB when the GPU reports "GPU Memory Used", else %) |
| Memory | 560 × 160 | memory and video memory: GB in use, % on the heading line, bar, GB free |
| Drives | 560 × (50 + 64 per row) | one row per fixed drive from `/drive/<letter>/...`, letter, used "of" total, fill bar; at most 6 |
| Network | 560 × 200 | download and upload in MB/s, each with a graph |
| All cores | 560 × 220 | one vertical bar per `CpuCoreLoads` core; width = 40% of the slot, 3 to 14 px; numbers while a slot is 22 px or more |
| Status strip | 1600 × 110 | CPU temperature and load, GPU temperature and load, memory %, drive C %, download, date and time |
| Big clock | 560 × 220 | time (150 px, 190 px from a 360 px slot; 72 px narrow) and date, centred as one block |

Category **Overview** gets four **summary** cards (216 × 136) for the 480 × 320 display: CPU and GPU (temperature large, load on the
heading line), memory (% large, GB used), drive (% large, GB free). The second reading sits on the heading line because two large
numbers side by side collided on a 216 px card.

**"Used of total" for memory.** LibreHardwareMonitor reports memory used and available, not a total, and a widget cannot add two
sensors, so memory shows GB used and GB free (video memory the same, from "GPU Memory Free"). Drives have a total sensor and show "of".

**Resizing (`PresetFit`).** Templates may pass a slot: a width (360 px or more) and optionally a height. Below 500 px the presets
switch to narrow metrics (18 px padding, smaller numbers). A height stretches a card to fill the slot without shrinking it: the
readout and network graphs and the core bars grow, the memory bar and the date stay on the bottom line. For drives the height is a
limit: only as many drives as fit are shown. From 1200 px wide the drives preset puts three drives on a row, on the same columns as
three 560 px cards above it.

Missing sensors degrade like the existing presets: the value shows `--`, the widget keeps an empty sensor id, and the name goes into
`Missing` (the gallery lists it). Optional extras (GB of video memory, GB free) are simply left out when the sensor is not there.
Without drive sensors the drives preset shows one placeholder row for C; without per-core sensors the cores preset shows one empty track.

## Starter themes
Order in the templates window: the existing six display themes, then **Essentials** before **Blank**, then the monitor themes.

| Theme | Size | Layout |
|---|---|---|
| Essentials | 480 × 320 | the four summary cards, 2 × 2, 16 px margins and gutters |
| Full HD monitor | 1920 × 1080 | three 560 px columns, 80 px margins all round, 40 px gutters; drives across the full width at the bottom (three per row); row 2 cores, memory, network at 240 px; row 1 CPU, GPU and clock take the rest (486 px with up to three drives, 422 px with four to six) |
| Desktop sidebar | 420 × 1080 | narrow (388 px) clock, CPU, GPU, memory, network, then as many drives as fit; 16 px margins, 10 px gaps, the bottom 48 px left free for a taskbar (a desktop-layer widget sits behind it). `ThemeTemplates.Sidebar` builds it at other widths from 392 px |
| Status strip | 1600 × 110 | the strip preset alone |

All four use the black background and compose from presets with `Composer.Add`, so each card is one group in the editor.
The sidebar fits three drives; with more, the rest are left out (the full drives preset can still be added from the gallery).

## Previews
- **Gallery:** a preset up to 280 px wide keeps the 300 px card; up to 600 px gets half a row (456 px, two side by side, a 560 px
  preset at about 73 %); wider gets the whole row (the strip, at about 55 %). Before, everything was squeezed into 252 px (45 % for
  the 560 px presets, 16 % for the strip).
- **Templates window:** two groups, "For the Glance display" and "For monitors and desktop widgets". Full HD spans two columns
  (636 × 358 preview), the strip the whole row, the sidebar keeps one column with a 400 px tall preview. Each card says its size and
  page count ("1920 × 1080, 1 page").
- The span rules are in `PreviewSizing` (Core, tested); the windows only apply them.

## Not covered
- Looked at on renders and window captures only: not on a real 1920 × 1080 full-screen display or a desktop widget at a screen edge.
- Previews are rendered at 1:1 and shown at the window's scale, as before; on a high-DPI screen they are as soft as the other cards.
