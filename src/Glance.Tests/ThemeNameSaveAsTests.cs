using Glance.Core.Themes;
using Xunit;

namespace Glance.Tests;

/// <summary>
/// Bug: a theme opened as "autumn26" and saved as winter26.json still said "autumn26" next to the File menu (and in the
/// file, so the tray app said so too). Saving to another file now gives the theme that file's name; a plain save keeps it.
/// </summary>
public class ThemeNameSaveAsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "glance-name-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static Task OnUi(Action a) { a(); return Task.CompletedTask; }

    private static Theme Starter(string name)
    {
        var t = Theme.CreateDefault(null);
        t.Name = name;
        return t;
    }

    // ---- the rule ----

    [Fact]
    public void Save_as_another_file_takes_the_file_name()
    {
        Assert.Equal("winter26", ThemeNaming.ForSave("autumn26", @"C:\Themes\autumn26\theme.json", @"D:\Mine\winter26.json"));
        Assert.Equal("winter26", ThemeNaming.ForSave("autumn26", @"D:\Mine\autumn26.json", @"D:\Mine\winter26.json"));   // same folder
    }

    [Fact]
    public void Save_as_theme_json_in_its_own_folder_takes_the_folder_name()
    {
        Assert.Equal("winter26", ThemeNaming.ForSave("autumn26", @"C:\Themes\autumn26\theme.json", @"C:\Themes\winter26\theme.json"));
    }

    [Fact]
    public void The_first_save_of_a_new_theme_takes_the_file_name()
    {
        Assert.Equal("winter26", ThemeNaming.ForSave("Essentials", null, @"D:\Mine\winter26.json"));
    }

    [Fact]
    public void A_plain_save_keeps_the_name()
    {
        // a theme.json in a folder named otherwise, saved again: the user's own name stays
        Assert.Equal("My screen", ThemeNaming.ForSave("My screen", @"C:\Themes\Essentials\theme.json", @"C:\Themes\Essentials\theme.json"));
        Assert.Equal("My screen", ThemeNaming.ForSave("My screen", @"C:\Themes\Essentials\theme.json", @"c:\THEMES\essentials\THEME.JSON"));
    }

    [Fact]
    public void Keeping_the_suggested_file_name_keeps_the_names_own_spelling()
    {
        // the picker suggests SafeFileName(name) + ".json"; accepting it must not turn "CPU: hot" into "CPU_ hot"
        Assert.Equal("CPU_ hot", ThemeNaming.SafeFileName("CPU: hot"));
        Assert.Equal("CPU: hot", ThemeNaming.ForSave("CPU: hot", null, @"D:\Mine\CPU_ hot.json"));
        Assert.Equal("Essentials", ThemeNaming.ForSave("Essentials", null, @"D:\Mine\essentials.json"));   // case is not a new name
    }

    // ---- through the editor's save (ThemeSaveJob) ----

    [Fact]
    public async Task Save_as_a_new_file_names_the_open_theme_and_the_file_after_it()
    {
        var oldPath = Path.Combine(_root, "Themes", "autumn26", "theme.json");
        var live = Starter("autumn26");
        live.Save(oldPath);
        var oldBytes = File.ReadAllBytes(oldPath);

        var newPath = Path.Combine(_root, "Mine", "winter26.json");   // outside the themes folder, as the user did
        var job = await ThemeSaveJob.SaveAsync(live, newPath, OnUi, ThemeNaming.ForSave(live.Name, oldPath, newPath));

        Assert.Equal("winter26", live.Name);                            // what the editor shows next to File
        Assert.Equal("winter26", Theme.Load(newPath).Name);             // what the tray app and a later Open show
        Assert.True(job.Renamed);
        Assert.Equal(job.SavedSnapshot, live.ToSnapshot());             // the undo baseline has the new name: not "unsaved"
        Assert.Equal(oldBytes, File.ReadAllBytes(oldPath));            // the original theme is not touched
        Assert.Equal("autumn26", Theme.Load(oldPath).Name);
    }

    [Fact]
    public async Task Save_as_in_the_same_folder_leaves_the_original_file_alone()
    {
        var oldPath = Path.Combine(_root, "Mine", "autumn26.json");
        var live = Starter("autumn26");
        live.Save(oldPath);
        var oldBytes = File.ReadAllBytes(oldPath);

        var newPath = Path.Combine(_root, "Mine", "winter26.json");
        var job = await ThemeSaveJob.SaveAsync(live, newPath, OnUi, ThemeNaming.ForSave(live.Name, oldPath, newPath));

        Assert.Equal("winter26", live.Name);
        Assert.Equal("winter26", Theme.Load(newPath).Name);
        Assert.True(job.Renamed);
        Assert.False(job.Moved);                                        // same folder: the editor clears the history for the rename
        Assert.Equal(oldBytes, File.ReadAllBytes(oldPath));
    }

    [Fact]
    public async Task A_plain_save_keeps_the_name_and_is_not_a_rename()
    {
        var path = Path.Combine(_root, "Themes", "Essentials 2", "theme.json");
        var live = Starter("Essentials");
        live.Save(path);

        var job = await ThemeSaveJob.SaveAsync(live, path, OnUi, ThemeNaming.ForSave(live.Name, path, path));

        Assert.Equal("Essentials", live.Name);
        Assert.Equal("Essentials", Theme.Load(path).Name);
        Assert.False(job.Renamed);
    }

    [Fact]
    public void A_name_typed_while_saving_wins_and_is_reported()
    {
        var live = Starter("autumn26");
        var job = ThemeSaveJob.Begin(live, Path.Combine(_root, "Mine", "winter26.json"), "winter26");
        job.Run();
        live.Name = "typed meanwhile";   // the user renamed it in the Screen panel while the files were copied
        job.Apply();

        Assert.Equal("typed meanwhile", live.Name);
        Assert.True(job.ChangedWhileSaving);   // the file says winter26; the editor asks for another save
        Assert.Equal("winter26", Theme.Load(Path.Combine(_root, "Mine", "winter26.json")).Name);
    }

    [Fact]
    public void A_failed_save_keeps_the_old_name()
    {
        var live = Starter("autumn26");
        // a folder where the file should go: the write fails
        var newPath = Path.Combine(_root, "Mine", "winter26.json");
        Directory.CreateDirectory(newPath);
        var job = ThemeSaveJob.Begin(live, newPath, "winter26");
        Assert.ThrowsAny<Exception>(() => job.Run());
        Assert.Equal("autumn26", live.Name);
    }
}
