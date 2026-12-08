using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Glance.App.Services;
using Glance.App.Ui;
using Glance.Core.Outputs;
using Glance.Core.Settings;
using Glance.Core.Threading;

namespace Glance.App.Views;

/// <summary>
/// "Show on": the editor's three outputs (USB display, desktop widget, full screen or window), always visible at the top right.
/// Each button shows whether its output is on and a short state (<see cref="ShowOnStatus"/>); clicking it opens a flyout with
/// its options. The widget and screen options only write settings <c>Outputs</c> (<see cref="AppSettings.Update(Action{AppSettings}, Action{string}?)"/>,
/// off the UI thread, in order); the tray app's folder watcher applies an Outputs-only change within about a second without a
/// <c>RELOAD</c>, which would restart the USB display (review L2 of CR2). Turning one on while no tray app runs starts the tray app
/// first, and saves once it answers, because the tray app draws these outputs and keeps them on after the editor closes.
/// </summary>
public sealed class ShowOnBar : StackPanel
{
    private static readonly WidgetLayer[] Layers = { WidgetLayer.Desktop, WidgetLayer.Normal, WidgetLayer.TopMost };

    private readonly Func<TrayState> _tray;
    private readonly Action _changed;
    private readonly OutputSaveQueue _saves = new(RunnerClient.Probe, RunnerClient.Launch, WaitForTray);   // saves in the order they were made

    private readonly OutputButton _usb, _widget, _screen;

    // widget flyout
    private readonly ToggleSwitch _widgetOn = new() { OnContent = "On", OffContent = "Off" };
    private readonly RadioButton[] _layer = Layers.Select(l => new RadioButton { Content = LayerChoice(l), GroupName = "glance-widget-layer" }).ToArray();
    private readonly CheckBox _clickThrough = new() { Content = "Click-through: clicks go to the window below" };
    private readonly TextBlock _widgetNote = Kit.Text("", "hint");
    private readonly TextBlock _widgetMessage = Message();

    // screen flyout
    private readonly StackPanel _screenChoices = new() { Spacing = 2 };
    private readonly CheckBox _startAtSignIn = new() { Content = "Open when Glance starts" };
    private readonly TextBlock _screenNote = Kit.Text("", "hint");
    private readonly TextBlock _screenMessage = Message();
    private List<(ScreenMode Mode, string? MonitorId, RadioButton Button)> _screenRadios = new();

    // the latest settings and monitors (read off the UI thread every few seconds and when a flyout opens)
    private readonly BackgroundProbe<OutputSettings> _outputs = new(ReadOutputs, new OutputSettings());
    private readonly BackgroundProbe<IReadOnlyList<NamedMonitor>> _monitors = new(DisplayMonitors.Read, Array.Empty<NamedMonitor>());
    private bool _loading;

    /// <param name="usbOptions">The USB display's options (brightness, page, display off), built by the editor, which owns the display.</param>
    /// <param name="setLcdEnabled">Saves settings <c>Outputs.LcdEnabled</c>; true when saved.</param>
    /// <param name="tray">The editor's latest answer about its tray app.</param>
    /// <param name="changed">Called after a save, so the editor asks the tray app again.</param>
    public ShowOnBar(Control usbOptions, Func<bool, Task<bool>> setLcdEnabled, Func<TrayState> tray, Action changed)
    {
        _tray = tray; _changed = changed;
        Orientation = Orientation.Horizontal;
        Spacing = Tokens.S2;
        VerticalAlignment = VerticalAlignment.Center;

        var usbOn = new ToggleSwitch { OnContent = "On", OffContent = "Off" };
        var usbNote = Kit.Text("", "hint");
        _usb = new OutputButton(Glyphs.Usb, "USB display", Flyout(
            "USB display", "The small Glance LCD connected by USB.", usbOn,
            new Control[] { usbOptions }, usbNote, Message()));
        _widget = new OutputButton(Glyphs.Widget, "Desktop widget", Flyout(
            "Desktop widget", "Your theme in a small window on the desktop. Drag it to move it.", _widgetOn,
            WidgetBody(), _widgetNote, _widgetMessage));
        _screen = new OutputButton(Glyphs.FullScreen, "Full screen", Flyout(
            "Full screen", "Your theme on a whole monitor, or in a window you can size.", null,
            ScreenBody(), _screenNote, _screenMessage));

        var label = Kit.Text("Show on", "caption");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, Tokens.S1, 0);
        Children.Add(label);
        Children.Add(_usb);
        Children.Add(_widget);
        Children.Add(_screen);

        // USB display: on/off is "use a Glance USB display" (also in the tray menu and the setup check)
        bool syncingUsb = false;
        _usb.Flyout.Opening += (_, _) =>
        {
            syncingUsb = true;
            usbOn.IsChecked = _outputs.Value.LcdEnabled;
            syncingUsb = false;
            usbNote.Text = UsbNote(_tray());
        };
        usbOn.IsCheckedChanged += async (_, _) =>
        {
            if (syncingUsb) return;
            bool on = usbOn.IsChecked == true;
            usbOn.IsEnabled = false;
            try { if (await setLcdEnabled(on)) _outputs.Report(Copy(_outputs.Value, o => o.LcdEnabled = on)); }
            finally { usbOn.IsEnabled = true; Refresh(); }
        };

        _widget.Flyout.Opening += (_, _) => TaskObserver.Observe(LoadAsync(), ex => Say(_widgetMessage, "Could not read the settings: " + ex.Message));
        _screen.Flyout.Opening += (_, _) => TaskObserver.Observe(LoadAsync(), ex => Say(_screenMessage, "Could not read the settings: " + ex.Message));

        _widgetOn.IsCheckedChanged += (_, _) => { bool on = _widgetOn.IsChecked == true; Save(_widgetMessage, o => o.Widget.Enabled = on, turnsOn: on); };
        for (int i = 0; i < _layer.Length; i++)
        {
            var layer = Layers[i];
            _layer[i].IsCheckedChanged += (s, _) => { if (((RadioButton)s!).IsChecked == true) Save(_widgetMessage, o => o.Widget.Layer = layer, turnsOn: false); };
        }
        _clickThrough.IsCheckedChanged += (_, _) => { bool on = _clickThrough.IsChecked == true; Save(_widgetMessage, o => o.Widget.ClickThrough = on, turnsOn: false); };
        _startAtSignIn.IsCheckedChanged += (_, _) => { bool on = _startAtSignIn.IsChecked == true; Save(_screenMessage, o => o.Screen.StartAtSignIn = on, turnsOn: false); };

        Update(TrayState.Unknown, UsbFacts.None);
    }

    /// <summary>The settings as last read (the editor's USB rules read <c>LcdEnabled</c> from here).</summary>
    public OutputSettings Outputs => _outputs.Value;

    /// <summary>Reads settings and monitors again in the background (the editor calls it every few seconds).</summary>
    public void Poke() { _outputs.Poke(); _monitors.Poke(); }

    /// <summary>UI thread: shows the latest state of the three outputs.</summary>
    public void Update(TrayState tray, UsbFacts usb)
    {
        var o = _outputs.Value;
        _usb.Show(ShowOnStatus.Usb(o, tray, usb));
        _widget.Show(ShowOnStatus.Widget(o, tray));
        _screen.Show(ShowOnStatus.Screen(o, tray, _monitors.Value));
        _lastTray = tray; _lastUsb = usb;
    }

    private TrayState _lastTray = TrayState.Unknown;
    private UsbFacts _lastUsb = UsbFacts.None;
    private void Refresh() => Update(_lastTray, _lastUsb);

    [WorkerThread]
    private static OutputSettings ReadOutputs() => AppSettings.Read().Settings.Outputs;

    private static OutputSettings Copy(OutputSettings o, Action<OutputSettings> change)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<OutputSettings>(System.Text.Json.JsonSerializer.Serialize(o)) ?? new OutputSettings();
        change(copy);
        return copy;
    }

    // ---- flyouts ----------------------------------------------------------------------------------------------------

    private static Flyout Flyout(string title, string description, ToggleSwitch? onOff, IEnumerable<Control> body, TextBlock note, TextBlock message)
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(Kit.Text(title, "subtitle"));
        if (onOff is not null)
        {
            onOff.VerticalAlignment = VerticalAlignment.Center;
            onOff.MinWidth = 0;
            AutomationProperties.SetName(onOff, title + " on or off");
            Grid.SetColumn(onOff, 1);
            head.Children.Add(onOff);
        }
        var desc = Kit.Text(description, "hint");
        var panel = new StackPanel { Spacing = Tokens.S3, Width = 340, Children = { head, desc } };
        foreach (var c in body) panel.Children.Add(c);
        var info = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = Tokens.S2, Margin = new Thickness(0, Tokens.S1, 0, 0) };
        var icon = Kit.Glyph(Glyphs.Info, 14);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 1, 0, 0);
        icon.Res(TextBlock.ForegroundProperty, "Glance.Text3");
        info.Children.Add(icon);
        Grid.SetColumn(note, 1);
        info.Children.Add(note);
        panel.Children.Add(Kit.Divider());
        panel.Children.Add(info);
        panel.Children.Add(message);
        return new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedRight };
    }

    private IEnumerable<Control> WidgetBody()
    {
        var layers = new StackPanel { Spacing = 2 };
        layers.Children.Add(Kit.Text("Layer", "section"));
        foreach (var r in _layer) layers.Children.Add(r);
        var move = Kit.Button("Move widget", () => TaskObserver.Observe(SendWidgetCommandAsync(ControlCommand.WidgetMove), ex => Say(_widgetMessage, ex.Message)), Glyphs.Move);
        ToolTip.SetTip(move, "Lifts the widget above other windows so you can drag it, also with click-through on.");
        var reset = Kit.Button("Reset position", () => TaskObserver.Observe(SendWidgetCommandAsync(ControlCommand.WidgetReset), ex => Say(_widgetMessage, ex.Message)), Glyphs.Reset);
        ToolTip.SetTip(reset, "Puts the widget in the middle of the main monitor.");
        return new Control[] { layers, _clickThrough, new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S2, Children = { move, reset } } };
    }

    private IEnumerable<Control> ScreenBody()
    {
        var keys = Kit.Text("F11 switches between full screen and a window. Esc closes full screen. Space shows the next page.", "hint");
        return new Control[] { _screenChoices, _startAtSignIn, keys };
    }

    private static string LayerChoice(WidgetLayer layer) => layer switch
    {
        WidgetLayer.Normal => "Normal window",
        WidgetLayer.TopMost => "Always on top of other windows",
        _ => "On the desktop, behind other windows",
    };

    private static TextBlock Message()
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
        t.Res(TextBlock.ForegroundProperty, "Glance.Error");
        return t;
    }

    private static void Say(TextBlock message, string text) { message.Text = text; message.IsVisible = true; }

    private static string UsbNote(TrayState tray) => tray == TrayState.Answering
        ? "The Glance tray app shows your saved theme on the display, also when the editor is closed. Show edits live sends your unsaved changes."
        : "With no tray app running, the editor shows the display only while Show edits live is on.";

    private static string TrayNote(TrayState tray) => tray switch
    {
        TrayState.Answering => "The Glance tray app shows this and keeps it on after you close the editor.",
        TrayState.None => "The Glance tray app shows this and keeps it on after you close the editor. Turning it on starts the tray app.",
        _ => TrayPresence.Explain(tray) ?? "",
    };

    /// <summary>Reads the settings and the monitors off the UI thread and fills the open flyouts.</summary>
    private async Task LoadAsync()
    {
        _loading = true;
        foreach (var c in Inputs) c.IsEnabled = false;
        try
        {
            var (outputs, monitors) = await Task.Run(() => (ReadOutputs(), DisplayMonitors.Read()));
            _outputs.Report(outputs);
            _monitors.Report(monitors);
            var tray = _tray();
            _widgetNote.Text = _screenNote.Text = TrayNote(tray);

            _widgetOn.IsChecked = outputs.Widget.Enabled;
            int layer = Math.Max(0, Array.IndexOf(Layers, outputs.Widget.Layer));
            for (int i = 0; i < _layer.Length; i++) _layer[i].IsChecked = i == layer;
            _clickThrough.IsChecked = outputs.Widget.ClickThrough;

            BuildScreenChoices(outputs.Screen, monitors);
            _startAtSignIn.IsChecked = outputs.Screen.StartAtSignIn;
        }
        finally
        {
            foreach (var c in Inputs) c.IsEnabled = true;
            _loading = false;
            Refresh();
        }
    }

    private IEnumerable<Control> Inputs => new Control[] { _widgetOn, _clickThrough, _startAtSignIn, _screenChoices }.Concat(_layer);

    /// <summary>Off, full screen on each monitor (by name and resolution), a window: the same choices as the tray menu.</summary>
    private void BuildScreenChoices(ScreenOutputSettings s, IReadOnlyList<NamedMonitor> monitors)
    {
        _screenChoices.Children.Clear();
        _screenRadios = new();
        void Add(string text, ScreenMode mode, string? monitor)
        {
            var r = new RadioButton { Content = text, GroupName = "glance-screen-mode" };
            _screenRadios.Add((mode, monitor, r));
            _screenChoices.Children.Add(r);
        }
        Add("Off", ScreenMode.Off, null);
        for (int i = 0; i < monitors.Count; i++) Add("Full screen on " + monitors[i].Label(i), ScreenMode.FullScreen, monitors[i].Monitor.Id);
        Add("In a window", ScreenMode.Window, null);

        var shown = MonitorMath.Find(s.MonitorId, monitors.Select(m => m.Monitor).ToList())?.Id;   // a monitor that is gone: the primary
        int pick = s.Mode switch
        {
            ScreenMode.FullScreen => Math.Max(0, _screenRadios.FindIndex(c => c.Mode == ScreenMode.FullScreen && string.Equals(c.MonitorId, shown, StringComparison.OrdinalIgnoreCase))),
            ScreenMode.Window => _screenRadios.Count - 1,
            _ => 0,
        };
        _screenRadios[pick].Button.IsChecked = true;
        foreach (var (mode, monitor, button) in _screenRadios)
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked != true) return;
                Save(_screenMessage, o => { o.Screen.Mode = mode; if (mode == ScreenMode.FullScreen) o.Screen.MonitorId = monitor; }, turnsOn: mode != ScreenMode.Off);
            };
    }

    // ---- saving -----------------------------------------------------------------------------------------------------

    /// <summary>Saves one option (UI values already read) off the UI thread; the tray app's folder watcher picks it up.</summary>
    private void Save(TextBlock message, Action<OutputSettings> change, bool turnsOn)
    {
        if (_loading) return;
        message.IsVisible = false;
        _outputs.Report(Copy(_outputs.Value, change));   // the button shows the choice at once; the next read confirms it
        Refresh();
        TaskObserver.Observe(SaveAsync(message, change, turnsOn), ex => Say(message, "Could not save: " + ex.Message));
    }

    private async Task SaveAsync(TextBlock message, Action<OutputSettings> change, bool turnsOn)
    {
        // one queued step per change (review M1): start the tray app if needed, wait for it, then save. A change made while a
        // tray app starts is saved after this one, never overwritten by it (OutputSaveQueue, Core, tested)
        var result = await _saves.SaveAsync(turnsOn, () => AppSettings.Update(s => change(s.Outputs)),   // ui-thread-ok: OutputSaveQueue runs it on its SerialWork worker
            starting: () => Avalonia.Threading.Dispatcher.UIThread.Post(() => Say(message, "Starting the Glance tray app...")));
        switch (result.Tray)
        {
            case TrayStart.NotFound:
                Say(message, "Could not start the tray app (Glance.Runner.exe was not found next to the editor). Your choice is saved and shows when the tray app runs.");
                break;
            case TrayStart.NoAnswer:
                Say(message, "The tray app was started but does not answer yet. Your choice is saved; it shows once the tray app is ready.");
                break;
            case TrayStart.Started:
                message.IsVisible = false;
                break;
        }
        if (!result.Saved) Say(message, "Could not save the setting (settings.json is busy or damaged). Try again.");
        _outputs.Poke();
        _changed();
    }

    /// <summary>A tray app just started: asks it every half second until it answers (at most 10 s).</summary>
    [WorkerThread]
    private static TrayState WaitForTray()
    {
        var state = TrayState.None;
        for (int i = 0; i < 20; i++)
        {
            state = RunnerClient.Probe();
            if (state == TrayState.Answering) return state;
            Thread.Sleep(500);
        }
        return state;
    }

    /// <summary>Move widget / Reset position: commands to the tray app (it owns the widget's window).</summary>
    private async Task SendWidgetCommandAsync(ControlCommand command)
    {
        _widgetMessage.IsVisible = false;
        if (_tray() != TrayState.Answering) { Say(_widgetMessage, "The tray app is not running. Turn the widget on first."); return; }
        var reply = await RunnerClient.SendAsync(command);
        if (reply == ControlCommand.WidgetOffReply)   // the tray answers from its window (review L1): on in the settings can still mean "not shown yet"
            Say(_widgetMessage, _outputs.Value.Widget.Enabled ? "The widget is not on the screen yet. Try again in a moment." : "Turn the widget on first.");
        else if (reply is null) Say(_widgetMessage, "The tray app did not answer. Try again in a moment.");
        else if (!reply.StartsWith("OK", StringComparison.Ordinal))
            Say(_widgetMessage, "This tray app is older than the editor. Use the tray icon's menu: Desktop widget > " + (command == ControlCommand.WidgetMove ? "Move widget." : "Reset position."));
        else if (command == ControlCommand.WidgetMove) Say(_widgetMessage, "Drag the widget to its new place now.");
    }

    // ---- one output button ------------------------------------------------------------------------------------------

    /// <summary>An output in the bar: its icon, name and a short state with a coloured marker; opens its flyout.</summary>
    private sealed class OutputButton : Button
    {
        private readonly TextBlock _icon;
        private readonly TextBlock _state = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 128 };
        private readonly Ellipse _dot = Kit.Dot(6);
        private readonly string _name;

        protected override Type StyleKeyOverride => typeof(Button);

        public OutputButton(string glyph, string name, Flyout flyout)
        {
            _name = name;
            Classes.Add("output");
            Flyout = flyout;
            _icon = Kit.Glyph(glyph, 16);
            _state.Res(TextBlock.ForegroundProperty, "Glance.Text2");
            var title = new TextBlock { Text = name };
            var stateRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { _dot, _state } };
            var chevron = Kit.Glyph(Glyphs.ChevronDown, 10);
            chevron.Res(TextBlock.ForegroundProperty, "Glance.Text3");
            chevron.Margin = new Thickness(6, 0, 0, 0);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            grid.Children.Add(_icon);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, stateRow } };
            Grid.SetColumn(text, 1); grid.Children.Add(text);
            Grid.SetColumn(chevron, 2); grid.Children.Add(chevron);
            Content = grid;
            MinWidth = 150;
            ToolTip.SetTip(this, name + ": click for options");
        }

        public new Flyout Flyout { get => (Flyout)base.Flyout!; private init => base.Flyout = value; }

        private OutputBadge? _shown;

        public void Show(OutputBadge badge)
        {
            if (badge == _shown) return;   // every second: rebind colours only when something changed
            _shown = badge;
            _state.Text = badge.State;
            Kit.SetTone(_dot, badge.IsOn ? badge.Tone : OutputTone.Off);
            Classes.Set("on", badge.IsOn);
            _icon.Res(TextBlock.ForegroundProperty, badge.IsOn ? "Glance.AccentText" : "Glance.Text2");
            AutomationProperties.SetName(this, $"{_name}: {(badge.IsOn ? "on" : "off")}, {badge.State}");
        }
    }
}
