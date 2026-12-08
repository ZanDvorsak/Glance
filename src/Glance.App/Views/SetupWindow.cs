using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Glance.App.Ui;
using Glance.Core.Outputs;
using Glance.Core.Setup;
using Glance.Core.Threading;

namespace Glance.App.Views;

/// <summary>Shows what Glance needs (display driver, sensor driver, FFmpeg, runner) with a one-click fix where there is one. Rechecks by itself.</summary>
public sealed class SetupWindow : Window
{
    private readonly Func<SetupContext> _context;
    private readonly Action _openService;
    private readonly Func<bool, Task<bool>> _setLcdEnabled;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBlock _summary = Kit.Text("", "subtitle");
    private readonly TextBlock _message = Kit.Text("", "secondary");
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _busyChecking, _installing;

    /// <param name="setLcdEnabled">Saves settings <c>Outputs.LcdEnabled</c> ("I don't have a Glance USB display" / "I have a USB display"); true when saved.</param>
    public SetupWindow(Func<SetupContext> context, Action openService, Func<bool, Task<bool>> setLcdEnabled)
    {
        _context = context; _openService = openService; _setLcdEnabled = setLcdEnabled;
        Title = "Setup check";
        Width = 720; Height = 640; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _summary.TextWrapping = TextWrapping.Wrap;
        _message.TextWrapping = TextWrapping.Wrap;
        _message.IsVisible = false;
        var title = Kit.Text("Setup check", "title");
        var sub = Kit.Text("What Glance needs on this PC. This page updates by itself, so you can plug in the display or install a driver and watch it turn green.", "hint");
        sub.Margin = new Thickness(0, Tokens.S1, 0, Tokens.S4);
        var recheck = Kit.Button("Check again", () => TaskObserver.Observe(RefreshAsync(), ex => Say("Could not run the checks: " + ex.Message)));
        var close = Kit.Button("Close", Close);
        var buttons = Kit.DialogButtons(recheck, close);
        buttons.Margin = new Thickness(0, Tokens.S3, 0, 0);

        var scroll = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var dock = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(sub, Dock.Top); DockPanel.SetDock(_summary, Dock.Top); DockPanel.SetDock(_message, Dock.Bottom); DockPanel.SetDock(buttons, Dock.Bottom);
        _summary.Margin = new Thickness(0, 0, 0, Tokens.S3); _message.Margin = new Thickness(0, Tokens.S3, 0, 0);
        dock.Children.Add(title); dock.Children.Add(sub); dock.Children.Add(_summary); dock.Children.Add(buttons); dock.Children.Add(_message); dock.Children.Add(scroll);
        Content = dock;

        _timer.Tick += async (_, _) => { if (!_installing) await RefreshAsync(); };
        Opened += async (_, _) => { await RefreshAsync(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private async Task RefreshAsync()
    {
        if (_busyChecking) return;
        _busyChecking = true;
        try
        {
            // the context asks the Service Control Manager and lists processes, and the checks spawn processes and touch USB:
            // all of it off the UI thread (M7)
            var results = await Task.Run(() => SetupChecks.Run(_context()));
            Render(results);
        }
        catch (Exception ex) { Say("Could not run the checks: " + ex.Message); }
        finally { _busyChecking = false; }
    }

    private void Render(List<CheckResult> results)
    {
        int problems = results.Count(r => r.Status == CheckStatus.Problem), warnings = results.Count(r => r.Status == CheckStatus.Warning);
        _summary.Text = problems > 0 ? $"{problems} thing{(problems == 1 ? "" : "s")} must be fixed before Glance can draw on the display."
                      : warnings > 0 ? $"Glance can run. {warnings} thing{(warnings == 1 ? "" : "s")} would improve it."
                      : "Everything Glance needs is in place.";

        _rows.Children.Clear();
        foreach (var r in results) _rows.Children.Add(Row(r));
    }

    private Control Row(CheckResult r)
    {
        var dot = Kit.Dot(10);
        Kit.SetTone(dot, r.Status switch { CheckStatus.Ok => OutputTone.On, CheckStatus.Warning => OutputTone.Waiting, CheckStatus.Problem => OutputTone.Problem, _ => OutputTone.Off });
        dot.VerticalAlignment = VerticalAlignment.Top;
        dot.Margin = new Thickness(0, 5, Tokens.S3, 0);
        ToolTip.SetTip(dot, r.Status switch { CheckStatus.Ok => "Ready", CheckStatus.Warning => "Would help", CheckStatus.Problem => "Needs fixing", _ => "For information" });
        var text = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                Kit.Text(r.Title, "section"),
                Kit.Text(r.Detail, "caption"),
            },
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(dot);
        Grid.SetColumn(text, 1); grid.Children.Add(text);

        var actions = new StackPanel { Spacing = Tokens.S2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Tokens.S3, 0, 0, 0) };
        if (FixButton(r) is { } fix) actions.Children.Add(fix);
        if (r.AltFix != FixKind.None && r.AltFixLabel is { } altLabel) actions.Children.Add(LcdChoiceButton(altLabel, r.AltFix));
        if (actions.Children.Count > 0) { Grid.SetColumn(actions, 2); grid.Children.Add(actions); }

        ((TextBlock)text.Children[1]).TextWrapping = TextWrapping.Wrap;
        return Kit.Surface(grid, Tokens.S3);
    }

    private Button? FixButton(CheckResult r)
    {
        if (r.Fix == FixKind.None || r.FixLabel is null) return null;
        if (r.Fix is FixKind.NoUsbDisplay or FixKind.UseUsbDisplay) return LcdChoiceButton(r.FixLabel, r.Fix);

        // once Zadig is installed, the useful action is to start it
        if (r.Fix == FixKind.WingetInstall && r.FixArg == SetupChecks.ZadigId && FindZadig() is { } zadig)
        {
            var open = new Button { Content = "Open Zadig" };
            open.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(zadig) { UseShellExecute = true }); }   // Zadig asks for administrator rights itself
                catch (Exception ex) { Say("Could not start Zadig: " + ex.Message); }
            };
            return open;
        }

        var b = new Button { Content = r.FixLabel };
        b.Click += async (_, _) =>
        {
            switch (r.Fix)
            {
                case FixKind.OpenServiceDialog: _openService(); break;
                case FixKind.OpenUrl: Process.Start(new ProcessStartInfo(r.FixArg!) { UseShellExecute = true }); break;
                case FixKind.WingetInstall or FixKind.WingetInstallMachine: await InstallAsync(r, b); break;
            }
        };
        return b;
    }

    /// <summary>"I don't have a Glance USB display" (on-screen only, no driver needed) and the way back.</summary>
    private Button LcdChoiceButton(string label, FixKind kind)
    {
        var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            bool on = kind == FixKind.UseUsbDisplay;
            bool saved = await _setLcdEnabled(on);
            Say(!saved ? "Could not save the setting; nothing changed."
                : on ? "Glance will use the USB display again. The checks below now look for it."
                : "OK, no USB display: Glance shows your theme on-screen only, and no driver is needed. You can change this here or in the tray menu (Use USB display).");
            await RefreshAsync();
        };
        return b;
    }

    private async Task InstallAsync(CheckResult r, Button button)
    {
        if (_installing) return;
        _installing = true; button.IsEnabled = false; button.Content = "Installing...";
        Say($"Installing {r.FixArg} with winget. Windows may ask for permission. This can take a minute.");
        try
        {
            bool machine = r.Fix == FixKind.WingetInstallMachine;
            var code = await Task.Run(() =>
            {
                using var p = Process.Start(SetupChecks.WingetInstallStartInfo(r.FixArg!, machine))!;
                if (!machine) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); }
                p.WaitForExit();
                return p.ExitCode;
            });
            Say(code == 0
                ? r.FixArg == SetupChecks.ZadigId
                    ? "Zadig is installed. Click \"Open Zadig\", then: Options > List All Devices, choose \"USB-Display\", pick libusb-win32 and click Install Driver."
                    : $"{r.FixArg} is installed."
                : r.FixArg == SetupChecks.FfmpegId && machine
                    ? $"The installer finished with code {code}. " + SetupChecks.FfmpegMachineInstallHelp
                    : $"The installer finished with code {code}. If it did not install, try the same command in a terminal: winget install --id {r.FixArg}");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == SetupChecks.UacCancelled) { Say("Install cancelled: Windows did not get permission."); }
        catch (Exception ex) { Say("Could not run winget: " + ex.Message); }
        finally { _installing = false; await RefreshAsync(); }
    }

    /// <summary>winget installs Zadig as a portable app; look for it in the places winget puts it.</summary>
    private static string? FindZadig()
    {
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (local is null) return null;
        var link = Path.Combine(local, "Microsoft", "WinGet", "Links", "zadig.exe");
        if (File.Exists(link)) return link;
        var pkgs = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (!Directory.Exists(pkgs)) return null;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(pkgs, "*Zadig*"))
                if (Directory.EnumerateFiles(dir, "zadig*.exe", SearchOption.AllDirectories).FirstOrDefault() is { } exe) return exe;
        }
        catch { }
        return null;
    }

    private void Say(string text) { _message.Text = text; _message.IsVisible = true; }
}
