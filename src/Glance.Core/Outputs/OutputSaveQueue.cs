using Glance.Core.Control;
using Glance.Core.Threading;

namespace Glance.Core.Outputs;

/// <summary>What happened to the tray app before a "Show on" change was saved.</summary>
public enum TrayStart
{
    /// <summary>The change turned nothing on, or a tray app was already there.</summary>
    NotNeeded,
    /// <summary>A tray app was started and answers.</summary>
    Started,
    /// <summary>Glance.Runner.exe could not be started (not found next to the editor).</summary>
    NotFound,
    /// <summary>A tray app was started but did not answer in time.</summary>
    NoAnswer,
}

public sealed record OutputSaveResult(TrayStart Tray, bool Saved);

/// <summary>
/// The editor's "Show on" saves, one at a time and in the order they were made (review of the redesign, M1). A change that turns
/// an output on with no tray app running starts the tray app first and waits for it inside the same queued step, then saves:
/// saving after the tray answers lets <see cref="ScreenStartGate"/> see a screen display picked now as a change, and keeping the
/// whole step in the queue means a change made meanwhile (switching it back off) is saved after it, never overwritten by it.
/// The tray is asked again inside the step, so a second change does not start a second tray app.
/// </summary>
public sealed class OutputSaveQueue
{
    private readonly SerialWork _work = new();
    private readonly Func<TrayState> _probe;
    private readonly Func<bool> _launch;
    private readonly Func<TrayState> _waitForTray;

    /// <param name="probe">Asks the tray app now (a <c>STATUS</c> round trip). Blocks.</param>
    /// <param name="launch">Starts the tray app; false when it could not be started. Blocks.</param>
    /// <param name="waitForTray">Waits (bounded) until the started tray app answers; its last state. Blocks.</param>
    public OutputSaveQueue(Func<TrayState> probe, Func<bool> launch, Func<TrayState> waitForTray)
    {
        _probe = probe; _launch = launch; _waitForTray = waitForTray;
    }

    /// <summary>Queues one change. <paramref name="save"/> writes it (true when saved); <paramref name="starting"/> runs on the
    /// worker just before a tray app is started, to tell the user.</summary>
    public Task<OutputSaveResult> SaveAsync(bool turnsOn, Func<bool> save, Action? starting = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        return _work.Run(() =>
        {
            var start = TrayStart.NotNeeded;
            if (turnsOn && ShowOnStatus.ShouldStartTray(true, _probe()))
            {
                starting?.Invoke();
                start = !_launch() ? TrayStart.NotFound
                      : _waitForTray() == TrayState.Answering ? TrayStart.Started
                      : TrayStart.NoAnswer;
            }
            return new OutputSaveResult(start, save());
        });
    }
}
