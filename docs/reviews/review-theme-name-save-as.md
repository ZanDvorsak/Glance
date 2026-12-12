# Review: Save As gives the theme the new file's name (theme-name-save-as)

- **Verdict:** ready to merge. The bug is fixed where it starts (the save never changed the name), with tests written first.
  It still needs one check by hand in the editor (section "Not verified").
- **Base:** `main` `073a5e9` (0.4.1). **Branch:** `claude/theme-name-save-as`. Not pushed or merged.
- **Build/tests:** solution builds, 0 errors. Full suite 1502/1502 passed (1492 before plus 10 new).

## The bug

The user opened their theme "autumn26" and used Save As to write `winter26.json` in a folder of their own. The status bar
said "Saved ...\winter26.json", but the name next to File and Help still said "autumn26".

- **Where the name comes from.** The name next to File and Help, in the window title and in the tray app's tooltip
  (`Showing "<name>"`) is the theme's own `Theme.Name`. It is stored in the JSON file (`MainWindow.UpdateTitle`,
  `RunnerContext` line ~321). It is not the folder name, the file name or a setting. The Recent menu is the one place
  that shows a name made from the path (`RecentThemes.Label`).
- **Why Save As did not change it.** `MainWindow.SaveAsync` picked the new path and passed it to `ThemeSaveJob`, which
  writes the theme as it is. Nothing ever set `Name`. So the new file said "autumn26" inside. The editor showed
  "autumn26", and so would the tray app and any later Open of `winter26.json`.
- **Reproduced** with the tests below, using the code's starter theme (`Theme.CreateDefault`) in a temp folder. On
  `main`, Save As to `...\Mine\winter26.json` (outside a Themes folder) and to `...\Themes\winter26\theme.json` both left
  `Name` as "autumn26", in memory and in the file. The user's own themes were not opened.
- **"New theme from an existing one."** The editor has no Duplicate or "Save a copy" for whole themes. The only ways are
  Open and then Save As, or New (a template) and then the first Save. Both go through `SaveAsync`, so the same fix
  covers both. The gallery adds widget presets, not themes.

## The rule

The theme's name follows its file when it is saved to a **different file**. A plain save keeps it.
`ThemeNaming.ForSave(currentName, currentPath, newPath)` in Core:

1. **Same file as before** (case ignored, full paths): keep the name. This is a plain Save, or Save As onto the file
   it already has. A theme renamed in the Screen panel keeps that name on Ctrl+S.
2. **Another file, or the first save of a new theme:** the name becomes `RecentThemes.Label(newPath)`, the same text the
   Recent menu shows. That is the folder name for `...\<name>\theme.json` and the file name without `.json` otherwise.
   So `winter26.json` becomes "winter26", and `Themes\winter26\theme.json` also becomes "winter26".
3. **Except** when the new file name is just the current name made safe for a file. That is what the save picker
   suggests (`SafeFileName(name) + ".json"`, case ignored). Then the name keeps its own spelling, so a theme called
   "CPU: hot" saved as `CPU_ hot.json` stays "CPU: hot". A new template saved under its suggested name keeps that name.

The user can still give any name in the Screen panel (Theme > Name). That name is saved, and kept by every plain save.

## Changes

- **`Core/Themes/ThemeNaming.cs` (new).** The rule above, plus `SafeFileName`. The editor's `SafeName` now calls it, so
  the picker's suggestion and the rule cannot drift apart.
- **`Core/Themes/ThemeSaveJob.cs`.** `Begin`/`SaveAsync` take an optional `name`. The detached copy that gets written
  carries the new name, so the file has it. `Apply` (UI thread, after the write succeeded) gives the live theme the
  name, but only if the user did not rename it while the files were copied. This is the same rule the job already used
  for picture and font paths. A name typed during the save stays, and `ChangedWhileSaving` asks for another save.
  `Renamed` says the name changed. A failed save never touches the live theme's name.
- **`App/MainWindow.cs` `SaveAsync`.** It works out the name with `ThemeNaming.ForSave(live.Name, _themePath, path)` and
  passes it to the job. After a rename it clears the undo history, as a move to another folder already did
  (`AfterSave(..., job.Moved || job.Renamed)`). Otherwise an undo step from before the save would bring the old name back.
  The status bar says so: "(undo history cleared: the theme has a new name)". This only matters for Save As within the
  same folder. Save As to another folder already cleared the history.

## What else uses the name, and how it follows

| Where | Source | After Save As to winter26 |
|---|---|---|
| Name next to File, window title | `Theme.Name` | "winter26" (set by `Apply`, shown by the 1 s `UpdateTitle` tick) |
| Screen panel, Theme > Name | `Theme.Name` (bound, `PropertyChanged`) | "winter26" |
| The saved file | `Theme.Name` in JSON | "winter26" (the copy written by the job) |
| Tray tooltip `Showing "..."` | `Name` read from `settings.LastTheme`'s file | "winter26": `LastTheme` is the new path (unchanged code) and that file has the new name |
| Show on / live theme | `LIVE` sends the editor's theme JSON | carries the new name; the tray says "Live preview from the editor" there anyway |
| Recent menu | `RecentThemes.Label(path)` | "winter26" (unchanged code; the rule uses the same function) |
| Export `.glance` | picker suggests `SafeName(Name).glance` | suggests `winter26.glance` |
| Settings `LastTheme` | the saved path | the new path (unchanged code) |

Nothing refers to a theme by its name, so no setting can be left pointing at "autumn26". The tray, Recent and
`LastTheme` all use paths.

**The original is never changed.** Save As writes only the new file (and assets next to it when the folder changes).
`Theme.Save` never writes the old path, and the name change happens on the in-memory copy that is written to the new
path. The tests compare the original file's bytes before and after, both for another folder and for the same folder.

## Proof

- **Tests first.** I added `ThemeNameSaveAsTests` (10 tests) with `ThemeNaming.ForSave` returning the old name and the
  job ignoring `name`, which is what `main` does. 6 of 10 failed: the three rename rules, Save As outside the Themes
  folder, Save As in the same folder, and "name typed while saving". The 4 that passed check that the name stays (plain
  save, suggested file name, plain save through the job, failed save), and `main` already keeps names. All 10 pass after
  the fix.
- **Mutation check.** Removing the "renamed while saving" guard in `Apply` fails `A_name_typed_while_saving_wins_and_is_reported`.
- **Full suite:** `dotnet build Glance.sln -c Release` gives 0 errors (the warnings were there before). `dotnet test Glance.Tests -c Release`
  passed 1502/1502 (1492 before plus 10 new), run after the final change.

## Not verified

- **Not checked in the running editor.** Every save in the editor writes `LastTheme` to the user's real `settings.json`.
  The tray app watches that file, so a test save would switch the user's display to the test theme. The editor
  cannot be pointed at another settings folder. The editor's own part of the change is three lines in `SaveAsync`
  that call the tested Core code, and the solution builds. **By hand:** open any theme, Save As `test1.json` anywhere.
  The name next to File should read "test1", and the tray tooltip should say `Showing "test1"`. Then Ctrl+S again: the
  name should stay.
- **The user's existing `winter26.json`** was saved before this fix, so it still says "autumn26" inside. Opening it
  will still show "autumn26". To fix that file: rename the theme in the Screen panel (Theme > Name) and save, or Save
  As once more with the fixed build. The fix does not rename themes on Open on purpose. A theme's own name (for example
  "Essentials" in a folder called "Essentials 2") is a real choice, and Open must not overwrite it.

## Findings

- **Low, left as is (existing behaviour).** The Save picker opens in the Themes folder itself. A file saved straight
  there (`Themes\winter26.json`) puts its pictures in `Themes\assets\`, which all such themes share. This is not new
  and not about naming. A Save As that makes a `Themes\<name>\` folder would fix it, but that is a separate change.
- **Low, by design.** Saving a theme as `theme.json` in a folder that is not named after it (for example
  `Documents\theme.json`) names it "Documents". That matches what the Recent menu has always shown for that file. The
  user can rename it in the Screen panel.

## Nearby branches

`claude/group-typed-resize`, `claude/lock-widgets` and `claude/spinner-arrows` touch `PropertiesPanel` and the canvas.
This branch touches neither. It changes `MainWindow.SaveAsync`, the one-line `SafeName`, `ThemeSaveJob` and a new Core
file. None of them is in `main` yet (`main` is still `073a5e9`), so no rebase was needed.
