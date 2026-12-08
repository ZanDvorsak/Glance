namespace Glance.Core.Themes;

/// <summary>
/// What the last frame needs to stay current without any other change: <paramref name="Animating"/> (a GIF, a video, a
/// picture still settling, a clock with fractions) redraws every tick; <paramref name="PeriodMs"/> &gt; 0 (a clock, a graph)
/// redraws when that period rolls over on the wall clock. <c>default</c>: nothing on the page changes by itself.
/// </summary>
public readonly record struct RedrawHint(bool Animating, int PeriodMs);
