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
/// The desktop widget's main options (settings <c>Outputs.Widget</c>). The tray app shows the widget; this window only writes the
/// settings (<see cref="AppSettings.Update(Action{AppSettings}, Action{string}?)"/>, off the UI thread, in order). The tray's
/// folder watcher applies an Outputs-only change within about a second (<see cref="SettingsReload"/>: no theme read, no USB
/// restart); it sends no <c>RELOAD</c>, which would restart the USB display for every click (review L2). The tray icon's menu has
/// the same options plus "Move widget" and "Reset position".
/// </summary>
public sealed class OutputsWindow : Window
{
    private static readonly WidgetLayer[] Layers = { WidgetLayer.Desktop, WidgetLayer.Normal, WidgetLayer.TopMost };

    private readonly CheckBox _show = new() { Content = "Show your theme as a desktop widget" };
    private readonly ComboBox _layer = new() { ItemsSource = new[] { "On the desktop, behind windows", "A normal window", "Always on top" }, SelectedIndex = 0, MinWidth = 260 };
    private readonly CheckBox _clickThrough = new() { Content = "Click-through: clicks go to what is below the widget" };
    private readonly TextBlock _tray = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#FF9F43")), IsVisible = false };
    private readonly SerialWork _saveWork = new();   // saves in the order they were made
    private bool _loading = true;

    public OutputsWindow()
    {
        Title = "Desktop widget";
        Width = 470; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var info = new TextBlock
        {
            Text = "The widget shows the same theme as the USB display, also without one. Drag it with the mouse to move it; " +
                   "it remembers its place per monitor. With click-through on, use the tray icon's menu: Desktop widget > Move widget.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75,
        };
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();

        foreach (var c in new Control[] { _show, _layer, _clickThrough }) c.IsEnabled = false;   // until the settings are read
        _show.IsCheckedChanged += (_, _) => { bool on = _show.IsChecked == true; Save(w => w.Enabled = on); };
        _clickThrough.IsCheckedChanged += (_, _) => { bool on = _clickThrough.IsChecked == true; Save(w => w.ClickThrough = on); };
        _layer.SelectionChanged += (_, _) =>
        {
            if (_layer.SelectedIndex is >= 0 and < 3) { var layer = Layers[_layer.SelectedIndex]; Save(w => w.Layer = layer); }
        };

        Content = new StackPanel
        {
            Spacing = 12, Margin = new Thickness(22),
            Children =
            {
                info, _show,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Layer", VerticalAlignment = VerticalAlignment.Center }, _layer } },
                _clickThrough, _tray, _message, close,
            },
        };
        TaskObserver.Observe(LoadAsync(), ex => Say("Could not read the settings: " + ex.Message));
    }

    private async Task LoadAsync()
    {
        _tray.Text = "Checking the tray app...";
        var (widget, tray) = await Task.Run(() => (AppSettings.Read().Settings.Outputs.Widget, RunnerClient.Probe()));
        _show.IsChecked = widget.Enabled;
        _layer.SelectedIndex = Math.Max(0, Array.IndexOf(Layers, widget.Layer));
        _clickThrough.IsChecked = widget.ClickThrough;
        _tray.Text = tray == TrayState.Answering
            ? "The tray app shows the widget; changes apply within a second."
            : "The tray app shows the widget, and it is not running. Start it in Background service; your choice is saved.";
        foreach (var c in new Control[] { _show, _layer, _clickThrough }) c.IsEnabled = true;
        _loading = false;
    }

    /// <summary>Saves one option (UI values already read) off the UI thread; the tray app's folder watcher picks it up.</summary>
    private void Save(Action<WidgetOutputSettings> change)
    {
        if (_loading) return;
        TaskObserver.Observe(SaveAsync(change), ex => Say("Could not save: " + ex.Message));
    }

    private async Task SaveAsync(Action<WidgetOutputSettings> change)
    {
        bool saved = await _saveWork.Run(() => AppSettings.Update(s => change(s.Outputs.Widget)));
        if (!saved) { Say("Could not save the widget setting (settings.json is busy or damaged). Try again."); return; }
        _message.IsVisible = false;
    }

    private void Say(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
    }
}
