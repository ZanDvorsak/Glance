using System.Runtime.InteropServices;

namespace Glance.Runner.Outputs;

/// <summary>The few Win32 calls the desktop widget and the screen display need. System32 only (like Glance.Core's imports).</summary>
internal static class NativeWin
{
    public const int GWL_EXSTYLE = -20;

    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const int WM_ACTIVATE = 0x0006;
    public const int WA_ACTIVE = 1;
    public const int WA_CLICKACTIVE = 2;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_NCHITTEST = 0x0084;
    public const int WM_NCLBUTTONDBLCLK = 0x00A3;
    public const int WM_ENTERSIZEMOVE = 0x0231;
    public const int WM_EXITSIZEMOVE = 0x0232;
    public const int WM_DPICHANGED = 0x02E0;
    public const int WM_GETDPISCALEDSIZE = 0x02E4;

    public const int HTCAPTION = 2;
    public const int MA_NOACTIVATE = 3;
    public const uint LWA_ALPHA = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

    /// <summary>
    /// Adds and removes extended styles on a live window and lets Windows redraw its frame. <paramref name="beforeRedraw"/> runs
    /// after the style is set and before the redraw (review N1: a new layered window needs its alpha before it is drawn).
    /// </summary>
    public static void ChangeExStyle(IntPtr hwnd, int add, int remove, Action? beforeRedraw = null)
    {
        var old = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        var now = (old | (uint)add) & ~(long)(uint)remove;
        if (now == old) return;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(now));
        beforeRedraw?.Invoke();
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
    }

    // ---- the desktop widget: a layered window with per-pixel alpha ----

    private const uint ULW_ALPHA = 0x2;
    private const byte AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr hdc);

    /// <summary>A memory DC holding a top-down 32-bit DIB of <paramref name="w"/> x <paramref name="h"/> (rows of w*4 bytes, BGRA
    /// premultiplied, as UpdateLayeredWindow wants). Returns the DC, or zero when GDI refused.</summary>
    public static IntPtr CreateLayeredSurface(int w, int h, out IntPtr bits, out IntPtr dib, out IntPtr old)
    {
        bits = dib = old = IntPtr.Zero;
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return IntPtr.Zero;
        var bi = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        dib = CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero) { DeleteDC(dc); dib = bits = IntPtr.Zero; return IntPtr.Zero; }
        old = SelectObject(dc, dib);
        return dc;
    }

    public static void FreeLayeredSurface(IntPtr dc, IntPtr dib, IntPtr old)
    {
        if (dc != IntPtr.Zero) { if (old != IntPtr.Zero) SelectObject(dc, old); DeleteDC(dc); }
        if (dib != IntPtr.Zero) DeleteObject(dib);
    }

    /// <summary>Shows the surface in <paramref name="dc"/> as the layered window's picture (per-pixel alpha), keeping its place.</summary>
    public static bool PresentLayered(IntPtr hwnd, IntPtr dc, int w, int h)
    {
        var size = new SIZE { Cx = w, Cy = h };
        var src = new POINT();
        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
        return UpdateLayeredWindow(hwnd, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref src, 0, ref blend, ULW_ALPHA);
    }

    // ---- the screen display: is it covered by other windows? ----

    private const uint GW_HWNDPREV = 3;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const int MaxWindowsAbove = 1000;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    /// <summary><c>GetWindowRgnBox</c>'s answer when the window has no window region.</summary>
    private const int RGN_ERROR = 0;

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetWindowRgnBox(IntPtr hWnd, out RECT rect);

    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT value, int size);

    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);

    /// <summary>
    /// The rectangles (physical pixels) of the visible windows above <paramref name="hwnd"/> in the z-order that hide what is
    /// below them: not minimised, not cloaked (another virtual desktop, a suspended app), not layered or click-through, not DirectComposition, not clipped by a region
    /// (overlays that may be see-through count as not covering, so the display keeps drawing). Cheap: a walk up the z-order.
    /// </summary>
    public static IEnumerable<Glance.Core.Outputs.PixelRect> OpaqueWindowsAbove(IntPtr hwnd)
    {
        int n = 0;
        for (var h = GetWindow(hwnd, GW_HWNDPREV); h != IntPtr.Zero && n < MaxWindowsAbove; h = GetWindow(h, GW_HWNDPREV), n++)
        {
            if (!IsWindowVisible(h)) continue;   // most windows: skip the other calls
            var facts = new Glance.Core.Outputs.WindowFacts(true, IsIconic(h), Cloaked(h), (long)GetWindowLongPtr(h, GWL_EXSTYLE),
                GetWindowRgnBox(h, out _) != RGN_ERROR);
            if (!Glance.Core.Outputs.Occlusion.Hides(facts)) continue;   // the rule (Core, tested): when unsure, not covering
            // the visible frame, without the invisible resize borders GetWindowRect includes
            if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(h, out r)) continue;
            if (r.Right > r.Left && r.Bottom > r.Top) yield return new Glance.Core.Outputs.PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
    }

    /// <summary>DWM's cloaked state (another virtual desktop, a suspended app); null when it could not be read.</summary>
    public static bool? Cloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 ? cloaked != 0 : null;

    /// <summary>The documented way to keep a window below all others (no WorkerW parenting): HWND_BOTTOM, without moving, sizing or activating it.</summary>
    public static void SendToBottom(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
}
