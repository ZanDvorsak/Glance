using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glance.Core.Settings;

/// <summary>What the tray app does when its folder watcher (or the user) asks it to reload.</summary>
public enum ReloadKind
{
    /// <summary>Nothing changed that matters (for example the tray's own save of the widget's place, already in memory).</summary>
    Nothing,
    /// <summary>Only <see cref="AppSettings.Outputs"/> changed: take the new settings and re-apply the outputs; the USB display keeps running.</summary>
    OutputsOnly,
    /// <summary>Read the settings and the theme again and restart the USB display (the old behaviour of every reload).</summary>
    Full,
}

/// <summary>
/// Decides how much a reload has to do (content compare, so the tray's own writes do not restart its display). The tray app's
/// folder watcher fires for every <c>*.json</c> change, its own saves of <see cref="AppSettings.Outputs"/> included (the widget's
/// place after each drag, the tray menu's widget options); reloading in full would restart the USB display and read the
/// theme again each time.
/// </summary>
public static class SettingsReload
{
    /// <param name="explicitRequest">The user or the editor asked (tray "Reload theme", the <c>RELOAD</c> command, a locked file read again): always in full.</param>
    /// <param name="changedFiles">The files the watcher reported since the last reload.</param>
    /// <param name="settingsFile">settings.json's full path.</param>
    /// <param name="current">The settings the tray app uses now.</param>
    /// <param name="read">settings.json as it was just read.</param>
    public static ReloadKind Decide(bool explicitRequest, IReadOnlyCollection<string> changedFiles, string settingsFile, AppSettings current, SettingsRead read)
    {
        if (explicitRequest) return ReloadKind.Full;
        if (changedFiles.Count == 0) return ReloadKind.Nothing;   // an earlier reload already took these changes
        if (!changedFiles.All(f => SamePath(f, settingsFile))) return ReloadKind.Full;   // a theme file changed
        if (read.State != SettingsFileState.Loaded) return ReloadKind.Full;              // keep the old handling of a missing, damaged or locked file
        var (sameRest, sameOutputs) = Compare(current, read.Settings);
        return !sameRest ? ReloadKind.Full : sameOutputs ? ReloadKind.Nothing : ReloadKind.OutputsOnly;
    }

    /// <summary>Whether everything but <see cref="AppSettings.Outputs"/> is equal, and whether the outputs are.</summary>
    public static (bool SameExceptOutputs, bool SameOutputs) Compare(AppSettings a, AppSettings b)
    {
        var ja = (JsonObject)JsonSerializer.SerializeToNode(a)!;
        var jb = (JsonObject)JsonSerializer.SerializeToNode(b)!;
        var oa = ja["Outputs"]?.ToJsonString();
        var ob = jb["Outputs"]?.ToJsonString();
        ja.Remove("Outputs");
        jb.Remove("Outputs");
        return (ja.ToJsonString() == jb.ToJsonString(), oa == ob);
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }
}
