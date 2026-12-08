namespace Glance.Core.Outputs;

/// <summary>Where <c>SetWindowPos</c> puts the widget in the z-order when its layer changes (always with <c>SWP_NOACTIVATE</c>).</summary>
public enum ZOrderStep
{
    /// <summary><c>HWND_TOP</c>: above the other normal windows.</summary>
    Top,
    /// <summary><c>HWND_TOPMOST</c>.</summary>
    TopMost,
    /// <summary><c>HWND_NOTOPMOST</c>: out of the topmost band, just below it.</summary>
    NoTopMost,
    /// <summary><c>HWND_BOTTOM</c>: below every other window (also ends "topmost").</summary>
    Bottom,
}

public static class WidgetZOrder
{
    /// <summary>
    /// The z-order step for a layer change (review L1). Normal from Desktop is <see cref="ZOrderStep.Top"/>: the window sits at
    /// the bottom and is not topmost, so <c>HWND_NOTOPMOST</c> would leave it there. Normal from TopMost (or Normal again) is
    /// <see cref="ZOrderStep.NoTopMost"/>, which ends "topmost" and puts it just below the topmost band.
    /// </summary>
    public static ZOrderStep For(WidgetLayer from, WidgetLayer to) => to switch
    {
        WidgetLayer.TopMost => ZOrderStep.TopMost,
        WidgetLayer.Desktop => ZOrderStep.Bottom,
        _ => from == WidgetLayer.Desktop ? ZOrderStep.Top : ZOrderStep.NoTopMost,
    };
}
