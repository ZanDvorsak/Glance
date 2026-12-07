using Glance.Core.Display;
using Glance.Core.Outputs;
using Glance.Core.Settings;
using Glance.Core.Setup;

namespace Glance.Tests;

/// <summary>
/// "No LCD" mode (on-screen outputs, CR1): people without the USB display are not sent to install a driver, and the tray
/// app never opens USB. Written first and run on the unchanged decision code (they failed: Problem + Zadig, RunUsb true).
/// </summary>
public class NoLcdModeTests
{
    [Fact]
    public void With_the_LCD_on_and_no_hardware_the_display_row_is_a_problem_with_a_Zadig_fix()
    {
        // unchanged behaviour for people who do have a display
        var r = SetupChecks.DiagnoseDisplay(dllPresent: false, found: false, runnerRunning: false, openError: null, registered: false, driverService: null, lcdEnabled: true);
        Assert.Equal(CheckStatus.Problem, r.Status);
        Assert.Equal(SetupChecks.ZadigId, r.FixArg);
    }

    [Theory]
    [InlineData(false, false, false)]   // no driver, never connected: before, "Install Zadig"
    [InlineData(true, false, true)]     // driver there, display unplugged
    [InlineData(true, true, true)]      // even a connected display is not this user's business now
    public void With_the_LCD_off_the_display_row_is_not_a_problem_and_offers_no_driver(bool dll, bool found, bool registered)
    {
        var r = SetupChecks.DiagnoseDisplay(dll, found, runnerRunning: false, openError: null, registered, driverService: null, lcdEnabled: false);
        Assert.NotEqual(CheckStatus.Problem, r.Status);
        Assert.NotEqual(CheckStatus.Warning, r.Status);
        Assert.NotEqual(FixKind.WingetInstall, r.Fix);
        Assert.NotEqual(SetupChecks.ZadigId, r.FixArg);
        Assert.Contains("on-screen", r.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void With_the_LCD_off_the_real_display_check_never_needs_attention_on_any_PC()
    {
        // CheckDisplay touches USB and the registry when it probes; with the LCD off it must not even look
        var r = SetupChecks.CheckDisplay(runnerRunning: false, lcdEnabled: false);
        Assert.Equal(CheckStatus.Info, r.Status);
        Assert.False(SetupChecks.NeedsAttention(new[] { r }));
    }

    [Fact]
    public void With_the_LCD_off_the_tray_does_not_run_USB()
    {
        var settings = new AppSettings();
        settings.Outputs.LcdEnabled = false;
        Assert.False(OutputPlan.Decide(settings, new RuntimeFacts()).RunUsb);
    }

    [Fact]
    public void With_the_LCD_on_the_tray_runs_USB() =>
        Assert.True(OutputPlan.Decide(new AppSettings(), new RuntimeFacts()).RunUsb);
}
