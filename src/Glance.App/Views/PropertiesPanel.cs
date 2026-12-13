using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Glance.App.Ui;
using Glance.Core.Editing;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.App.Views;

/// <summary>
/// The inspector on the right: the selected widget's properties, or "Screen" (the theme's name, size and background) when
/// nothing is selected. Rows are built by reflection from <see cref="Widget"/> / <see cref="Theme"/> property names, so those
/// names must stay in sync. Editors stay in sync with the model while dragging.
/// </summary>
public sealed class PropertiesPanel : ScrollViewer
{
    private readonly StackPanel _stack = new() { Spacing = Tokens.S2 };
    private readonly Dictionary<string, Action> _updaters = new();
    private ObservableObject? _target;
    private bool _suppress;
    private PositionFields? _position;   // X, Y, Width, Height of the selected widget, or of its whole group
    private Action? _refreshPosition;

    /// <summary>Raised after any value is edited by the user.</summary>
    public event Action<string>? Edited;
    /// <summary>Asks the host to show a file picker; returns the chosen path or null.</summary>
    public Func<Task<string?>>? PickImage { get; set; }
    public Func<Task<string?>>? PickFont { get; set; }
    /// <summary>Opens the sensor picker for the selected widget (the host assigns the sensor).</summary>
    public Func<Task>? ChooseSensor { get; set; }
    /// <summary>The sensor with this id on this PC, or null.</summary>
    public Func<string, SensorInfo?>? FindSensor { get; set; }
    /// <summary>This PC's monitors, for the screen size list (read off the UI thread by the host).</summary>
    public Func<IReadOnlyList<NamedMonitor>>? Monitors { get; set; }
    /// <summary>The group buttons under Group: pick the whole group (false) or this part on its own (true).</summary>
    public Action<bool>? PickAlone { get; set; }
    /// <summary>The group buttons under Group: Ungroup (a group picked) or Take out of group (a part picked alone).</summary>
    public Action? Ungroup { get; set; }
    public Action? TakeOut { get; set; }

    private static readonly Lazy<string[]> Fonts = new(() =>
        Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().OrderBy(n => n).ToArray());

    // a subclass only gets the ScrollViewer template (scroll area, scrollbar, wheel support) with this key
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public PropertiesPanel()
    {
        Content = _stack;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _stack.Margin = new Thickness(Tokens.S4, Tokens.S4, Tokens.S4 + 2, Tokens.S5);   // keeps the overlay scrollbar off the fields
    }

    private Theme? _theme;
    private bool _alone;   // the widget is one part of its group, picked on its own

    /// <param name="alone">The widget is one part of its group picked on its own (design note <c>group-layers-ungroup</c>):
    /// the position fields then act on it alone.</param>
    public void Show(Theme theme, Widget? w, bool alone = false)
    {
        _alone = alone;
        if (_target is not null) _target.PropertyChanged -= OnModelChanged;
        _theme = theme;
        _updaters.Clear();
        _position?.EndRun();
        _position = null;
        _refreshPosition = null;
        _stack.Children.Clear();

        if (w is null)
        {
            _target = theme;
            Title(Kit.Glyph(Glyphs.Monitor, 18), "Screen", "Click a widget on the screen to change it. Drag to move it, arrow keys nudge it (Shift for 10 px).");
            Section("Theme");
            Text("Name", "Name");
            Section("Size");
            var refill = SizeRow();
            Num("Width", "Width", 1, 4096, 1); Num("Height", "Height", 1, 4096, 1);
            void Chain(string prop) { var prev = _updaters[prop]; _updaters[prop] = () => { prev(); refill(); }; }
            Chain("Width"); Chain("Height");
            Hint("Widgets keep their places when the size changes; drag or resize them to suit.");
            Section("Background");
            ColorRow("Colour", "BackgroundColor");
            Check("No background", "NoBackground");
            Hint("The desktop widget shows your desktop through it. The USB display and full screen show black there.");
        }
        else
        {
            _target = w;
            Title(Kit.KindIcon(w.Kind, 18), Kit.KindName(w.Kind), Kit.KindHint(w.Kind));
            Text("Name", "Name"); Check("Visible", "Visible"); Check("Locked", "Locked"); Text("Group", "Group"); GroupButtons();
            switch (w.Kind)
            {
                case WidgetKind.Text:
                    Section("Content"); Text("Text", "Text");
                    Position(false); FontRows(); Section("Colour"); ColorRow("Colour", "Color"); break;
                case WidgetKind.Sensor:
                    Section("Content"); Text("Label", "Text"); SensorRows();
                    Text("Format", "Format"); Text("Unit", "Unit"); Num("Multiplier", "Multiplier", -1000000, 1000000, 1);
                    Position(false); FontRows(); Section("Colour"); ColorRow("Colour", "Color"); Thresholds(); break;
                case WidgetKind.Gauge:
                    Section("Content"); SensorRows();
                    Text("Caption", "Text"); Text("Unit", "Unit"); Text("Format", "Format");
                    Num("Min", "Min", -100000, 100000, 1); Num("Max", "Max", -100000, 100000, 1); Num("Multiplier", "Multiplier", -1000000, 1000000, 1);
                    Position(true);
                    Section("Shape");
                    Num("Thickness", "Thickness", 1, 200, 1); Num("Start angle", "StartAngle", -360, 360, 5); Num("Sweep", "Sweep", 10, 360, 5);
                    Hint("Sweep 270 with start 135 is a classic gauge; sweep 360 with start -90 is a full ring.");
                    FontRows();
                    Section("Colour"); ColorRow("Arc", "Color"); ColorRow("Track", "BackColor"); ColorRow("Text", "TextColor"); Thresholds(); break;
                case WidgetKind.Graph:
                    Section("Content"); SensorRows();
                    Num("Min", "Min", -100000, 100000, 1); Num("Max", "Max", -100000, 100000, 1);
                    Hint("Set Min and Max equal (for example both 0) to fit the graph to the data automatically.");
                    Num("Multiplier", "Multiplier", -1000000, 1000000, 1); Num("History (s)", "HistorySeconds", 5, 900, 5);
                    Position(true);
                    Section("Line"); Num("Line width", "Thickness", 1, 12, 0.5); Check("Grid lines", "ShowGrid"); Check("Fill under the line", "FillArea");
                    Section("Colour"); ColorRow("Line", "Color"); ColorRow("Grid", "BackColor"); Thresholds(); break;
                case WidgetKind.Clock:
                    Section("Content"); Text("Format", "Text");
                    Hint("For example HH:mm, HH:mm:ss, dd.MM.yyyy or dddd.");
                    Position(false); FontRows(); Section("Colour"); ColorRow("Colour", "Color"); break;
                case WidgetKind.Bar:
                    Section("Content"); SensorRows();
                    Num("Min", "Min", -100000, 100000, 1); Num("Max", "Max", -100000, 100000, 1);
                    Position(true);
                    Section("Shape"); Num("Corner radius", "CornerRadius", 0, 200, 1); Check("Vertical", "Vertical");
                    Section("Colour"); ColorRow("Fill", "Color"); ColorRow("Track", "BackColor"); Thresholds(); break;
                case WidgetKind.Image:
                    Section("Content");
                    Text("File", "ImagePath"); PathProblem("ImagePath"); BrowseButton();
                    Hint("PNG, JPG, animated GIF and video (MP4, WebM, MKV and more; video needs FFmpeg).");
                    EnumRow("Fit", "Fit"); Num("Opacity %", "Opacity", 0, 100, 5);
                    Position(true); break;
                case WidgetKind.Panel:
                    Position(true);
                    Section("Shape"); Num("Corner radius", "CornerRadius", 0, 200, 1);
                    Section("Colour"); ColorRow("Colour", "Color"); break;
            }
        }
        _target.PropertyChanged += OnModelChanged;
    }

    private void OnModelChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is { } n && _updaters.TryGetValue(n, out var up))
        {
            var prev = _suppress; _suppress = true;
            try { up(); } finally { _suppress = prev; }
        }
    }

    // ---- row builders -------------------------------------------------------------------------------------------

    private PropertyInfo Prop(string name) => _target!.GetType().GetProperty(name)!;

    private void Set(string prop, object? value)
    {
        if (_suppress || _target is null) return;
        var pi = Prop(prop);
        pi.SetValue(_target, pi.PropertyType.IsEnum ? value : Convert.ChangeType(value, pi.PropertyType));
        Edited?.Invoke(prop);
    }

    private void Title(Control icon, string title, string hint)
    {
        icon.VerticalAlignment = VerticalAlignment.Center;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { icon, Kit.Text(title, "subtitle") } };
        _stack.Children.Add(head);
        var h = Kit.Text(hint, "hint");
        h.Margin = new Thickness(0, 0, 0, Tokens.S2);
        _stack.Children.Add(h);
    }

    private void Section(string title)
    {
        var t = Kit.Text(title, "section");
        t.Margin = new Thickness(0, Tokens.S3, 0, 0);
        _stack.Children.Add(t);
    }

    /// <summary>
    /// X and Y (and width and height for widgets that have a box; text widgets size by their font). For a widget in a
    /// group they are the group's outline, the box drawn on the screen, and act on the whole group as its handles do
    /// (<see cref="PositionFields"/>); then every widget kind shows width and height, since the group has a box.
    /// </summary>
    private void Position(bool box)
    {
        var fields = _position = new PositionFields(_theme!.Widgets, (Widget)_target!, _alone);
        Section("Position and size");
        var refreshers = new List<Action>();
        void Field(string name, double min, double max, bool boxOnly)
        {
            var nud = new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, Increment = 1, FormatString = "0.##",
                Value = (decimal)fields.Get(name) };
            nud.FontFeatures = TabularFigures;
            if (ScreenAxis.IsVertical(name)) ScreenDirection.Apply(nud);   // Y: ^ moves the widget (or the group) up the screen
            nud.PropertyChanged += (_, e) =>
            {
                if (e.Property != NumericUpDown.ValueProperty || nud.Value is not { } v || _suppress) return;
                fields.Set(name, (double)v);
                Edited?.Invoke(name);
            };
            // the box was not rewritten while it had focus; show the current value once it is left. The run of typed values
            // goes on (a change made anywhere else ends it), so typing 2, leaving and coming back to type 250 loses nothing
            nud.LostFocus += (_, _) => _refreshPosition?.Invoke();
            nud.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(nud, name);
            var row = Kit.Row(name, nud);
            _stack.Children.Add(row);
            refreshers.Add(() =>
            {
                row.IsVisible = !boxOnly || box || fields.IsGroup;
                if (nud.IsKeyboardFocusWithin) return;   // never rewrite a number while it is being typed
                var v = (decimal)fields.Get(name);
                if (nud.Value != v) nud.Value = v;
            });
        }
        Field("X", -2000, 4000, false); Field("Y", -2000, 4000, false);
        Field("Width", 1, 4000, true); Field("Height", 1, 4000, true);
        var hint = Kit.Text("", "hint");
        _stack.Children.Add(hint);
        refreshers.Add(() =>
        {
            var text = GroupScope.PositionHint(_theme!.Widgets, new EditorPick((Widget)_target!, _alone));
            hint.IsVisible = text is not null;
            if (text is not null) hint.Text = text;
        });
        _refreshPosition = () =>
        {
            var prev = _suppress; _suppress = true;
            try { foreach (var r in refreshers) r(); } finally { _suppress = prev; }
        };
        foreach (var name in PositionFields.Names) _updaters[name] = _refreshPosition;
        _refreshPosition();
    }

    /// <summary>
    /// Under Group, for a widget in a group: "Edit this part alone" and "Ungroup" while the whole group is picked;
    /// "Whole group" and "Take out of group" while this part is picked on its own. Hidden otherwise; it follows a Group
    /// typed in the box above.
    /// </summary>
    private void GroupButtons()
    {
        var w = (Widget)_target!;
        bool alone = _alone;
        var pick = Kit.Button(alone ? "Whole group" : "Edit this part alone", () => PickAlone?.Invoke(!alone), alone ? Glyphs.Group : null);
        ToolTip.SetTip(pick, alone ? "Select the whole group again (Esc)" : "Select only this widget, so dragging, the handles, the arrow keys and X/Y move it on its own (or double-click it on the screen)");
        var split = Kit.Button(alone ? "Take out of group" : "Ungroup", () => (alone ? TakeOut : Ungroup)?.Invoke(), Glyphs.Ungroup);
        ToolTip.SetTip(split, alone ? "Take this widget out of its group; it stays where it is (Ctrl+Shift+G)" : "Split the group into separate widgets; nothing moves (Ctrl+Shift+G)");
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Children = { pick, split } };
        pick.Margin = new Thickness(0, 0, Tokens.S2, Tokens.S1);
        split.Margin = new Thickness(0, 0, 0, Tokens.S1);
        void Update() => row.IsVisible = _theme is not null && GroupScope.InGroup(_theme.Widgets, w);
        Update();
        var previous = _updaters.TryGetValue("Group", out var p) ? p : null;
        _updaters["Group"] = () => { previous?.Invoke(); Update(); };
        _stack.Children.Add(row);
    }

    /// <summary>Brings the position fields up to date after the preview has drawn: a group's outline comes from where its
    /// widgets were last drawn, which changes without a property change (text that grows, a redraw after a resize).</summary>
    public void RefreshPosition() => _refreshPosition?.Invoke();

    private void EnumRow(string label, string prop)
    {
        var type = Prop(prop).PropertyType;
        var combo = new ComboBox { ItemsSource = Enum.GetValues(type), SelectedItem = Prop(prop).GetValue(_target) };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is { } v) Set(prop, v); };
        _updaters[prop] = () => combo.SelectedItem = Prop(prop).GetValue(_target);
        Row(label, combo);
    }

    /// <summary>
    /// A warning under a file path box that says why the file is not shown when Glance refuses the path (a network or
    /// device path, or one that depends on the current drive; see <see cref="Theme.AssetProblem"/>). Hidden otherwise.
    /// Follows the box: it is chained onto the property's updater, which runs on every change of that property.
    /// </summary>
    private void PathProblem(string prop)
    {
        var tb = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        tb.Res(TextBlock.ForegroundProperty, "Glance.Warn");
        void Update()
        {
            var why = _theme?.AssetProblem(Prop(prop).GetValue(_target) as string ?? "");
            tb.Text = why ?? "";
            tb.IsVisible = why is not null;
        }
        Update();
        var previous = _updaters.TryGetValue(prop, out var p) ? p : null;
        _updaters[prop] = () => { previous?.Invoke(); Update(); };
        _stack.Children.Add(tb);
    }

    private void Hint(string t) => _stack.Children.Add(Kit.Text(t, "hint"));

    private void Row(string label, Control editor)
    {
        editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(editor, label);
        _stack.Children.Add(Kit.Row(label, editor));
    }

    private void Text(string label, string prop)
    {
        var tb = new TextBox { Text = Convert.ToString(Prop(prop).GetValue(_target)) };
        tb.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Set(prop, tb.Text ?? ""); };
        _updaters[prop] = () => { var v = Convert.ToString(Prop(prop).GetValue(_target)); if (tb.Text != v) tb.Text = v; };
        Row(label, tb);
    }

    private void Num(string label, string prop, double min, double max, double step)
    {
        var nud = new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, FormatString = "0.##",
            Value = Convert.ToDecimal(Prop(prop).GetValue(_target)) };
        nud.FontFeatures = TabularFigures;
        if (ScreenAxis.IsVertical(prop)) ScreenDirection.Apply(nud);   // Y: ^ moves the widget up the screen
        nud.PropertyChanged += (_, e) => { if (e.Property == NumericUpDown.ValueProperty && nud.Value is { } v) Set(prop, (double)v); };
        _updaters[prop] = () => { var v = Convert.ToDecimal(Prop(prop).GetValue(_target)); if (nud.Value != v) nud.Value = v; };
        Row(label, nud);
    }

    /// <summary>Numbers line up in columns (tabular figures).</summary>
    private static readonly FontFeatureCollection TabularFigures = new() { FontFeature.Parse("tnum") };

    private void Check(string label, string prop)
    {
        var cb = new CheckBox { IsChecked = (bool)Prop(prop).GetValue(_target)! };
        cb.PropertyChanged += (_, e) => { if (e.Property == ToggleButton_IsChecked) Set(prop, cb.IsChecked == true); };
        _updaters[prop] = () => cb.IsChecked = (bool)Prop(prop).GetValue(_target)!;
        Row(label, cb);
    }
    private static readonly AvaloniaProperty ToggleButton_IsChecked = Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty;

    private void ColorRow(string label, string prop)
    {
        var cp = new ColorPicker { IsAlphaEnabled = true };
        Color Cur() => Color.TryParse(Convert.ToString(Prop(prop).GetValue(_target)), out var c) ? c : Colors.White;
        cp.Color = Cur();
        cp.PropertyChanged += (_, e) => { if (e.Property == ColorPicker.ColorProperty) Set(prop, ColorText.ToHex(cp.Color.A, cp.Color.R, cp.Color.G, cp.Color.B)); };   // never Color.ToString(): it writes names ("White") the renderer used to drop
        _updaters[prop] = () => { if (cp.Color != Cur()) cp.Color = Cur(); };
        Row(label, cp);
    }

    /// <summary>
    /// The sensor: a button that shows the chosen sensor by name and opens the sensor picker, and its id (which can be typed or
    /// pasted, for example from another theme).
    /// </summary>
    private void SensorRows()
    {
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        detail.Res(TextBlock.ForegroundProperty, "Glance.Text2");
        var chevron = Kit.Glyph(Glyphs.ChevronDown, 10);
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Tokens.S2 };
        content.Children.Add(new StackPanel { Children = { name, detail } });
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);
        var choose = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 5) };
        choose.Click += async (_, _) => { if (ChooseSensor is { } c) await c(); };
        void Update()
        {
            var id = Prop("SensorId").GetValue(_target) as string ?? "";
            var info = id.Length == 0 ? null : FindSensor?.Invoke(id);
            name.Text = id.Length == 0 ? "Choose sensor..." : info?.Name ?? "Sensor not found on this PC";
            detail.Text = info is null ? (id.Length == 0 ? "Nothing chosen yet" : "Choose another one") : $"{info.Hardware}, {info.Type.ToLowerInvariant()}";
            detail.IsVisible = true;
            ToolTip.SetTip(choose, id.Length == 0 ? "Choose the sensor this widget shows" : id);
        }
        Update();
        Row("Sensor", choose);
        AutomationProperties.SetName(choose, "Choose sensor");
        Text("Sensor id", "SensorId");
        var previous = _updaters["SensorId"];
        _updaters["SensorId"] = () => { previous(); Update(); };
    }

    /// <summary>Colour changes when the value reaches the warning or critical level (0 turns a level off).</summary>
    private void Thresholds()
    {
        Section("Colour thresholds");
        Num("Warn at", "WarnAt", 0, 1000000, 1); ColorRow("Warn colour", "WarnColor");
        Num("Critical at", "CritAt", 0, 1000000, 1); ColorRow("Critical colour", "CritColor");
        Hint("Levels are in the displayed unit (after the multiplier). 0 turns a level off.");
    }

    private void FontRows()
    {
        Section("Text style");
        var combo = new ComboBox { ItemsSource = Fonts.Value, SelectedItem = Prop("FontFamily").GetValue(_target) as string, MaxDropDownHeight = 300 };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string s) Set("FontFamily", s); };
        _updaters["FontFamily"] = () => combo.SelectedItem = Prop("FontFamily").GetValue(_target) as string;
        Row("Font", combo);
        Num("Size", "FontSize", 4, 400, 1);
        Check("Bold", "Bold");
        Check("Italic", "Italic");
        EnumRow("Align", "Align");
        Text("Font file", "FontFile");
        PathProblem("FontFile");
        BrowseButton("FontFile", "Use a font file...", PickFont);
        Hint("A font file (.ttf, .otf, .ttc) replaces the font above and is saved and exported with the theme. Clear the box to go back to the installed font.");
    }

    /// <summary>Screen size presets: the usual LCDs, Full HD and this PC's monitors (<see cref="ScreenSizes"/>).</summary>
    private Action SizeRow()
    {
        var combo = new ComboBox { MaxDropDownHeight = 360 };
        List<ScreenSize> sizes = new();
        bool syncing = false;
        void Fill()
        {
            if (_theme is not { } theme) return;
            syncing = true;
            sizes = ScreenSizes.All(Monitors?.Invoke() ?? Array.Empty<NamedMonitor>()).ToList();
            var labels = sizes.Select(s => s.Label).ToList();
            int match = ScreenSizes.IndexOf(sizes, theme.Width, theme.Height);
            if (match < 0) { labels.Add(ScreenSizes.CustomLabel(theme.Width, theme.Height)); match = labels.Count - 1; }
            combo.ItemsSource = labels;
            combo.SelectedIndex = match;
            syncing = false;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (syncing || _theme is null || combo.SelectedIndex < 0 || combo.SelectedIndex >= sizes.Count) return;
            var s = sizes[combo.SelectedIndex];
            _theme.Width = s.Width; _theme.Height = s.Height;   // widgets keep their positions; the preview resizes on the next frame
            Edited?.Invoke("Size");
        };
        combo.DropDownOpened += (_, _) => { if (!syncing) Fill(); };   // monitors may have changed since
        Fill();
        Row("Preset", combo);
        return Fill;
    }

    private void BrowseButton(string prop = "ImagePath", string label = "Choose a picture or video...", Func<Task<string?>>? pick = null)
    {
        pick ??= PickImage;
        var b = new Button { Content = label, Margin = new Thickness(Tokens.RowLabel, 0, 0, 0) };
        b.Click += async (_, _) =>
        {
            if (pick is null) return;
            var path = await pick();
            if (path is not null) Set(prop, path);
            if (path is not null && _updaters.TryGetValue(prop, out var up)) up();
        };
        _stack.Children.Add(b);
    }
}
