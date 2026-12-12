# Review: custom accent colour in More widgets (widgets-custom-accent)

- **Verdict:** ready to merge. The custom colour works end to end: the editor's colour picker at the end of the accent row, the
  ring, live previews, Add to screen and the New theme templates all use one rule, and any colour stays visible. An independent
  review (a separate agent that read the code cold, with no shell) found no correctness defects. Its findings were UI cost, one
  handler that reacted to too much, one misleading sentence and test gaps. All but two nits are fixed below.
- **Scope:** `src/Glance.Core/Presets/{PresetAccents,AccentChoice}.cs` (new), `WidgetPresets.cs` (`Ctx` applies the rule and names
  its card and track colours), `src/Glance.App/Views/GalleryWindow.cs`, `src/Glance.Tests/PresetAccentTests.cs` (new). Nothing
  in the properties panel, the canvas, the number fields or saving is touched. `claude/group-typed-resize`, `claude/lock-widgets`,
  `claude/spinner-arrows` and `claude/theme-name-save-as` change none of these files. `main` is still at `073a5e9`, so no rebase was needed.
- **Build/tests:** `dotnet build src/Glance.sln -c Release`: 0 errors (warnings are the existing ones). `dotnet test src/Glance.Tests -c Release`:
  1618 passed, 0 failed (1492 existing tests + 126 new accent tests).
  Mutation check: with the lightness rule switched off (`IsReadable` returning true for dark colours), 13 accent tests failed.
- **By hand:** this worktree's `Glance.App.exe --dark --new --gallery`, Essentials template, driven with UI Automation and captured
  with PrintWindow (my own PID only; the tray app and service untouched, "Show edits live" never on). **settings.json unchanged:
  yes** (SHA-256 `2CBD0403…7E09E09` before and after each of three runs; the editor rewrites the file on close, so its time changed).
  Hex typing was not exercised by hand: UI Automation cannot focus inside the flyout, and the hex box only commits on Enter or focus
  loss. It is the picker's own code, unchanged and the same as in the properties panel. Colours were set through the palette and
  the R, G and B sliders instead.

## Choices to confirm

- **Remembered for the session, not saved.** The last accent and custom colour are kept while the editor runs (one static
  `AccentChoice`). They are not written to `settings.json`, and neither is Card style. Saving both is a small follow-up if wanted.
- **Dark colours are lightened, and the window says so.** A colour with OKLab lightness under 0.42, or within 0.15 of a preset
  track, is drawn as the same hue made just light enough, for example #121646 → #5D6AA1. The swatch keeps showing the picked colour,
  and a line under the row gives the colour used. The seven swatches, light colours and saturated ones (pure red, green, blue,
  magenta, teal) are drawn exactly as picked. The other option was to draw any colour as picked and let a black accent vanish.
- **No alpha.** The picker hides its alpha slider and alpha is dropped: the presets draw the accent opaque, on translucent tracks.
- **Only the More widgets window.** The New theme (templates) window keeps its seven swatches. It would take a few lines to give it
  the same control now (`PresetAccents.Swatches`, `AccentChoice`).

## Findings (independent review) and what was done

- **Medium M1: a drag in the spectrum rebuilt every preview about eight times a second on the UI thread, and the old preview
  bitmaps were never disposed** (`GalleryWindow.cs`, `Rebuild`, `Thumbnail`). **Fixed in part:** the coalescing timer went from
  120 to 200 ms (about five rebuilds a second), and every rebuild (and closing the window) disposes the previous previews' bitmaps
  (`ReleaseThumbnails`). The time per rebuild was not measured. In the hand test, drags through UI Automation stayed responsive,
  but a real mouse drag on a slower PC is unverified. Rendering only the changed previews at their shown size is listed as a follow-up.
- **Low L1: the re-select handler reacted to any click in the open flyout** (`handledEventsToo` on the whole picker). That would
  select the custom colour, and rebuild, on a tab switch. **Fixed:** only a click whose source is the picker's own drop-down button
  counts. Checked by hand: opening the picker and switching its tabs before any custom colour left Blue chosen.
- **Low L2: the note said "too dark to show"**, but mid greys near the track (#666666) are lightened too. **Fixed:** "This colour
  would not stand out on the dark cards and level tracks, so the widgets use a lighter shade of it (#…)."
- **Low L3: the OKLab tests compared OKLab with OKLab**, so a wrong coefficient used both ways could pass. **Fixed:**
  `OKLab_matches_known_values` (white, black, grey, red, green, blue: lightness, chroma, hue), and
  `Lightening_lands_on_real_screen_colours_that_read_back_at_their_lightness`.
- **Low L4: the "every preset" test checks only bars, gauges and graphs.** **Not changed:** the property-by-property test
  (`A_custom_accent_replaces_the_accent_everywhere_and_nothing_else`) already covers every `...Color` property of every widget in
  every preset and card style, the network arrows included.
- **Low L5: the selection rules lived in the window, untested.** **Fixed:** `AccentChoice` (Core) holds them, with five tests. The
  window only shows it.
- **Nit N1: state written to statics in several places.** Fixed by L5 (one shared `AccentChoice`).
- **Nit N2: typing the shown swatch's own colour as the first custom colour does not select the custom swatch** (no colour change, so
  no event). **Not changed:** the result is the same colour, and picking any other colour selects it.

## What I checked that held

- The accent reaches presets only through `Ctx.Accent` (bars, gauges, graphs, the network arrows); a search found no other use of
  `Options.Accent` in the preset or template code. The only derived shade is the renderer's graph-fill gradient (the accent at alpha
  110), which follows any opaque colour.
- Previews, Add to screen (`MainWindow.AddPreset` rebuilds with the same `PresetOptions`) and templates draw the same colour.
- The tracks the rule measures against are computed from the presets' own constants, so the rule follows if they change.
- Light colours: nothing is changed (White already showed that light accents need nothing); pixel tests confirm a very light fill
  still differs from its track and card.
