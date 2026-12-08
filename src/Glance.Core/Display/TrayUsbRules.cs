using Glance.Core.Outputs;
using Glance.Core.Service;

namespace Glance.Core.Display;

/// <summary>What the tray app's display check does about the USB display right now.</summary>
public enum TraySuperviseStep
{
    /// <summary>Windows sleeps or the session is ending: pay an owed blank, blank and close the display, do not open it.</summary>
    PowerOff,
    /// <summary>Paused, or the USB display is switched off: close (and blank) a display that is open, open nothing.</summary>
    Release,
    /// <summary>Open the display if it is not open, and keep it healthy.</summary>
    Drive,
}

/// <summary>How the tray pays a blank that a power event could not do because the tray's lock was busy.</summary>
public enum OwedBlankAction { None, StopPusher, StopClosingPusher, BlankDirect }

/// <summary>
/// The tray app's USB display rules (review L5 of no-lcd-foundation), pure so they are tested. With the USB display switched
/// off (settings <c>Outputs.LcdEnabled</c>) the tray never opens it, never blanks it directly, and discards a display that
/// finishes opening; switched back on, it drives it again. <c>RunnerContext</c> only applies these answers.
/// </summary>
public static class TrayUsbRules
{
    public const string PausedStatus = "Display paused";
    public const string UsbOffStatus = "USB display off: on-screen only (tick Use USB display to use one)";

    /// <summary>The display check's step. Power first (sleep and session end blank whatever else is set), then <see cref="OutputPlan.RunUsb"/>.</summary>
    public static TraySuperviseStep Step(DisplayPowerPolicy power, bool paused, bool lcdEnabled)
    {
        if (!power.MayDrive) return TraySuperviseStep.PowerOff;
        var outputs = new OutputSettings { LcdEnabled = lcdEnabled };
        return OutputPlan.Decide(outputs, RuntimeFacts.From(power, paused)).RunUsb ? TraySuperviseStep.Drive : TraySuperviseStep.Release;
    }

    /// <summary>The tray's status line for <see cref="TraySuperviseStep.Release"/>.</summary>
    public static string ReleaseStatus(bool lcdEnabled) => lcdEnabled ? PausedStatus : UsbOffStatus;

    /// <summary>Whether a display that finishes opening in the background is kept (false: it is blanked and closed, never adopted).</summary>
    public static bool WantsOpenedDisplay(bool paused, bool lcdEnabled) => !paused && lcdEnabled;

    /// <summary>
    /// Paying an owed blank. A display the tray holds (open, or still closing) is blanked whatever the setting: it is the
    /// tray's own. Blanking through <c>DisplayConnector.TryBlank</c> with nothing held would reach for USB, so not with the LCD off.
    /// </summary>
    public static OwedBlankAction PayOwedBlank(bool owed, bool hasPusher, bool closingStillHeld, bool lcdEnabled) =>
        !owed ? OwedBlankAction.None
        : hasPusher ? OwedBlankAction.StopPusher
        : closingStillHeld ? OwedBlankAction.StopClosingPusher
        : lcdEnabled ? OwedBlankAction.BlankDirect
        : OwedBlankAction.None;

    /// <summary>The tray menu's service row (review N3). <paramref name="state"/> is asked only when the service did not answer.</summary>
    public static string ServiceText(string? serviceStatus, Func<ServiceState> state, bool lcdEnabled)
    {
        if (serviceStatus is { } s) return "running, " + s;
        var display = lcdEnabled ? "display over USB" : "on-screen only";
        return state() switch
        {
            ServiceState.NotInstalled => $"not installed (basic sensors, {display})",
            ServiceState.Running => "running, but not answering",
            _ => $"not running (basic sensors, {display})",
        };
    }
}
