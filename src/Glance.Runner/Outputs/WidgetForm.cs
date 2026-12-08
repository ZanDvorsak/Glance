using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.Runner.Outputs;

/// <summary>
/// The desktop widget's window: borderless, not in the taskbar or Alt+Tab (<c>WS_EX_TOOLWINDOW</c>), see-through where the theme is, dragged by its
/// whole surface (<c>WM_NCHITTEST</c> -> <c>HTCAPTION</c>). It owns one <see cref="FramePump"/> (its own renderer) and shows
/// its latest frame. Sizes are physical pixels and stay so across monitors with another DPI. <see cref="WidgetController"/>
/// (Core, tested) decides everything; this class only does what it is told, on the UI thread.
/// </summary>
/// <remarks>
/// Layers: <see cref="WidgetLayer.Desktop"/> uses the documented <c>SetWindowPos(HWND_BOTTOM)</c> (no WorkerW parenting):
/// put at the bottom when shown, <c>WS_EX_NOACTIVATE</c>, every z-order change turned into "bottom" in
/// <c>WM_WINDOWPOSCHANGING</c>, and put back on activation and every supervise tick. Win+D ("show desktop") hides it like
/// other windows; that is accepted. The window is always layered with per-pixel alpha
/// (<c>UpdateLayeredWindow</c>), so a theme with no background shows the desktop; click-through adds <c>WS_EX_TRANSPARENT</c>.
/// </remarks>
internal sealed class WidgetForm : Form, IWidgetView, IFrameSink
{
    private static readonly Color HintColor = Color.FromArgb(0x4F, 0x8C, 0xFF);
    private static readonly Color MoveTint = Color.FromArgb(0x40, 0x4F, 0x8C, 0xFF);   // while moving: the whole rectangle can be grabbed

    private readonly FramePump _pump;
    private readonly Action<string> _log;
    private readonly object _frameLock = new();
    private readonly Action _invalidate;
    private byte[]? _pixels;          // the latest frame, BGRA premultiplied, rows packed (guarded by _frameLock)
    private int _frameW, _frameH;
    private bool _frameDirty, _closed;
    private Bitmap? _bitmap;          // UI thread only
    private Bitmap? _surface;         // UI thread only: GDI+ view of the layered surface's DIB
    private IntPtr _surfaceDc, _surfaceDib, _surfaceOld, _surfaceBits;
    private bool _presentFailed;
    private int _invalidatePosted;
    private long _targetSize;         // the pump's target (W << 32 | H), read on the pump thread
    private WidgetLayer _layer = WidgetLayer.Normal;
    private bool _clickThrough, _moveHint, _pumpStarted;

    /// <summary>This window's render loop, for a bounded stop when the tray app exits (review L4).</summary>
    internal FramePump Pump => _pump;

    /// <summary>The user finished dragging the window; its bounds in physical pixels.</summary>
    public event Action<PixelRect>? MoveEnded;

    /// <summary>The window moved to a monitor with another DPI (or the DPI changed); the size is kept, the place should be checked.</summary>
    public event Action? DpiChangedKeepingSize;

    public WidgetForm(Func<Theme?> theme, ISensorSource sensors, Action<string> log)
    {
        _log = log;
        Text = "Glance widget";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ControlBox = false; MaximizeBox = false; MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.None;   // sizes are physical pixels, set by WidgetController
        BackColor = Color.Black;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        _invalidate = () =>
        {
            Volatile.Write(ref _invalidatePosted, 0);
            if (!IsDisposed) Redraw();
        };
        _pump = new FramePump(theme, sensors, () => Unpack(Interlocked.Read(ref _targetSize)), this);
    }

    private static long Pack(int w, int h) => ((long)w << 32) | (uint)h;
    private static (int W, int H) Unpack(long v) => ((int)(v >> 32), (int)(v & 0xFFFFFFFF));

    protected override bool ShowWithoutActivation => true;   // SW_SHOWNOACTIVATE: showing the widget never takes the focus

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeWin.WS_EX_TOOLWINDOW;   // not in the taskbar or Alt+Tab
            cp.ExStyle &= ~NativeWin.WS_EX_APPWINDOW;   // (review N2: not ShowInTaskbar = false, which gives the window a hidden owner)
            if (_layer == WidgetLayer.Desktop) cp.ExStyle |= NativeWin.WS_EX_NOACTIVATE;
            if (_layer == WidgetLayer.TopMost) cp.ExStyle |= NativeWin.WS_EX_TOPMOST;
            cp.ExStyle |= NativeWin.WS_EX_LAYERED;   // per-pixel alpha, drawn by Redraw
            if (_clickThrough) cp.ExStyle |= NativeWin.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Redraw();   // a layered window shows nothing until its surface is given
    }

    // ---- IWidgetView (UI thread) ----------------------------------------------------------------------------------

    public void SetLayer(WidgetLayer layer)
    {
        var from = _layer;
        _layer = layer;   // set first: WM_WINDOWPOSCHANGING stops vetoing raises once the layer is not Desktop
        if (!IsHandleCreated) return;   // CreateParams has it
        NativeWin.ChangeExStyle(Handle, layer == WidgetLayer.Desktop ? NativeWin.WS_EX_NOACTIVATE : 0, layer == WidgetLayer.Desktop ? 0 : NativeWin.WS_EX_NOACTIVATE);
        // not Form.TopMost: its SetWindowPos has no SWP_NOACTIVATE and would take the focus. The step is WidgetZOrder's (Core,
        // tested, review L1): from the bottom, Normal needs HWND_TOP; HWND_NOTOPMOST would leave the window at the bottom.
        var after = WidgetZOrder.For(from, layer) switch
        {
            ZOrderStep.TopMost => NativeWin.HWND_TOPMOST,
            ZOrderStep.Bottom => NativeWin.HWND_BOTTOM,
            ZOrderStep.Top => NativeWin.HWND_TOP,
            _ => NativeWin.HWND_NOTOPMOST,
        };
        NativeWin.SetWindowPos(Handle, after, 0, 0, 0, 0, NativeWin.SWP_NOMOVE | NativeWin.SWP_NOSIZE | NativeWin.SWP_NOACTIVATE | NativeWin.SWP_NOOWNERZORDER);
    }

    public void SetClickThrough(bool on)
    {
        _clickThrough = on;
        if (!IsHandleCreated) return;
        // the window stays layered (its surface is kept); only the click-through bit changes
        NativeWin.ChangeExStyle(Handle, on ? NativeWin.WS_EX_TRANSPARENT : 0, on ? 0 : NativeWin.WS_EX_TRANSPARENT);
        Redraw();
    }

    void IWidgetView.SetBounds(PixelRect b)
    {
        Interlocked.Exchange(ref _targetSize, Pack(b.Width, b.Height));
        if (IsHandleCreated)
            NativeWin.SetWindowPos(Handle, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, NativeWin.SWP_NOZORDER | NativeWin.SWP_NOACTIVATE | NativeWin.SWP_NOOWNERZORDER);
        else Bounds = new Rectangle(b.X, b.Y, b.Width, b.Height);
        Redraw();   // the last frame stretched to the new size until the pump draws at it
        _pump.Wake();   // draw at the new size now, not at the next tick
    }

    public void SetRendering(bool on) => _pump.Visible = on;

    public void SetMoveHint(bool on)
    {
        _moveHint = on;
        Redraw();
    }

    void IWidgetView.Show()
    {
        var wanted = Bounds;
        Show();   // without activation (ShowWithoutActivation)
        // the exact physical rectangle, whatever WinForms did with it while creating the window
        if (Bounds != wanted) NativeWin.SetWindowPos(Handle, IntPtr.Zero, wanted.X, wanted.Y, wanted.Width, wanted.Height, NativeWin.SWP_NOZORDER | NativeWin.SWP_NOACTIVATE | NativeWin.SWP_NOOWNERZORDER);
        KeepLayer();
        if (!_pumpStarted) { _pumpStarted = true; _pump.Start(); }
    }

    public void KeepLayer()
    {
        if (_layer == WidgetLayer.Desktop && IsHandleCreated) NativeWin.SendToBottom(Handle);
    }

    // ---- window messages ------------------------------------------------------------------------------------------

    private static void Reply(ref Message m, int value) => m.Result = new IntPtr(value);   // ui-thread-ok: Message.Result (the window message's answer), not a task

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NativeWin.WM_NCHITTEST:
                Reply(ref m, NativeWin.HTCAPTION);   // drag by the whole surface (a click-through window gets no hit tests)
                return;
            case NativeWin.WM_NCLBUTTONDBLCLK:
                Reply(ref m, 0);   // a "caption" double-click would maximise
                return;
            case NativeWin.WM_MOUSEACTIVATE when _layer == WidgetLayer.Desktop:
                Reply(ref m, NativeWin.MA_NOACTIVATE);
                return;
            case NativeWin.WM_WINDOWPOSCHANGING when _layer == WidgetLayer.Desktop:
                var pos = Marshal.PtrToStructure<NativeWin.WINDOWPOS>(m.LParam);
                if ((pos.flags & NativeWin.SWP_NOZORDER) == 0 && pos.hwndInsertAfter != NativeWin.HWND_BOTTOM)
                {
                    pos.hwndInsertAfter = NativeWin.HWND_BOTTOM;   // veto every raise
                    Marshal.StructureToPtr(pos, m.LParam, false);
                }
                break;
            case NativeWin.WM_GETDPISCALEDSIZE:
                Reply(ref m, 1);   // "computed": the size Windows passed in (the current one) stays
                return;
            case NativeWin.WM_DPICHANGED:
                Reply(ref m, 0);     // do not take the suggested (rescaled) rectangle: the physical size stays
                BeginInvoke(() => DpiChangedKeepingSize?.Invoke());
                return;
            case NativeWin.WM_EXITSIZEMOVE:
                base.WndProc(ref m);
                var b = Bounds;
                MoveEnded?.Invoke(new PixelRect(b.X, b.Y, b.Width, b.Height));
                return;
            case NativeWin.WM_ACTIVATE when _layer == WidgetLayer.Desktop:
                base.WndProc(ref m);
                // activated anyway (for example by a click while a menu was open): back to the bottom. Not on deactivation
                // (review N4): WA_INACTIVE comes while another window is being raised, and the bottom is kept by the veto anyway
                var state = (int)((long)m.WParam & 0xFFFF);
                if (state is NativeWin.WA_ACTIVE or NativeWin.WA_CLICKACTIVE) BeginInvoke(KeepLayer);
                return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 on the widget: it is switched off from the tray menu instead, so the setting and the window agree
        if (e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }

    // ---- frames ---------------------------------------------------------------------------------------------------

    /// <summary>The pump's thread: copy the frame (latest wins) and ask the UI thread to paint. Never waits for the UI thread.</summary>
    void IFrameSink.Present(PumpFrame frame)
    {
        int w = frame.Width, h = frame.Height, row = w * 4;
        lock (_frameLock)
        {
            if (_closed) return;
            if (_pixels is null || _pixels.Length != row * h) _pixels = new byte[row * h];
            if (frame.RowBytes == row) frame.Pixels[..(row * h)].CopyTo(_pixels);
            else for (int y = 0; y < h; y++) frame.Pixels.Slice(y * frame.RowBytes, row).CopyTo(_pixels.AsSpan(y * row, row));
            _frameW = w; _frameH = h; _frameDirty = true;
        }
        if (Interlocked.Exchange(ref _invalidatePosted, 1) != 0) return;   // a paint is already on its way
        try { BeginInvoke(_invalidate); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { Volatile.Write(ref _invalidatePosted, 0); }   // closing
    }

    // a layered window drawn with UpdateLayeredWindow gets no WM_PAINT drawing of its own: Redraw does it all
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    /// <summary>
    /// UI thread: puts the latest frame (scaled to the window if a resize is under way) and the move hint into the window's
    /// per-pixel-alpha surface, so see-through parts of the theme ("No background") show the desktop. Pixels with alpha 0
    /// also let clicks through; while "Move widget" is on, a faint tint makes the whole rectangle draggable.
    /// </summary>
    private void Redraw()
    {
        if (!IsHandleCreated || IsDisposed) return;
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        TakeLatestFrame();
        if (!EnsureSurface(w, h)) return;

        using (var g = Graphics.FromImage(_surface!))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.Clear(_moveHint ? MoveTint : Color.Transparent);
            if (_bitmap is not null)
            {
                g.CompositingMode = _moveHint ? CompositingMode.SourceOver : CompositingMode.SourceCopy;
                g.InterpolationMode = _bitmap.Width == w && _bitmap.Height == h ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // pixel rectangles on both sides: no DPI scaling by GDI+ (the next frame comes at the new size after a resize)
                g.DrawImage(_bitmap, new Rectangle(0, 0, w, h), new Rectangle(0, 0, _bitmap.Width, _bitmap.Height), GraphicsUnit.Pixel);
            }
            if (_moveHint)
            {
                g.CompositingMode = CompositingMode.SourceOver;
                g.PixelOffsetMode = PixelOffsetMode.Default;
                using var pen = new Pen(HintColor, 4) { Alignment = PenAlignment.Inset };
                g.DrawRectangle(pen, 0, 0, w - 1, h - 1);
            }
        }
        if (!NativeWin.PresentLayered(Handle, _surfaceDc, w, h) && !_presentFailed)
        {
            _presentFailed = true;   // once: it would repeat every frame
            _log($"Desktop widget: UpdateLayeredWindow failed (error {Marshal.GetLastWin32Error()}).");
        }
    }

    /// <summary>The window-sized 32-bit DIB that UpdateLayeredWindow reads, with a GDI+ bitmap over the same memory.</summary>
    private bool EnsureSurface(int w, int h)
    {
        if (_surface is not null && _surface.Width == w && _surface.Height == h) return true;
        FreeSurface();
        _surfaceDc = NativeWin.CreateLayeredSurface(w, h, out _surfaceBits, out _surfaceDib, out _surfaceOld);
        if (_surfaceDc == IntPtr.Zero) return false;
        _surface = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _surfaceBits);
        return true;
    }

    private void FreeSurface()
    {
        _surface?.Dispose();
        _surface = null;
        NativeWin.FreeLayeredSurface(_surfaceDc, _surfaceDib, _surfaceOld);
        _surfaceDc = _surfaceDib = _surfaceOld = _surfaceBits = IntPtr.Zero;
    }

    private void TakeLatestFrame()
    {
        lock (_frameLock)
        {
            if (_frameDirty && _pixels is not null)
            {
                if (_bitmap is null || _bitmap.Width != _frameW || _bitmap.Height != _frameH)
                {
                    _bitmap?.Dispose();
                    _bitmap = new Bitmap(_frameW, _frameH, PixelFormat.Format32bppPArgb);
                }
                var data = _bitmap.LockBits(new Rectangle(0, 0, _frameW, _frameH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int row = _frameW * 4;
                    if (data.Stride == row) Marshal.Copy(_pixels, 0, data.Scan0, row * _frameH);
                    else for (int y = 0; y < _frameH; y++) Marshal.Copy(_pixels, y * row, data.Scan0 + y * data.Stride, row);
                }
                finally { _bitmap.UnlockBits(data); }
                _frameDirty = false;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pump.RequestStop();   // never waits: the loop ends after its frame and frees its renderer itself
            if (_pump.LastRenderError is { } err) _log("Desktop widget: last drawing problem: " + err);
            lock (_frameLock) { _closed = true; _pixels = null; }
            _bitmap?.Dispose();
            _bitmap = null;
            FreeSurface();   // the GDI objects of the layered surface
        }
        base.Dispose(disposing);
    }
}
