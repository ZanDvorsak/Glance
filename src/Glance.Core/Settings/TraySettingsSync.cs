using Glance.Core.Threading;

namespace Glance.Core.Settings;

/// <summary>
/// The tray app's settings.json bookkeeping, apart from WinForms so it is tested (review L3): the files its folder watcher
/// reported, whether a reload was asked for, the decision how much a reload does (<see cref="SettingsReload"/>), and saving a
/// change to the file <em>and</em> to the settings in memory, so the watcher's reload after the tray's own save finds nothing new.
/// Thread-safe: the watcher's threads report files, a worker takes them.
/// </summary>
public sealed class TraySettingsSync
{
    private readonly string _settingsFile;
    private readonly Action<string>? _log;
    private readonly object _lock = new();
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private bool _asked;

    /// <param name="settingsFile">settings.json's full path (<see cref="AppSettings.SettingsFile"/>; a temporary file in tests).</param>
    public TraySettingsSync(string settingsFile, Action<string>? log = null)
    {
        _settingsFile = settingsFile;
        _log = log;
    }

    /// <summary>The folder watcher saw this file change (any thread). The next reload decides what it means.</summary>
    public void FileChanged(string path)
    {
        lock (_lock) _changed.Add(path);
    }

    /// <summary>The user or the editor asked for a reload (tray "Reload theme", <c>RELOAD</c>, a locked file read again): the next one is full.</summary>
    public void Ask()
    {
        lock (_lock) _asked = true;
    }

    /// <summary>
    /// Takes what was reported since the last call, reads settings.json and decides (<see cref="SettingsReload.Decide"/>).
    /// <paramref name="current"/> is the settings the tray uses now. The read is returned for the caller to use.
    /// </summary>
    [WorkerThread]
    public (ReloadKind Kind, SettingsRead Read) Next(AppSettings current)
    {
        bool asked;
        string[] changed;
        lock (_lock)
        {
            asked = _asked;
            _asked = false;
            changed = _changed.ToArray();
            _changed.Clear();
        }
        var read = AppSettings.Read(_settingsFile, _log);
        return (SettingsReload.Decide(asked, changed, _settingsFile, current, read), read);
    }

    /// <summary>
    /// Saves <paramref name="change"/> to settings.json (<see cref="AppSettings.Update(string, Action{AppSettings}, Action{string}?)"/>,
    /// keeps the rest of the file), then makes the same change in <paramref name="current"/>. False, and memory unchanged, when the save failed.
    /// </summary>
    [WorkerThread]
    public bool Save(AppSettings current, Action<AppSettings> change)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_settingsFile))!); }
        catch (Exception ex) { _log?.Invoke("Settings not saved: " + ex.Message); return false; }
        if (!AppSettings.Update(_settingsFile, change, _log)) return false;
        change(current);
        return true;
    }
}
