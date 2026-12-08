using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Glance.Core.Outputs;
using Glance.Core.Sensors;
using AppTheme = Glance.Core.Themes.Theme;

namespace Glance.App.Views;

/// <summary>
/// A software stand-in for the LCD: shows the editor's live theme (with its page rotation), drawn by a <see cref="FramePump"/>
/// on its own thread at the window's size in physical pixels (<see cref="FitPolicy"/>, black bars) and shown 1:1, so text stays
/// sharp at any size and DPI. Space or Right = next page, Left = previous, F11 or double-click = full screen, Esc = leave it.
/// The sink copies each frame and posts it to the UI thread (never <c>Invoke</c>); closing only asks the pump to stop, and
/// the main window stops it (bounded) before it disposes the sensors.
/// </summary>
public sealed unsafe class VirtualDisplayWindow : Window, IFrameSink
{
    private readonly Func<AppTheme> _theme;
    private readonly Image _image = new() { Stretch = Stretch.None };
    private readonly object _lock = new();
    private byte[] _pending = Array.Empty<byte>();   // the latest frame (latest wins), guarded by _lock
    private int _pendingW, _pendingH;
    private bool _posted;                              // a blit is queued on the UI thread
    private long _target;                              // physical client size packed as (W << 32) | H, read by the pump
    private WriteableBitmap? _wb;

    public VirtualDisplayWindow(Func<AppTheme> theme, ISensorSource sensors, Func<long> themeVersion)
    {
        _theme = theme;
        Title = "Virtual display";
        Width = 960; Height = 640; MinWidth = 320; MinHeight = 200;
        Background = Brushes.Black;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.None);   // 1:1, never smoothed
        Content = _image;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Pump = new FramePump(_theme, sensors, TargetSize, this, themeVersion: themeVersion);

        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Space or Key.Right or Key.PageDown: Pump.Next(); break;
                case Key.Left or Key.PageUp: Pump.Prev(); break;
                case Key.F11: ToggleFullScreen(); break;
                case Key.Escape when WindowState == WindowState.FullScreen: WindowState = WindowState.Normal; break;
                default: return;
            }
            e.Handled = true;
        };
        DoubleTapped += (_, _) => ToggleFullScreen();
        SizeChanged += (_, _) => UpdateTarget();
        ScalingChanged += (_, _) => UpdateTarget();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty) Pump.Visible = WindowState != WindowState.Minimized;
        };
        Opened += (_, _) => { UpdateTarget(); Pump.Start(); };
        Closed += (_, _) =>
        {
            Pump.RequestStop();   // never waits; MainWindow keeps the pump and stops it (bounded) before the sensors go (review N4)
            lock (_lock)
            {
                _image.Source = null;
                _wb?.Dispose();   // a late blit sees !IsVisible and returns before it touches the bitmap
                _wb = null;
            }
        };
    }

    /// <summary>The pump drawing this window; stopped with <see cref="FramePump.StopAll"/> off the UI thread.</summary>
    public FramePump Pump { get; }

    private void ToggleFullScreen() => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    private (int W, int H) TargetSize()
    {
        long t = Interlocked.Read(ref _target);
        return ((int)(t >> 32), (int)(t & 0xFFFFFFFF));
    }

    /// <summary>UI thread: the client area in physical pixels (rounded down, so the frame is never clipped).</summary>
    private void UpdateTarget()
    {
        double scale = RenderScaling;
        int w = Math.Max(0, (int)Math.Floor(ClientSize.Width * scale + 0.01));
        int h = Math.Max(0, (int)Math.Floor(ClientSize.Height * scale + 0.01));
        Interlocked.Exchange(ref _target, ((long)w << 32) | (uint)h);
        Pump.Wake();
    }

    /// <summary>Pump thread: copy the frame, then post one blit to the UI thread (a newer frame replaces one not yet shown).</summary>
    void IFrameSink.Present(PumpFrame frame)
    {
        int rowBytes = frame.Width * 4;
        lock (_lock)
        {
            int size = rowBytes * frame.Height;
            if (_pending.Length != size) _pending = new byte[size];
            for (int y = 0; y < frame.Height; y++)
                frame.Pixels.Slice(y * frame.RowBytes, rowBytes).CopyTo(_pending.AsSpan(y * rowBytes, rowBytes));
            _pendingW = frame.Width; _pendingH = frame.Height;
            if (_posted) return;
            _posted = true;
        }
        Dispatcher.UIThread.Post(Blit);
    }

    /// <summary>UI thread: the latest frame into the bitmap, at the window's DPI so one frame pixel is one screen pixel.</summary>
    private void Blit()
    {
        lock (_lock)
        {
            _posted = false;
            if (_pendingW <= 0 || _pendingH <= 0 || !IsVisible) return;
            var dpi = 96 * RenderScaling;
            if (_wb is null || _wb.PixelSize.Width != _pendingW || _wb.PixelSize.Height != _pendingH || Math.Abs(_wb.Dpi.X - dpi) > 0.01)
            {
                var old = _wb;
                _wb = new WriteableBitmap(new PixelSize(_pendingW, _pendingH), new Vector(dpi, dpi), PixelFormat.Bgra8888, AlphaFormat.Premul);
                _image.Source = _wb;
                old?.Dispose();
            }
            using var fb = _wb.Lock();
            int rowBytes = _pendingW * 4;
            fixed (byte* src = _pending)
                for (int y = 0; y < _pendingH; y++)
                    Buffer.MemoryCopy(src + (long)y * rowBytes, (byte*)fb.Address + (long)y * fb.RowBytes, fb.RowBytes, rowBytes);
        }
        _image.InvalidateVisual();

        var theme = _theme();
        int count = theme.Pages.Count, page = Math.Min(Pump.CurrentPageIndex, Math.Max(0, count - 1));
        var pages = count > 1 ? $"  ·  page {page + 1}/{count} ({theme.Pages[page].Name})" : "";
        Title = $"Virtual display  ·  {theme.Name}  ·  {theme.Width} × {theme.Height}{pages}  ·  Space = next page, F11 = full screen";
    }
}
