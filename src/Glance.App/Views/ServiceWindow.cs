using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glance.App.Services;
using Glance.App.Ui;
using Glance.Core.Outputs;
using Glance.Core.Service;
using Glance.Core.Threading;

namespace Glance.App.Views;

/// <summary>
/// The Glance service (Windows service, owns the display and the sensors) and this session's tray app (draws your theme).
/// Starting the service needs no prompt; stopping it asks Windows for permission once. Everything is read off the UI thread.
/// </summary>
public sealed class ServiceWindow : Window
{
    private readonly TextBlock _state = Kit.Text("", "subtitle");
    private readonly TextBlock _detail = Kit.Text("", "secondary");
    private readonly Avalonia.Controls.Shapes.Ellipse _dot = Kit.Dot(10);
    private readonly Button _serviceButton = new();
    private readonly TextBlock _trayState = Kit.Text("", "subtitle");
    private readonly Avalonia.Controls.Shapes.Ellipse _trayDot = Kit.Dot(10);
    private readonly Button _trayButton = new();
    private readonly TextBlock _message = Kit.Text("", "secondary");
    private readonly Button _removeTask = new() { Content = "Remove the old auto-start task", IsVisible = false };
    private ServiceState _service = ServiceState.Unknown;
    private bool _trayRunning, _busy, _refreshing;

    public ServiceWindow()
    {
        Title = "Background service and tray app";
        Width = 560; SizeToContent = SizeToContent.Height; CanResize = false;
        _detail.TextWrapping = _message.TextWrapping = TextWrapping.Wrap;
        _message.IsVisible = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var info = Kit.Text("The Glance service runs in the background as part of Windows, also before anyone signs in. It owns the display " +
                   "and reads all hardware sensors, including CPU and motherboard. It never opens your themes or files.", "hint");
        var trayInfo = Kit.Text("The tray app draws your saved theme with your own rights and sends it to the service, so the editor does not need " +
                   "to be open. It starts by itself when you sign in; to stop that, turn it off in Task Manager > Startup apps.", "hint");

        _serviceButton.Click += async (_, _) => await ToggleService();
        _trayButton.Click += async (_, _) => await ToggleTray();
        _removeTask.Click += async (_, _) => await RemoveOldTask();
        var close = Kit.DialogButtons(Kit.Button("Close", Close));
        _serviceButton.HorizontalAlignment = _trayButton.HorizontalAlignment = _removeTask.HorizontalAlignment = HorizontalAlignment.Left;
        Control Heading(Control dot, TextBlock text) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S3, Children = { dot, text } };

        Content = new StackPanel
        {
            Spacing = Tokens.S4, Margin = new Thickness(Tokens.S5),
            Children =
            {
                Kit.Surface(new StackPanel { Spacing = Tokens.S3, Children = { Heading(_dot, _state), _detail, info, _serviceButton } }),
                Kit.Surface(new StackPanel { Spacing = Tokens.S3, Children = { Heading(_trayDot, _trayState), trayInfo, _trayButton } }),
                _message, _removeTask, close,
            },
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) => await Refresh();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Show(ServiceState.Unknown, null, null, false);   // "checking..." until Refresh has asked, off the UI thread
        TaskObserver.Observe(Refresh(), ex => Say("Could not read the service state: " + ex.Message));
        TaskObserver.Observe(CheckOldTask(), ex => Say("Could not look for the old sign-in task: " + ex.Message));
    }

    private async Task Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var (state, status, tray, trayExe) = await Task.Run(() =>
            {
                var s = ServiceControl.Query();
                return (s, s == ServiceState.Running ? DisplayConnector.ServiceStatus() : null, RunnerClient.Probe() == TrayState.Answering, AppPaths.FindTrayExe() is not null);   // M13: a round trip, not a process name
            });
            Show(state, status, tray, trayExe);
        }
        finally { _refreshing = false; }
    }

    private void Show(ServiceState service, string? status, bool? trayKnown, bool trayExeFound)
    {
        var trayRunning = trayKnown == true;
        _service = service; _trayRunning = trayRunning;
        Kit.SetTone(_dot, service == ServiceState.Running ? OutputTone.On : service == ServiceState.NotInstalled ? OutputTone.Off : OutputTone.Waiting);
        _state.Text = service switch
        {
            ServiceState.Running => "Glance service is running",
            ServiceState.Starting => "Glance service is starting...",
            ServiceState.Stopping => "Glance service is stopping...",
            ServiceState.Stopped => "Glance service is stopped",
            ServiceState.NotInstalled => "Glance service is not installed",
            _ => "Glance service: checking",
        };
        _detail.Text = service switch
        {
            ServiceState.Running => status is null ? "Running." : "Display: " + status,
            ServiceState.NotInstalled => "This copy of Glance was not installed with the installer (portable use). The tray app and the editor " +
                                         "drive the display directly, with the basic sensors only (no CPU temperatures, fans or voltages).",
            ServiceState.Stopped => "Only the basic sensors are available, and the tray app or the editor drive the display directly.",
            _ => "",
        };
        _serviceButton.Content = service is ServiceState.Running or ServiceState.Starting ? "Stop the service (Windows asks for permission)" : "Start the service";
        _serviceButton.IsVisible = service is not (ServiceState.NotInstalled or ServiceState.Unknown);
        _serviceButton.IsEnabled = !_busy && service is ServiceState.Running or ServiceState.Stopped;

        Kit.SetTone(_trayDot, trayRunning ? OutputTone.On : OutputTone.Off);
        _trayState.Text = trayKnown is null ? "Tray app: checking" : trayRunning ? "Tray app is running" : "Tray app is not running";
        _trayButton.Content = trayRunning ? "Stop the tray app" : "Start the tray app";
        _trayButton.IsEnabled = !_busy && trayKnown is not null && (trayRunning || trayExeFound);   // looked up in Refresh, off the UI thread
        _removeTask.IsEnabled = !_busy;
    }

    private async Task ToggleService()
    {
        if (!BeginBusy()) return;
        _message.IsVisible = false;
        try
        {
            string? error = _service == ServiceState.Running
                ? await Task.Run(() => Autostart.RunElevated(ServiceControl.StopElevatedStartInfo(), code => code == 0 ? null : $"sc.exe exited with code {code}."))
                : await Task.Run(() => ServiceControl.Start());
            if (error is not null) Say(error);
            await Task.Delay(1500);
        }
        finally { _busy = false; await Refresh(); }
    }

    private async Task ToggleTray()
    {
        if (!BeginBusy()) return;
        _message.IsVisible = false;
        try
        {
            if (_trayRunning) { await Task.Run(() => RunnerClient.Send(ControlCommand.Exit)); await Task.Delay(1200); }
            else if (!await Task.Run(RunnerClient.Launch)) Say("Could not start the tray app (Glance.Runner.exe was not found next to the editor).");
            else await Task.Delay(1500);
        }
        finally { _busy = false; await Refresh(); }
    }

    /// <summary>Glance 0.1.x started an elevated runner at sign-in through a scheduled task; offer to remove a leftover one.</summary>
    private async Task CheckOldTask()
    {
        if (!await Task.Run(Autostart.IsInstalled)) return;
        Say("The old \"Glance Runner\" sign-in task from Glance 0.1 is still set up. It starts the old runner with administrator " +
            "rights and is no longer needed: the Glance service replaces it. Remove it (Windows asks for permission).");
        _removeTask.IsVisible = true;
    }

    private async Task RemoveOldTask()
    {
        if (!BeginBusy()) return;
        try
        {
            var error = await Task.Run(Autostart.Remove);
            if (error is null) { _message.IsVisible = false; _removeTask.IsVisible = false; }
            else Say(error);
        }
        finally { _busy = false; await Refresh(); }
    }

    /// <summary>One action at a time: its buttons are disabled at once (not only at the next refresh), so a second click does nothing.</summary>
    private bool BeginBusy()
    {
        if (_busy) return false;
        _busy = true;
        _serviceButton.IsEnabled = _trayButton.IsEnabled = _removeTask.IsEnabled = false;
        return true;
    }

    private void Say(string text) { _message.Text = text; _message.IsVisible = true; }
}
