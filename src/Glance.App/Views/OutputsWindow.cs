using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glance.App.Services;
using Glance.Core.Outputs;
using Glance.Core.Settings;
using Glance.Core.Threading;

namespace Glance.App.Views;

/// <summary>
/// The on-screen outputs' main options: the desktop widget (settings <c>Outputs.Widget</c>) and the screen display
/// (<c>Outputs.Screen</c>: off, full screen on a monitor, or a window; open when Glance starts). The tray app shows them; this window
/// only writes the settings (<see cref="AppSettings.Update(Action{AppSettings}, Action{string}?)"/>, off the UI thread, in
/// order). The tray's folder watcher applies an Outputs-only change within about a second (<see cref="SettingsReload"/>: no
/// theme read, no USB restart); it sends no <c>RELOAD</c>, which would restart the USB display for every click (review L2).
/// The tray icon's menu has the same options plus "Move widget" and "Reset position".
/// </summary>
public sealed class OutputsWindow : Window
{
    private static readonly WidgetLayer[] Layers = { WidgetLayer.Desktop, WidgetLayer.Normal, WidgetLayer.TopMost };

    private readonly CheckBox _show = new() { Content = "Show your theme as a desktop widget" };
    private readonly ComboBox _layer = new() { ItemsSource = new[] { "On the desktop, behind windows", "A normal window", "Always on top" }, SelectedIndex = 0, MinWidth = 260 };
    private readonly CheckBox _clickThrough = new() { Content = "Click-through: clicks go to what is below the widget" };
    private readonly ComboBox _screen = new() { MinWidth = 330 };
    private readonly CheckBox _startAtSignIn = new() { Content = "Open when Glance starts (sign-in, restart, update; off: only when you pick it)" };
    private readonly TextBlock _tray = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#FF9F43")), IsVisible = false };
    private readonly SerialWork _saveWork = new();   // saves in the order they were made
    private List<(ScreenMode Mode, string? MonitorId)> _screenChoices = new();
    private bool _loading = true;

    public OutputsWindow()
    {
        Title = "Widget and screen display";
        Width = 520; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var widgetInfo = new TextBlock
        {
            Text = "The widget shows the same theme as the USB display, also without one. Drag it with the mouse to move it; " +
                   "it remembers its place per monitor. With click-through on, use the tray icon's menu: Desktop widget > Move widget.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75,
        };
        var screenInfo = new TextBlock
        {
            Text = "The screen display shows the theme on a whole monitor, or in a window you can size and move (it remembers both). " +
                   "F11 switches between them, Esc leaves full screen, Space shows the next page.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75,
        };
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();

        foreach (var c in Inputs) c.IsEnabled = false;   // until the settings are read
        _show.IsCheckedChanged += (_, _) => { bool on = _show.IsChecked == true; Save(o => o.Widget.Enabled = on); };
        _clickThrough.IsCheckedChanged += (_, _) => { bool on = _clickThrough.IsChecked == true; Save(o => o.Widget.ClickThrough = on); };
        _layer.SelectionChanged += (_, _) =>
        {
            if (_layer.SelectedIndex is >= 0 and < 3) { var layer = Layers[_layer.SelectedIndex]; Save(o => o.Widget.Layer = layer); }
        };
        _screen.SelectionChanged += (_, _) =>
        {
            if (_screen.SelectedIndex < 0 || _screen.SelectedIndex >= _screenChoices.Count) return;
            var (mode, monitor) = _screenChoices[_screen.SelectedIndex];
            Save(o => { o.Screen.Mode = mode; if (mode == ScreenMode.FullScreen) o.Screen.MonitorId = monitor; });
        };
        _startAtSignIn.IsCheckedChanged += (_, _) => { bool on = _startAtSignIn.IsChecked == true; Save(o => o.Screen.StartAtSignIn = on); };

        static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 15 };
        Content = new StackPanel
        {
            Spacing = 12, Margin = new Thickness(22),
            Children =
            {
                Heading("Desktop widget"), widgetInfo, _show,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Layer", VerticalAlignment = VerticalAlignment.Center }, _layer } },
                _clickThrough,
                new Separator { Margin = new Thickness(0, 6) },
                Heading("Screen display"), screenInfo,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Show", VerticalAlignment = VerticalAlignment.Center }, _screen } },
                _startAtSignIn,
                _tray, _message, close,
            },
        };
        TaskObserver.Observe(LoadAsync(), ex => Say("Could not read the settings: " + ex.Message));
    }

    private Control[] Inputs => new Control[] { _show, _layer, _clickThrough, _screen, _startAtSignIn };

    private async Task LoadAsync()
    {
        _tray.Text = "Checking the tray app...";
        var (outputs, monitors, tray) = await Task.Run(() => (AppSettings.Read().Settings.Outputs, DisplayMonitors.Read(), RunnerClient.Probe()));
        _show.IsChecked = outputs.Widget.Enabled;
        _layer.SelectedIndex = Math.Max(0, Array.IndexOf(Layers, outputs.Widget.Layer));
        _clickThrough.IsChecked = outputs.Widget.ClickThrough;

        // Off, full screen on each monitor, window: the same choices as the tray menu
        var labels = new List<string> { "Off" };
        _screenChoices = new() { (ScreenMode.Off, null) };
        for (int i = 0; i < monitors.Count; i++)
        {
            labels.Add("Full screen on " + monitors[i].Label(i));
            _screenChoices.Add((ScreenMode.FullScreen, monitors[i].Monitor.Id));
        }
        labels.Add("A window");
        _screenChoices.Add((ScreenMode.Window, null));
        _screen.ItemsSource = labels;
        var s = outputs.Screen;
        var shownMonitor = MonitorMath.Find(s.MonitorId, monitors.Select(m => m.Monitor).ToList())?.Id;   // a monitor that is gone: the primary
        _screen.SelectedIndex = s.Mode switch
        {
            ScreenMode.FullScreen => Math.Max(0, _screenChoices.FindIndex(c => c.Mode == ScreenMode.FullScreen && string.Equals(c.MonitorId, shownMonitor, StringComparison.OrdinalIgnoreCase))),
            ScreenMode.Window => _screenChoices.Count - 1,
            _ => 0,
        };
        _startAtSignIn.IsChecked = s.StartAtSignIn;

        _tray.Text = tray == TrayState.Answering
            ? "The tray app shows the widget and the screen display; changes apply within a second."
            : "The tray app shows the widget and the screen display, and it is not running. Start it in Background service; your choices are saved.";
        foreach (var c in Inputs) c.IsEnabled = true;
        _loading = false;
    }

    /// <summary>Saves one option (UI values already read) off the UI thread; the tray app's folder watcher picks it up.</summary>
    private void Save(Action<OutputSettings> change)
    {
        if (_loading) return;
        TaskObserver.Observe(SaveAsync(change), ex => Say("Could not save: " + ex.Message));
    }

    private async Task SaveAsync(Action<OutputSettings> change)
    {
        bool saved = await _saveWork.Run(() => AppSettings.Update(s => change(s.Outputs)));
        if (!saved) { Say("Could not save the setting (settings.json is busy or damaged). Try again."); return; }
        _message.IsVisible = false;
    }

    private void Say(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
    }
}
