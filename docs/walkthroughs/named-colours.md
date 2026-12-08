# Named colours: a walkthrough of the "white background turns black" fix

This walkthrough is for a mid-level developer. It explains why picking pure white in the editor's colour picker made the screen go black,
why every colour field had the same bug, and how a small Core helper fixed both the editor (what it writes) and the renderer (what it reads).
It covers how Avalonia and SkiaSharp turn colours into text, the fix, the tests, and five ways the change could be better.

**The change:** branch `claude/fix-named-colours`, commits `ac49808` (fix) and the review-fix commit after it, on top of `main` `ba74b0c`.
**Files:** `src/Glance.Core/Themes/ColorText.cs` (new), `src/Glance.Core/Themes/ThemeRenderer.cs` (one line),
`src/Glance.App/Views/PropertiesPanel.cs` (one line), `src/Glance.Tests/NamedColourTests.cs` (new).
**Independent review:** `docs/reviews/review-named-colours.md`. For the big picture (theme model, renderer, property editor) read
`docs/WALKTHROUGH.md`.

---

## 1. The problem

The user's report: in the editor's colour picker, white with the opacity slider pushed all the way to the top makes the screen go black.
White at 99 % opacity looked fine. So did any colour that was not exactly a "named" one.

A theme stores every colour as **text** in `theme.json`: `Widget.Color`, `BackColor`, `TextColor`, `WarnColor`, `CritColor` and
`Theme.BackgroundColor`. Two libraries touch that text:

- The **editor** (Avalonia) writes it when you drag the picker: `PropertiesPanel.ColorRow` stored `cp.Color.ToString()`.
- The **renderer** (SkiaSharp, in `Glance.Core`) reads it every frame: `ThemeRenderer.Parse` called `SKColor.TryParse`, and when that failed it
  used a fallback colour. For the screen background the fallback is black: `canvas.Clear(Parse(bg, SKColors.Black))`.

The two libraries do not agree on the format.

## 2. How the two libraries spell a colour

| Colour | Avalonia `Color.ToString()` | `SKColor.TryParse` reads it? |
|---|---|---|
| `#FFFFFFFF` (white, full alpha) | `White` | no → fallback |
| `#FEFFFFFF` (white, alpha 254) | `#feffffff` | yes |
| `#FFFF0000` | `Red` | no → fallback |
| `#FF123456` | `#ff123456` | yes |

- Avalonia's `Color.ToString()` first looks the colour up in its known colours (`KnownColors`, the 141 CSS/.NET names). If the whole ARGB value
  matches one, it returns the **name**. Only full-alpha colours (and `Transparent`) can match, which is why "opacity all the way up" mattered.
- `SKColor.TryParse` reads only hex: `#rgb`, `#argb`, `#rrggbb`, `#aarrggbb`. It knows nothing about names, so `"White"` fails.
- The renderer never reported the failure. It silently drew the fallback: black for the background, white for most widget colours,
  black for a panel, grey for a track, and the built-in amber/red for warn/critical colours.

So the bug hit every colour field, not only the background. It just showed most clearly there, because white turned into its opposite.

## 3. The fix, at both ends

Fixing only the editor would leave themes the user has **already saved** with `"White"` broken. Fixing only the renderer would keep the editor
writing a format nobody else expects. So both ends now go through one Core helper.

**`Glance.Core.Themes.ColorText`** (new, about 40 lines):

```csharp
public static bool TryParse(string? text, out SKColor color)
{
    color = default;
    if (string.IsNullOrWhiteSpace(text)) return false;
    if (SKColor.TryParse(text, out color)) return true;      // hex, exactly as before
    return Names.TryGetValue(text.Trim(), out color);        // then a colour name, case ignored
}
public static SKColor Parse(string? text, SKColor fallback) => TryParse(text, out var c) ? c : fallback;
public static string ToHex(byte a, byte r, byte g, byte b) => /* always "#AARRGGBB" */;
```

- **Hex first.** Every theme Glance writes is hex, so the render hot path (one `Parse` per colour per widget per frame) takes the same branch as
  before. The name lookup runs only when hex fails.
- **Names come from `SKColors`.** Its public static fields are the same .NET/CSS colour set Avalonia writes. They are read once by reflection into a
  case-insensitive dictionary (a static readonly field, so the runtime makes its initialisation thread-safe). `SKColors.Empty` is left out,
  because it is a field but not a colour name.
- **One value is corrected.** A probe against the built Avalonia 12 and SkiaSharp DLLs checked all 141 names Avalonia writes. All exist in
  `SKColors`, but `DarkSeaGreen` differs: SkiaSharp has `#8FBC8B` (an old .NET slip), while Avalonia and CSS use `#8FBC8F`. The dictionary uses
  the Avalonia value, because that is the colour the user picked.
- **`ToHex` always writes eight hex digits**, upper case, like the defaults in `Theme.cs` (`"#FF000000"`) and the AIDA64 importer.

**Renderer** (`ThemeRenderer.cs`, one line):

```csharp
-    private static SKColor Parse(string s, SKColor fallback) => SKColor.TryParse(s, out var c) ? c : fallback;
+    private static SKColor Parse(string s, SKColor fallback) => ColorText.Parse(s, fallback);
```

Every colour the renderer draws goes through this private `Parse`, so all six fields heal at once. The LCD, the desktop widget, the screen
display, the editor preview and the virtual display all use the same renderer.

**Editor** (`PropertiesPanel.cs`, one line):

```csharp
-  ... Set(prop, cp.Color.ToString()); };
+  ... Set(prop, ColorText.ToHex(cp.Color.A, cp.Color.R, cp.Color.G, cp.Color.B)); };
```

The change is kept to that one line on purpose. The unmerged editor redesign (`claude/feature-editor-redesign-380c5f`) has the same `ColorRow`
around line 258, and `git merge-tree` confirms the two branches merge without a conflict. Reading back (`Cur()`) still uses Avalonia's
`Color.TryParse`, which already understands both hex and names.

**Other places checked.** A grep of `src/` for colour parsing and colour-to-text found no other theme path. The gallery and template windows'
accent chips parse their own constant hex lists with Avalonia. The AIDA64 importer already writes `#FF...` hex. Templates and presets use hex literals.

## 4. The tests, and how to know they test the bug

`src/Glance.Tests/NamedColourTests.cs`:

- **Render checks** (the failing-first tests): a theme with `BackgroundColor = "White"` must render white; `"wHITE"` too; a panel with
  `Color = "Red"` must render red; a bar above its warn level with `WarnColor = "Blue"` must render blue; and junk text still falls back to black.
- **`ColorText` unit tests:** names in any case and with spaces around them, `Transparent`, `DarkSeaGreen`, 6- and 8-digit hex, alpha 254;
  junk (`null`, empty, `"Empty"`, `#GG0000`, five digits, trailing text) returns false and `Parse` returns the fallback;
  `ToHex` writes `#AARRGGBB` and reads back to the same colour for every byte value.
- **A scan test:** no file in `Glance.App` turns a colour into text with `.Color.ToString()`, and `PropertiesPanel` calls `ColorText.ToHex(`.
  The editor has no UI tests, so this is the guard for the writing end.

**Before** (on `main`'s renderer): 4 of the 5 render checks failed. The background and the panel came out `#ff000000` instead of white and red,
and the warn colour came out `#ffffc107`, the built-in amber fallback, instead of blue. Only the junk test passed, as it should.
**Mutation check:** putting `cp.Color.ToString()` back into `PropertiesPanel` makes the scan test fail.
**After:** all pass; the full suite is 1245/1245 green.

**Not verified here:** dragging the picker in the running editor and looking at the preview and the LCD. That needs a person at the PC.

## 5. Self-review: five ways to improve the change

## 5. What the review found

The independent review (`docs/reviews/review-named-colours.md`) found nothing wrong with the commit. It confirmed the root cause with its
own probe, checked all 141 names, and measured a parse at about 0.13 µs. It raised three points:

- **M1 (open, for the merge):** the unmerged editor redesign adds two new readers of colour text, `Backgrounds.TryParse` and
  `Widget.IsLightBackground`, that read hex only. After both branches merge (cleanly, so nothing will flag it), a theme saved with `"White"`
  would count as a dark background, and toggling "No background" would turn it black. Whichever branch merges second should route both
  through `ColorText.TryParse` and add `"White"`/`"Transparent"` tests.
- **N1 (fixed):** the scan test now also catches `Colors.X.ToString()`, `{x.Color}` interpolation and `Convert.ToString(x.Color)`. It also checks
  that every `Set(prop, ...)` inside `ColorRow` writes `ColorText.ToHex(...)`. Mutation-checked with `$"{cp.Color}"` and a local `.ToString()`.
- **N2 (left open on purpose):** the picker's `Cur()` still reads with Avalonia's parser, so hand-edited hex without `#` shows white in the
  picker. Fixing it needs a second line in `PropertiesPanel`, which this change keeps to one for the merge with the redesign.

## 6. Self-review: five ways to improve the change

1. **Fix M1 at the merge, not later.** The redesign's two hex-only readers are the same bug waiting to come back. Better still, give
   `Glance.Core` one colour type, so that no reader can parse text on its own.
2. **Heal the file, not only the render.** Themes saved with `"White"` now render correctly, but the name stays in `theme.json` until the user
   touches that colour. `Theme.Normalize` could rewrite every readable colour to `ColorText.ToHex` on load, so old files converge on hex.
3. **Make a bad colour visible.** An unreadable colour still falls back silently: black, white or grey, depending on the field. That silence
   is why this bug looked like "the screen goes black" rather than "bad colour text". The editor could show an orange line under the row, as it
   already does for a bad image path (`Theme.AssetProblem`).
4. **Close N2 after the redesign merges.** Read `Cur()` through `ColorText.TryParse` too, so the picker and the renderer always agree on what
   a piece of text means.
5. **Test the editor end for real.** The writing side is guarded by a source scan, because `Glance.Tests` does not reference the App. Moving
   "picked colour to theme text" into a tiny Core function that `ColorRow` calls would make it testable without a scan, and would also cover
   any future colour control.
