using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Threading;
using Glance.App.Services;
using Glance.Core.Display;
using Glance.Core.Editing;
using Glance.Core.Usb;
using Glance.Core.Settings;
using Glance.App.Views;
using Glance.Core.Media;
using Glance.Core.Outputs;
using Glance.Core.Presets;
using Glance.Core.Setup;
using Glance.Core.Sensors;
using Glance.App.Ui;
using Glance.Core.Themes;
using Glance.Core.Threading;
using SkiaSharp;
using AppTheme = Glance.Core.Themes.Theme;

namespace Glance.App;

public sealed partial class MainWindow : Window
{
    private double _scale = 1.5;            // current preview zoom (pixels per theme pixel)
    private string _zoom = "Fit";           // "Fit" or a percentage like "150%"

    private VirtualDisplayWindow? _virtual;
    private readonly List<FramePump> _virtualPumps = new();   // every virtual display's pump until it has stopped: the exit stops them before the sensors go
    private long _themeVersion;   // bumped by every edit: the virtual display's pump redraws only when it changes (the theme is edited in place)

    // What reading settings.json found. Settings that stand in for an unreadable file refuse to be saved (review M1).
    private readonly SettingsRead _settingsRead = AppSettings.Read();
    private AppSettings _settings => _settingsRead.Settings;
    private string? _startupNote;   // shown in the status bar once the window is open (damaged settings or theme)
    private readonly SensorHub _hub = new();
    private readonly ThemeRenderer _renderer = new();
    private readonly PropertiesPanel _props = new();
    private readonly ListBox _layers = new();
    private readonly Image _preview = new() { Stretch = Stretch.Fill };
    private readonly TextBlock _status = new();
    private readonly ToggleButton _send = new();   // "Show edits live": the editor drives the outputs with its unsaved theme
    private readonly Button _ffmpegBtn = new() { Content = "Install FFmpeg" };

    private AppTheme _theme;
    private string? _themePath;
    private Widget? _selected;
    private bool _alone;   // _selected is one part of its group picked on its own (design note group-layers-ungroup)
    private EditorPick? CurrentPick => _selected is null ? null : new EditorPick(_selected, _alone);
    private bool _syncingLayers;
    private WriteableBitmap? _wb;
    private SKBitmap? _bmp;
    private SKCanvas? _canvas;
    private readonly PusherSlot _display;          // the editor's own display (through the service, or USB), when no tray app draws
    private DisplayPusher? _pusher => _display.Current;
    private bool _installingFfmpeg;

    // M7: nothing below blocks the UI thread. Opening and closing the display, pipe round trips and process checks run on
    // _displayWork (in order, one at a time); file work (open, save, imports) runs in Task.Run while _fileBusy disables the
    // file buttons; slow yes/no checks are BackgroundProbes read without waiting.
    private readonly SerialWork _displayWork = new();
    // M13: a STATUS round trip to this user's tray app (RunnerClient.Probe), never a process name; the only cache of the answer
    private readonly BackgroundProbe<TrayState> _trayProbe = new BackgroundProbe<TrayState>(RunnerClient.Probe, TrayState.Unknown);
    private readonly BackgroundProbe<bool> _ffmpegFound = new BackgroundProbe<bool>(() => Ffmpeg.Find() is not null, true);
    private int _sendGeneration;            // bumped by every Send toggle; a slow open whose toggle is stale changes no UI
    private bool _restarting;               // a dead-loop restart is running on _displayWork
    private bool _fileBusy;                 // an open, save or import is running
    private string? _pendingPackage;        // a .glance named on the command line: unpacked once the window is open
    private readonly List<Control> _fileButtons = new();
    private Button _offBtn = null!;

    // drag / resize state
    private bool _dragging;
    private Point _dragOffset;
    private Point? _hoverPoint;   // the pointer over the preview (theme pixels), so Alt can refresh the cursor without a move
    private MoveDrag? _drag;      // the widgets the current drag moves (null when the press hit something locked)
    private GalleryWindow? _gallery;
    private int _presetsAdded;
    private Handle _handle;                       // resize handle currently being dragged
    private SKRect _startRect;
    private double _startFont;
    private GroupOps.Scaler? _groupScaler;   // set while a whole group is being resized

    // undo / redo
    private UndoManager _undo = null!;
    private readonly DispatcherTimer _commitTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly HashSet<Widget> _hooked = new();
    private AppTheme? _hookedTheme;
    private bool _restoring;
    private Button _undoBtn = null!, _redoBtn = null!;
    private readonly Dictionary<StandardCursorType, Cursor> _cursors = new();


    public MainWindow()
    {
        Title = "Glance";
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Glance.App/Assets/glance.ico"))); } catch { /* cosmetic */ }
        Width = 1440; Height = 880; MinWidth = 1280; MinHeight = 680;
        _display = new PusherSlot(_power, OpenPusher);
        _theme = LoadInitialTheme();
        _undo = new UndoManager(_theme.ToSnapshot());
        HookTheme();
        _commitTimer.Tick += (_, _) => { _commitTimer.Stop(); CommitNow(); };
        _props.PickImage = PickImageAsync;
        _props.PickFont = PickFontAsync;
        _props.ChooseSensor = ChooseSensorAsync;
        _props.FindSensor = id => _hub.Snapshot.FirstOrDefault(s => s.Id == id);
        _props.Monitors = () => _monitorsProbe.Value;
        _props.PickAlone = alone => { if (_selected is not null) SelectWidget(_selected, alone); };
        _props.Ungroup = () => RunGroupAction(GroupAction.Ungroup);
        _props.TakeOut = () => RunGroupAction(GroupAction.TakeOut);
        _props.Edited += name =>
        {
            if (name is "Name" or "Visible" or "Locked" or "Group") RefreshLayers();
            UpdateTitle();
        };
        _monitorsProbe.Poke();

        Content = BuildLayout();
        WireEvents();

        RefreshLayers();
        SelectWidget(null);
        RefreshPageBar();
        UpdateTitle();

        var preview = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
        preview.Tick += (_, _) => RenderPreview();
        preview.Start();

        var slow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        slow.Tick += (_, _) => SlowTick();
        slow.Start();

        Opened += async (_, _) =>
        {
            var startArgs = Environment.GetCommandLineArgs();   // handy for demos and testing: open a window straight away
            if (startArgs.Contains("--setup")) OpenSetupCheck();
            if (startArgs.Contains("--new")) NewTheme();
            if (startArgs.Contains("--gallery")) OpenGallery();
            if (startArgs.Contains("--service")) new ServiceWindow().Show(this);
            if (startArgs.Contains("--virtual")) OpenVirtualDisplay();
            var note = string.Join("  ", new[] { _settingsRead.Problem, _startupNote }.Where(s => s is not null));
            if (note.Length > 0) _status.Text = note;
            if (_pendingPackage is { } package) { _pendingPackage = null; await OpenPathAsync(package); }   // unpacked off the UI thread
            try { await MaybeShowSetupOnFirstRunAsync(); } catch { /* never block startup */ }
        };

        Program.UiError += OnUiError;
        Closing += (_, e) =>
        {
            // a save or import still copying files: closing now could leave half a theme folder. Windows shutting down wins.
            if (_fileBusy && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
            {
                e.Cancel = true;
                _status.Text = "Glance is still saving, exporting or importing; close it again when that has finished.";
                return;
            }
            Program.UiError -= OnUiError;
            StopLive();
            _power.Handle(PowerEvent.Quit);   // nothing may reopen the display from here on
            // Avalonia also closes the window this way when Windows shuts down (WM_QUERYENDSESSION), so this is usually where the
            // session-end blank happens. It runs off the UI thread so the window closes at once; Program.Main waits for it (bounded).
            // Always queued on _displayWork, behind a release or open still running (review M1): those already took the pusher
            // out of _display.Current, so an empty slot does not mean the display is dark.
            PendingExitBlank = _display.ReleaseOnExit(_displayWork);
            // M5: LIVE_CLEAR (queued by StopLive) and anything before it reach the tray before the process ends (bounded)
            PendingTrayClose = Task.Run(() => RunnerClient.CloseLink(TrayCloseBudget));
            if (OperatingSystem.IsWindows()) _powerWatcher?.Dispose();
            _renderer.Dispose();
            // the virtual display's pumps read the sensors on their own threads: stopped (bounded) on the same ordered queue, before
            // they go. Also one whose window closed just before (it only had RequestStop and may still finish a frame; review N4).
            var virtualPumps = _virtualPumps.ToArray();
            if (virtualPumps.Length > 0)
                Observe(_displayWork.Run(() => { FramePump.StopAll(virtualPumps, TimeSpan.FromSeconds(1)); }), "Could not stop the virtual display");
            Observe(_displayWork.Run(_hub.Dispose), "Could not stop the sensors");   // after the blank: an open still running reads the sensors
            // off the UI thread (it reads the file first: the tray app may have changed Outputs, and this copy must not undo
            // that); Program waits for it with the exit blank (review L1)
            PendingSettingsSave = Task.Run(() => _settings.SaveKeepingOutputs());
        };
        StartPowerWatcher();   // blank the display at shutdown, sign-out and sleep while the editor drives it
    }

    // ---- pages --------------------------------------------------------------------------------------------------

    private void SwitchPage(int index)
    {
        _theme.ActivePageIndex = Math.Clamp(index, 0, _theme.Pages.Count - 1);
        _dragging = false; _drag = null; _handle = Handle.None;
        _selected = null; _alone = false; _lastPick = null;
        RefreshLayers();
        _props.Show(_theme, null);
        RefreshPageBar();
        // while editing, the display shows the page being edited instead of rotating
        ApplyPins();
    }

    private readonly CheckBox _pinDisplay = new() { Content = "Keep the display on this page while editing" };

    /// <summary>The page the display should stay on, or null to let the theme rotate through its pages.</summary>
    private int? DesiredPin => _pinDisplay.IsChecked == true ? _theme.ActivePageIndex : null;

    private void ApplyPins()
    {
        if (_pusher is { } pusher) pusher.PinnedPage = DesiredPin;   // read once: a Windows sleep event can clear it from another thread
        if (_liveToRunner) RunnerClient.Post(ControlCommand.Page((DesiredPin ?? -1) + 1));   // PAGE 0 releases the pin; in order with LIVE (M5)
    }

    private void AddPage()
    {
        _theme.Pages.Add(new ThemePage { Name = $"Page {_theme.Pages.Count + 1}", DurationSeconds = 10 });
        SwitchPage(_theme.Pages.Count - 1);
        _status.Text = "Added a page. With two or more pages the display rotates through them.";
    }

    private void DuplicatePage()
    {
        var src = _theme.ActivePage;
        var copy = new ThemePage { Name = src.Name + " copy", DurationSeconds = src.DurationSeconds, BackgroundColor = src.BackgroundColor };
        foreach (var w in src.Widgets) { var c = w.Clone(); c.Name = w.Name; copy.Widgets.Add(c); }
        _theme.Pages.Insert(_theme.ActivePageIndex + 1, copy);
        SwitchPage(_theme.ActivePageIndex + 1);
    }

    private void DeletePage()
    {
        if (_theme.Pages.Count <= 1) { _status.Text = "A theme needs at least one page."; return; }
        var index = _theme.ActivePageIndex;
        _theme.Pages.RemoveAt(index);
        SwitchPage(Math.Min(index, _theme.Pages.Count - 1));
    }

    private void OpenVirtualDisplay()
    {
        if (_virtual is { IsVisible: true }) { _virtual.Activate(); return; }
        _virtual = new VirtualDisplayWindow(() => _theme, _hub, () => Interlocked.Read(ref _themeVersion));
        _virtualPumps.RemoveAll(p => !p.IsAlive);   // closed earlier and finished (the new one is added below, before it starts)
        _virtualPumps.Add(_virtual.Pump);
        _virtual.Closed += (_, _) => _virtual = null;
        _virtual.Show(this);
    }



    private static (double, double) DefaultRange(SensorInfo s) => s.Type switch
    {
        "Fan" => (0, 3000),
        "Clock" => (0, 6000),
        "Voltage" => (0, 15),
        "Power" => (0, 300),
        _ => (0, 100),
    };

    // ---- theme management ---------------------------------------------------------------------------------------

    private AppTheme LoadInitialTheme()
    {
        // Glance.App.exe <theme.json | theme.glance> opens that file instead of the last theme (also how "Open with" would work)
        var fileArg = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a));
        if (fileArg is not null && fileArg.EndsWith(ThemePackage.Extension, StringComparison.OrdinalIgnoreCase))
            _pendingPackage = fileArg;   // a package can be up to 1 GB: unpacked once the window is open, off the UI thread (M7)
        else if (fileArg is not null)
        {
            try { _themePath = fileArg; return ReadThemeNoting(fileArg); }
            catch { _themePath = null; /* fall through to the usual start-up theme */ }
        }

        if (_settings.LastTheme is { } p && File.Exists(p))
        {
            try { _themePath = p; return ReadThemeNoting(p); } catch { _themePath = null; }
        }
        return AppTheme.CreateDefault(FindStarterBackground());
    }

    /// <summary>
    /// Reads a theme file; a damaged one falls back to its backup from the save before (review L7). The theme keeps
    /// the real file's path, so the next save repairs it, and the user is told in the status bar.
    /// </summary>
    private AppTheme ReadThemeNoting(string path)
    {
        var read = ThemeFile.Load(path);
        if (read.FromBackup) _startupNote = read.Problem;
        return read.Theme;
    }

    /// <summary>Said after a save when the settings (the last theme, brightness) could not be saved with it.</summary>
    private string SettingsNotSavedNote() => _settingsRead.State == SettingsFileState.Unreadable
        ? "  Settings were not saved: they could not be read when Glance started, and saving would replace them with the defaults."
        : "  Settings could not be saved (see glance.log in " + AppSettings.Folder + ").";

    private static string? FindStarterBackground()
    {
        for (var d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
        {
            var p = Path.Combine(d, "Themes", "autumn (Aida).png");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private void SetTheme(AppTheme t, string? path)
    {
        _theme = t; _themePath = path;
        HookTheme();
        _commitTimer.Stop();
        _undo.Reset(_theme.ToSnapshot());
        UpdateUndoButtons();
        _renderer.ClearImageCache();
        RefreshLayers();
        SelectWidget(null);
        RefreshPageBar();
        ApplyPins();
        UpdateTitle();
    }

    // ---- undo / redo --------------------------------------------------------------------------------------------

    private readonly HashSet<ThemePage> _hookedPages = new();

    private void HookTheme()
    {
        Interlocked.Increment(ref _themeVersion);
        if (_hookedTheme is not null)
        {
            _hookedTheme.PropertyChanged -= OnModelChanged;
            _hookedTheme.Pages.CollectionChanged -= OnWidgetsChanged;
        }
        foreach (var p in _hookedPages) { p.PropertyChanged -= OnModelChanged; p.Widgets.CollectionChanged -= OnWidgetsChanged; }
        _hookedPages.Clear();
        foreach (var w in _hooked) w.PropertyChanged -= OnModelChanged;
        _hooked.Clear();
        _hookedTheme = _theme;
        _theme.PropertyChanged += OnModelChanged;
        _theme.Pages.CollectionChanged += OnWidgetsChanged;
        HookAll();
    }

    /// <summary>Watches every page and widget of the theme (not just the one being edited) so every change becomes an undo step.</summary>
    private void HookAll()
    {
        foreach (var p in _theme.Pages)
        {
            if (_hookedPages.Add(p)) { p.PropertyChanged += OnModelChanged; p.Widgets.CollectionChanged += OnWidgetsChanged; }
            foreach (var w in p.Widgets) if (_hooked.Add(w)) w.PropertyChanged += OnModelChanged;
        }
        foreach (var gone in _hookedPages.Where(p => !_theme.Pages.Contains(p)).ToList())
        { gone.PropertyChanged -= OnModelChanged; gone.Widgets.CollectionChanged -= OnWidgetsChanged; _hookedPages.Remove(gone); }
        var live = _theme.Pages.SelectMany(p => p.Widgets).ToHashSet();
        foreach (var gone in _hooked.Where(h => !live.Contains(h)).ToList()) { gone.PropertyChanged -= OnModelChanged; _hooked.Remove(gone); }
    }

    private void OnWidgetsChanged(object? s, NotifyCollectionChangedEventArgs e) { HookAll(); OnModelChanged(s, new PropertyChangedEventArgs(null)); }

    /// <summary>Any edit restarts a short timer; when it fires, the burst of changes becomes one undo step.</summary>
    private void OnModelChanged(object? s, PropertyChangedEventArgs e)
    {
        Interlocked.Increment(ref _themeVersion);   // before the early return: drags show live in the virtual display
        if (_restoring || _dragging || _handle != Handle.None) return;  // drags commit on release
        _commitTimer.Stop(); _commitTimer.Start();
    }

    private void CommitNow()
    {
        if (_restoring) return;
        if (_undo.Commit(_theme.ToSnapshot())) UpdateUndoButtons();
    }

    // not while a save runs: it would swap in widgets the save does not know, and they would keep paths into the old folder
    private void DoUndo() { if (_fileBusy) return; _commitTimer.Stop(); CommitNow(); Restore(_undo.Undo()); }
    private void DoRedo() { if (_fileBusy) return; _commitTimer.Stop(); Restore(_undo.Redo()); }

    private void Restore(string? snapshot)
    {
        if (snapshot is null) return;
        var selectedId = _selected?.Id;
        _restoring = true;
        try { _theme.ApplySnapshot(snapshot); HookAll(); }
        finally { _restoring = false; }
        // no cache clearing here: the renderer keys pictures by file and notices files that change on disk, so undo
        // neither decodes every picture again on the UI thread nor restarts videos
        _selected = _theme.Widgets.FirstOrDefault(w => w.Id == selectedId);
        _alone = _selected is not null && GroupScope.Normalize(_theme.Widgets, new EditorPick(_selected, _alone)).Alone;
        _lastPick = CurrentPick;
        RefreshLayers();
        _props.Show(_theme, _selected, _alone);
        RefreshPageBar();
        UpdateUndoButtons();
    }

    private void UpdateUndoButtons()
    {
        _undoBtn.IsEnabled = !_fileBusy && _undo.CanUndo;
        _redoBtn.IsEnabled = !_fileBusy && _undo.CanRedo;
    }

    private TemplatesWindow? _templates;

    /// <summary>"New" opens the starter themes. The current theme stays as it is until the user picks one.</summary>
    private void NewTheme()
    {
        if (_templates is { IsVisible: true }) { _templates.Activate(); return; }
        _templates = new TemplatesWindow(_hub, (template, options) =>
        {
            var theme = template.Build(_hub.Snapshot, options);
            SetTheme(theme, null);
            _renderer.SeedGraphHistory(_theme.ActivePage, _hub);
            _status.Text = $"New theme from \"{template.Name}\". Use Save to keep it.";
        });
        _templates.Closed += (_, _) => _templates = null;
        _templates.Show(this);
    }

    /// <summary>Shares the current theme as one .glance file with its images and videos inside.</summary>
    private async Task ExportAsync()
    {
        if (_fileBusy) { _status.Text = FileBusyText; return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export theme", SuggestedFileName = SafeName(_theme.Name) + ThemePackage.Extension, DefaultExtension = "glance",
            FileTypeChoices = new[] { new FilePickerFileType("Glance theme") { Patterns = new[] { "*.glance" } } },
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        if (_fileBusy) { _status.Text = FileBusyText; return; }   // a save started while the picker was open
        // file work (review L4): no save can race it and closing waits; it zips a copy, because a save changes the live theme's paths
        var copy = _theme.Detach();
        using (BeginFileWork("Exporting " + path + "..."))
        {
            try
            {
                var size = await Task.Run(() => { ThemePackage.Export(copy, path); return new FileInfo(path).Length; });
                _status.Text = $"Exported to {path} ({size / 1024.0 / 1024.0:0.0} MB). Anyone can open it with Glance.";
            }
            catch (Exception ex) { _status.Text = "Export failed: " + ex.Message; }
        }
    }

    /// <summary>Paths the last .glance import removed from the theme; shown once by <see cref="ShowRemovedImportPathsAsync"/>.</summary>
    private IReadOnlyList<RemovedAssetPath> _importRemoved = Array.Empty<RemovedAssetPath>();

    /// <summary>Opens a .glance file by unpacking it into its own folder under the themes folder.</summary>
    [WorkerThread]
    private static string ImportPackage(string package, out IReadOnlyList<RemovedAssetPath> removed)
    {
        var baseName = SafeName(Path.GetFileNameWithoutExtension(package));
        var folder = Path.Combine(AppSettings.ThemesFolder, baseName);
        for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(AppSettings.ThemesFolder, $"{baseName} {n}");
        try { return ThemePackage.Import(package, folder, out removed); }
        catch { try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { } throw; }   // do not leave a half-imported folder
    }

    /// <summary>
    /// Marks a file operation (open, save, import) as running: the file buttons and undo are disabled and the status says what
    /// is happening, until the returned object is disposed. One at a time; callers check <see cref="_fileBusy"/> first.
    /// </summary>
    private IDisposable BeginFileWork(string status)
    {
        _fileBusy = true;
        foreach (var b in _fileButtons) b.IsEnabled = false;
        UpdateUndoButtons();
        _status.Text = status;
        return new EndFileWork(this);
    }

    private sealed class EndFileWork : IDisposable
    {
        private MainWindow? _w;
        public EndFileWork(MainWindow w) => _w = w;
        public void Dispose()
        {
            if (_w is not { } w) return;
            _w = null;
            w._fileBusy = false;
            foreach (var b in w._fileButtons) b.IsEnabled = true;
            w.UpdateUndoButtons();
        }
    }

    /// <summary>
    /// Work started and not awaited (review L1): if it fails, the error goes to editor.log and the status bar, and
    /// <paramref name="reset"/> puts the UI back first (for example turns Show edits live off). Call on the UI thread; the handler
    /// runs there too.
    /// </summary>
    private void Observe(Task task, string what, Action? reset = null) => TaskObserver.Observe(task, ex =>
    {
        Glance.Core.Diagnostics.CrashLog.Write(Program.CrashLogFile, what, ex, DateTime.Now);
        try { reset?.Invoke(); } catch { /* the status below still says what happened */ }
        _status.Text = what + ": " + ex.Message;
    });

    private const string FileBusyText = "Glance is still saving, exporting or importing; try again when it has finished.";

    /// <summary>Tells the user which file paths an imported theme pointed outside its own package and were removed.</summary>
    private async Task ShowRemovedImportPathsAsync()
    {
        var removed = _importRemoved;
        _importRemoved = Array.Empty<RemovedAssetPath>();
        if (removed.Count == 0) return;
        _status.Text = $"{removed.Count} file path(s) in the shared theme pointed outside it and were removed; those widgets show nothing.";
        await new ReportWindow("Shared theme cleaned",
            "This theme referred to files outside its own package (another computer, a system file, or a folder above the theme). " +
            "Glance does not open such paths from a shared theme, so they were removed. Pick the pictures or fonts again if you need them.",
            removed.Select(r => r.ToString())).ShowDialog(this);
    }

    private async Task OpenAsync()
    {
        if (_fileBusy) { _status.Text = FileBusyText; return; }
        Directory.CreateDirectory(AppSettings.ThemesFolder);
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open theme", AllowMultiple = false,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(AppSettings.ThemesFolder),
            FileTypeFilter = new[] { new FilePickerFileType("Glance theme") { Patterns = new[] { "*.json", "*.glance" } } },
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        await OpenPathAsync(path);
    }

    /// <summary>Opens a theme.json, or unpacks a shared .glance first; the file work runs off the UI thread.</summary>
    private async Task OpenPathAsync(string path)
    {
        if (_fileBusy) { _status.Text = FileBusyText; return; }
        var package = path.EndsWith(ThemePackage.Extension, StringComparison.OrdinalIgnoreCase);
        using (BeginFileWork((package ? "Unpacking " : "Opening ") + path + "..."))
        {
            try
            {
                var (themePath, read, removed) = await Task.Run(() =>
                {
                    IReadOnlyList<RemovedAssetPath> removed = Array.Empty<RemovedAssetPath>();
                    var p = package ? ImportPackage(path, out removed) : path;   // a shared theme: unpack it first
                    return (p, ThemeFile.Load(p), removed);
                });
                SetTheme(read.Theme, themePath); _settings.LastTheme = themePath; NoteRecent(themePath); _status.Text = read.Problem ?? "Opened " + themePath;
                _importRemoved = removed;
            }
            catch (Exception ex) { _status.Text = "Could not open theme: " + ex.Message; return; }
        }
        await ShowRemovedImportPathsAsync();
    }

    /// <returns>True when the theme was written.</returns>
    private async Task<bool> SaveAsync(bool saveAs)
    {
        if (_fileBusy) { _status.Text = FileBusyText; return false; }
        var path = _themePath;
        if (path is null || saveAs)
        {
            Directory.CreateDirectory(AppSettings.ThemesFolder);
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save theme", SuggestedFileName = SafeName(_theme.Name) + ".json", DefaultExtension = "json",
                SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(AppSettings.ThemesFolder),
                FileTypeChoices = new[] { new FilePickerFileType("Theme") { Patterns = new[] { "*.json" } } },
            });
            if (file?.TryGetLocalPath() is not { } p) return false;
            path = p;
        }
        if (_fileBusy) { _status.Text = FileBusyText; return false; }   // another file operation started while the picker was open
        var live = _theme;
        // saving to another file (Save As, first save) names the theme after that file; a plain save keeps the name
        var name = ThemeNaming.ForSave(live.Name, _themePath, path);
        ThemeSaveJob job;
        using (BeginFileWork("Saving " + path + "..."))
        {
            // pictures and videos are copied off the UI thread from a copy of the theme; the editor stays usable (M7)
            try { job = await ThemeSaveJob.SaveAsync(live, path, a => Dispatcher.UIThread.InvokeAsync(a).GetTask(), name); }
            catch (Exception ex) { _status.Text = "Save failed: " + ex.Message; return false; }
        }
        if (!ReferenceEquals(live, _theme)) { _status.Text = "Saved " + path; return true; }   // another theme was opened from a window meanwhile

        // a plain save is not an undo step; a move to another folder clears the history, and so does a new name (an undo step
        // from before it would bring the old name back). Edits made while saving stay an undo step.
        _undo.AfterSave(job.ChangedWhileSaving ? job.SavedSnapshot : _theme.ToSnapshot(), job.Moved || job.Renamed);
        if (job.ChangedWhileSaving) { _commitTimer.Stop(); CommitNow(); }
        UpdateUndoButtons();
        _themePath = path; _settings.LastTheme = path;
        NoteRecent(path);
        var settingsSaved = await Task.Run(() => _settings.SaveKeepingOutputs());   // reads and writes settings.json (review L1)
        _status.Text = "Saved " + path + (job.Moved ? " (undo history cleared: the theme now lives in a new folder)"
                                          : job.Renamed ? " (undo history cleared: the theme has a new name)" : "")
                       + (job.ChangedWhileSaving ? "  Changes made while saving are not in the file yet; save again to keep them." : "")
                       + (settingsSaved ? "" : SettingsNotSavedNote());
        return true;
    }

    // ---- errors caught by Program's UI crash handler -------------------------------------------------------------

    private bool _errorDialogOpen;

    private void OnUiError(Glance.Core.Diagnostics.CrashVerdict verdict, Exception ex)
    {
        if (verdict == Glance.Core.Diagnostics.CrashVerdict.Notify)
        {
            _status.Text = $"Something went wrong: {ex.Message} The editor kept running; details are in {Program.CrashLogFile}.";
            return;
        }
        if (_errorDialogOpen) return;
        _errorDialogOpen = true;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await ShowRepeatingErrorAsync(ex); }
            catch { /* the dialog itself failed: the status bar and the log still have it */ }
            finally { _errorDialogOpen = false; }
        });
    }

    /// <summary>The same error keeps repeating: the editor is stuck in a failing loop. Offer to save and close.</summary>
    private async Task ShowRepeatingErrorAsync(Exception ex)
    {
        _status.Text = $"The same error keeps happening: {ex.Message} Details are in {Program.CrashLogFile}.";
        var saveAndClose = false;
        var dlg = new Window
        {
            Title = "Glance keeps hitting an error", Width = 520, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var save = new Button { Content = "Save and close" };
        save.Classes.Add("accent");
        var keep = new Button { Content = "Keep going" };
        save.Click += (_, _) => { saveAndClose = true; dlg.Close(); };
        keep.Click += (_, _) => dlg.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Tokens.S2, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(keep); buttons.Children.Add(save);
        var body = new StackPanel { Margin = new Thickness(Ui.Tokens.S5), Spacing = Ui.Tokens.S4 };
        body.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"The same error happened {Glance.Core.Diagnostics.CrashGuard.StormCount} times in a few seconds:\n\n{ex.Message}\n\n" +
                   "The editor may not work properly until it is restarted. Save your theme and close Glance, then start it again. " +
                   $"Details are in {Program.CrashLogFile}.",
        });
        body.Children.Add(buttons);
        dlg.Content = body;
        await dlg.ShowDialog(this);
        if (saveAndClose && await SaveAsync(saveAs: false)) Close();
    }

    private async Task ImportAidaAsync()
    {
        if (_fileBusy) { _status.Text = FileBusyText; return; }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import an AIDA64 LCD theme", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("AIDA64 LCD theme") { Patterns = new[] { "*.axlcd" } } },
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (_fileBusy) { _status.Text = FileBusyText; return; }
        var name = Path.GetFileName(path);
        var temp = Path.Combine(Path.GetTempPath(), "Glance", "import-preview-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1) import into a throw-away folder and show it before touching the themes folder (off the UI thread: it copies pictures)
            Core.Import.AidaImportResult preview;
            var sensors = _hub.Snapshot;
            using (BeginFileWork("Reading " + name + "..."))
                preview = await Task.Run(() => Core.Import.AidaImporter.Import(path, temp, sensors));
            _status.Text = "Check the preview of " + name + ".";
            var ok = await new ImportPreviewWindow(name, preview, _hub, _hub.FromService).ShowDialog<bool>(this);
            if (!ok) { _status.Text = "Import cancelled."; return; }
            if (_fileBusy) { _status.Text = FileBusyText; return; }

            // 2) confirmed: import again into the real themes folder and save it there, also off the UI thread
            using (BeginFileWork("Importing " + name + "..."))
            {
                var sensorsNow = _hub.Snapshot;
                var (res, folder, themeFile) = await Task.Run(() =>
                {
                    var baseName = SafeName(Path.GetFileNameWithoutExtension(path));
                    var folder = Path.Combine(AppSettings.ThemesFolder, baseName);
                    for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(AppSettings.ThemesFolder, $"{baseName} {n}");
                    var res = Core.Import.AidaImporter.Import(path, folder, sensorsNow);
                    var themeFile = Path.Combine(folder, "theme.json");
                    res.Theme.Save(themeFile);   // a new theme nothing else has seen yet
                    return (res, folder, themeFile);
                });
                SetTheme(res.Theme, themeFile);
                _settings.LastTheme = themeFile;
                NoteRecent(themeFile);
                var settingsSaved = await Task.Run(() => _settings.SaveKeepingOutputs());
                _status.Text = $"Imported {name} - saved to {folder}" + (settingsSaved ? "" : SettingsNotSavedNote());
            }
        }
        catch (Exception ex) { _status.Text = "Import failed: " + ex.Message; }
        finally { _ = Task.Run(() => { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { } }); }
    }
    private static string SafeName(string n) => ThemeNaming.SafeFileName(n);

    private async Task<string?> PickImageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an image, GIF or video", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Images, GIFs and videos") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp", "*.mp4", "*.webm", "*.mkv", "*.mov", "*.avi", "*.m4v", "*.wmv" } } },
        });
        return await LocalizePickAsync(files.Count > 0 ? files[0].TryGetLocalPath() : null);   // a changed file is noticed by the renderer itself
    }

    /// <summary>Where network files picked for a theme that was never saved are copied (Save then adopts them).</summary>
    private static string PickedStagingFolder => Path.Combine(Path.GetTempPath(), "Glance", "picked");

    /// <summary>
    /// A file picked on a network share is copied into the theme now, while the user's choice is fresh: the renderer and
    /// Save never open network paths (a theme from someone else could name any host). Local files are used as they are.
    /// </summary>
    private async Task<string?> LocalizePickAsync(string? picked)
    {
        if (picked is null || !AppTheme.IsNetworkOrDevicePath(picked)) return picked;
        // a save moves the theme's folder and copies its files: a copy into the old folder now would be left behind
        if (_fileBusy) { _status.Text = FileBusyText; return null; }
        try
        {
            _status.Text = $"Copying {Path.GetFileName(picked)} from the network...";
            var into = new AppTheme { BaseFolder = _theme.BaseFolder };   // Localize only needs the folder; the live theme stays on the UI thread
            var local = await Task.Run(() => PickedFile.Localize(picked, into, PickedStagingFolder));
            _status.Text = $"Copied {Path.GetFileName(picked)} from the network into the theme (Glance does not read network folders while it runs).";
            return local;
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not copy {Path.GetFileName(picked)} from the network: {ex.Message}";
            return null;
        }
    }

    private async Task<string?> PickFontAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a font file", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Fonts") { Patterns = new[] { "*.ttf", "*.otf", "*.ttc" } } },
        });
        return await LocalizePickAsync(files.Count > 0 ? files[0].TryGetLocalPath() : null);
    }

    // ---- widgets ------------------------------------------------------------------------------------------------

    private async Task AddWidgetAsync(WidgetKind kind)
    {
        var theme = _theme;   // the picker and the size read are awaited: another theme may be opened meanwhile
        var w = Widget.CreateFor(theme.ActivePage, theme, kind, 30 + theme.Widgets.Count % 8 * 10, 30 + theme.Widgets.Count % 8 * 10);   // black text on a light page
        if (kind == WidgetKind.Image)
        {
            var path = await PickImageAsync();
            if (path is null) return;
            w.ImagePath = path; w.Name = Path.GetFileNameWithoutExtension(path);
            if (!Ffmpeg.IsVideo(path))
            {
                var file = _theme.ResolveAsset(path);   // a copied network pick is "assets/..."
                if (file is not null && await Task.Run(() => ImageSize(file)) is { } size)
                {
                    var s = Math.Min(1.0, Math.Min((double)_theme.Width / size.Width, (double)_theme.Height / size.Height));
                    w.Width = Math.Round(size.Width * s); w.Height = Math.Round(size.Height * s);
                }
            }
            else { w.X = 0; w.Y = 0; w.Width = _theme.Width; w.Height = _theme.Height; w.Fit = ImageFit.Cover; }
        }
        if (!ReferenceEquals(theme, _theme)) { _status.Text = "Another theme was opened meanwhile; add the widget again."; return; }   // a path may point into the old theme's folder
        _theme.Widgets.Add(w);
        RefreshLayers();
        SelectWidget(w);
    }

    /// <summary>A picture's pixel size, or null when it cannot be decoded. Reads the whole file.</summary>
    [WorkerThread]
    private static (int Width, int Height)? ImageSize(string file)
    {
        using var data = SKData.Create(file);
        using var codec = data is null ? null : SKCodec.Create(data);
        return codec is null ? null : (codec.Info.Width, codec.Info.Height);
    }

    // ---- setup check -------------------------------------------------------------------------------------------

    private SetupWindow? _setup;

    /// <summary>Asks the Service Control Manager and lists processes; the sensor hub is safe to read from any thread.</summary>
    [WorkerThread]
    private SetupContext CurrentSetupContext() => new(_hub.FromService, _hub.Snapshot.Count, Glance.Core.Service.ServiceControl.Query(), RunnerClient.Probe() == TrayState.Answering,
        AppSettings.ReadLcdEnabled(fallback: _settings.Outputs.LcdEnabled));   // as the file says now: the tray menu may have changed it (review M1)

    private void OpenSetupCheck()
    {
        if (_setup is { IsVisible: true }) { _setup.Activate(); return; }
        _setup = new SetupWindow(CurrentSetupContext, () => Dispatcher.UIThread.Post(async () => await new ServiceWindow().ShowDialog(this)), SetLcdEnabledAsync);
        _setup.Closed += (_, _) => _setup = null;
        _setup.Show(this);
    }

    /// <summary>
    /// "I don't have a Glance USB display" (and back): saves settings <c>Outputs.LcdEnabled</c> off the UI thread, keeping the
    /// rest of the file; the tray app picks it up from its folder watcher and stops (or starts) looking for the display.
    /// </summary>
    private async Task<bool> SetLcdEnabledAsync(bool on)
    {
        bool saved = await Task.Run(() => AppSettings.Update(s => s.Outputs.LcdEnabled = on));
        if (saved) _settings.Outputs.LcdEnabled = on;
        _status.Text = !saved ? "Could not save the USB display setting." + SettingsNotSavedNote()
            : on ? "USB display on: Glance looks for it again." : "No USB display: Glance shows your theme on-screen only.";
        return saved;
    }

    /// <summary>On the very first run, open the setup check by itself if something required (the display) is not ready.</summary>
    private async Task MaybeShowSetupOnFirstRunAsync()
    {
        if (_settings.SetupCheckShown) return;
        await Task.Delay(2500);   // let sensors and the runner connection settle first
        var results = await Task.Run(() => SetupChecks.Run(CurrentSetupContext()));
        if (!SetupChecks.NeedsAttention(results)) return;
        _settings.SetupCheckShown = true;
        await Task.Run(() => _settings.SaveKeepingOutputs());
        OpenSetupCheck();
    }

    // ---- premade widgets ----------------------------------------------------------------------------------------

    private void OpenGallery()
    {
        if (_gallery is { IsVisible: true }) { _gallery.Activate(); return; }
        _gallery = new GalleryWindow(_hub, AddPreset);
        _gallery.Closed += (_, _) => _gallery = null;
        _gallery.Show(this);
    }

    /// <summary>Places a premade widget (a group of widgets bound to this PC's sensors) on the page being edited.</summary>
    private void AddPreset(WidgetPreset preset, PresetOptions options)
    {
        var result = preset.Build(_hub.Snapshot, options);
        int n = 1;
        var groups = _theme.Pages.SelectMany(p => p.Widgets).Select(w => w.Group).ToHashSet();
        while (groups.Contains($"{preset.Name} {n}")) n++;
        var group = $"{preset.Name} {n}";

        // centre it, then cascade a little so repeated adds do not stack exactly
        double cascade = (_presetsAdded++ % 6) * 14;
        double x0 = Math.Max(0, Math.Round((_theme.Width - result.Width) / 2 + cascade));
        double y0 = Math.Max(0, Math.Round((_theme.Height - result.Height) / 2 + cascade));
        foreach (var w in result.Widgets)
        {
            w.X += x0; w.Y += y0; w.Group = group;
            _theme.Widgets.Add(w);
        }
        _renderer.SeedGraphHistory(_theme.ActivePage, _hub);
        RefreshLayers();
        if (result.Widgets.Count > 0) SelectWidget(result.Widgets[0]);
        _status.Text = result.Missing.Count == 0
            ? $"Added \"{preset.Name}\". Drag any part to move it all; double-click a part, or click it in Layers, to move it on its own."
            : $"Added \"{preset.Name}\", but no sensor was found for: {string.Join(", ", result.Missing)}. Assign one from the sensor list.";
    }

    /// <summary>The widgets behind the rows picked in Layers (a group header counts as its whole group).</summary>
    private List<Widget> PickedInList() => LayerRows.WidgetsOf(_layerRows, _layers.Selection.SelectedIndexes, _theme.Widgets);

    /// <summary>Runs a structural edit (group, ungroup, order, delete, duplicate) as exactly one undo step: edits still
    /// waiting for the debounce are committed first, then the change, then it is committed at once.</summary>
    private void OneStep(Action change)
    {
        _commitTimer.Stop(); CommitNow();
        change();
        _commitTimer.Stop(); CommitNow();
    }

    /// <summary>The Group button above Layers, Ctrl+G and Ctrl+Shift+G: Group, Ungroup or Take out, as the selection allows.</summary>
    private void RunGroupAction(GroupAction want)
    {
        var picked = PickedInList();
        var can = GroupScope.ToolbarAction(_theme.Widgets, CurrentPick, picked);
        if (want == GroupAction.Ungroup && can == GroupAction.TakeOut) want = GroupAction.TakeOut;   // Ctrl+Shift+G on a part: take it out
        if (want != can)
        {
            _status.Text = want == GroupAction.Group
                ? "Select two or more layers first (Ctrl+click or Shift+click in Layers), then click Group or press Ctrl+G."
                : "Select a group first (click a widget of it, or its name in Layers), then click Ungroup or press Ctrl+Shift+G.";
            return;
        }
        switch (want)
        {
            case GroupAction.Group:
            {
                string? name = null;
                OneStep(() => name = GroupOps.Group(_theme.Widgets, picked, _theme.Pages.SelectMany(p => p.Widgets).Select(w => w.Group)));
                var keep = _selected is not null && picked.Contains(_selected) ? _selected : picked[^1];
                SelectWidget(keep);
                _status.Text = $"Grouped {picked.Count} widgets as \"{name}\". Drag to move them together; double-click one to move it on its own. Ctrl+Shift+G ungroups them.";
                break;
            }
            case GroupAction.Ungroup:
            {
                var head = picked.Count > 1 ? picked[0] : _selected!;   // the group highlighted in Layers
                var group = head.Group;
                List<Widget> changed = new();
                OneStep(() => changed = GroupOps.Ungroup(_theme.Widgets, new[] { head }));
                SelectWidget(head);
                _status.Text = $"Ungrouped \"{group}\": {changed.Count} widgets now move and resize on their own. Nothing moved; Ctrl+Z groups them again.";
                break;
            }
            case GroupAction.TakeOut:
            {
                var w = _selected!;
                var group = w.Group;
                OneStep(() => GroupOps.TakeOutOfGroup(_theme.Widgets, w));
                SelectWidget(w);
                _status.Text = $"Took \"{w.Name}\" out of \"{group}\". It stays where it is and now moves on its own.";
                break;
            }
        }
    }

    /// <summary>The Group button's look for the current selection: Group, Ungroup or Take out (disabled when none applies).</summary>
    private void UpdateGroupButton()
    {
        var action = GroupScope.ToolbarAction(_theme.Widgets, CurrentPick, PickedInList());
        var (glyph, text, tip) = action switch
        {
            GroupAction.Ungroup => (Glyphs.Ungroup, "Ungroup", "Ungroup (Ctrl+Shift+G): split this group into separate widgets. Nothing moves."),
            GroupAction.TakeOut => (Glyphs.Ungroup, "Take out", "Take out of group (Ctrl+Shift+G): this widget leaves its group and stays where it is."),
            GroupAction.Group => (Glyphs.Group, "Group", "Group (Ctrl+G): the selected layers move and resize as one."),
            _ => (Glyphs.Group, "Group", "Group (Ctrl+G): Ctrl+click or Shift+click two or more layers first. Select a group to ungroup it."),
        };
        _groupBtnIcon.Text = glyph;
        _groupBtnText.Text = text;
        ToolTip.SetTip(_groupBtn, tip);
        AutomationProperties.SetName(_groupBtn, text);
        _groupBtn.IsEnabled = action != GroupAction.None;
    }

    /// <summary>Delete: the widget, the whole group when a group is picked, or one part picked alone.</summary>
    private void DeleteSelected()
    {
        if (CurrentPick is not { } pick) return;
        var i = GroupScope.Targets(_theme.Widgets, pick).Select(_theme.Widgets.IndexOf).Min();
        List<Widget> gone = new();
        OneStep(() => gone = GroupOps.Delete(_theme.Widgets, pick));
        SelectWidget(_theme.Widgets.Count == 0 ? null : _theme.Widgets[Math.Min(i, _theme.Widgets.Count - 1)]);
        if (gone.Count > 1) _status.Text = $"Deleted the group \"{pick.Widget.Group}\" ({gone.Count} widgets). Ctrl+Z brings it back.";
    }

    /// <summary>Duplicate: the widget, the whole group as a new group, or one part picked alone (the copy stays in the group).</summary>
    private void DuplicateSelected()
    {
        if (CurrentPick is not { } pick) return;
        List<Widget> copies = new();
        OneStep(() => copies = GroupOps.Duplicate(_theme.Widgets, pick, _theme.Pages.SelectMany(p => p.Widgets).Select(w => w.Group)));
        if (copies.Count > 0) SelectWidget(copies[^1], pick.Alone);
    }

    /// <summary>dir +1 = bring forward, -1 = send backward; a group moves as one block, a part alone within its group.</summary>
    private void MoveSelected(int dir)
    {
        if (CurrentPick is not { } pick) return;
        bool moved = false;
        OneStep(() => moved = LayerOrder.Move(_theme.Widgets, pick, dir));
        RefreshLayers();
        if (!moved && pick.Alone)
            _status.Text = $"\"{pick.Widget.Name}\" is already at the {(dir > 0 ? "front" : "back")} of its group. Take it out of the group (Ctrl+Shift+G) to move it further.";
    }

    private EditorPick? _lastPick;

    /// <summary>Selects a widget: the whole group it belongs to, or only this part when <paramref name="alone"/>.</summary>
    private void SelectWidget(Widget? w, bool alone = false, bool fromList = false)
    {
        _selected = w;
        _alone = w is not null && GroupScope.Normalize(_theme.Widgets, new EditorPick(w, alone)).Alone;
        if (!fromList) RefreshLayers();
        _props.Show(_theme, w, _alone);
        UpdateGroupButton();
        // say how to get into or out of a group when the pick changes to one
        var pick = CurrentPick;
        if (pick != _lastPick && pick is { } p && GroupScope.StatusText(_theme.Widgets, p) is { } text
            && (_lastPick is not { } last || last.Alone != p.Alone || last.Widget.Group != p.Widget.Group)) _status.Text = text;
        _lastPick = pick;
    }

    // ---- preview interaction ------------------------------------------------------------------------------------

    private Point ToTheme(Point p) => new(p.X / _scale, p.Y / _scale);

    /// <summary>The zoom that makes the theme fill the preview area (never smaller than 20% or bigger than 400%).</summary>
    private double DesiredScale()
    {
        if (_zoom != "Fit")
            return double.TryParse(_zoom.TrimEnd('%'), out var pct) ? pct / 100.0 : 1.0;
        var b = _stage.Bounds;
        if (b.Width < 100 || b.Height < 100) return _scale;
        var (fw, fh) = FrameOverhead();   // the bezel (and a monitor's stand) around the design
        return Math.Round(Math.Clamp(Math.Min((b.Width - 64 - fw) / _theme.Width, (b.Height - 48 - fh) / _theme.Height), 0.2, 4.0), 2);
    }

    private void OnPreviewPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_preview).Properties.IsLeftButtonPressed) return;
        Focus();
        var p = ToTheme(e.GetPosition(_preview));

        // resize handles of the selected widget take priority over everything underneath (a locked selection has none)
        if (_selected is not null && LockRules.ResizeBlocker(_theme.Widgets, _selected, _alone) is null)
        {
            var (box, free, members) = SelectionBox();
            var h = Handles.HitTest(box, free, (float)p.X, (float)p.Y, ThemeRenderer.HandleSize, 3);
            if (h != Handle.None)
            {
                _handle = h; _startRect = box; _startFont = _selected.FontSize;
                _groupScaler = members.Count > 1 ? new GroupOps.Scaler(members, box) : null;
                e.Pointer.Capture(_preview);
                return;
            }
        }

        // a widget under the pointer picks its whole group, as does the empty space inside a group's box; a double-click, or
        // Alt, picks the one part under the pointer on its own, and inside a group other parts are picked alone too
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var pick = GroupScope.Press(_theme.Widgets, (float)p.X, (float)p.Y, CurrentPick, alt, doubleClick: e.ClickCount >= 2);
        if (pick is not { } picked) { SelectWidget(null); return; }
        if (picked != CurrentPick) SelectWidget(picked.Widget, picked.Alone);
        var hit = picked.Widget;
        // a group moves together, a part picked alone moves on its own.
        // A locked widget, or a group with a locked member, is selected but not dragged.
        _drag = MoveDrag.Start(_theme.Widgets, hit, _alone, out var blocker);
        if (blocker is not null) { _status.Text = LockRules.Explain(blocker, hit); return; }
        _dragging = true;
        _dragOffset = new Point(p.X - hit.X, p.Y - hit.Y);
        e.Pointer.Capture(_preview);
    }

    private void OnPreviewMoved(object? sender, PointerEventArgs e)
    {
        var p = ToTheme(e.GetPosition(_preview));
        if (_handle != Handle.None && _selected is not null) { ResizeTo(p, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); return; }
        if (!_dragging || _drag is null) { _hoverPoint = p; UpdateCursor(p, e.KeyModifiers.HasFlag(KeyModifiers.Alt)); return; }
        _drag.MoveHeadTo(Math.Round(p.X - _dragOffset.X), Math.Round(p.Y - _dragOffset.Y));
    }

    /// <summary>Moves the selected widget, and the rest of its group unless it is picked alone or <paramref name="single"/>
    /// (Alt) is held; nothing moves when one of them is locked.</summary>
    private void Nudge(double dx, double dy, bool single)
    {
        if (_selected is null) return;
        if (LockRules.Nudge(_theme.Widgets, _selected, dx, dy, single || _alone) is { } blocker) _status.Text = LockRules.Explain(blocker, _selected);
    }

    /// <summary>Ctrl+L: locks the layers selected in the list (or the selected widget), each with its whole group; unlocks
    /// them when they are all locked already.</summary>
    private void ToggleLockSelected()
    {
        var picked = PickedInList();
        if (picked.Count == 0 && _selected is not null) picked.Add(_selected);
        // a part picked alone locks alone; several rows, or a group, lock whole groups
        bool alone = _alone && picked.Count == 1 && ReferenceEquals(picked[0], _selected);
        var targets = LockRules.ToggleTargets(_theme.Widgets, picked, alone);
        if (targets.Count == 0) { _status.Text = "Select a widget first, then press Ctrl+L to lock or unlock it."; return; }
        var locked = LockRules.Toggle(targets);
        var keep = _selected;
        RefreshLayers();
        SelectWidget(keep, _alone);
        var what = targets.Count == 1 ? $"\"{targets[0].Name}\"" : $"{targets.Count} widgets";
        _status.Text = locked
            ? $"Locked {what}. Drags, resize handles and arrow keys leave {(targets.Count == 1 ? "it" : "them")} in place; typed values still apply."
            : $"Unlocked {what}.";
    }

    /// <summary>Alt pressed or released while the pointer rests over the preview: Alt ignores group boxes, so the cursor
    /// over a group's empty space changes between move and arrow.</summary>
    private void OnAltKey(KeyEventArgs e, bool down)
    {
        if (e.Key is not (Key.LeftAlt or Key.RightAlt) || _hoverPoint is not { } p || _dragging || _handle != Handle.None) return;
        UpdateCursor(p, down);
    }

    /// <summary>Resize cursors over the selection's handles; the move cursor over anything a press would drag
    /// (a widget, or the empty space inside a group's box); the arrow elsewhere.</summary>
    private void UpdateCursor(Point p, bool alt)
    {
        Handle h = Handle.None;
        if (_selected is not null && LockRules.ResizeBlocker(_theme.Widgets, _selected, _alone) is null)
        {
            var (box, free, _) = SelectionBox();
            h = Handles.HitTest(box, free, (float)p.X, (float)p.Y, ThemeRenderer.HandleSize, 3);
        }
        // locked things get the plain arrow: a press selects them but does not drag
        bool movable = h == Handle.None && GroupScope.Press(_theme.Widgets, (float)p.X, (float)p.Y, CurrentPick, alt, false) is { } hit
            && LockRules.Blocker(GroupScope.Targets(_theme.Widgets, hit), hit.Widget) is null;
        var type = h switch
        {
            Handle.TopLeft => StandardCursorType.TopLeftCorner,
            Handle.BottomRight => StandardCursorType.BottomRightCorner,
            Handle.TopRight => StandardCursorType.TopRightCorner,
            Handle.BottomLeft => StandardCursorType.BottomLeftCorner,
            Handle.Left or Handle.Right => StandardCursorType.SizeWestEast,
            Handle.Top or Handle.Bottom => StandardCursorType.SizeNorthSouth,
            _ when movable => StandardCursorType.SizeAll,
            _ => StandardCursorType.Arrow,
        };
        if (!_cursors.TryGetValue(type, out var c)) _cursors[type] = c = new Cursor(type);
        _preview.Cursor = c;
    }

    /// <summary>Bars, images and panels resize by edges; text widgets scale their font from the corners. Shift keeps the aspect ratio.</summary>
    /// <summary>The selected widget, and the box its resize handles sit on: the whole group's outline when it belongs to one.</summary>
    private (SKRect box, bool free, List<Widget> members) SelectionBox()
    {
        var members = GroupScope.Targets(_theme.Widgets, new EditorPick(_selected!, _alone));
        return members.Count > 1
            ? (GroupOps.Union(members), true, members)
            : (_selected!.LastBounds, Handles.IsFree(_selected), members);
    }

    private void ResizeTo(Point p, bool keepAspect)
    {
        var w = _selected!;
        double px = Math.Round(p.X), py = Math.Round(p.Y);
        var r = _startRect;
        bool left = _handle is Handle.TopLeft or Handle.Left or Handle.BottomLeft;
        bool top = _handle is Handle.TopLeft or Handle.Top or Handle.TopRight;

        if (_groupScaler is not null)
        {
            _groupScaler.Apply(GroupOps.DragRect(r, _handle, px, py, keepAspect, 8));
            return;
        }

        if (Handles.IsFree(w))
        {
            var d = GroupOps.DragRect(r, _handle, px, py, keepAspect);
            w.X = d.Left; w.Y = d.Top; w.Width = d.Width; w.Height = d.Height;
            return;
        }

        // text: the corner opposite the handle stays put and the font scales
        double ox = left ? r.Right : r.Left, oy = top ? r.Bottom : r.Top;
        double sw = Math.Max(r.Width, 1), sh = Math.Max(r.Height, 1);
        double scale = Math.Max(Math.Abs(px - ox) / sw, Math.Abs(py - oy) / sh);
        double font = Math.Clamp(Math.Round(_startFont * scale), 4, 400);
        double real = font / _startFont;
        double newW = sw * real, newH = sh * real;
        double newLeft = left ? ox - newW : ox, newTop = top ? oy - newH : oy;
        w.FontSize = font;
        w.Y = Math.Round(newTop);
        w.X = Math.Round(w.Align switch { TextAlign.Right => newLeft + newW, TextAlign.Center => newLeft + newW / 2, _ => newLeft });
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox or NumericUpDown or ComboBox) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.Key == Key.Z && !shift) { DoUndo(); e.Handled = true; return; }
            if (e.Key == Key.Y || (e.Key == Key.Z && shift)) { DoRedo(); e.Handled = true; return; }
            if (e.Key == Key.L && !shift) { ToggleLockSelected(); e.Handled = true; return; }
            if (e.Key == Key.G) { RunGroupAction(shift ? GroupAction.Ungroup : GroupAction.Group); e.Handled = true; return; }
        }
        if (e.Key == Key.Escape && _selected is not null)
        {
            // one level up: a part alone -> its whole group -> nothing
            var up = GroupScope.Escape(_theme.Widgets, CurrentPick);
            SelectWidget(up?.Widget, up?.Alone ?? false);
            e.Handled = true;
            return;
        }
        if (_selected is null) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: Nudge(-step, 0, e.KeyModifiers.HasFlag(KeyModifiers.Alt)); break;
            case Key.Right: Nudge(step, 0, e.KeyModifiers.HasFlag(KeyModifiers.Alt)); break;
            case Key.Up: Nudge(0, -step, e.KeyModifiers.HasFlag(KeyModifiers.Alt)); break;
            case Key.Down: Nudge(0, step, e.KeyModifiers.HasFlag(KeyModifiers.Alt)); break;
            case Key.Delete: DeleteSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- rendering / display ------------------------------------------------------------------------------------

    private bool? _seeThrough;
    private static IBrush? _checker;

    /// <summary>A see-through background shows a checkerboard behind the design (the desktop widget shows the desktop there).</summary>
    private void SetStageBackdrop(bool seeThrough)
    {
        if (_seeThrough == seeThrough) return;
        _seeThrough = seeThrough;
        _screenArea.Background = seeThrough ? (_checker ??= Checker()) : Brushes.Black;
    }

    private static unsafe IBrush Checker()
    {
        const int n = 16, cell = 8;
        var wb = new WriteableBitmap(new PixelSize(n, n), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = wb.Lock())
        {
            for (int y = 0; y < n; y++)
            {
                var row = (uint*)((byte*)fb.Address + (long)y * fb.RowBytes);
                for (int x = 0; x < n; x++) row[x] = ((x / cell + y / cell) % 2 == 0) ? 0xFF3C3C3Cu : 0xFF2A2A2Au;
            }
        }
        return new ImageBrush(wb) { TileMode = TileMode.Tile, Stretch = Stretch.None, DestinationRect = new RelativeRect(0, 0, n, n, RelativeUnit.Absolute) };
    }

    private unsafe void RenderPreview()
    {
        try
        {
            bool resized = _bmp is null || _bmp.Width != _theme.Width || _bmp.Height != _theme.Height;
            if (resized)
            {
                _canvas?.Dispose(); _bmp?.Dispose();
                _bmp = new SKBitmap(new SKImageInfo(_theme.Width, _theme.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                _canvas = new SKCanvas(_bmp);
                _wb = new WriteableBitmap(new PixelSize(_theme.Width, _theme.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                _preview.Source = _wb;
                UpdateFrame();   // an LCD module or a monitor around the design, by its size
            }
            var desired = DesiredScale();
            if (resized || Math.Abs(desired - _scale) > 0.004)
            {
                _scale = desired;
                _preview.Width = _theme.Width * _scale;
                _preview.Height = _theme.Height * _scale;
                _sizeText.Text = $"{_theme.Width} × {_theme.Height} px, shown at {_scale * 100:0}%";
            }
            _renderer.Render(_canvas!, _theme, _hub, _selected, selectedAlone: _alone);
            _props.RefreshPosition();   // a group's X, Y, Width and Height follow where its widgets were just drawn
            SetStageBackdrop(Backgrounds.IsSeeThrough(Backgrounds.Of(_theme, _theme.ActivePage)));
            using var fb = _wb!.Lock();
            var src = (byte*)_bmp.GetPixels();
            var dst = (byte*)fb.Address;
            var rowBytes = Math.Min(_bmp.RowBytes, fb.RowBytes);
            for (int y = 0; y < _bmp.Height; y++)
                Buffer.MemoryCopy(src + (long)y * _bmp.RowBytes, dst + (long)y * fb.RowBytes, rowBytes, rowBytes);
            _preview.InvalidateVisual();
        }
        catch (InvalidOperationException) { /* collection changed mid-render; next tick */ }
    }

    private void SlowTick()
    {
        // video widgets need FFmpeg; offer a one-click install when one is present and it is missing.
        // The search (PATH, winget folders) runs in the background; this tick shows the last answer.
        bool hasVideo = _theme.Widgets.Any(w => w.Kind == WidgetKind.Image && Ffmpeg.IsVideo(w.ImagePath));
        if (hasVideo) _ffmpegFound.Poke();
        bool needFfmpeg = hasVideo && !_ffmpegFound.Value;
        _ffmpegNotice.IsVisible = needFfmpeg || _installingFfmpeg;
        _ffmpegBtn.IsEnabled = !_installingFfmpeg;
        _ffmpegBtn.Content = _installingFfmpeg ? "Installing..." : "Install FFmpeg";

        _trayProbe.Poke();                     // asks the tray in the background; the answer is at most a tick or two old
        var tray = _trayProbe.Value;

        if (_pusher is { IsAlive: false } && !_restarting) Observe(RestartDeadPusherAsync(), "Could not restart the display");
        if (_pusher is { } p)
        {
            if (p.LastError is { } e2) _status.Text = "USB display problem: " + e2;
            else if (p.LastRenderError is { } re) _status.Text = "Could not draw the theme: " + re;   // USB is fine; reopening would not help
        }
        else if (_liveToRunner)
        {
            // a tray app that is still there but slow keeps the live link (LiveSendGate says it did not answer); a gone one ends it
            if (tray is TrayState.None or TrayState.OtherAccount)
            {
                _send.IsChecked = false;
                _status.Text = "The Glance tray app stopped, so showing edits live ended." + (TrayPresence.Explain(tray) is { } why ? " " + why : "");
            }
        }
        UpdateStatus(tray);
    }

    private async Task InstallFfmpegAsync()
    {
        if (_installingFfmpeg) return;
        _installingFfmpeg = true;
        _status.Text = "Installing FFmpeg for your user via winget (Gyan.FFmpeg). This can take a minute.";
        try
        {
            // per-user is enough: video is decoded by your own editor and tray app, never by the Glance service
            using var proc = Process.Start(SetupChecks.WingetInstallStartInfo(SetupChecks.FfmpegId, machineScope: false))!;
            var drain = Task.WhenAll(proc.StandardOutput.ReadToEndAsync(), proc.StandardError.ReadToEndAsync());   // a full pipe would stall winget
            await proc.WaitForExitAsync();
            await drain;
            Ffmpeg.Reset();
            var found = await Task.Run(() => Ffmpeg.Find() is not null);   // a full search; it also refills the cache the renderer reads
            _ffmpegFound.Report(found);
            _renderer.ClearImageCache();
            _status.Text = found ? "FFmpeg is installed. Video backgrounds are ready." : $"FFmpeg was not found after the install (winget exit code {proc.ExitCode}).";
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 2) { _status.Text = "winget was not found. Install the App Installer from the Microsoft Store, then try again."; }
        catch (Exception ex) { _status.Text = "FFmpeg install failed: " + ex.Message; }
        finally { _installingFfmpeg = false; }
    }

    // ---- live streaming to the tray app (when it runs, it draws the display) ---------------------------------------

    private bool _liveToRunner;
    private readonly LiveSendGate _liveGate = new();   // one send at a time, newest snapshot, retried until the runner says OK
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private void StartLive()
    {
        _liveToRunner = true; _liveGate.Reset(); _keepAlive.Reset();
        _liveTimer.Tick -= OnLiveTick; _liveTimer.Tick += OnLiveTick;
        _liveTimer.Start();
        // one ordered link (M5): these arrive before the LIVE below, and a later LIVE_CLEAR after it
        RunnerClient.Post(ControlCommand.Resume);
        foreach (var c in LiveKeepAlive.RestoreCommands(_settings.Brightness, DesiredPin)) RunnerClient.Post(c);
        PushLive();
        _status.Text = LiveSendGate.ShowingText;
    }

    private void StopLive()
    {
        _liveTimer.Stop();
        if (!_liveToRunner) return;
        _liveToRunner = false;
        RunnerClient.Post(ControlCommand.LiveClear);   // behind any LIVE still on its way, never before it (M5)
    }

    private void OnLiveTick(object? s, EventArgs e)
    {
        PushLive();
        KeepLive();
    }

    private readonly LiveKeepAlive _keepAlive = new();

    /// <summary>
    /// M5: the tray shows the live theme only while the editor keeps it alive (a 5 s lease). If the tray no longer holds it (it
    /// restarted, or the lease ran out), the pin and brightness go again and then the theme (M2). If another editor took the
    /// display over, live sending stops here instead of taking it back every heartbeat (M1). Monotonic time (L1).
    /// </summary>
    private void KeepLive()
    {
        if (!_liveToRunner || !_keepAlive.TryBegin(MonotonicClock.Now)) return;
        RunnerClient.SendAsync(ControlCommand.LiveKeep).ContinueWith(t =>
        {
            var reply = t.IsCompletedSuccessfully ? t.Result : null;
            Dispatcher.UIThread.Post(() =>
            {
                var result = _keepAlive.Complete(reply);
                if (!_liveToRunner) return;
                if (result == KeepResult.Resend)
                {
                    foreach (var c in LiveKeepAlive.RestoreCommands(_settings.Brightness, DesiredPin)) RunnerClient.Post(c);
                    _liveGate.Lost();   // the next tick sends the theme, after these
                }
                else if (result == KeepResult.Taken)
                {
                    _send.IsChecked = false;   // runs ToggleSend(false), which sets its own status; ours goes after it
                    _status.Text = "Another Glance editor is showing its edits on the display now, so live sending stopped here. Turn on Show edits live to take it back.";
                }
            });
        });
    }

    /// <summary>Turns the display black right now, whoever is driving it. The USB and pipe work runs on <see cref="_displayWork"/>.</summary>
    private async Task TurnDisplayOffAsync()
    {
        StopLive();
        _send.IsChecked = false;          // runs ToggleSend(false), which queues the release (it blanks the screen as it closes)
        var generation = _sendGeneration;
        _offBtn.IsEnabled = false;        // one at a time
        _status.Text = "Turning the display off...";
        try
        {
            var (tray, busy, error) = await _displayWork.Run(() =>
            {
                _display.Release(blank: true, DisplayPusher.StopTimeout);   // nothing left to release when ToggleSend's ran first
                var t = RunnerClient.Probe();   // M13: a round trip to this user's tray, not a process name
                if (t == TrayState.Answering)
                {
                    RunnerClient.Send(ControlCommand.Pause);   // the runner blanks it and stops drawing (in order behind LIVE_CLEAR)
                    return (t, (string?)null, (string?)null);
                }
                if (_display.StillClosing() is { } b) return (t, b, null);   // the old loop blanks and closes it when its stuck transfer gives up
                return (t, null, Glance.Core.Service.DisplayConnector.TryBlank());
            });
            _trayProbe.Report(tray);
            bool runner = tray == TrayState.Answering;
            if (generation != _sendGeneration) return;   // Send was ticked again meanwhile: its status wins
            _status.Text = runner ? "Display off (the tray app is paused). Turn on Show edits live to turn it back on."
                         : busy ?? (error is { } err ? "Could not turn the display off: " + err : "Display off. Turn on Show edits live to turn it back on.");
        }
        catch (Exception ex) { _status.Text = "Could not turn the display off: " + ex.Message; }
        finally { _offBtn.IsEnabled = true; }
    }

    /// <summary>Sends the current theme to the runner whenever it changed, or again after a failed send (see <see cref="LiveSendGate"/>).</summary>
    private void PushLive()
    {
        if (!_liveToRunner) return;
        string snap;
        try { snap = _theme.ToSnapshot(); } catch { return; }
        if (_liveGate.TryBegin(snap) is not { } send) return;
        var folder = _theme.BaseFolder;
        RunnerClient.SendLiveAsync(snap, folder).ContinueWith(t =>
        {
            var reply = t.IsCompletedSuccessfully ? t.Result : null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_liveGate.Complete(send, reply) is { } text && _liveToRunner) _status.Text = text;
            });
        });
    }

    /// <summary>
    /// The pusher's loop ended without being stopped (it should not, but it must never freeze the display silently): reopen it,
    /// through the same power and "still closing" checks as any other open. While Windows sleeps it stays closed and the wake-up
    /// path reopens it; after a session end it stays closed.
    /// </summary>
    private async Task RestartDeadPusherAsync()
    {
        _restarting = true;
        try
        {
            var generation = _sendGeneration;
            var open = OpenArgsNow();
            var (result, why, error) = await _displayWork.Run(() =>
            {
                _openArgs = open;
                var r = _display.RestartIfDead(out var w, out var e);
                return (r, w, e);
            });
            switch (result)
            {
                case PusherSlot.RestartResult.Reopened:
                    if (generation == _sendGeneration) _status.Text = "The display stopped (" + why + "); reopened it.";
                    break;
                case PusherSlot.RestartResult.NotNow:
                    if (_display.Power.Suspended) _resumeAfterSleep = true;
                    break;
                case PusherSlot.RestartResult.Failed when generation == _sendGeneration:
                    _send.IsChecked = false;   // runs ToggleSend(false), which sets its own status; ours goes after it
                    _status.Text = "The display stopped (" + why + ") and could not be reopened: " + error;
                    break;
            }
        }
        finally { _restarting = false; }
    }

    /// <summary>What a new pusher starts with. Read on the UI thread (Avalonia controls refuse other threads), used by <see cref="OpenPusher"/>.</summary>
    private (int Brightness, int? Pin) OpenArgsNow() => (_settings.Brightness, DesiredPin);
    private (int Brightness, int? Pin) _openArgs;   // set by the _displayWork item that opens, just before it opens

    [WorkerThread]
    private DisplayPusher OpenPusher() => new(() => _theme, _hub, _openArgs.Brightness) { PinnedPage = _openArgs.Pin };

    /// <summary>Opens the display on <see cref="_displayWork"/>; on failure turns Show edits live off and says why.</summary>
    private async Task<bool> StartSendingAsync(int generation)
    {
        var open = OpenArgsNow();
        var (opened, error) = await _displayWork.Run(() => { _openArgs = open; return (_display.TryOpen(out var e), e); });
        if (generation != _sendGeneration) return opened;   // unticked meanwhile: the release it queued runs after this open
        if (opened) { _status.Text = "Sending to the display..."; return true; }
        bool deviceProblem = _display.PowerReason is null && _display.StillClosing() is null;
        _send.IsChecked = false;   // runs ToggleSend(false), which sets its own status; ours goes after it
        _status.Text = error + (deviceProblem ? "  (No display? Use Virtual display to preview and demo your theme on screen.)" : "");
        return false;
    }

    /// <summary>
    /// Show edits live turned on or off. Returns at once: the release, the "is the tray app running?" check and the open run
    /// on <see cref="_displayWork"/> in the order they were asked for, so ticking it again quickly never opens before the
    /// release has finished. A slow open whose toggle is no longer the latest changes no UI (<see cref="_sendGeneration"/>).
    /// </summary>
    private void ToggleSend(bool on)
    {
        var generation = ++_sendGeneration;
        Observe(_displayWork.Run(() => _display.Release(blank: true, DisplayPusher.StopTimeout)), "Could not stop the display");   // also releases an open still running
        StopLive();
        if (!on) { _status.Text = "Stopped sending."; return; }
        Observe(StartSendingOrLiveAsync(generation), "Could not start sending to the display",
            reset: () => { if (generation == _sendGeneration) _send.IsChecked = false; });   // never left ticked on "Connecting..."
    }

    private async Task StartSendingOrLiveAsync(int generation)
    {
        _status.Text = "Connecting to the display...";
        // M13 + live-lease review L2: ask this user's tray now (a round trip, in order behind the release), not a cached answer
        var tray = await _displayWork.Run(() => RunnerClient.Probe());
        _trayProbe.Report(tray);
        if (generation != _sendGeneration) return;
        if (tray == TrayState.Answering) { StartLive(); return; }
        if (tray == TrayState.None) { await StartSendingAsync(generation); return; }
        // a tray app is there but the editor cannot use it: do not fight it for the display, say why instead
        _send.IsChecked = false;   // runs ToggleSend(false), which sets its own status; ours goes after it
        _status.Text = TrayPresence.Explain(tray) ?? "Could not tell whether the Glance tray app runs; try again in a moment.";
    }


    // ---- shutdown, sign-out, sleep and wake while the editor itself drives the display ------------------------------

    private readonly DisplayPowerPolicy _power = new();
    private SessionPowerWatcher? _powerWatcher;
    private volatile bool _resumeAfterSleep;

    /// <summary>The blank started while the window closed. <see cref="Program"/> waits for it (bounded) before the process exits.</summary>
    internal static Task? PendingExitBlank { get; private set; }

    /// <summary>The last commands to the tray app (LIVE_CLEAR) while the window closed; waited for like <see cref="PendingExitBlank"/>.</summary>
    internal static Task? PendingTrayClose { get; private set; }

    /// <summary>The settings save started while the window closed (off the UI thread); waited for like <see cref="PendingExitBlank"/>.</summary>
    internal static Task? PendingSettingsSave { get; private set; }

    /// <summary>How long the exit waits for the tray app to take the last commands (M5). If it is too slow, the tray still ends the
    /// live preview itself when the editor's connection closes.</summary>
    private static readonly TimeSpan TrayCloseBudget = TimeSpan.FromSeconds(2);

    internal static void WaitForExitBlank()
    {
        // both started while the window closed and run side by side: one shared budget, not one after the other
        var tasks = new[] { PendingExitBlank, PendingTrayClose, PendingSettingsSave }.OfType<Task>().ToArray();
        try { Task.WaitAll(tasks, PowerBlank.SessionEndBudget); } catch { /* best effort */ }   // ui-thread-ok: the message loop has ended; bounded
    }

    private void StartPowerWatcher()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { _powerWatcher = new SessionPowerWatcher(OnPowerEvent, log: m => Trace.WriteLine("Glance power: " + m)); }
        catch (Exception ex)
        {
            Trace.WriteLine("Glance power watcher failed: " + ex);
            _status.Text = "Could not watch for shutdown and sleep, so the display will not be turned off then: " + ex.Message;
        }
    }

    /// <summary>
    /// Runs on a watcher thread while Windows waits for the answer, so the blank happens here and never needs the UI thread.
    /// It is bounded (<see cref="PusherSlot.BlankForPowerEvent"/>). For sleep this is the only path; for a shutdown Avalonia
    /// usually closes the window first (see <c>Closing</c>), and this is the backup, for example when an installer closes the app.
    /// </summary>
    private void OnPowerEvent(PowerEvent e)
    {
        var action = _power.Handle(e);   // the policy has its own lock: from now on the slot refuses to open
        if (action is PowerAction.BlankAndStop or PowerAction.BlankAndHold)
        {
            var result = _display.BlankForPowerEvent(e, out bool hadOne);
            Trace.WriteLine($"Glance power: {e} -> {action}, blank {result}");
            if (action == PowerAction.BlankAndHold)
            {
                _resumeAfterSleep = hadOne;
                if (hadOne) Dispatcher.UIThread.Post(() => _status.Text = "Display off while Windows sleeps.");
            }
        }
        if (e == PowerEvent.SessionEnding)
            Dispatcher.UIThread.Post(() => { try { Close(); } catch { /* already closing */ } }); // an installer asked the app to close
        else if (action == PowerAction.Reopen && _resumeAfterSleep)
        {
            _resumeAfterSleep = false;
            Dispatcher.UIThread.Post(ResumeSendingAfterSleep);
        }
    }

    /// <summary>After wake, reopen the display if the editor was sending to it. USB can take a while to come back (hibernate, hubs).</summary>
    private async void ResumeSendingAfterSleep()
    {
        string? error = null;
        _status.Text = "Waiting for the display after wake...";
        foreach (var delay in ResumeRetry.Delays())
        {
            await Task.Delay(delay);
            if (_send.IsChecked != true || _pusher is not null || _liveToRunner || !_power.MayDrive) return; // the user (or Windows) moved on
            var generation = _sendGeneration;
            var open = OpenArgsNow();
            (var opened, error) = await _displayWork.Run(() => { _openArgs = open; return (_display.TryOpen(out var e), e); });
            if (generation != _sendGeneration) return;   // Send was toggled while it opened; that toggle decides
            if (opened) { _status.Text = "Sending to the display..."; return; }
        }
        _send.IsChecked = false;   // runs ToggleSend(false), which sets its own status; ours goes after it
        _status.Text = "Could not reopen the display after waking up: " + error;
    }
}
