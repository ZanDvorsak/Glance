using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Glance.Core.Display;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.Core.Outputs;

/// <summary>
/// One rendered frame for an on-screen output: 32-bit BGRA, premultiplied alpha, top row first. The pixels belong to the
/// pump and are valid only during <see cref="IFrameSink.Present"/>; a sink that keeps them copies them.
/// </summary>
public readonly ref struct PumpFrame
{
    public PumpFrame(int width, int height, int rowBytes, ReadOnlySpan<byte> pixels)
    {
        Width = width; Height = height; RowBytes = rowBytes; Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    /// <summary>Bytes from one row to the next (at least <c>Width * 4</c>).</summary>
    public int RowBytes { get; }
    public ReadOnlySpan<byte> Pixels { get; }
}

/// <summary>Where a <see cref="FramePump"/> sends its frames (a widget window, a screen window, a test).</summary>
public interface IFrameSink
{
    /// <summary>
    /// Called on the pump's render thread. Copy what you keep: the frame is reused once this returns. Do not block for long,
    /// and never wait synchronously for the thread that stops the pump (no <c>Control.Invoke</c> / <c>Dispatcher.Invoke</c>
    /// onto a UI thread that may be closing the window: copy the pixels, then <c>BeginInvoke</c>/<c>Post</c>). UI hosts stop
    /// with <see cref="FramePump.RequestStop"/>, which never waits.
    /// </summary>
    void Present(PumpFrame frame);
}

/// <summary>The pump's timings. Production uses <see cref="Default"/>; tests pass short values.</summary>
/// <param name="TickMs">Time per frame (100 ms: sensors change about once a second, clocks and GIFs need more).</param>
/// <param name="ForcedRefreshMs">An unchanged frame is presented again after this long, in case a window lost its picture.</param>
/// <param name="ErrorBackoffMs">Pause after a render error before trying again.</param>
/// <param name="NoPagesReportMs">How long the theme may have no pages before that is reported.</param>
/// <param name="InvalidOperationLimit">Theme-edited-mid-frame errors in a row tolerated silently before they are reported.</param>
public sealed record PumpTiming(int TickMs = 100, int ForcedRefreshMs = 10_000, int ErrorBackoffMs = 1000, int NoPagesReportMs = 1000, int InvalidOperationLimit = 10)
{
    public static readonly PumpTiming Default = new();
}

/// <summary>Draws one theme page into a canvas. One per pump; the pump creates it on its own thread and disposes it once.</summary>
internal interface IPageRenderer : IDisposable
{
    /// <summary>Draws the page and says what the frame needs to stay current (<see cref="RedrawHint"/>).</summary>
    RedrawHint Render(SKCanvas canvas, Theme theme, ISensorSource sensors, ThemePage page);
}

/// <summary>The production renderer: a <see cref="ThemeRenderer"/> of the pump's own (its caches are per instance).</summary>
internal sealed class ThemePageRenderer : IPageRenderer
{
    private readonly ThemeRenderer _renderer = new();
    public RedrawHint Render(SKCanvas canvas, Theme theme, ISensorSource sensors, ThemePage page)
    {
        _renderer.Render(canvas, theme, sensors, null, page);
        return _renderer.LastRedrawHint;
    }
    public void Dispose() => _renderer.Dispose();
}

/// <summary>
/// The render loop for on-screen outputs (desktop widget, screen display, the editor's virtual display), apart from the
/// USB <see cref="DisplayPusher"/>: any size, BGRA, no USB. One dedicated thread and one renderer per pump. Each tick it
/// reads the theme, the sensor snapshot, the page and the target size; it draws only when <see cref="RenderGate"/> says one
/// of them changed, the last frame animates or shows the time, or a forced refresh is due (review L4 of CR1: a static theme
/// at 4K was drawn and hashed 10 times a second). A drawn frame is the current page fitted into the target
/// (<see cref="FitPolicy"/>, scaled on the canvas so text stays crisp, black bars), presented unless its pixels equal the
/// last one's (the hash is the fallback; a forced refresh every <see cref="PumpTiming.ForcedRefreshMs"/> presents anyway).
/// Hosts set <see cref="Visible"/> false while their window is minimised, covered or Windows sleeps: nothing is rendered
/// then. Never blocks its caller: <see cref="Stop"/> is bounded.
/// </summary>
public sealed class FramePump : IDisposable
{
    /// <summary>The largest side a pump renders; a bigger target is drawn at this size (a 8K monitor is 7680).</summary>
    public const int MaxSide = 8192;
    /// <summary>How long <see cref="Dispose"/> waits for the loop. A frame takes milliseconds; a stuck sink is the host's bug.</summary>
    public static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(2);
    internal const string NoPagesMessage = "The theme has no pages to show.";

    private readonly Func<Theme?> _theme;
    private readonly ISensorSource _sensors;
    private readonly Func<(int W, int H)> _targetSize;
    private readonly IFrameSink _sink;
    private readonly PumpTiming _timing;
    private readonly Func<IPageRenderer> _newRenderer;
    private readonly Func<long>? _themeVersion;
    private readonly RenderGate _gate;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _lifecycle = new();
    private Thread? _thread;
    private volatile bool _stopping, _visible = true, _visibleChanged;
    private volatile int _pinned = -1;
    private volatile int _pageIndex;
    private int _step;
    private long _presented, _allocations, _rendersAttempted;
    private int _stopped;

    /// <param name="theme">The theme to show, read every tick (null: nothing to draw, the last frame stays).</param>
    /// <param name="sensors">Shared, read only (a <see cref="SensorHub"/> keeps itself up to date).</param>
    /// <param name="targetSize">The output's size in physical pixels, read every tick; a change reallocates the frame.</param>
    /// <param name="themeVersion">
    /// For a theme that is edited in place (the editor's): a number that changes with every edit. Without it a theme counts as
    /// changed only when <paramref name="theme"/> returns another object (the tray app: a reload or the editor's next live theme).
    /// </param>
    public FramePump(Func<Theme?> theme, ISensorSource sensors, Func<(int W, int H)> targetSize, IFrameSink sink, PumpTiming? timing = null, Func<long>? themeVersion = null)
        : this(theme, sensors, targetSize, sink, timing, static () => new ThemePageRenderer(), themeVersion) { }

    /// <summary>Tests pass their own renderer factory (to count, fail or slow down rendering).</summary>
    internal FramePump(Func<Theme?> theme, ISensorSource sensors, Func<(int W, int H)> targetSize, IFrameSink sink, PumpTiming? timing, Func<IPageRenderer> newRenderer, Func<long>? themeVersion = null)
    {
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _sensors = sensors ?? throw new ArgumentNullException(nameof(sensors));
        _targetSize = targetSize ?? throw new ArgumentNullException(nameof(targetSize));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _timing = timing ?? PumpTiming.Default;
        _newRenderer = newRenderer;
        _themeVersion = themeVersion;
        _gate = new RenderGate(_timing.ForcedRefreshMs);
    }

    /// <summary>False stops rendering (minimised window, Windows asleep); true renders and presents at once.</summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            _visibleChanged = true;
            Wake();
        }
    }

    /// <summary>When set, the pump stays on this page; null rotates as the theme says.</summary>
    public int? PinnedPage { get => _pinned < 0 ? null : _pinned; set { _pinned = value is { } v ? Math.Max(0, v) : -1; Wake(); } }

    /// <summary>The page shown (0-based).</summary>
    public int CurrentPageIndex => _pageIndex;

    /// <summary>The last problem drawing the theme; null after the next good frame. The last frame stays on screen meanwhile.</summary>
    public string? LastRenderError { get; private set; }

    /// <summary>The last exception from the sink; null after the next frame it took.</summary>
    public string? LastPresentError { get; private set; }

    /// <summary>Frames handed to the sink so far.</summary>
    public long FramesPresented => Interlocked.Read(ref _presented);

    /// <summary>True while the render thread runs.</summary>
    public bool IsAlive => _thread is { IsAlive: true };

    /// <summary>Tests: how many times the frame bitmap was (re)allocated, and how many renders were attempted.</summary>
    internal long BitmapAllocations => Interlocked.Read(ref _allocations);
    internal long RendersAttempted => Interlocked.Read(ref _rendersAttempted);

    /// <summary>Next page now (restarts its timer).</summary>
    public void Next() { Interlocked.Increment(ref _step); Wake(); }

    /// <summary>Previous page now (restarts its timer).</summary>
    public void Prev() { Interlocked.Decrement(ref _step); Wake(); }

    /// <summary>Render now instead of at the next tick, even if nothing seems to have changed (a moved window). Changed frames only are presented, as always.</summary>
    public void Wake()
    {
        _gate.Force();
        WakeLoop();
    }

    private void WakeLoop()
    {
        try { _wake.Set(); } catch (ObjectDisposedException) { /* stopped */ }
    }

    /// <summary>Starts the render thread. A pump runs once: starting a stopped pump throws.</summary>
    public void Start()
    {
        lock (_lifecycle)
        {
            if (Volatile.Read(ref _stopped) != 0) throw new ObjectDisposedException(nameof(FramePump), "A stopped pump cannot start again; create a new one.");
            if (_thread is not null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Glance frame pump" };
            _thread.Start();
        }
    }

    /// <summary>
    /// Asks the loop to end and waits at most <paramref name="timeout"/>. True when it ended (its renderer and event are
    /// disposed); false if a frame was still being drawn or presented (the loop ends and disposes them after that frame).
    /// Safe from any thread and more than once; called from the pump's own thread (a sink) it does not wait and returns false.
    /// A UI thread uses <see cref="RequestStop"/> instead, or a timeout of zero.
    /// </summary>
    public bool Stop(TimeSpan timeout)
    {
        Thread? thread;
        lock (_lifecycle)
        {
            Volatile.Write(ref _stopped, 1);
            _stopping = true;
            thread = _thread;
        }
        WakeLoop();
        if (thread is null) { DisposeWake(); return true; }   // never started: nothing else will release the event
        if (thread == Thread.CurrentThread) return false;     // a sink that stops its own pump: the loop ends after this frame
        return thread.Join(timeout);                          // the loop releases its renderer and the event on its way out
    }

    /// <summary>Stops with <see cref="DefaultStopTimeout"/>: may block up to 2 s. A UI thread uses <see cref="RequestStop"/>.</summary>
    public void Dispose() => Stop(DefaultStopTimeout);

    /// <summary>
    /// Asks the loop to end and returns at once (review L2): for UI hosts, whose sink may be waiting for their thread. The loop
    /// finishes its frame, then disposes its renderer, bitmap and event itself. The pump cannot start again.
    /// </summary>
    public void RequestStop() => Stop(TimeSpan.Zero);

    /// <summary>
    /// Stops every pump and waits for them within one <paramref name="budget"/> for all (review L4: the tray's exit, before it
    /// disposes the sensors the pumps read). All are asked first, so they end in parallel. True when every loop ended.
    /// Blocks: never on a UI thread whose sink a pump may be waiting for.
    /// </summary>
    [Threading.WorkerThread]
    public static bool StopAll(IEnumerable<FramePump> pumps, TimeSpan budget)
    {
        var list = pumps.ToList();
        foreach (var p in list) p.RequestStop();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var all = true;
        foreach (var p in list)
        {
            var left = budget - clock.Elapsed;
            all &= p.Stop(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
        return all;
    }

    private int _wakeDisposed;
    /// <summary>Tests: the wake-up event has been released.</summary>
    internal bool WakeHandleDisposed => Volatile.Read(ref _wakeDisposed) != 0;

    private void DisposeWake()
    {
        if (Interlocked.Exchange(ref _wakeDisposed, 1) == 0) _wake.Dispose();   // a late Wake() catches ObjectDisposedException
    }

    /// <summary>The size to render for a target: the target itself, or scaled down by one factor so its longer side is <see cref="MaxSide"/> (same shape; the host stretches it).</summary>
    internal static (int W, int H) RenderSize(int w, int h)
    {
        if (w <= MaxSide && h <= MaxSide) return (w, h);
        double f = (double)MaxSide / Math.Max(w, h);
        return (Math.Clamp((int)Math.Round(w * f), 1, MaxSide), Math.Clamp((int)Math.Round(h * f), 1, MaxSide));
    }

    private void Loop()
    {
        IPageRenderer? renderer = null;
        SKBitmap? bitmap = null;
        try
        {
            renderer = _newRenderer();
            Run(renderer, ref bitmap);
        }
        catch (Exception ex)
        {
            // everything inside a frame is caught in Run, so this is the renderer failing to start
            LastRenderError = Describe(ex);
        }
        finally
        {
            bitmap?.Dispose();
            try { renderer?.Dispose(); } catch { /* best effort */ }
            DisposeWake();   // every way out: joined, timed out, or stopped from the sink (review L3)
        }
    }

    private void Run(IPageRenderer renderer, ref SKBitmap? bitmap)
    {
        var clock = Stopwatch.StartNew();
        long pageSince = 0, lastPresentAt = 0;
        long? noPagesSince = null;
        ulong lastHash = 0;
        bool havePresented = false;
        int invalidOps = 0;

        while (!_stopping)
        {
            long frameStart = clock.ElapsedMilliseconds;
            int wait = _timing.TickMs;

            if (_visibleChanged) { _visibleChanged = false; havePresented = false; _gate.Force(); }   // shown again: draw and present the next frame whatever it is
            if (_visible)
            {
                try
                {
                    if (RenderFrame(renderer, ref bitmap, frameStart, ref pageSince, ref noPagesSince) is { } frame)
                    {
                        invalidOps = 0;
                        var hash = Hash(frame);
                        if (!havePresented || hash != lastHash || frameStart - lastPresentAt >= _timing.ForcedRefreshMs)
                        {
                            Present(frame);
                            lastHash = hash; lastPresentAt = frameStart; havePresented = true;
                        }
                    }
                }
                catch (InvalidOperationException ex) when (ex is not ObjectDisposedException && ++invalidOps < _timing.InvalidOperationLimit)
                {
                    /* the theme was edited mid-frame; try again next tick. Repeating every frame falls through to the report below. */
                    _gate.Failed();
                }
                catch (Exception ex)
                {
                    LastRenderError = Describe(ex);
                    wait = Math.Max(wait, _timing.ErrorBackoffMs);
                    _gate.Failed();
                }
            }

            int left = (int)Math.Max(0, wait - (clock.ElapsedMilliseconds - frameStart));
            if (!_stopping && left > 0) _wake.WaitOne(left);   // Stop, Wake, Next/Prev and Visible wake it at once
        }
    }

    /// <summary>
    /// Draws the current page when <see cref="RenderGate"/> says it is due; null when there is nothing to draw (no theme, no
    /// pages, an empty target) or nothing changed since the last frame.
    /// </summary>
    private SKBitmap? RenderFrame(IPageRenderer renderer, ref SKBitmap? bitmap, long now, ref long pageSince, ref long? noPagesSince)
    {
        var (w, h) = _targetSize();
        if (w <= 0 || h <= 0) return null;
        (w, h) = RenderSize(w, h);
        if (_theme() is not { } theme) return null;
        long version = _themeVersion?.Invoke() ?? 0;
        var snapshot = _sensors.Snapshot;

        var pages = DisplayPusher.StablePages(theme);
        if (pages.Length == 0)
        {
            // an instant while the editor swaps pages is normal (keep the last picture); longer is a broken theme
            noPagesSince ??= now;
            if (now - noPagesSince.Value >= _timing.NoPagesReportMs) LastRenderError = NoPagesMessage;
            return null;
        }
        noPagesSince = null;
        _pageIndex = DisplayPusher.NextPageIndex(pages, theme.AutoRotate, _pageIndex, ref pageSince, now, _pinned, Interlocked.Exchange(ref _step, 0));
        var page = pages[Math.Clamp(_pageIndex, 0, pages.Length - 1)];

        var inputs = new RenderInputs(theme, version, snapshot, _pageIndex, w, h);
        long wall = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        if (!_gate.Due(inputs, now, wall)) return null;

        if (bitmap is null || bitmap.Width != w || bitmap.Height != h)
        {
            bitmap?.Dispose();
            bitmap = null;
            bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            Interlocked.Increment(ref _allocations);
        }

        Interlocked.Increment(ref _rendersAttempted);
        RedrawHint hint;
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Black);
            int tw = theme.Width, th = theme.Height;
            var fit = FitPolicy.Compute((tw, th), (w, h));
            canvas.Save();
            canvas.Translate(fit.OffsetX, fit.OffsetY);
            canvas.Scale(fit.Scale, fit.Scale);   // the renderer draws at the theme's size; Skia scales vectors and text, so they stay sharp
            canvas.ClipRect(new SKRect(0, 0, Math.Max(1, tw), Math.Max(1, th)));
            try { hint = renderer.Render(canvas, theme, _sensors, page); }
            finally { canvas.Restore(); }
        }
        _gate.Rendered(inputs, hint, now, wall);
        LastRenderError = null;
        return bitmap;
    }

    private void Present(SKBitmap bitmap)
    {
        try
        {
            _sink.Present(new PumpFrame(bitmap.Width, bitmap.Height, bitmap.RowBytes, bitmap.GetPixelSpan()));
            Interlocked.Increment(ref _presented);
            LastPresentError = null;
        }
        catch (Exception ex) { LastPresentError = Describe(ex); }
    }

    /// <summary>A cheap 64-bit hash of the frame, to skip presenting one identical to the last (a forced refresh covers a collision).</summary>
    internal static ulong Hash(SKBitmap bitmap)
    {
        var bytes = bitmap.GetPixelSpan();
        ulong h = 14695981039346656037UL ^ (ulong)bitmap.Width ^ ((ulong)bitmap.Height << 32);
        var words = MemoryMarshal.Cast<byte, ulong>(bytes);
        foreach (var v in words) h = (BitOperations.RotateLeft(h, 5) ^ v) * 0x100000001B3UL;
        for (int i = words.Length * 8; i < bytes.Length; i++) h = (h ^ bytes[i]) * 0x100000001B3UL;
        return h;
    }

    private static string Describe(Exception ex) => $"{ex.Message} ({ex.GetType().Name})";
}
