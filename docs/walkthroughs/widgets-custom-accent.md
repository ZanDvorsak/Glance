# A custom accent colour in More widgets: a walkthrough

This walkthrough is for a mid-level developer. It explains how the More widgets window (Add > More widgets...) got a custom colour
next to its seven accent swatches: the control, how the window keeps track of the choice, the rule that keeps any colour visible on
the presets' dark cards, where that rule sits so previews and added widgets agree, what is remembered, and what the tests check.

**The change:** branch `claude/widgets-custom-accent` on top of `main` `073a5e9` (0.4.1).
**Files:** `src/Glance.Core/Presets/{PresetAccents,AccentChoice}.cs` (new), `src/Glance.Core/Presets/WidgetPresets.cs`,
`src/Glance.App/Views/GalleryWindow.cs`, `src/Glance.Tests/PresetAccentTests.cs` (new).
**Review:** `docs/reviews/review-widgets-custom-accent.md`.

---

## 1. The request

"Allow selecting custom color in the more widgets." The window offered Blue, Green, Orange, Purple, Pink, Red and White. Picking one
recoloured the previews and the widgets that "Add to screen" puts on the page. Anything else meant adding a preset and then changing
the colour of each bar, gauge and graph by hand in the properties panel.

## 2. The control: the editor's own colour picker

The properties panel's colour rows use Avalonia's `ColorPicker` (a drop-down button that shows the colour; its flyout has a
spectrum, a palette and a components tab with hex entry). The gallery now puts the same control after the swatches:

```csharp
private readonly ColorPicker _customPicker = new() { IsAlphaEnabled = false, IsAlphaVisible = false, VerticalAlignment = VerticalAlignment.Center };
```

Two differences from the properties panel, both deliberate:

- **No alpha.** The presets draw the accent at full strength; a half-transparent bar on a half-transparent track would look like a
  lighter track. The alpha slider is hidden rather than shown disabled, and `PresetAccents.TryRead` drops alpha anyway.
- **A ring.** The picker sits in a `Border` that gets the same 2 px `Glance.Text1` ring as a chosen swatch.

The colour is turned into text with `ColorText.ToHex`, never `Color.ToString()`: that is the "named colours" fix the properties panel
already has (Avalonia writes `White` instead of `#FFFFFFFF` for named colours, and the renderer used to drop names).

The picker's drop-down button comes from its template, so the accessible name ("Custom colour", ", chosen" when it is the accent)
and the tooltip are set on that button once the template is applied (`TemplateApplied`). Without that, screen readers and UI
Automation saw an unnamed button.

## 3. Selection state

The choice lives in `AccentChoice` (Core, so it is tested) rather than in one accent string in the window:

```csharp
public string Preset { get; }      // the last swatch picked
public string? Custom { get; }     // the custom colour, null until one is picked
public bool UseCustom { get; }     // which of the two is the accent
public string Accent => UseCustom && Custom is not null ? Custom : Preset;
```

A plain string was enough while every accent was a swatch. With a custom colour it cannot tell "the custom colour happens to equal
Blue" from "Blue is chosen", and it would forget the custom colour as soon as a swatch was clicked. `PickSwatch`, `PickCustom` and
`ReuseCustom` each return whether the accent changed, so the window redraws the previews only when it did; it always updates the
marks, because the ring can move without the colour changing.

- **A swatch click** picks the swatch, updates the marks and rebuilds the previews.
- **A colour change in the picker** makes it the custom colour and the accent, updates the marks at once and starts `_recolour`, a
  200 ms `DispatcherTimer`. Dragging across the spectrum sends dozens of changes a second, and a rebuild renders and PNG-encodes every
  preview on the UI thread; the timer turns that into about five rebuilds a second, which still looks live. Each rebuild frees the
  previous previews' bitmaps (`ReleaseThumbnails`), so a long drag does not pile up native memory.
- **Opening the picker again** while a swatch is chosen brings the custom colour back (`ReuseCustom`, from a `Button.ClickEvent`
  handler with `handledEventsToo`, because the drop-down button handles its own click). Only the picker's own drop-down button counts:
  clicks inside the open flyout (its tabs, the RGB/HSV switch) bubble up to the picker too and must not select anything. Before any
  custom colour exists, opening it changes nothing: the picker starts from the chosen swatch's colour (`PickerColour`), and only a
  change makes it the accent.

The swatches used to be thrown away and rebuilt on every click (`BuildAccentChips` cleared the panel). That would now remove the
picker from the tree while its flyout is open and close it mid-drag, so the row is built once and `ShowAccent()` updates borders,
names and the picker's colour in place. `_syncingPicker` stops `ShowAccent`'s own write to `_customPicker.Color` from counting as a
user's pick.

## 4. Keeping any colour visible

### What the accent touches

`Ctx` (in `WidgetPresets.cs`) is where every preset gets its colours. The accent reaches:

| Where | Drawn on |
|---|---|
| bars (`Ctx.Bar`, `Instrument.Bar`) | a track: `#33FFFFFF` over the card, or `#FF1F2630` in the Large presets |
| gauges and rings (`Ctx.Gauge`) | the same `#33FFFFFF` track |
| graph lines (`Ctx.Graph`, `Instrument.Graph`) | the card, with a faint `#22FFFFFF` grid |
| graph fill (small presets, `FillArea`) | the renderer's gradient, the accent at alpha 110 fading to 0 |
| the network card's arrows | the card |

Nothing else is derived from the accent: tracks, cards, labels, values and the amber and red warning colours are fixed. The only
derived shade is the graph fill gradient, which is made in the renderer from whatever colour the graph has, so it follows any
opaque accent.

White is a swatch and needs no special handling: it is light, the screens are dark, and a white fill stands out from the grey track.
That is the rule followed here: light colours are used as chosen. The problem is the other end. A black, navy or dark brown accent
disappears into a near-black card, and a mid grey close to the track's grey gives a bar you cannot see against its track.

### The rule

`PresetAccents.IsReadable` asks two things, in OKLab (a perceptual colour space; lightness 0..1, distance about 0.02 is just
noticeable):

1. **Lightness at least 0.42** (`MinLightness`), so it shows on a near-black screen.
2. **Distance at least 0.15 from every track** (`MinTrackDistance`), so a fill stands out from the track it fills.

The tracks are worked out from the same constants the presets use (`Ctx.TrackColor` over `Ctx.SolidPanel`, over `Ctx.GlassPanel` on
black, and `Instrument.TrackColor`), so the rule follows them if the cards change. The lightest is `#33FFFFFF` on the solid card,
which composites to `#454951`.

OKLab rather than the WCAG contrast ratio the editor's own accent uses (`AccentPalette.Text`): WCAG luminance ignores colourfulness,
so it calls pure red (#FF0000) and pure blue too dim on a grey track and would have pushed them towards pink and lavender. A
saturated colour is easy to see against grey; OKLab distance counts that. With these thresholds the seven swatches, pure red,
green, blue, magenta, teal and every light colour are drawn exactly as chosen.

### Lightening

When a colour fails, `PresetAccents.Lighten` raises its OKLab lightness in 0.005 steps, keeping its hue and as much of its chroma as
fits in sRGB at that lightness (a binary search on the chroma when it does not fit), and stops at the first readable colour. Some
results:

| Chosen | Drawn |
|---|---|
| #121646 (dark navy) | #5D6AA1 |
| #000080 (navy) | #143FB1 |
| #400000 (dark red) | #965046 |
| #3B1F0A (dark brown) | #896751 |
| #000000, #555555 | #737373 |

The first version mixed towards white in sRGB instead. That washes colours out: the dark navy became a grey (#6E718E), which is
"readable" but not "a lighter shade of my colour". Keeping hue and chroma in OKLab fixed that.

The window tells the user when this happens, under the accent row: "This colour would not stand out on the dark cards and level
tracks, so the widgets use a lighter shade of it (#5D6AA1)." (Not "too dark": a mid grey such as #666666 is lightened because it
matches the track, not because it is dark.) The custom swatch keeps showing the colour they picked.

### Where the rule is applied

In one place, `Ctx`'s constructor:

```csharp
Accent = PresetAccents.Readable(options.Accent);
```

`PresetOptions.Accent` stays whatever the window passes. Every preset reads `c.Accent`, so the gallery previews, the widgets "Add to
screen" creates (`MainWindow.AddPreset` builds the preset again with the same options) and the New theme templates all draw the
same colour. The templates window has no custom colour yet; its swatches pass through unchanged.

## 5. What is remembered

The last accent (swatch or custom) and the last custom colour are kept in one static `AccentChoice` for as long as the editor runs. Closing and
opening More widgets again shows the same accent; after picking a swatch, the custom colour is still one click away.

They are not saved in `settings.json`. Reasons: the request was about choosing a colour, not keeping it; settings writes go through
`AppSettings` and the tray's watcher, which other branches are changing at the moment; and the Card style choice is not saved
either, so saving only the accent would be an odd half. Saving both is a small follow-up if the user wants it.

## 6. Tests

`PresetAccentTests` (126 cases, next to the existing preset tests):

- **The rule:** the seven swatches are readable and unchanged; light and saturated colours are unchanged; dark colours and greys
  like the track are lightened, become readable, and are no lighter than a grey needs to be; lightened colours keep their hue
  (within 6 degrees) and at least 75 % of their chroma; a grey stays grey; 4000 random colours (any alpha) all come out opaque
  and readable, and readable ones unchanged.
- **OKLab itself:** known reference values for white, black, grey, red, green and blue (lightness, chroma, hue), so a wrong
  coefficient cannot hide behind tests that only compare OKLab with OKLab.
- **The window's choice** (`AccentChoice`): starts on Blue with no custom colour; a custom colour becomes the accent, survives a
  swatch pick and comes back with `ReuseCustom`; the picker starts from the swatch; only a real change of colour asks for a redraw;
  `Lightened` is true only for a custom colour the presets lighten.
- **Reading colours:** alpha dropped, `#abc`, lower case and colour names accepted, garbage gives the default accent.
- **Everywhere and nothing else:** for every preset, every card style and four custom colours (light, dark, grey, lime), each
  widget's colour properties (found by reflection, so a new `...Color` property is covered) equal the default-accent build's
  values, except where that build had the accent, which must now be the drawn custom colour. This is the check that the accent
  reaches every place it used to and nothing else changed.
- **Templates:** bars, gauges and graphs in every template take the drawn accent.
- **On the screen:** pixel checks on real renders: a bar's fill stands out from its track and its card for black, navy, grey and
  very light accents on solid, glass and no card; a graph line in the drawn accent exists and stands out from its card.

A mutation check (the lightness rule switched off) failed 13 of the accent tests (before the review added more).

## 7. How it was checked by hand

The worktree's editor was started with `--dark --new --gallery`, the Essentials template chosen in New theme, and the window driven
with UI Automation (no mouse or keyboard input). A palette colour (#FFB900) became the accent with the ring on the picker and the
previews recoloured; Blue then took the ring; opening the picker again brought the custom colour back; "Add CPU temperature gauge"
put a gauge in #FFB900 on the template's page; dark navy (#121646, set with the R, G and B sliders) showed the note and previews in
#5D6AA1; closing and reopening More widgets kept the custom colour chosen. After the review fixes it was run again: opening the
picker and switching its tabs before any custom colour left Blue chosen; a custom colour, then Green, then opening the picker
again gave "Custom colour, chosen"; the note showed its new text. `settings.json` had the same SHA-256 before and after every run
(the editor rewrites it on close, so its time changes, not its content). Typing in the hex box could not be driven this way
(UI Automation cannot focus inside the flyout and the box commits on Enter or focus loss), so hex entry was not exercised by
hand; it is the picker's own, unchanged code, the same as in the properties panel.

## 8. What could be better

- **The templates window** has its own copy of the seven swatches and no custom colour. `PresetAccents.Swatches` is ready for it.
- **Card style** and the accent could be saved in settings if the user wants them to survive a restart.
- **Rebuilds** still render every preview on the UI thread, and the time per rebuild was not measured. Rendering only the previews
  that change colour, at their shown size, or off the UI thread would make a drag cheaper.
- **A user's own background.** With "No card" on a light background image, the rule (made for dark cards) can still leave a light
  accent hard to see. The presets assume a dark screen throughout.
