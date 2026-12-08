using Glance.Core.Outputs;
using Glance.Core.Settings;

namespace Glance.Tests;

/// <summary>Fixes for review-desktop-widget.md in git history that live in Core.</summary>
public class WidgetZOrderTests
{
    [Theory]
    // L1: leaving the bottom needs HWND_TOP; HWND_NOTOPMOST on a window that is not topmost does not move it at all
    [InlineData(WidgetLayer.Desktop, WidgetLayer.Normal, ZOrderStep.Top)]
    [InlineData(WidgetLayer.TopMost, WidgetLayer.Normal, ZOrderStep.NoTopMost)]
    [InlineData(WidgetLayer.Normal, WidgetLayer.Normal, ZOrderStep.NoTopMost)]
    [InlineData(WidgetLayer.Desktop, WidgetLayer.TopMost, ZOrderStep.TopMost)]
    [InlineData(WidgetLayer.Normal, WidgetLayer.TopMost, ZOrderStep.TopMost)]
    [InlineData(WidgetLayer.TopMost, WidgetLayer.Desktop, ZOrderStep.Bottom)]
    [InlineData(WidgetLayer.Normal, WidgetLayer.Desktop, ZOrderStep.Bottom)]
    [InlineData(WidgetLayer.Desktop, WidgetLayer.Desktop, ZOrderStep.Bottom)]
    public void Each_layer_change_takes_the_z_order_step_that_really_moves_the_window(WidgetLayer from, WidgetLayer to, ZOrderStep step)
    {
        Assert.Equal(step, WidgetZOrder.For(from, to));
    }
}

public class TraySettingsSyncTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "glance-tray-sync-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly string _theme;
    private readonly List<string> _log = new();
    private readonly TraySettingsSync _sync;

    public TraySettingsSyncTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "settings.json");
        _theme = Path.Combine(_dir, "Themes", "t", "theme.json");
        _sync = new TraySettingsSync(_file, _log.Add);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private AppSettings Saved(Action<AppSettings>? change = null)
    {
        var s = new AppSettings();
        change?.Invoke(s);
        Assert.True(s.TrySave(_file, _log.Add));
        return AppSettings.Read(_file, _log.Add).Settings;
    }

    [Fact]
    public void The_watcher_seeing_the_trays_own_save_reloads_nothing()
    {
        var current = Saved();
        Assert.True(_sync.Save(current, s => s.Outputs.Widget.Enabled = true));
        Assert.True(current.Outputs.Widget.Enabled);                       // memory has the change too
        Assert.True(AppSettings.Read(_file).Settings.Outputs.Widget.Enabled);

        _sync.FileChanged(_file);
        Assert.Equal(ReloadKind.Nothing, _sync.Next(current).Kind);
    }

    [Fact]
    public void An_editor_change_to_the_widget_only_reloads_the_outputs()
    {
        var current = Saved();
        Assert.True(AppSettings.Update(_file, s => s.Outputs.Widget.Layer = WidgetLayer.TopMost));
        _sync.FileChanged(_file);

        var (kind, read) = _sync.Next(current);
        Assert.Equal(ReloadKind.OutputsOnly, kind);
        Assert.Equal(WidgetLayer.TopMost, read.Settings.Outputs.Widget.Layer);
    }

    [Fact]
    public void A_watcher_tick_is_not_an_explicit_reload_but_Ask_is()
    {
        var current = Saved();
        Assert.Equal(ReloadKind.Nothing, _sync.Next(current).Kind);        // the debounce fired, nothing was reported
        _sync.Ask();
        Assert.Equal(ReloadKind.Full, _sync.Next(current).Kind);
        Assert.Equal(ReloadKind.Nothing, _sync.Next(current).Kind);        // asked once, used once
    }

    [Fact]
    public void A_theme_file_or_another_setting_reloads_everything()
    {
        var current = Saved();
        _sync.FileChanged(_theme);
        Assert.Equal(ReloadKind.Full, _sync.Next(current).Kind);

        Assert.True(AppSettings.Update(_file, s => s.Brightness = s.Brightness == 7 ? 6 : 7));
        _sync.FileChanged(_file);
        Assert.Equal(ReloadKind.Full, _sync.Next(current).Kind);
    }

    [Fact]
    public void Reported_files_are_taken_once()
    {
        var current = Saved();
        _sync.FileChanged(_theme);
        _sync.FileChanged(_theme);
        Assert.Equal(ReloadKind.Full, _sync.Next(current).Kind);
        Assert.Equal(ReloadKind.Nothing, _sync.Next(current).Kind);
    }

    [Fact]
    public void A_failed_save_leaves_memory_as_it_was()
    {
        var current = Saved();
        using (new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))   // locked: unreadable, never replaced
            Assert.False(_sync.Save(current, s => s.Outputs.Widget.Enabled = true));
        Assert.False(current.Outputs.Widget.Enabled);
    }

    [Fact]
    public void Files_reported_from_many_threads_are_all_seen()
    {
        var current = Saved();
        Parallel.For(0, 200, i => _sync.FileChanged(Path.Combine(_dir, "Themes", "t", $"a{i}.png")));
        Assert.Equal(ReloadKind.Full, _sync.Next(current).Kind);
        Assert.Equal(ReloadKind.Nothing, _sync.Next(current).Kind);
    }
}
