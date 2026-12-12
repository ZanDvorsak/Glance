# Walkthrough: Save As gives the theme the new file's name

Branch `claude/theme-name-save-as`. Review: `docs/reviews/review-theme-name-save-as.md`.

## What the user saw

They opened "autumn26", chose File > Save as..., and saved `winter26.json` in a folder of their own. The status bar said
"Saved ...\winter26.json". The name next to File and Help still said "autumn26", with "Saved" under it.

## Where that name lives

There is only one theme name: `Theme.Name`, a property saved in the theme's JSON file.

- `MainWindow.UpdateTitle` (runs every second) writes `_theme.Name` next to File and into the window title.
- The Screen panel (click an empty part of the canvas) shows it as Theme > Name, and the user can edit it there.
- The tray app reads the file named by `settings.LastTheme` and shows `Showing "<Name>"` in its tooltip.

The Recent menu is different. It makes its text from the path (`RecentThemes.Label`): the folder name for
`...\<folder>\theme.json`, the file name otherwise.

## Why Save As kept the old name

```
SaveAsync(saveAs: true)
  -> save picker -> path = ...\winter26.json
  -> ThemeSaveJob.SaveAsync(live, path)     // writes the theme exactly as it is: Name = "autumn26"
  -> _themePath = path; LastTheme = path; NoteRecent(path)
```

The path changed everywhere, but nothing set `Name`. The new file says "autumn26" inside, so the editor kept showing it.
The tray app would show it too, and so would any later Open of `winter26.json`.

## The fix, step by step

1. **Decide the name before saving** (`MainWindow.SaveAsync`):

   ```csharp
   var name = ThemeNaming.ForSave(live.Name, _themePath, path);
   ```

   `ThemeNaming.ForSave` (Core, new) works out the name:
   - Same file as before: keep the name (plain Save).
   - Another file, or the first save: use `RecentThemes.Label(path)`, so `winter26.json` gives "winter26" and
     `Themes\winter26\theme.json` gives "winter26".
   - Unless that label is just the current name made file-safe (what the picker suggests). Then keep the name as written,
     so "CPU: hot" saved as `CPU_ hot.json` stays "CPU: hot".

2. **Write the file with the new name** (`ThemeSaveJob`). The job already saves a detached copy of the theme off the
   UI thread. Its constructor now sets `_copy.Name = name`, so the JSON on disk says "winter26". The live theme is not
   touched yet. If the write fails, the editor still shows the old name, which is right because nothing was saved.

3. **Give the open theme the new name once the file is written** (`ThemeSaveJob.Apply`, UI thread):

   ```csharp
   if (_live.Name == _nameBefore && _copy.Name != _nameBefore) { _live.Name = _copy.Name; Renamed = true; }
   ```

   This follows the job's existing rule for picture paths. If the user typed a different name in the Screen panel
   while the files were being copied, that name wins, and `ChangedWhileSaving` tells the editor to ask for another save.

4. **Undo history.** Undo snapshots are whole-theme JSON, name included. After a rename, an older undo step would put
   "autumn26" back. So a rename clears the history, as Save As to another folder already did:

   ```csharp
   _undo.AfterSave(..., job.Moved || job.Renamed);
   ```

   The status bar then says "(undo history cleared: the theme has a new name)".

5. **One file-safe function.** The editor's `SafeName` (used for the picker's suggested file name) now calls
   `ThemeNaming.SafeFileName`, so the suggestion and step 1's "unless" check always agree.

## What follows the new name without any change

- **Tray app:** `LastTheme` already pointed at the new file. That file now has the new name, so the tooltip says
  `Showing "winter26"`.
- **Recent menu:** already labelled by path.
- **Export:** the picker suggests `<Name>.glance`, now `winter26.glance`.
- **Show edits live:** the editor sends its theme JSON, which now carries the new name.

## What never changes

The original theme on disk. Save As writes only the new path (plus an `assets` folder next to it when the folder
changes). The rename happens on the copy written to the new path. The tests check the original file byte for byte.

## Tests (`src/Glance.Tests/ThemeNameSaveAsTests.cs`)

| Test | What it pins down |
|---|---|
| `Save_as_another_file_takes_the_file_name` | another folder and same folder: file name wins |
| `Save_as_theme_json_in_its_own_folder_takes_the_folder_name` | `Themes\<name>\theme.json` layout |
| `The_first_save_of_a_new_theme_takes_the_file_name` | template, then first Save |
| `A_plain_save_keeps_the_name` | same file (case ignored): a user's own name stays |
| `Keeping_the_suggested_file_name_keeps_the_names_own_spelling` | "CPU: hot" stays; case alone is not a new name |
| `Save_as_a_new_file_names_the_open_theme_and_the_file_after_it` | the user's case: live name, file, undo baseline, original untouched |
| `Save_as_in_the_same_folder_leaves_the_original_file_alone` | rename without a move; original untouched |
| `A_plain_save_keeps_the_name_and_is_not_a_rename` | through the job |
| `A_name_typed_while_saving_wins_and_is_reported` | the guard in `Apply` (mutation-checked) |
| `A_failed_save_keeps_the_old_name` | nothing renamed when the write fails |

Six of these failed with the old behaviour, and all ten pass now.

## Try it by hand

1. Open any theme (not one you care about), then File > Save as..., and save as `test1.json` in any folder.
2. The name next to File reads "test1". Hover the tray icon: `Showing "test1"`.
3. Rename it in the Screen panel to "My test" and press Ctrl+S. It stays "My test".
4. Open the original theme again. It still has its old name and content.

Your existing `winter26.json` was saved before this fix and still says "autumn26" inside. Rename it in the Screen panel
and save, or Save As once more.
