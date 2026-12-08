using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using Glance.Core.Themes;

namespace Glance.Runner.Outputs;

/// <summary>
/// The screen display's window: <see cref="ScreenMode.FullScreen"/> = borderless over a whole monitor (not topmost, not
/// maximised; the cursor hides after a few idle seconds; Esc or the right-click menu closes it), or
/// <see cref="ScreenMode.Window"/> = a normal resizable window that remembers its place (F11 toggles). It owns one
/// <see cref="FramePump"/> whose target is the client area in physical pixels, so the theme is drawn at that size (crisp text
/// and shapes, black bars) and painted 1:1. Minimised or covered by other windows, the pump stops drawing.
/// <see cref="ScreenController"/> (Core, tested) decides; this class only does what it is told, on the UI thread.
/// </summary>
internal sealed class ScreenForm : Form, IScreenView, IFrameSink
{
    /// <summary>The cursor hides over a full-screen display after this long without moving.</summary>
    private const int CursorIdleMs = 3000;
    /// <summary>How often minimised/covered and the idle cursor are checked.</summary>
    private const int CheckMs = 500;
    /// <summary>A move or resize outside a drag (Win+Arrow, Snap layouts) is reported once nothing moved for this long (review N3).</summary>
    private const int SettleMs = 250;

    private static readonly Lazy<Cursor> Blank = new(MakeBlankCursor);

    private readonly FramePump _pump;
    private readonly Action<string> _log;
    private readonly object _frameLock = new();
    private readonly Action _invalidate;
    private readonly System.Windows.Forms.Timer _check = new() { Interval = CheckMs };
    private readonly ToolStripMenuItem _toggleItem = new();
    private byte[]? _pixels;          // the latest frame, BGRA premultiplied, rows packed (guarded by _frameLock)
    private int _frameW, _frameH;
    private bool _frameDirty, _closed;
    private Bitmap? _bitmap;          // UI thread only
    private int _invalidatePosted;
    private long _targetSize;         // the pump's target (W << 32 | H), read on the pump thread
    private ScreenMode _mode = ScreenMode.Window;
    private bool _planRendering = true, _covered, _pumpStarted, _activateOnShow, _cursorHidden, _selfCloaked, _inSizeMove, _placing;
    private volatile bool _locked;    // the session is locked (written on SystemEvents' thread)
    private readonly System.Windows.Forms.Timer _settle = new() { Interval = SettleMs };   // a move outside a drag is reported once it settles
    private long _lastMouseMove = Environment.TickCount64;

    /// <summary>This window's render loop, for a bounded stop when the tray app exits.</summary>
    internal FramePump Pump => _pump;

    /// <summary>The user finished moving or resizing the window (Window mode, not maximised); its outer rectangle in physical pixels.</summary>
    public event Action<PixelRect>? MoveEnded;
    /// <summary>F11, a double-click or the menu: switch between full screen and a window. The window's normal rectangle.</summary>
    public event Action<PixelRect>? ToggleRequested;
    /// <summary>Esc (full screen), the close button, Alt+F4, the menu or Task Manager: switch the screen display off (the window does not close itself).</summary>
    public event Action? CloseRequested;
    /// <summary>The window closed for a reason it may not refuse (Windows shuts down, the tray app exits): it is gone (review N2).</summary>
    public event Action? Gone;
    /// <summary>The DPI changed while full screen: the window should cover its monitor again.</summary>
    public event Action? DpiChangedFullScreen;

    public ScreenForm(Func<Theme?> theme, ISensorSource sensors, Action<string> log)
    {
        _log = log;
        Text = "Glance screen display";
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;   // sizes are physical pixels, set by ScreenController
        BackColor = Color.Black;
        KeyPreview = true;
        MinimumSize = new Size(ScreenController.MinWindowWidth / 2, ScreenController.MinWindowHeight / 2);
        try { if (Icon.ExtractAssociatedIcon(Application.ExecutablePath) is { } icon) Icon = icon; } catch { /* the default icon */ }
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        _invalidate = () =>
        {
            Volatile.Write(ref _invalidatePosted, 0);
            if (!IsDisposed) Invalidate();
        };
        _pump = new FramePump(theme, sensors, () => Unpack(Interlocked.Read(ref _targetSize)), this);

        var next = new ToolStripMenuItem("Next page", null, (_, _) => _pump.Next()) { ShortcutKeyDisplayString = "Space" };
        var prev = new ToolStripMenuItem("Previous page", null, (_, _) => _pump.Prev()) { ShortcutKeyDisplayString = "Left" };
        _toggleItem.ShortcutKeyDisplayString = "F11";
        _toggleItem.Click += (_, _) => ToggleRequested?.Invoke(NormalBounds());
        var close = new ToolStripMenuItem("Close screen display", null, (_, _) => CloseRequested?.Invoke()) { ShortcutKeyDisplayString = "Esc" };
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.AddRange(new ToolStripItem[] { next, prev, new ToolStripSeparator(), _toggleItem, close });
        ContextMenuStrip.Opening += (_, _) => _toggleItem.Text = _mode == ScreenMode.FullScreen ? "Show in a window" : "Full screen on this monitor";

        _check.Tick += (_, _) => Check();
        _settle.Tick += (_, _) => { _settle.Stop(); ReportMove(); };
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;   // a static event: unsubscribed in Dispose
    }

    private static long Pack(int w, int h) => ((long)w << 32) | (uint)h;
    private static (int W, int H) Unpack(long v) => ((int)(v >> 32), (int)(v & 0xFFFFFFFF));

    protected override bool ShowWithoutActivation => !_activateOnShow;   // at sign-in it does not take the focus

    // ---- IScreenView (UI thread) -----------------------------------------------------------------------------------

    public void SetMode(ScreenMode mode)
    {
        _placing = true;   // moves the controller makes are not the user's
        try { ApplyMode(mode); } finally { _placing = false; }
    }

    private void ApplyMode(ScreenMode mode)
    {
        _mode = mode;
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        if (mode == ScreenMode.FullScreen)
        {
            FormBorderStyle = FormBorderStyle.None;   // not maximised and not topmost: a borderless window the size of the monitor
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true; MinimizeBox = true;
            ShowCursor();
        }
    }

    void IScreenView.SetBounds(PixelRect b)
    {
        _placing = true;
        try { Place(b); } finally { _placing = false; }
    }

    private void Place(PixelRect b)
    {
        if (_mode == ScreenMode.Window && WindowState == FormWindowState.Maximized) return;   // it keeps its normal place for later
        if (IsHandleCreated)
            NativeWin.SetWindowPos(Handle, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, NativeWin.SWP_NOZORDER | NativeWin.SWP_NOACTIVATE | NativeWin.SWP_NOOWNERZORDER);
        else Bounds = new Rectangle(b.X, b.Y, b.Width, b.Height);
        UpdateTarget();
    }

    public void SetRendering(bool on)
    {
        _planRendering = on;
        UpdateVisible();
    }

    void IScreenView.Show(bool activate)
    {
        var wanted = Bounds;
        _activateOnShow = activate;
        _placing = true;
        try { ShowPlaced(activate, wanted); } finally { _placing = false; }
        UpdateTarget();
        _check.Start();
        if (!_pumpStarted) { _pumpStarted = true; _pump.Start(); }
    }

    private void ShowPlaced(bool activate, Rectangle wanted)
    {
        Show();
        if (activate) Activate();
        // the exact physical rectangle, whatever WinForms did with it while creating the window
        if (Bounds != wanted) NativeWin.SetWindowPos(Handle, IntPtr.Zero, wanted.X, wanted.Y, wanted.Width, wanted.Height, NativeWin.SWP_NOZORDER | NativeWin.SWP_NOACTIVATE | NativeWin.SWP_NOOWNERZORDER);
    }

    // ---- size, visibility, cursor --------------------------------------------------------------------------------

    /// <summary>The pump draws at the client size in physical pixels (the tray app is per-monitor DPI aware).</summary>
    private void UpdateTarget()
    {
        var c = ClientSize;
        var packed = Pack(Math.Max(0, c.Width), Math.Max(0, c.Height));
        if (Interlocked.Exchange(ref _targetSize, packed) != packed) _pump.Wake();   // draw at the new size now
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        UpdateTarget();
        UpdateVisible();
    }

    /// <summary>Draw only while it can be seen: not asleep, not minimised, not covered by other windows.</summary>
    private void UpdateVisible() =>
        _pump.Visible = ScreenVisibility.Draws(_planRendering, WindowState == FormWindowState.Minimized, _covered, _selfCloaked, _locked);   // Core, tested

    /// <summary>Lock and unlock (on SystemEvents' own thread): nothing to see while locked (review N5).</summary>
    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        bool locked = e.Reason switch
        {
            Microsoft.Win32.SessionSwitchReason.SessionLock => true,
            Microsoft.Win32.SessionSwitchReason.SessionUnlock => false,
            _ => _locked,
        };
        if (locked == _locked) return;
        _locked = locked;
        if (!IsHandleCreated) return;
        try { BeginInvoke(UpdateVisible); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { /* closing */ }
    }

    /// <summary>Win+Arrow, Snap layouts and other moves outside a drag (review N3): reported once they settle, like a drag's end.</summary>
    protected override void OnMove(EventArgs e) { base.OnMove(e); MovedOutsideDrag(); }

    protected override void OnResize(EventArgs e) { base.OnResize(e); MovedOutsideDrag(); }

    private void MovedOutsideDrag()
    {
        if (_placing || _inSizeMove || !IsHandleCreated || _mode != ScreenMode.Window) return;
        _settle.Stop();
        _settle.Start();
    }

    private void ReportMove()
    {
        if (IsDisposed || _mode != ScreenMode.Window || WindowState != FormWindowState.Normal) return;
        var b = Bounds;
        MoveEnded?.Invoke(new PixelRect(b.X, b.Y, b.Width, b.Height));
    }

    private void Check()
    {
        if (IsDisposed || !IsHandleCreated) return;
        bool covered = false;
        if (WindowState != FormWindowState.Minimized)
        {
            var client = RectangleToScreen(ClientRectangle);
            covered = Occlusion.IsFullyCovered(new PixelRect(client.X, client.Y, client.Width, client.Height), NativeWin.OpaqueWindowsAbove(Handle));
        }
        bool cloaked = NativeWin.Cloaked(Handle) == true;   // on another virtual desktop (review N5)
        if (covered != _covered || cloaked != _selfCloaked) { _covered = covered; _selfCloaked = cloaked; UpdateVisible(); }

        if (_mode == ScreenMode.FullScreen && !_cursorHidden && Environment.TickCount64 - _lastMouseMove >= CursorIdleMs && !ContextMenuStrip!.Visible)
        {
            Cursor = Blank.Value;   // only over this window; the rest of the desktop keeps its cursor
            _cursorHidden = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _lastMouseMove = Environment.TickCount64;
        ShowCursor();
    }

    private void ShowCursor()
    {
        if (!_cursorHidden) return;
        _cursorHidden = false;
        Cursor = Cursors.Default;
    }

    private static Cursor MakeBlankCursor()
    {
        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);   // fully transparent
        return new Cursor(bmp.GetHicon());
    }

    /// <summary>The window's normal rectangle (its restore rectangle while maximised).</summary>
    private PixelRect NormalBounds()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        return new PixelRect(b.X, b.Y, b.Width, b.Height);
    }

    // ---- keys, mouse, closing ------------------------------------------------------------------------------------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape when _mode == ScreenMode.FullScreen: CloseRequested?.Invoke(); break;
            case Keys.F11: ToggleRequested?.Invoke(NormalBounds()); break;
            case Keys.Space or Keys.Right or Keys.PageDown: _pump.Next(); break;
            case Keys.Left or Keys.PageUp: _pump.Prev(); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left) ToggleRequested?.Invoke(NormalBounds());
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // the close button, Alt+F4, Task Manager...: the controller closes it at once and saves "off", so the setting and the window
        // agree (review N2). Only Windows shutting down and the tray app's own exit close it directly (then Gone tells the host).
        if (e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall))
        {
            e.Cancel = true;
            CloseRequested?.Invoke();
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        Gone?.Invoke();
    }

    private static void Reply(ref Message m, int value) => m.Result = new IntPtr(value);   // ui-thread-ok: Message.Result (the window message's answer), not a task

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NativeWin.WM_GETDPISCALEDSIZE when _mode == ScreenMode.FullScreen:
                Reply(ref m, 1);   // keep the size: it covers its monitor
                return;
            case NativeWin.WM_DPICHANGED when _mode == ScreenMode.FullScreen:
                Reply(ref m, 0);   // not the suggested (rescaled) rectangle
                BeginInvoke(() => DpiChangedFullScreen?.Invoke());
                return;
            case NativeWin.WM_ENTERSIZEMOVE:
                _inSizeMove = true;   // a drag: reported once, at its end
                _settle.Stop();
                break;
            case NativeWin.WM_EXITSIZEMOVE:
                _inSizeMove = false;
                _settle.Stop();
                base.WndProc(ref m);
                if (_mode == ScreenMode.Window && WindowState == FormWindowState.Normal)
                {
                    var b = Bounds;
                    MoveEnded?.Invoke(new PixelRect(b.X, b.Y, b.Width, b.Height));
                }
                return;
        }
        base.WndProc(ref m);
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

    protected override void OnPaintBackground(PaintEventArgs e) { /* opaque: OnPaint covers every pixel */ }

    protected override void OnPaint(PaintEventArgs e)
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

        var g = e.Graphics;
        var client = ClientRectangle;
        if (_bitmap is null) { g.Clear(Color.Black); return; }
        g.CompositingMode = CompositingMode.SourceCopy;
        // 1:1 when the frame has the client's size (always, once the pump caught up with a resize); stretched only meanwhile
        bool exact = _bitmap.Width == client.Width && _bitmap.Height == client.Height;
        g.InterpolationMode = exact ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_bitmap, client, new Rectangle(0, 0, _bitmap.Width, _bitmap.Height), GraphicsUnit.Pixel);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _check.Stop();
            _check.Dispose();
            _settle.Stop();
            _settle.Dispose();
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            _pump.RequestStop();   // never waits: the loop ends after its frame and frees its renderer itself
            if (_pump.LastRenderError is { } err) _log("Screen display: last drawing problem: " + err);
            lock (_frameLock) { _closed = true; _pixels = null; }
            _bitmap?.Dispose();
            _bitmap = null;
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }
}
