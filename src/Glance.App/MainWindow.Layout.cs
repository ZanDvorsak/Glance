using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Glance.App.Services;
using Glance.App.Ui;
using Glance.App.Views;
using Glance.Core.Display;
using Glance.Core.Editing;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using Glance.Core.Threading;

namespace Glance.App;

/// <summary>
/// The editor's layout (see docs/design/editor-redesign.md):
/// <code>
/// File Help | theme name, saved state | Save Undo Redo          Show edits live | Show on: USB display, Desktop widget, Full screen
/// Add (widget types, More widgets) | page tabs, the design framed like its output, size/zoom/page timing/Preview window | inspector
/// Layers (list and its tools)      |                                                                                   | (widget or Screen)
/// status message                                              Sensors: ... | USB display: ... | Tray app: ...
/// </code>
/// Colours, type and radii come from App.axaml, sizes and glyphs from <see cref="Tokens"/> and <see cref="Glyphs"/>.
/// </summary>
public sealed partial class MainWindow
{
    // top bar
    private readonly TextBlock _themeName = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 };
    private readonly TextBlock _savedText = Kit.Text("", "caption");
    private readonly MenuItem _recentMenu = new() { Header = "Open _recent" };
    private ShowOnBar _showOn = null!;

    // centre
    private readonly StackPanel _pageTabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly NumericUpDown _pageDuration = new() { Width = 108, Minimum = 1, Maximum = 3600, Increment = 1, Value = 10, FormatString = "0" };
    private readonly CheckBox _autoRotate = new() { Content = "Rotate pages", IsChecked = true };
    private readonly StackPanel _pageTiming = new() { Orientation = Orientation.Horizontal, Spacing = Tokens.S2, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _zoomCombo = new() { Width = 96, ItemsSource = new[] { "Fit", "50%", "100%", "150%", "200%", "300%" }, SelectedIndex = 0 };
    private readonly TextBlock _sizeText = Kit.Text("", "caption");
    private readonly Border _screenArea = new() { ClipToBounds = true, Background = Brushes.Black, CornerRadius = new CornerRadius(2) };
    private readonly Border _frame = new() { HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(1) };
    private readonly Control _lcdTab = LcdTab(), _stand = Stand();
    private Border _stage = null!;
    private Border _ffmpegNotice = null!;
    private bool _syncingPageBar;
    private StageFrame _frameKind = (StageFrame)(-1);

    // left column
    private readonly TextBlock _layersEmpty = Kit.Text("Nothing on this page yet. Add a widget above, or pick a ready-made one from More widgets.", "hint");

    // status bar
    private readonly TextBlock _sensorText = Kit.Text("", "caption");
    private readonly TextBlock _usbText = Kit.Text("", "caption");
    private readonly TextBlock _trayText = Kit.Text("", "caption");

    // background answers read without waiting (M7)
    private readonly BackgroundProbe<IReadOnlyList<NamedMonitor>> _monitorsProbe = new(DisplayMonitors.Read, Array.Empty<NamedMonitor>());
    private int _ticks;

    private Control BuildLayout()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto") };
        var top = BuildTopBar();
        root.Children.Add(top);
        var line1 = Kit.Divider(); Grid.SetRow(line1, 1); root.Children.Add(line1);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{Tokens.LeftColumn},*,{Tokens.RightColumn}") };
        Grid.SetRow(body, 2);
        var left = BuildLeft(); Grid.SetColumn(left, 0);
        var centre = BuildCentre(); Grid.SetColumn(centre, 1);
        var right = BuildRight(); Grid.SetColumn(right, 2);
        body.Children.Add(left); body.Children.Add(centre); body.Children.Add(right);
        root.Children.Add(body);

        var line2 = Kit.Divider(); Grid.SetRow(line2, 3); root.Children.Add(line2);
        var status = BuildStatusBar(); Grid.SetRow(status, 4);
        root.Children.Add(status);
        return root;
    }

    // ---- top bar ------------------------------------------------------------------------------------------------

    private Control BuildTopBar()
    {
        var menu = new Menu { VerticalAlignment = VerticalAlignment.Center, Items = { BuildFileMenu(), BuildHelpMenu() } };

        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Tokens.S3, 0, Tokens.S2, 0), Children = { _themeName, _savedText } };
        ToolTip.SetTip(name, "The theme you are editing. Change its name in Screen (click an empty part of the stage).");

        var save = Kit.IconButton(Glyphs.Save, "Save (Ctrl+S)", () => Observe(SaveAsync(false), "Could not save"));
        _fileButtons.Add(save);
        _undoBtn = Kit.IconButton(Glyphs.Undo, "Undo (Ctrl+Z)", DoUndo);
        _redoBtn = Kit.IconButton(Glyphs.Redo, "Redo (Ctrl+Y)", DoRedo);
        UpdateUndoButtons();
        var edit = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { save, _undoBtn, _redoBtn } };

        _send.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Kit.Glyph(Glyphs.Live, 14), new TextBlock { Text = "Show edits live", VerticalAlignment = VerticalAlignment.Center } } };
        _send.VerticalAlignment = VerticalAlignment.Center;
        _send.Classes.Add("live");
        ToolTip.SetTip(_send, "Show your unsaved changes while you edit: on the USB display, and on the widget and full screen when the tray app runs. Save keeps them.");
        AutomationProperties.SetName(_send, "Show edits live");

        _showOn = new ShowOnBar(BuildUsbOptions(), SetLcdEnabledAsync, () => _trayProbe.Value, () => _trayProbe.Poke());

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto"), Margin = new Thickness(Tokens.S2, Tokens.S2, Tokens.S3, Tokens.S2) };
        grid.Children.Add(menu);
        Grid.SetColumn(name, 1); grid.Children.Add(name);
        Grid.SetColumn(edit, 2); grid.Children.Add(edit);
        _send.Margin = new Thickness(Tokens.S3, 0, Tokens.S4, 0);
        Grid.SetColumn(_send, 4); grid.Children.Add(_send);
        Grid.SetColumn(_showOn, 5); grid.Children.Add(_showOn);

        // the usual file shortcuts (they also work while a text box has the focus)
        void Key(string gesture, Action action) => KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse(gesture), Command = new RelayCommand(action) });
        Key("Ctrl+N", NewTheme);
        Key("Ctrl+O", () => Observe(OpenAsync(), "Could not open"));
        Key("Ctrl+S", () => Observe(SaveAsync(false), "Could not save"));
        Key("Ctrl+Shift+S", () => Observe(SaveAsync(true), "Could not save"));
        return grid;
    }

    private MenuItem BuildFileMenu()
    {
        MenuItem Item(string header, string? glyph, Action click, string? gesture = null, bool fileWork = true)
        {
            var item = new MenuItem { Header = header };
            if (glyph is not null) item.Icon = Kit.Glyph(glyph, 14);
            if (gesture is not null) item.InputGesture = KeyGesture.Parse(gesture);
            item.Click += (_, _) => click();
            if (fileWork) _fileButtons.Add(item);   // disabled while a file operation runs (BeginFileWork)
            return item;
        }
        _fileButtons.Add(_recentMenu);
        RebuildRecentMenu();
        return new MenuItem
        {
            Header = "_File",
            Items =
            {
                Item("_New theme...", Glyphs.New, NewTheme, "Ctrl+N"),
                Item("_Open...", Glyphs.Open, () => Observe(OpenAsync(), "Could not open"), "Ctrl+O"),
                _recentMenu,
                new Separator(),
                Item("_Save", Glyphs.Save, () => Observe(SaveAsync(false), "Could not save"), "Ctrl+S"),
                Item("Save _as...", null, () => Observe(SaveAsync(true), "Could not save"), "Ctrl+Shift+S"),
                new Separator(),
                Item("_Import an AIDA64 theme...", Glyphs.Import, () => Observe(ImportAidaAsync(), "Could not import")),
                Item("_Export to share (.glance file)...", Glyphs.Export, () => Observe(ExportAsync(), "Could not export")),
                new Separator(),
                Item("E_xit", null, Close, fileWork: false),
            },
        };
    }

    private void RebuildRecentMenu()
    {
        var items = _settings.RecentThemes.Select(path =>
        {
            var item = new MenuItem { Header = RecentThemes.Label(path) };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => Observe(OpenPathAsync(path), "Could not open");
            return (object)item;
        }).ToList();
        if (items.Count == 0) items.Add(new MenuItem { Header = "No themes opened yet", IsEnabled = false });
        _recentMenu.ItemsSource = items;
    }

    /// <summary>Remembers a theme in File > Open recent (saved with the other settings).</summary>
    private void NoteRecent(string path)
    {
        _settings.RecentThemes = RecentThemes.Push(_settings.RecentThemes, path);
        RebuildRecentMenu();
    }

    private MenuItem BuildHelpMenu()
    {
        MenuItem Item(string header, string glyph, Action click)
        {
            var item = new MenuItem { Header = header, Icon = Kit.Glyph(glyph, 14) };
            item.Click += (_, _) => click();
            return item;
        }
        return new MenuItem
        {
            Header = "_Help",
            Items =
            {
                Item("_Setup check...", Glyphs.Setup, OpenSetupCheck),
                Item("_Background service and tray app...", Glyphs.Service, () => Observe(new ServiceWindow().ShowDialog(this), "Could not open the service window")),
                new Separator(),
                Item("_Keyboard shortcuts", Glyphs.Info, () => Observe(new ReportWindow("Keyboard shortcuts", "Keyboard shortcuts", Shortcuts).ShowDialog(this), "Could not show the shortcuts")),
            },
        };
    }

    private static readonly string[] Shortcuts =
    {
        "Ctrl+N: new theme",
        "Ctrl+O: open a theme",
        "Ctrl+S: save; Ctrl+Shift+S: save as",
        "Ctrl+Z: undo; Ctrl+Y or Ctrl+Shift+Z: redo",
        "Arrow keys: move the selected widget by 1 px, with Shift by 10 px",
        "Double-click a part of a group, or click it in Layers: select just that part, so dragging, the handles, the arrow keys and X/Y move it on its own",
        "Esc: from one part back to its whole group, then nothing selected",
        "Alt with the arrow keys or a drag: move one widget of a group on its own",
        "Shift while resizing: keep the proportions",
        "Delete: delete the selected widget",
        "Ctrl+L: lock or unlock the selected widget and its group (only the part, when one part is selected on its own), so drags, handles and arrow keys leave it in place",
        "Ctrl+click or Shift+click in Layers: select several layers; Ctrl+G groups them",
        "Ctrl+Shift+G: ungroup the selected group, or take a part selected on its own out of its group",
        "In the preview window: Space or Right for the next page, Left for the previous one, F11 for full screen, Esc to leave full screen",
    };

    /// <summary>The USB display's options, shown in its "Show on" flyout (the editor owns the display, so it builds them).</summary>
    private Control BuildUsbOptions()
    {
        var slider = new Slider { Minimum = 0, Maximum = 7, Value = _settings.Brightness, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, "Brightness");
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty) return;
            _settings.Brightness = (int)Math.Round(slider.Value);
            _pusher?.SetBrightness(_settings.Brightness);
            if (_liveToRunner) RunnerClient.Post(ControlCommand.Brightness(_settings.Brightness));
        };
        _pinDisplay.Content = "Keep showing the page you are editing";
        _pinDisplay.IsChecked = _settings.PinDisplayToPage;
        _pinDisplay.IsCheckedChanged += (_, _) => { _settings.PinDisplayToPage = _pinDisplay.IsChecked == true; ApplyPins(); };
        ToolTip.SetTip(_pinDisplay, "Off: the display rotates through all pages while you edit. On: it stays on the page you are editing.");
        _offBtn = Kit.Button("Turn the display off", () => Observe(TurnDisplayOffAsync(), "Could not turn the display off"), Glyphs.Power);
        ToolTip.SetTip(_offBtn, "Turns the display black (backlight off). Show edits live turns it back on.");
        return new StackPanel
        {
            Spacing = Tokens.S2,
            Children = { Kit.Row("Brightness", slider, 88), _pinDisplay, _offBtn },
        };
    }

    // ---- left column: add widgets, layers ---------------------------------------------------------------------------

    private Control BuildLeft()
    {
        var add = new UniformGrid { Columns = 2 };
        foreach (var k in Enum.GetValues<WidgetKind>())
        {
            var kind = k;
            var b = Kit.QuietButton(Kit.KindIcon(kind), Kit.KindShortName(kind), Kit.KindName(kind) + ": " + Kit.KindHint(kind), () => Observe(AddWidgetAsync(kind), "Could not add the widget"));
            AutomationProperties.SetName(b, "Add " + Kit.KindName(kind));
            add.Children.Add(b);
        }
        var more = Kit.QuietButton(Kit.Glyph(Glyphs.Gallery), "More widgets...", "Ready-made cards, gauges and graphs wired to this PC's sensors", OpenGallery);

        var layerTools = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 0,
            Children =
            {
                Kit.IconButton(Glyphs.Up, "Bring forward", () => MoveSelected(+1), 14),
                Kit.IconButton(Glyphs.Down, "Send backward", () => MoveSelected(-1), 14),
                Kit.IconButton(Glyphs.Duplicate, "Duplicate", DuplicateSelected, 14),
                Kit.IconButton(Glyphs.Delete, "Delete (Del)", DeleteSelected, 14),
                BuildGroupButton(),   // last: its label changes with the selection
            },
        };
        var layersHead = new StackPanel
        {
            Margin = new Thickness(0, Tokens.S4, 0, Tokens.S1),
            Children = { Kit.Text("Layers", "section"), Kit.Text("The top of the list is in front.", "hint") },
        };
        _layersEmpty.Margin = new Thickness(Tokens.S2, Tokens.S2);
        var list = new Panel { Children = { _layers, _layersEmpty } };

        var dock = new DockPanel { Margin = new Thickness(Tokens.S3, Tokens.S3, Tokens.S3, Tokens.S2) };
        var addHead = Kit.Text("Add", "section");
        addHead.Margin = new Thickness(Tokens.S2, 0, 0, Tokens.S1);
        foreach (var c in new Control[] { addHead, add, more, layersHead, layerTools }) { DockPanel.SetDock(c, Dock.Top); dock.Children.Add(c); }
        layersHead.Margin = new Thickness(Tokens.S2, Tokens.S4, 0, Tokens.S1);
        dock.Children.Add(list);
        return dock;
    }

    private readonly Button _groupBtn = new();
    private readonly TextBlock _groupBtnIcon = Kit.Glyph(Glyphs.Group, 14), _groupBtnText = new() { VerticalAlignment = VerticalAlignment.Center };
    private List<LayerRow> _layerRows = new();
    private readonly HashSet<string> _collapsed = new();   // groups folded in Layers (this session only)

    /// <summary>One button for Group, Ungroup and Take out, with a label, that follows the selection (<see cref="UpdateGroupButton"/>).</summary>
    private Button BuildGroupButton()
    {
        _groupBtnIcon.VerticalAlignment = VerticalAlignment.Center;
        _groupBtnText.Classes.Add("caption");
        _groupBtn.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _groupBtnIcon, _groupBtnText } };
        _groupBtn.Classes.Add("quiet");   // not "icon": that style fixes the width at 32 px and cuts the label
        _groupBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _groupBtn.Height = 32;
        _groupBtn.Padding = new Thickness(8, 0);
        _groupBtn.VerticalContentAlignment = VerticalAlignment.Center;
        _groupBtn.Click += (_, _) => RunGroupAction(GroupScope.ToolbarAction(_theme.Widgets, CurrentPick, PickedInList()));
        return _groupBtn;
    }

    private void RefreshLayers()
    {
        _syncingLayers = true;
        try
        {
            // shown front-to-back so the top of the list is the top of the picture; a group's adjacent members sit indented
            // under a header row with its name (LayerRows, Core)
            _layerRows = LayerRows.Build(_theme.Widgets, _collapsed, CurrentPick);
            _layers.ItemsSource = _layerRows.Select(r => r.Kind == LayerRowKind.Group ? GroupRow(r) : WidgetRow(r)).ToList();
            _layers.SelectedIndex = LayerRows.RowOf(_layerRows, CurrentPick);
            _layersEmpty.IsVisible = _theme.Widgets.Count == 0;
        }
        finally { _syncingLayers = false; }
        UpdateGroupButton();
    }

    private ListBoxItem WidgetRow(LayerRow r)
    {
        var w = r.Widget!;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10, Opacity = w.Visible ? 1 : 0.5 };
        if (r.Indented) row.Margin = new Thickness(Tokens.S5, 0, 0, 0);   // under its group's header
        var icon = Kit.KindIcon(w.Kind, 14);
        icon.Res(TextBlock.ForegroundProperty, "Glance.Text2");
        row.Children.Add(icon);
        var name = new TextBlock { Text = w.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (w.Locked) marks.Children.Add(Kit.Glyph(Glyphs.Lock, 12).Res(TextBlock.ForegroundProperty, "Glance.Text3"));
        if (!w.Visible) marks.Children.Add(Kit.Glyph(Glyphs.Hidden, 12).Res(TextBlock.ForegroundProperty, "Glance.Text3"));
        Grid.SetColumn(marks, 2);
        row.Children.Add(marks);
        var li = new ListBoxItem { Content = row };
        AutomationProperties.SetName(li, w.Name);
        var tip = Kit.KindName(w.Kind) + (w.Visible ? "" : ", hidden") + (w.Locked ? ", locked (Ctrl+L unlocks it)" : "")
            + (r.Indented ? $". Part of {w.Group}: click to select it on its own and move it alone." : "");
        ToolTip.SetTip(li, tip);
        if (r.Indented)
        {
            li.ContextMenu = new ContextMenu
            {
                ItemsSource = new object[]
                {
                    MenuItemFor("Edit this part alone", () => SelectWidget(w, true)),
                    MenuItemFor("Select whole group", () => SelectWidget(w, false)),
                    new Separator(),
                    MenuItemFor("Take out of group", () => { SelectWidget(w, true); RunGroupAction(GroupAction.TakeOut); }),
                    MenuItemFor("Ungroup", () => { SelectWidget(w, false); RunGroupAction(GroupAction.Ungroup); }),
                },
            };
        }
        return li;
    }

    private ListBoxItem GroupRow(LayerRow r)
    {
        var group = r.Group;
        int count = GroupOps.Members(_theme.Widgets, r.Members[0]).Count;
        var chevron = Kit.IconButton(r.Collapsed ? Glyphs.ChevronRight : Glyphs.ChevronDown, r.Collapsed ? "Show the parts of " + group : "Fold " + group, () =>
        {
            if (!_collapsed.Remove(group)) _collapsed.Add(group);
            // a part picked alone keeps its group open; folding it goes back to the whole group so the fold shows
            if (_collapsed.Contains(group) && CurrentPick is { Alone: true } p && p.Widget.Group == group) SelectWidget(p.Widget, false);
            else RefreshLayers();
        }, 10);
        chevron.Padding = new Thickness(2);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 6 };
        row.Children.Add(chevron);
        var icon = Kit.Glyph(Glyphs.Group, 14).Res(TextBlock.ForegroundProperty, "Glance.Text2");
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);
        var name = new TextBlock { Text = group, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 2);
        row.Children.Add(name);
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (r.Members.Any(m => m.Locked)) marks.Children.Add(Kit.Glyph(Glyphs.Lock, 12).Res(TextBlock.ForegroundProperty, "Glance.Text3"));
        var n = Kit.Text(count.ToString(System.Globalization.CultureInfo.CurrentCulture), "hint");
        n.VerticalAlignment = VerticalAlignment.Center;
        marks.Children.Add(n);
        Grid.SetColumn(marks, 3);
        row.Children.Add(marks);
        var li = new ListBoxItem { Content = row };
        AutomationProperties.SetName(li, "Group " + group);
        ToolTip.SetTip(li, $"Group {group}: {count} widgets that move and resize together. Click to select the whole group; "
            + "click a part below (or double-click it on the screen) to move it on its own. Ctrl+Shift+G ungroups.");
        var head = r.Members[0];
        li.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                MenuItemFor("Select whole group", () => SelectWidget(head, false)),
                MenuItemFor("Ungroup", () => { SelectWidget(head, false); RunGroupAction(GroupAction.Ungroup); }),
            },
        };
        return li;
    }

    private static MenuItem MenuItemFor(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    // ---- centre: page tabs, the stage, the strip below -------------------------------------------------------------

    private Control BuildCentre()
    {
        // the design, framed like the output it is shown on: an LCD module for small sizes, a monitor for big ones
        _screenArea.Child = _preview;
        _frame.Child = _screenArea;
        _frame.Res(Border.BackgroundProperty, "Glance.Bezel").Res(Border.BorderBrushProperty, "Glance.BezelEdge");
        _stage = new Border { Child = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { _frame, _lcdTab, _stand } } };
        _stage.PointerPressed += (_, e) => { if (e.Source == _stage) SelectWidget(null); };   // a click beside the design: the Screen settings

        var addPage = Kit.IconButton(Glyphs.Add, "Add a page", AddPage, 14);
        var pageMenu = Kit.IconButton(Glyphs.More, "Page options: rename, duplicate, delete", () => { }, 14);
        pageMenu.Flyout = PageMenu();
        var tabList = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S1, Children = { _pageTabs, addPage, pageMenu } };
        // the page timing sits with the pages it is about (shown from two pages on)
        var tabs = new DockPanel { Margin = new Thickness(Tokens.S3, Tokens.S2, Tokens.S4, 0) };
        DockPanel.SetDock(_pageTiming, Dock.Right);
        tabs.Children.Add(_pageTiming);
        tabs.Children.Add(tabList);

        // FFmpeg is needed for video: offered here, where the video is, instead of in the status bar
        _ffmpegBtn.Click += async (_, _) => await InstallFfmpegAsync();
        var warn = Kit.Glyph(Glyphs.Warning, 14).Res(TextBlock.ForegroundProperty, "Glance.Warn");
        var noticeText = new TextBlock { Text = "This theme plays a video, which needs FFmpeg. It is free and installs for your user only.", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var notice = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = Tokens.S3 };
        notice.Children.Add(warn);
        Grid.SetColumn(noticeText, 1); notice.Children.Add(noticeText);
        Grid.SetColumn(_ffmpegBtn, 2); notice.Children.Add(_ffmpegBtn);
        _ffmpegNotice = new Border { Child = notice, Padding = new Thickness(Tokens.S3, Tokens.S2), Margin = new Thickness(Tokens.S3, Tokens.S2, Tokens.S3, 0), IsVisible = false };
        _ffmpegNotice.Classes.Add("raised");

        // the strip below the stage: size and zoom, page timing, the preview window
        _zoomCombo.SelectionChanged += (_, _) => _zoom = _zoomCombo.SelectedItem as string ?? "Fit";
        AutomationProperties.SetName(_zoomCombo, "Zoom");
        _sizeText.FontFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") };
        _sizeText.VerticalAlignment = VerticalAlignment.Center;
        var zoomLabel = Kit.Text("Zoom", "caption"); zoomLabel.VerticalAlignment = VerticalAlignment.Center;
        var leftStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S2, VerticalAlignment = VerticalAlignment.Center, Children = { _sizeText, new Border { Width = Tokens.S2 }, zoomLabel, _zoomCombo } };

        _pageDuration.PropertyChanged += (_, e) =>
        {
            if (e.Property == NumericUpDown.ValueProperty && !_syncingPageBar && _pageDuration.Value is { } v) _theme.ActivePage.DurationSeconds = (double)v;
        };
        _autoRotate.IsCheckedChanged += (_, _) => { if (!_syncingPageBar) _theme.AutoRotate = _autoRotate.IsChecked == true; };
        ToolTip.SetTip(_autoRotate, "With more than one page, the outputs switch pages by themselves. Each page has its own time.");
        AutomationProperties.SetName(_pageDuration, "Seconds this page is shown");
        _pageTiming.Children.Add(_autoRotate);
        var pageTime = Kit.Text("This page", "secondary");
        pageTime.VerticalAlignment = VerticalAlignment.Center;
        pageTime.Margin = new Thickness(Tokens.S2, 0, 0, 0);
        _pageTiming.Children.Add(pageTime);
        _pageTiming.Children.Add(_pageDuration);
        _pageTiming.Children.Add(new TextBlock { Text = "s", VerticalAlignment = VerticalAlignment.Center });
        var preview = Kit.Button("Preview window", OpenVirtualDisplay, Glyphs.Window);
        ToolTip.SetTip(preview, "Shows the theme live in its own window, as the outputs show it (also without a USB display)");
        var rightStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S4, VerticalAlignment = VerticalAlignment.Center, Children = { preview } };
        var strip = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(Tokens.S4, Tokens.S2, Tokens.S3, Tokens.S2) };
        strip.Children.Add(leftStrip);
        Grid.SetColumn(rightStrip, 2); strip.Children.Add(rightStrip);

        var dock = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top); dock.Children.Add(tabs);
        DockPanel.SetDock(_ffmpegNotice, Dock.Top); dock.Children.Add(_ffmpegNotice);
        DockPanel.SetDock(strip, Dock.Bottom); dock.Children.Add(strip);
        dock.Children.Add(_stage);
        var centre = new Border { Child = dock };
        centre.Classes.Add("stage");
        return centre;
    }

    /// <summary>Rename, duplicate and delete the page being edited (the "..." button and a tab's right-click menu).</summary>
    private MenuFlyout PageMenu()
    {
        var rename = new MenuItem { Header = "Rename page...", Icon = Kit.Glyph(Glyphs.Rename, 14) };
        rename.Click += (_, _) => RenamePage();
        var dup = new MenuItem { Header = "Duplicate page", Icon = Kit.Glyph(Glyphs.Duplicate, 14) };
        dup.Click += (_, _) => DuplicatePage();
        var del = new MenuItem { Header = "Delete page", Icon = Kit.Glyph(Glyphs.Delete, 14) };
        del.Click += (_, _) => DeletePage();
        var add = new MenuItem { Header = "Add a page", Icon = Kit.Glyph(Glyphs.Add, 14) };
        add.Click += (_, _) => AddPage();
        var flyout = new MenuFlyout { Items = { rename, dup, del, new Separator(), add } };
        flyout.Opening += (_, _) => del.IsEnabled = _theme.Pages.Count > 1;
        return flyout;
    }

    /// <summary>Renames the page being edited in a small flyout under its tab.</summary>
    private void RenamePage()
    {
        if (_pageTabs.Children.ElementAtOrDefault(_theme.ActivePageIndex) is not Control tab) return;
        var box = new TextBox { Text = _theme.ActivePage.Name, Width = 220 };
        AutomationProperties.SetName(box, "Page name");
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var ok = Kit.Button("Rename", () => flyout.Hide(), accent: true);
        flyout.Content = new StackPanel { Spacing = Tokens.S2, Children = { Kit.Text("Page name", "section"), box, ok } };
        var page = _theme.ActivePage;
        flyout.Closed += (_, _) =>
        {
            var name = (box.Text ?? "").Trim();
            if (name.Length > 0 && name != page.Name) { page.Name = name; RefreshPageBar(); }
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { flyout.Hide(); e.Handled = true; }
            else if (e.Key == Key.Escape) { box.Text = page.Name; flyout.Hide(); e.Handled = true; }
        };
        flyout.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        flyout.ShowAt(tab);
    }

    private void RebuildPageTabs()
    {
        _pageTabs.Children.Clear();
        for (int i = 0; i < _theme.Pages.Count; i++)
        {
            int index = i;
            bool active = i == _theme.ActivePageIndex;
            var underline = new Border { Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 6, 0, 0) };
            if (active) underline.Res(Border.BackgroundProperty, "Glance.AccentFill");
            var tab = new Button { Content = new StackPanel { Children = { new TextBlock { Text = _theme.Pages[i].Name, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis }, underline } } };
            tab.Classes.Add("tab");
            if (active) tab.Classes.Add("active");
            AutomationProperties.SetName(tab, $"Page {i + 1}: {_theme.Pages[i].Name}");
            ToolTip.SetTip(tab, active ? "Double-click or right-click to rename, duplicate or delete this page" : "Edit this page");
            tab.Click += (_, _) => SwitchPage(index);
            tab.DoubleTapped += (_, _) => { SwitchPage(index); RenamePage(); };
            tab.ContextRequested += (_, e) => { SwitchPage(index); PageMenu().ShowAt(_pageTabs.Children[index]); e.Handled = true; };
            _pageTabs.Children.Add(tab);
        }
    }

    /// <summary>Brings the page tabs and the page timing in line with the theme.</summary>
    private void RefreshPageBar()
    {
        _syncingPageBar = true;
        try
        {
            RebuildPageTabs();
            _pageDuration.Value = (decimal)_theme.ActivePage.DurationSeconds;
            _autoRotate.IsChecked = _theme.AutoRotate;
            _pageTiming.IsVisible = _theme.Pages.Count > 1;   // one page: nothing to rotate
        }
        finally { _syncingPageBar = false; }
    }

    /// <summary>Frames the design like its output: a small LCD module (bezel and a cable tab) or a monitor (bezel, chin and stand).</summary>
    private void UpdateFrame()
    {
        var kind = ScreenSizes.FrameFor(_theme.Width, _theme.Height);
        if (kind == _frameKind) return;
        _frameKind = kind;
        bool lcd = kind == StageFrame.LcdModule;
        _frame.Padding = lcd ? new Thickness(14) : new Thickness(10, 10, 10, 22);
        _frame.CornerRadius = new CornerRadius(lcd ? 6 : 8);
        _lcdTab.IsVisible = lcd;
        _stand.IsVisible = !lcd;
    }

    /// <summary>Room the frame takes around the design, for the "Fit" zoom (horizontal, vertical).</summary>
    private (double W, double H) FrameOverhead() => _frameKind == StageFrame.LcdModule ? (30, 30 + 10) : (22, 34 + 48);

    private static Control LcdTab()
    {
        var tab = new Border { Width = 56, Height = 8, CornerRadius = new CornerRadius(0, 0, 3, 3), HorizontalAlignment = HorizontalAlignment.Center };
        return tab.Res(Border.BackgroundProperty, "Glance.BezelEdge");
    }

    private static Control Stand()
    {
        var neck = new Border { Width = 70, Height = 34, HorizontalAlignment = HorizontalAlignment.Center }.Res(Border.BackgroundProperty, "Glance.BezelEdge");
        var foot = new Border { Width = 200, Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center }.Res(Border.BackgroundProperty, "Glance.BezelEdge");
        return new StackPanel { Children = { neck, foot } };
    }

    // ---- right column: the inspector -------------------------------------------------------------------------------

    private Control BuildRight() => _props;

    // ---- status bar ------------------------------------------------------------------------------------------------

    private Control BuildStatusBar()
    {
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.FontSize = 12;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Res(TextBlock.ForegroundProperty, "Glance.Text1");
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S5, VerticalAlignment = VerticalAlignment.Center, Children = { _sensorText, _usbText, _trayText } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Tokens.S5, Margin = new Thickness(Tokens.S4, 5, Tokens.S4, 6) };
        grid.Children.Add(_status);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    // ---- events, sensors, title ---------------------------------------------------------------------------------

    private void WireEvents()
    {
        _layers.SelectionMode = SelectionMode.Multiple;   // Ctrl/Shift+click several layers, then Group
        _layers.SelectionChanged += (_, _) =>
        {
            if (_syncingLayers) return;
            if (_layers.Selection.SelectedIndexes.Count > 1)
            {
                UpdateGroupButton();
                _status.Text = GroupScope.ToolbarAction(_theme.Widgets, CurrentPick, PickedInList()) == GroupAction.Group
                    ? $"{PickedInList().Count} widgets selected. Click Group (Ctrl+G) to make them move and resize together."
                    : $"{_layers.Selection.SelectedIndexes.Count} layers selected.";
                return;
            }
            // a group's header picks the whole group; a row under it picks that part on its own
            var pick = LayerRows.PickFor(_layerRows, _layers.SelectedIndex, CurrentPick);
            SelectWidget(pick?.Widget, pick?.Alone ?? false, fromList: true);
        };

        _preview.PointerPressed += OnPreviewPressed;
        _preview.PointerMoved += OnPreviewMoved;
        _preview.PointerReleased += (_, e) =>
        {
            _dragging = false; _drag = null; _handle = Handle.None; _groupScaler = null;
            e.Pointer.Capture(null);
            _commitTimer.Stop(); CommitNow();      // one undo step per drag or resize
        };

        _preview.PointerExited += (_, _) => _hoverPoint = null;
        KeyDown += OnKeyDown;
        // Alt may be taken by menu access keys, so listen to handled events too
        AddHandler(KeyDownEvent, (_, e) => OnAltKey(e, true), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) => OnAltKey(e, false), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _send.IsCheckedChanged += (_, _) => ToggleSend(_send.IsChecked == true);
    }

    /// <summary>"Choose sensor..." in the inspector: the sensor picker, then the sensor goes to the widget it was opened for.</summary>
    private async Task ChooseSensorAsync()
    {
        if (_selected is not { } widget) return;
        var picked = await new SensorPickerWindow(() => _hub.Snapshot, widget.Name).ShowDialog<SensorInfo?>(this);
        if (picked is null || !_theme.Pages.Any(p => p.Widgets.Contains(widget))) return;   // cancelled, or the widget was deleted meanwhile
        AssignSensor(widget, picked);
    }

    private void AssignSensor(Widget w, SensorInfo info)
    {
        if (w.Kind is not (WidgetKind.Sensor or WidgetKind.Bar or WidgetKind.Gauge or WidgetKind.Graph)) return;
        w.SensorId = info.Id;
        if (w.Kind is WidgetKind.Sensor or WidgetKind.Gauge) w.Unit = info.Unit;
        if (w.Kind is WidgetKind.Bar or WidgetKind.Gauge) (w.Min, w.Max) = DefaultRange(info);
        if (w.Kind == WidgetKind.Graph) (w.Min, w.Max) = (0, 0);   // fit to the data
        if (w.Name is "Sensor" or "Bar" or "Gauge" or "Graph") w.Name = info.Name;
        RefreshLayers();
        _status.Text = $"Now showing {info.Name} ({info.Hardware}).";
    }

    /// <summary>The theme's name and whether it is saved, next to the File menu and in the window title.</summary>
    private void UpdateTitle()
    {
        _themeName.Text = _theme.Name;
        _savedText.Text = _themePath is null ? "Not saved yet" : _undo.HasUnsavedChanges ? "Unsaved changes" : "Saved";
        var title = _theme.Name + " - Glance";
        if (Title != title) Title = title;
    }

    /// <summary>Once a second: the status bar, the "Show on" bar and the title (all from answers read in the background).</summary>
    private void UpdateStatus(TrayState tray)
    {
        if (_ticks++ % 3 == 0) _showOn.Poke();        // settings.json: the tray menu may have changed an output
        if (_ticks % 10 == 1) _monitorsProbe.Poke();  // monitors come and go
        var p = _pusher;
        var facts = new UsbFacts(p is not null, p?.LastError ?? p?.LastRenderError, _liveToRunner,
            tray == TrayState.Answering ? RunnerClient.LastDisplayStatus : null, p?.CurrentPageIndex ?? 0, _theme.Pages.Count);
        _showOn.Update(tray, facts);
        _sensorText.Text = _hub.Status;
        _usbText.Text = ShowOnStatus.UsbLine(_showOn.Outputs, tray, facts);
        _trayText.Text = ShowOnStatus.TrayLine(tray);
        UpdateTitle();
    }
}
