using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.Core.Outputs;

/// <summary>
/// What a pump's frame was drawn from. Theme and sensor snapshot compare by reference: a new object is a change (the tray
/// reads a new theme object on reload and for every live theme; <c>SensorHub</c> publishes a new list for every update).
/// <see cref="ThemeVersion"/> covers a theme edited in place (the editor's).
/// </summary>
public readonly record struct RenderInputs(Theme? Theme, long ThemeVersion, IReadOnlyList<SensorInfo>? Sensors, int Page, int Width, int Height);

/// <summary>
/// When a <see cref="FramePump"/> draws (review L4 of CR1). Pure apart from one thread-safe flag (<see cref="Force"/>); the
/// pump's own thread calls the rest. A frame is due when:
/// <list type="bullet">
/// <item>nothing was drawn yet, or the last try failed;</item>
/// <item>an input changed (<see cref="RenderInputs"/>: theme, theme version, sensor snapshot, page, size);</item>
/// <item>the last frame animates (<see cref="RedrawHint.Animating"/>: a GIF, a video, a picture settling);</item>
/// <item>the last frame shows the time and its period rolled over on the wall clock (a clock each second, a graph each sample);</item>
/// <item>the forced refresh is due, or someone asked (<see cref="Force"/>: woken, shown again).</item>
/// </list>
/// </summary>
public sealed class RenderGate
{
    private readonly int _forcedRefreshMs;
    private RenderInputs? _last;
    private RedrawHint _hint;
    private long _lastAt, _lastWall;
    private int _force;

    /// <param name="forcedRefreshMs">At most this long between two frames, whatever the inputs say (a picture file changed on disk).</param>
    public RenderGate(int forcedRefreshMs) => _forcedRefreshMs = Math.Max(1, forcedRefreshMs);

    /// <summary>The next check is due whatever changed (from any thread).</summary>
    public void Force() => Volatile.Write(ref _force, 1);

    /// <summary>The frame that was due could not be drawn (an error, the theme edited mid-frame): the next check is due again.</summary>
    public void Failed() => Force();

    /// <param name="nowMs">A monotonic clock (the pump's).</param>
    /// <param name="wallMs">The wall clock in milliseconds (UTC), for <see cref="RedrawHint.PeriodMs"/>: a clock's second turns over on it.</param>
    public bool Due(RenderInputs inputs, long nowMs, long wallMs)
    {
        if (Interlocked.Exchange(ref _force, 0) != 0) return true;
        if (_last is not { } last || last != inputs) return true;
        if (_hint.Animating) return true;
        if (_hint.PeriodMs > 0 && Bucket(wallMs, _hint.PeriodMs) != Bucket(_lastWall, _hint.PeriodMs)) return true;
        return nowMs - _lastAt >= _forcedRefreshMs;
    }

    /// <summary>A frame was drawn from <paramref name="inputs"/>; <paramref name="hint"/> is what the renderer said it needs.</summary>
    public void Rendered(RenderInputs inputs, RedrawHint hint, long nowMs, long wallMs)
    {
        _last = inputs;
        _hint = hint;
        _lastAt = nowMs;
        _lastWall = wallMs;
    }

    private static long Bucket(long wallMs, int periodMs) => wallMs >= 0 ? wallMs / periodMs : (wallMs - periodMs + 1) / periodMs;
}
