using Glance.Core.Editing;

namespace Glance.Core.Themes;

/// <summary>
/// What a theme is called after a save. The name shown next to the File menu, in the window title and in the tray app is
/// the theme's own <see cref="Theme.Name"/>, stored in its file.
/// <list type="bullet">
/// <item>A plain save (the same file again) keeps the name.</item>
/// <item>Saving to another file (Save As, or the first save of a new theme) gives the theme that file's name, as the Recent
/// menu shows it (<see cref="RecentThemes.Label"/>): the folder name for <c>Themes\&lt;name&gt;\theme.json</c>, otherwise the
/// file name without <c>.json</c>.</item>
/// <item>When the file name is just the theme's name made safe for a file (the name the save picker suggests), the
/// name keeps its own spelling, so "CPU: hot" saved as "CPU_ hot.json" stays "CPU: hot".</item>
/// </list>
/// </summary>
public static class ThemeNaming
{
    /// <summary>The theme's name with every character a file name cannot hold replaced by <c>_</c>.</summary>
    public static string SafeFileName(string name) =>
        string.Concat((name ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>The name a theme called <paramref name="currentName"/>, last saved to <paramref name="currentPath"/>
    /// (null: never saved), takes when it is saved to <paramref name="newPath"/>.</summary>
    public static string ForSave(string currentName, string? currentPath, string newPath)
    {
        if (currentPath is not null && SameFile(currentPath, newPath)) return currentName;   // a plain save
        var label = RecentThemes.Label(newPath);
        if (string.IsNullOrWhiteSpace(label)) return currentName;
        // the file is named after the theme already (the picker's suggestion): keep the name as the user wrote it
        if (string.Equals(SafeFileName(currentName), label, StringComparison.OrdinalIgnoreCase)) return currentName;
        return label;
    }

    private static bool SameFile(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);   // Windows paths ignore case
}
