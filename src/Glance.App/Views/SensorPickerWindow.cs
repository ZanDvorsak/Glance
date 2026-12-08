using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Glance.App.Ui;
using Glance.Core.Sensors;

namespace Glance.App.Views;

/// <summary>
/// "Choose a sensor" for the selected widget: the searchable sensor list (groups, types, live values). Double-click a sensor,
/// or select one and click "Use this sensor". Returns the chosen sensor, or null when cancelled.
/// </summary>
public sealed class SensorPickerWindow : Window
{
    private readonly SensorBrowser _browser = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <param name="sensors">Read every second for live values (the sensor hub is safe to read from the UI thread).</param>
    /// <param name="widgetName">The widget the sensor is for, named in the title line.</param>
    public SensorPickerWindow(Func<IReadOnlyList<SensorInfo>> sensors, string widgetName)
    {
        Title = "Choose a sensor";
        Width = 560; Height = 700; MinWidth = 420; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var title = Kit.Text("Choose a sensor", "title");
        var sub = Kit.Text($"For \"{widgetName}\". The values are live readings from this PC.", "hint");
        sub.Margin = new Thickness(0, 2, 0, Tokens.S4);

        var use = Kit.Button("Use this sensor", Use, accent: true);
        use.IsEnabled = false;
        var cancel = Kit.Button("Cancel", () => Close(null));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S2, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, Tokens.S4, 0, 0), Children = { cancel, use } };

        var dock = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(sub, Dock.Top); DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(title); dock.Children.Add(sub); dock.Children.Add(buttons); dock.Children.Add(_browser);
        Content = dock;

        _browser.Refresh(sensors());
        _browser.SelectionChanged += () => use.IsEnabled = _browser.Selected is not null;
        _browser.Picked += info => Close(info);
        _timer.Tick += (_, _) => _browser.Refresh(sensors());
        Opened += (_, _) => { _timer.Start(); _browser.Focus(); };
        Closed += (_, _) => _timer.Stop();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(null); };
    }

    private void Use()
    {
        if (_browser.Selected is { } info) Close(info);
    }
}
