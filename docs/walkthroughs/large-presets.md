# Large presets and starter themes for monitors: a walkthrough

This walkthrough is for a mid-level developer. It explains how Glance got premade widgets and starter themes for big screens
(a 1920 × 1080 monitor in full screen, a tall desktop widget, a 1600 px strip) next to the ones made for the 480 × 320 USB display:
how a preset is built, how text of different sizes is made to line up, how one preset serves a wide card and a narrow column, how
the previews stay readable, and what the tests check. It ends with what the review found and five ways the change could be better.

**The change:** branch `claude/large-presets` on top of `main` `cc02276` (0.3.1).
**Files:** `src/Glance.Core/Presets/{LargePresets,PreviewSizing,WidgetPresets,ThemeTemplates}.cs`, `src/Glance.Core/Themes/{Widget,ThemeRenderer}.cs`,
`src/Glance.App/Views/{GalleryWindow,TemplatesWindow,PropertiesPanel}.cs`, `src/Glance.Tests/{LargePresetTests,PresetTests,TestSupport}.cs`,
`docs/design/large-presets.md` and its renders, `docs/TUTORIAL.md`, `AGENTS.md`.
**Independent review:** `docs/reviews/review-large-presets.md`. For the big picture (renderer, presets, templates) read `docs/WALKTHROUGH.md`, section 4.12.

---

## 1. The problem

Glance started as a designer for a small USB LCD, and every premade widget showed it: a temperature card is 210 × 96 px with an
all-caps 13 px label. Since the desktop widget and the full-screen display arrived (CR2, CR3), the same themes run on monitors. A
210 px card on a 1920 px screen is a postage stamp, and scaling it up only makes a blurry postage stamp.

The user asked for premade widgets made for big screens, and for whole starter themes with the classic readings (CPU and GPU
temperature and load, memory, disk). The approved look was an instrument panel: big numbers in Bahnschrift, quiet labels, thin bars
and graphs, true black, no gradients.

## 2. How a preset is built

A preset is a function from "the sensors on this PC" to "widgets laid out from (0,0)". The builder gets a `Ctx`, which finds sensors and
records the ones it could not find:

```csharp
P("cpu-temp-card", "CPU temperature", "Temperature", "...", c => TempCard(c, "CPU", "TCPU", "CPU temperature")),
```

`c.Sensor("TCPU", ...)` resolves an AIDA64-style code through `AidaSensorMap` and returns `(id, multiplier)`; a miss adds the name to
`c.Missing` and returns an empty id, so the widget shows `--` and the gallery says "No sensor found for: ...". `c.Done(w, h, widgets...)`
packages the result. A template (`ThemeTemplate`) is a function that calls `Composer.Add(page, presetId, x, y)` for each card; `Add`
offsets the widgets and gives them one `Group` so they move together in the editor.

The new presets keep that shape. They live in `LargePresets.cs`, a second part of the now `partial` `PresetLibrary`, and the list is
`Small().Concat(Compact()).Concat(Large())`, so the existing order and ids are untouched.

## 3. The instrument look, in one place

`Instrument` (internal, in `LargePresets.cs`) holds the tokens and the small builders every new preset uses:

```csharp
public const string NumberFont = "Bahnschrift";
public const string LabelColor = "#FF8B95A7", ValueColor = "#FFF2F4F7", TrackColor = "#FF1F2630", Background = "#FF000000";

public static Widget Number(string name, (string id, double mult) s, double x, double baseline, double size, string unit, ...) =>
    new() { Kind = WidgetKind.Sensor, ..., Y = Math.Round(baseline - NumberAscent * size, 1), FontFamily = NumberFont, ... };
```

Bars and graphs are made by the existing `Ctx.Bar`/`Ctx.Graph` (so they take the accent) and then get the thin track and, for graphs,
`FillArea = false`.

### Placing text by its baseline
A text widget's `Y` is the top of its line box (`ThemeRenderer.DrawText`: `baseline = Y - ascent`). Line boxes differ by font: Segoe UI
has a tall ascent (1.079 em) and Bahnschrift a short one (0.794 em). Put a 15 px label and a 26 px number at the same `Y` and their
letters do not sit on one line. The first renders showed exactly that: the CPU label crowded the hero number, and rows drifted.

So the builders take a **baseline**, not a top, and convert with measured metrics (a throwaway test printed `SKFont.Metrics`):

| | ascent (baseline below Y) | cap height |
|---|---|---|
| Bahnschrift | 0.794 em | 0.71 em |
| Segoe UI | 1.079 em | 0.70 em |

With that, layout reads like a typographer's grid. In the readouts:

```csharp
double head = BaselineFor(p, LabelSize, LabelCap);                // heading capitals start at the padding
double heroBase = BaselineFor(head + 18, hero);                   // hero capitals 18 px under the heading
double first = BaselineFor(p, row), step = (heroBase - first) / 2;
// row 1 lines up with the heading, row 3 sits on the hero's baseline; the GPU's row 4 continues the rhythm
```

`Label` and `Number` both take that baseline, so "Load" and "40%" share a line whatever their sizes.

### Fonts that are not there
Bahnschrift ships with Windows 10 and later. If it is missing, `SKTypeface.FromFamilyName` on Windows returns the font manager's
default face (Segoe UI), so numbers still draw, just narrower. The test `Bahnschrift_draws_the_numbers_and_a_missing_font_falls_back_to_the_default_face`
renders the same text in a made-up family and in `SKTypeface.Default.FamilyName` and checks the ink is identical. A renderer-level
fallback that compares family names was considered and rejected: legacy names like "Segoe UI Semibold" in imported AIDA themes come back
with the family "Segoe UI" and would have been replaced.

### No gradients
`DrawGraph` always shaded the area under the line with a fading gradient. A new `Widget.FillArea` (default `true`) wraps that block;
the property panel shows it as "Fill under the line". Because the default is on and `System.Text.Json` keeps the initializer when the
property is absent, saved themes draw exactly as before (a test removes the property from a snapshot and checks it reads `true`).

## 4. One preset, several slots

A sidebar 420 px wide cannot use 560 px cards, and a row of cards in a 1080 px grid wants equal heights. Rather than separate narrow
presets, a preset can take a **slot**:

```csharp
internal readonly record struct PresetFit(double Width, double? Height = null);
internal PresetResult Build(IReadOnlyList<SensorInfo> sensors, PresetOptions options, PresetFit? fit);   // the public Build passes null
```

- **Width.** Under 500 px a preset switches to narrow metrics (18 px padding, a 68 px hero instead of 100, 14 px row labels).
- **Height.** Stretchable cards fill it but never shrink below their own height (`Stretch(natural, slot)`). Contents are anchored so
  stretching looks intended: the readout's graph starts under the GPU's fourth row in both readouts (so CPU and GPU graphs line up side
  by side) and grows down; the memory bar and "GB free" stay on the bottom line; the clock centres the time and date as one block and uses larger figures from a 360 px slot.
- **Drives** treat the height as a limit: `floor((height - top) / rowHeight)` rows. From 1200 px wide they put three drives on a row on the
  same 560 px columns as the cards above, which is how the Full HD theme gets a full-width drives band.

The `Composer.Add` overload returns the `PresetResult`, so the sidebar can stack cards and hand the drives the rest:

```csharp
foreach (var id in new[] { "large-clock", "large-cpu", "large-gpu", "large-memory", "large-network" })
    y += c.Add(p, id, m, y, fit).Height + g;
c.Add(p, "large-drives", m, y, fit with { Height = t.Height - m - y });   // as many drives as still fit
```

## 5. The themes

- **Essentials (480 × 320)** is four new 216 × 136 summary cards, 2 × 2. The first version put a second large-ish number next to the
  big one; in the render "60%" ran into "20,0 GB". The second reading moved to the heading line as a short phrase ("40% load",
  "20,0 GB used", "400 GB free"), which leaves the big number the whole width.
- **Full HD monitor** first stacked cards per column. The render was ragged, with an empty bottom third. It became two rows of equal
  height (300 and 240 px) with the drives across the full width, centred vertically; that still left about 170 px of black above and
  below, and a clock card with the time at the top and the date at the bottom. Now the grid fills the screen inside an 80 px margin all
  round: the drives sit on the bottom margin, the second row is 240 px, and the readouts and clock take the rest (486 px with up to
  three drives). The readouts' graphs grow into it, and the clock is one centred block in 190 px figures.
- **Desktop sidebar** stacks narrow versions with 10 px gaps and leaves the bottom 48 px free for a taskbar (see section 8). The narrow
  clock, readouts and network were trimmed so three drives still fit. `ThemeTemplates.Sidebar(c, width)` builds it at other widths.
- **Status strip** is the 1600 × 110 preset alone: seven label-over-value cells on a 176 px grid, hairlines after the CPU pair and the GPU pair, the date over the time on the right.

## 6. Previews that stay readable

The gallery put every preset in a 300 px card: a 560 px preset showed at 45 %, the strip at 16 %. The templates window drew every
theme into a fixed 300 × 200 box: Full HD at 16 %, the sidebar 78 px wide.

`PreviewSizing` (Core, tested) now decides the size, and the windows only apply it:

- Gallery: up to 280 px wide, the usual card; up to 600 px, half a row (456 px, two side by side, about 73 %); wider, the whole row.
  A first attempt gave 560 px presets a two-column card at 100 %; the capture showed one card per row and half the window empty, so the
  half-row size won. A whole-row card uses `MaxWidth` instead of `Width`, so a narrow window shrinks it instead of cutting it off.
- Templates: two headed groups, "For the Glance display" and "For monitors and desktop widgets" (a `StackPanel` of heading plus
  `WrapPanel` per group, because a `WrapPanel` cannot force a line break). Full HD spans two columns, the strip the whole row, the sidebar
  gets a 400 px tall preview. Each card says its size and page count.

## 7. Tests

`LargePresetTests` and `LargeTemplateTests` (about 80 cases with the theory rows):

- sizes as agreed; every new preset and template builds on `Fake.Typical()` and on an empty sensor list, reports nothing missing on the
  typical PC, and keeps every widget inside its own bounds. Text sizes itself, so a render test checks `LastBounds` of every text,
  number and clock against the preset and the theme.
- the look as rules: numbers in Bahnschrift, labels muted and not all-caps, no middle dots, accent fills on the track colour, graphs with
  `FillArea` off and 120 s of history, the 75/90 and 80/95 thresholds, the card following `PanelStyle`.
- drives: one row per drive, in letter order, capped at six, fewer when the slot is short, one placeholder row without drives; cores:
  bars narrow from 8 to 32 cores and never overlap; video memory in GB or, without that sensor, in percent.
- templates: their sizes, black background, groups that do not overlap and keep a margin, the sidebar fitting its drives.
- `FillArea`: a pixel test (no ink under the line with it off) and old JSON without the property.
- `PreviewSizing`: spans, card widths, preview boxes, captions.

`Fake.Typical()` gained NVIDIA's three "GPU Memory" sensors (free, used, total, in MB), as LibreHardwareMonitor reports them.

`Render_the_new_presets_and_themes` is not a check: with `GLANCE_RENDER_DIR` set it writes every preset and theme as a PNG with
pre-filled graphs. That is how the renders in `docs/design/large-presets/` were made, and how each layout was iterated.

## 8. What the review found

A separate agent reviewed the branch without changing code (`docs/reviews/review-large-presets.md`). It built and ran everything,
probed extreme values (three-digit temperatures, 64 cores, eight 18 000 GB drives, 1182 MB/s) in eight cultures without finding an
overlap, and ran mutation checks. One medium finding and a handful of gaps:

- **M1, the taskbar.** The sidebar filled its 1080 px to 16 px above the bottom. A desktop-layer widget sits *behind* the taskbar, so on
  a 1080p monitor the third drive was hidden. Nothing in the renders shows that: they have no taskbar. The fix leaves 48 px free
  (`SidebarTaskbar`) and trims the narrow cards so three drives still fit; a test checks that no widget reaches the taskbar space.
- **L1, L2: tests that did not bite.** Making the drives one column, or turning off stretching, still passed every test except one. The
  layout rules that made the Full HD theme look right (three drives per row on the card columns, one height per row) had no test of
  their own. Both have one now.
- **L3: a test that tested nothing.** The "old file without `FillArea`" step removed `"FillArea":true,` from an indented snapshot that
  says `"FillArea": true,`. The replace did nothing and the assert passed whatever the default was. It now uses a regex and asserts the
  property is gone first. Worth remembering: a test that edits JSON should check its edit happened.
- **L5: previews drawn at full size.** Every accent click drew all ten templates at their own size and PNG-encoded them on the UI thread,
  about 170 ms. Previews are now drawn at the size of their box.
- **L6: a width parameter.** The sidebar is now `Sidebar(c, width)` and is tested at 392, 420 and 480 px.
- **L4 stays open.** An idle network reads "0,00 MB/s". KB/s would show idle traffic but turns 1 Gbit/s into six digits that do not fit;
  the right fix is an automatic unit in the renderer.
- Nits: the drive summary now prefers drive C as the Essentials description promised, the sidebar test asserts exactly three drives,
  and "All cores" says it stops at 32.

## 9. Self-review: five ways to improve the change

1. **An automatic unit for speeds.** The review's L4 is real: MB/s hides small traffic and KB/s overflows on fast links. A `Unit = "auto"`
   in the renderer (B/s, KB/s, MB/s by size, with a stable width) would fix the Large presets and the old network presets together.
2. **Measure fonts instead of hard-coding them.** `Instrument` uses measured constants for Bahnschrift and Segoe UI. If the fallback
   face is drawn, the constants are slightly wrong. Reading `SKFont.Metrics` once at start would make baseline placement exact for any face.
3. **The taskbar is a guess.** 48 px is Windows 11 at 100 %. The tray app knows the real work area; a desktop widget could be placed so its
   bottom sits on the work area instead of the template guessing. That belongs in `WidgetController`, not in a template.
4. **Previews off the UI thread.** Drawing at box size cut the cost, but building ten themes still happens on the UI thread on each click.
   Building and drawing on a worker and posting the bitmaps back, as the gallery could too, would make the window feel instant.
5. **Fewer magic numbers in templates.** Full HD and the sidebar compute their grids by hand (margins, gutters, row heights). A small
   `Grid` helper in `Composer` (columns, gutter, rows that take the rest) would make a future 2560 × 1440 or 1280 × 720 theme a few lines
   and give the "fills the screen" test a single place to check.
