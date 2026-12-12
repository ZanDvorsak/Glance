# Building Glance: a developer walkthrough

This walkthrough is for a mid-level developer who wants to understand how Glance was built, why it is shaped the way it is,
and where it could be better. Glance is a Windows app that designs live hardware screens and shows them on a small USB LCD,
as a desktop widget, or on a monitor. It replaces the LCD designer in AIDA64. It describes Glance 0.4.1 (December 2026).

It assumes you know C# and .NET, and that you have used async/await, JSON serialization and a UI framework. You do not need to
know USB, Skia or Avalonia: each is explained where it first appears.

**Contents**

1. [The problem](#1-the-problem)
2. [Technologies at a glance](#2-technologies-at-a-glance)
3. [High-level walkthrough](#3-high-level-walkthrough)
4. [Detailed code review](#4-detailed-code-review)
   - 4.1 [Talking to the display over USB](#41-talking-to-the-display-over-usb)
   - 4.2 [From pixels to the wire: RGB565](#42-from-pixels-to-the-wire-rgb565)
   - 4.3 [The display loop](#43-the-display-loop-displaypusher)
   - 4.4 [The theme model](#44-the-theme-model)
   - 4.5 [The renderer](#45-the-renderer)
   - 4.6 [Sensors and the service's feed](#46-sensors-and-the-services-feed)
   - 4.7 [The Windows service](#47-the-windows-service-a-display-and-sensor-server-nothing-more)
   - 4.8 [The tray app and its control pipe](#48-the-tray-app-and-its-control-pipe)
   - 4.9 [On-screen outputs: the desktop widget and the screen display](#49-on-screen-outputs-the-desktop-widget-and-the-screen-display)
   - 4.10 [Blanking on shutdown, sleep and sign-out](#410-blanking-on-shutdown-sleep-and-sign-out)
   - 4.11 [Keeping the UI threads free](#411-keeping-the-ui-threads-free)
   - 4.12 [Undo and redo with snapshots](#412-undo-and-redo-with-snapshots)
   - 4.13 [Groups: moving and resizing many widgets as one](#413-groups-moving-and-resizing-many-widgets-as-one)
   - 4.14 [Sharing themes safely: the `.glance` package](#414-sharing-themes-safely-the-glance-package)
   - 4.15 [Importing AIDA64 themes](#415-importing-aida64-themes)
   - 4.16 [Presets and templates](#416-presets-and-templates)
   - 4.17 [The setup check](#417-the-setup-check)
   - 4.18 [The editor's look](#418-the-editors-look)
   - 4.19 [Video backgrounds with FFmpeg](#419-video-backgrounds-with-ffmpeg)
   - 4.20 [Tests and CI](#420-tests-and-ci)
   - 4.21 [Packaging, signing and releasing](#421-packaging-signing-and-releasing)
5. [How the project evolved](#5-how-the-project-evolved)
6. [Self-review: five ways to improve the code](#6-self-review-five-ways-to-improve-the-code)

---

## 1. The problem

The display is a cheap 3.5" 480x320 USB screen (USB ID `1908:0102`) that is often sold to put inside a PC case. AIDA64 can drive it,
but its designer is dated and AIDA64 is paid software. The goal was a modern replacement with these features:

- **Live sensors**: CPU, GPU, motherboard, fans, drives and network, with no AIDA64 needed.
- **Rich visuals**: images, animated GIFs and video backgrounds, gauges, graphs and custom fonts.
- **A modern editor**: drag and drop, undo, multiple pages and premade widgets.
- **Keeps running**: the theme stays on the screen after the editor is closed, and the display goes dark when the PC shuts down or sleeps.
- **Windows first.**

Later the goal widened: Glance should be useful **without the USB display**, so the same theme can also run as a desktop widget or
full screen on a monitor (section 4.9).

The hard constraints came from the hardware. There was no documentation, so the protocol had to be worked out from a USB capture.
The display turned out to accept only whole frames, at about 2.5 frames per second. That one measurement shaped many later decisions.
The other constraint came from Windows: CPU and motherboard sensors need administrator rights, and running user-controlled code with
those rights turned out to be the project's hardest security problem (sections 3.2 and 4.7).

---

## 2. Technologies at a glance

| Area | Technology | Why it was chosen |
|---|---|---|
| Language and runtime | **C# 14 / .NET 10 (LTS)** | Mature, fast and good for both native interop and UI. `unsafe` code is allowed where pixel loops need it. |
| Editor UI | **Avalonia 12** (Fluent theme, ColorPicker) | Modern cross-platform XAML-family UI. The UI is **built in code**: there is no XAML except `App.axaml`. |
| Tray app (runner) | **WinForms** (`net10.0-windows`) | Its `NotifyIcon` and `ApplicationContext` are the simplest way to make a tray-only app. It also hosts the desktop widget and the screen display windows. |
| Windows service | Plain `net10.0-windows` exe with **`StartServiceCtrlDispatcher` through P/Invoke** | `ServiceBase` cannot accept the pre-shutdown notice, which the service needs to blank the display before Windows turns off. |
| 2D rendering | **SkiaSharp** | The same renderer draws the editor preview, the real display, the desktop widget, the screen display and the editor's preview window, and works without a window. |
| Hardware sensors | **LibreHardwareMonitorLib** + the **PawnIO** driver | Open-source access to CPU, GPU, motherboard, fan and drive sensors. Reading CPU and motherboard data needs admin rights, so it runs in the service. |
| USB | **libusb-win32** (`libusb0.dll`) through P/Invoke | The display enumerates as a vendor device. AIDA64 uses libusb-win32 with the same device, and Zadig installs it. |
| MVVM helpers | **CommunityToolkit.Mvvm** | `[ObservableProperty]` source-generates `INotifyPropertyChanged` boilerplate for the model. |
| Video | **FFmpeg** (child process) | Decodes any video format to raw BGRA frames on stdout. It is optional, found automatically, and only ever runs as the user. |
| Inter-process communication | **Named pipes** with explicit ACLs and owner checks | Sensors and finished frames between the service and the user's processes; commands between the editor and the tray app. |
| Tests | **xUnit** (about 1,490 tests) | Cover all hardware-free logic, including pixel-level rendering checks, the pipes and the service's rules. |
| CI | **GitHub Actions** (`windows-latest`) | Builds and tests on every push. |
| Packaging | `dotnet publish` (self-contained, ReadyToRun), **Inno Setup 6**, `Set-AuthenticodeSignature` | Produces a zip, an installer that installs the service, and signed executables. |
| Releases | **GitHub CLI** (`gh release create`) | Publishes the zip and installer. |

---

## 3. High-level walkthrough

### 3.1 The solution layout

```
src/
  Glance.Core/        everything that is not UI: USB, renderer, theme model, sensors, pipes, service rules, outputs, presets, importer, setup checks
  Glance.App/         Avalonia editor (MainWindow.cs is the editor's brain; its layout is in MainWindow.Layout.cs)
  Glance.Runner/      WinForms tray app, normal user rights: renders the theme, hosts the desktop widget and the screen display
  Glance.Service/     Windows service (LocalSystem): owns the USB display, reads the sensors, blanks on shutdown and sleep
  Glance.Tests/       xUnit tests for Glance.Core
  Glance.Demo/, UsbProbe/   small diagnostic tools that are not shipped
build/      publish.ps1, make-installer.ps1, sign.ps1
installer/  Inno Setup script
docs/       PROTOCOL.md, TUTORIAL.md, this file, design/ (one design note per larger change)
```

The most important rule is that **logic goes in `Glance.Core`, not in the UI**. `Glance.App` and `Glance.Runner` have no automated
tests, so anything that can be decided without a window (page rotation, group scaling, setup diagnosis, import mapping, which outputs
run, what to do on sleep) lives in Core, where it is tested. You will see this pattern again and again below.

### 3.2 Three processes

Windows lets only administrators read CPU and motherboard sensors. An editor running as admin causes trouble: drag and drop from
Explorer stops working, file dialogs run elevated, and it is bad practice in general. The first version (0.1) therefore ran the tray
app elevated and the editor as the user. A review then found the real problem: the elevated tray app was started at sign-in with the
**user's own environment**, and any program the user runs can set environment variables (for example `CORECLR_PROFILER_PATH`) that
load code into a .NET process before `Main`. That is a way to get administrator rights.

So since 0.2 the work is split by rights, not by window (design note `docs/design/runner-service.md`, in git history):

```
Glance.Service (LocalSystem, Windows service, session 0; environment from the Service Control Manager)
  LocalSensorSource -> SensorPipeServer  --pipe "Glance.Sensors" (1 JSON line/s, read only)----> PipeSensorClient -> SensorHub
  DisplayServer -> Ax206Display (USB)    <--pipe "Glance.Service.Display" (binary frames)------- RemoteFrameDisplay <- DisplayPusher
  power/session: PRESHUTDOWN, POWEREVENT, SESSIONCHANGE -> blank the display

Glance.Runner (tray, normal user, one per session)          Glance.App (editor, normal user)
  reads %AppData%\Glance, renders the theme (DisplayPusher)    TrayLink --pipe "Glance.Runner.Control.<session>.<sid>"--> tray
  desktop widget and screen display (FramePump each)           draws itself through DisplayConnector when no tray runs
```

- The **service** has administrator rights and does as little as possible: it reads sensors, owns the USB device and blanks it on
  shutdown and sleep. It **never renders**: it never reads a theme, an image, a font or a video, and never starts a process. The only
  data it accepts from users is a fixed-size frame, a brightness byte and a few commands.
- The **tray app** runs as the user. It reads the user's theme, renders it and streams finished frames to the service. It also hosts
  the on-screen outputs and takes commands from the editor: reload, pause, change page, brightness, and "show this unsaved theme".
- The **editor** designs themes. It gets sensor values from the service's pipe, or falls back to basic local sensors. When no tray
  app runs, it draws to the display itself through the same connector.
- Without the service (the portable zip, or a stopped service) the tray app and the editor open the USB display directly, with the
  basic sensors a normal user can read.

### 3.3 The data flow for one frame

1. `DisplayPusher` (in the tray app) asks for the current `Theme` and works out which page to show.
2. `ThemeRenderer` draws that page's widgets onto an `SKCanvas`, reading the latest sensor values.
3. `FrameConverter` turns the BGRA bitmap into RGB565 big-endian bytes.
4. If the bytes differ from the last frame sent, the pusher hands them to its `IFrameDisplay`. That is `RemoteFrameDisplay`, which
   sends them over the pipe to the service, whose `DisplayServer` passes them to `Ax206Display.Blit` (about 400 ms over USB).
   Without a service it is `Ax206Display` itself.

The editor's preview, the desktop widget, the screen display and the editor's preview window run steps 1 and 2 with the
**same renderer**, which is why every output shows exactly what the display shows.

### 3.4 The user's journey

1. **Setup check**: USB display and driver, PawnIO, sensors, the Glance service and FFmpeg, each with a one-click fix. People
   without the USB display say so once, and are not asked about drivers again.
2. **New theme** from a template wired to the sensors on *this* PC (small screen, Full HD monitor, desktop sidebar or status strip),
   or **Import AIDA64** to convert an `.axlcd` file.
3. **Edit**: drag, resize and group widgets, pick sensors, add premade widgets from the gallery, add pages and backgrounds.
4. **Show edits live** to see unsaved changes on the outputs, **Save** (the tray app reloads the file automatically).
5. **Show on**: turn on the USB display, the desktop widget or the full-screen display from the editor's top bar.
6. **Export** to a `.glance` file to share the theme.

The installer installs the service and, by default, a Startup shortcut that starts the tray app at sign-in.

---

## 4. Detailed code review

### 4.1 Talking to the display over USB

**File:** `src/Glance.Core/Usb/Ax206Display.cs`, `Libusb0.cs`, `docs/PROTOCOL.md`

The protocol was worked out from a USBPcap capture of AIDA64. It turned out to be a *mass-storage-style wrapper*: every command is a
31-byte "Command Block Wrapper" (CBW) that holds a 16-byte command (CDB), then optional data, then a 13-byte status reply (CSW).

The P/Invoke layer is deliberately small: only the libusb-0.1 functions that are needed, all with `Cdecl`:

```csharp
internal static unsafe class Libusb0
{
    private const string Dll = "libusb0.dll";
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr usb_open(IntPtr dev);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int usb_claim_interface(IntPtr h, int iface);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int usb_bulk_write(IntPtr h, int ep, byte* data, int size, int timeoutMs);
    // ...
    // libusb-win32 x64 struct layouts (LIBUSB_PATH_MAX = 512)
    private const int BusDevicesOffset = 16 + PathMax;          // after next, prev, dirname
```

> **Review note:** device enumeration walks libusb's linked lists using hand-computed **x64 struct offsets** instead of
> `[StructLayout]` structs. It works and it is commented, but it ties the code to x64. That is acceptable because the package is
> `win-x64` only.

Building a command looks like this:

```csharp
private byte[] BuildCbw(byte[] cdb, int dataLen)
{
    var b = new byte[31];
    b[0] = (byte)'U'; b[1] = (byte)'S'; b[2] = (byte)'B'; b[3] = (byte)'C';
    b[4] = 0xDE; b[5] = 0xAD; b[6] = 0xBE; b[7] = 0xEF;       // tag, always DEADBEEF
    BitConverter.GetBytes((uint)dataLen).CopyTo(b, 8);       // data length, little-endian
    b[14] = 16;                                              // CDB length
    Array.Copy(cdb, 0, b, 15, Math.Min(16, cdb.Length));
    return b;
}
```

Sending a frame ("blit") is: write the CBW, write the pixel data in 64 KiB chunks, then read the status. The whole exchange runs
under one lock (`_io`), which `Dispose` also takes, so a blank or a close can never cut into the middle of a frame:

```csharp
public void Blit(int x, int y, int w, int h, byte[] rgb565Be)
{
    if (rgb565Be.Length != w * h * 2) throw new ArgumentException("Buffer size does not match rectangle.");
    int x1 = x + w - 1, y1 = y + h - 1;
    var cdb = new byte[16];
    cdb[0] = 0xCD; cdb[5] = 6; cdb[6] = 0x12;
    cdb[7] = (byte)x; cdb[8] = (byte)(x >> 8);
    // ... y, x1, y1 the same way
    var cbw = BuildCbw(cdb, rgb565Be.Length);
    lock (_io)
    {
        Write(cbw, 0, cbw.Length);
        for (int off = 0; off < rgb565Be.Length; off += ChunkSize)
            Write(rgb565Be, off, Math.Min(ChunkSize, rgb565Be.Length - off));
        ReadStatus();
    }
}
```

> **Review note:** `ReadStatus` reads the 13-byte reply and throws it away, and a transfer that breaks off partway is not repaired.
> A fix (check the reply, resynchronise the display, plus a hardware probe) exists on a parked branch; it was left out because the
> problem has never been seen and the new checks were never run on the real display. `AGENTS.md` ("Known gaps") has the details.

The API takes a rectangle because the protocol does, but **testing on the real display showed that only full-screen rectangles
work**. A partial blit never gets a status reply: it times out after 3 s and nothing is drawn. The doc comment and `PROTOCOL.md`
both record this, so nobody builds "dirty rectangle" optimizations on top of it. This is a good habit: **write down negative results**,
not only what works.

Two other details worth copying:

- **`TryProbeOpen`** checks whether another program (AIDA64) holds the device. Opening it is not enough, because `usb_open` succeeds
  even when the device is busy. What fails is *claiming the interface*:

  ```csharp
  // opening can succeed even while another program owns the display; claiming the interface is what fails then
  if (Libusb0.usb_claim_interface(h, 0) < 0) return Libusb0.LastError();
  ```

- **`Blank`** sends a black frame and then sets the backlight to 0. Otherwise the display keeps showing its last picture forever after the app exits.

Since 0.2, `Ax206Display` normally lives inside the service (section 4.7); the tray app and the editor only open it directly when
there is no service. `Glance.Core` also loads `libusb0.dll` from System32 only (`[assembly: DefaultDllImportSearchPaths(System32)]`),
so a DLL dropped next to a Glance exe is never loaded in its place.

### 4.2 From pixels to the wire: RGB565

**File:** `src/Glance.Core/Rendering/FrameConverter.cs`

Skia renders 32-bit BGRA. The display wants 16-bit RGB565 (5 bits red, 6 green, 5 blue) in **big-endian** order. The byte order was
confirmed by eye: with little-endian, red, green and blue came out as blue, pink and green.

```csharp
for (int y = 0; y < h; y++)
{
    var s = src + y * stride;            // respect RowBytes: rows can be padded
    var d = dst + y * w * 2;
    for (int x = 0; x < w; x++, s += 4, d += 2)
    {
        int r = bgra ? s[2] : s[0];
        int g = s[1];
        int b = bgra ? s[0] : s[2];
        int px = ((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3);
        d[0] = (byte)(px >> 8);          // high byte first = big-endian
        d[1] = (byte)px;
    }
}
```

This is `unsafe` pointer code because it runs on 153,600 pixels several times a second. Note that it uses `stride` (`RowBytes`)
instead of `w * 4`: assuming the two are equal is a classic bitmap bug.

### 4.3 The display loop: `DisplayPusher`

**File:** `src/Glance.Core/Display/DisplayPusher.cs`

`DisplayPusher` owns a long-running background task (`TaskCreationOptions.LongRunning`) that renders and sends frames. Its public
constructor opens the display through `DisplayConnector.Open()`: the service when it answers, USB directly otherwise (section 4.7).
Three ideas are worth studying.

**1. Page rotation is a pure static function.** It takes the current state and the time, and returns the next page. That makes it
trivial to test, and the on-screen outputs' `FramePump` (section 4.9) reuses the same function:

```csharp
public static int NextPageIndex(IReadOnlyList<ThemePage> pages, bool autoRotate, int current, ref long since, long nowMs, int pinned, int step)
{
    int n = pages.Count;
    if (n <= 1) { since = nowMs; return 0; }
    if (pinned >= 0) { since = nowMs; return Math.Min(pinned, n - 1); }
    if (current >= n || current < 0) current = 0;                      // pages were deleted under us
    if (step != 0) { since = nowMs; return ((current + step) % n + n) % n; }   // manual next/prev, wraps both ways
    long dwell = (long)(Math.Max(1, pages[current].DurationSeconds) * 1000);
    if (autoRotate && nowMs - since >= dwell) { since = nowMs; return (current + 1) % n; }
    return current;
}
```

It takes a page *list* rather than the theme because of a real bug (0.3.1): the loop used to read `theme.Pages` while the editor's
undo replaced pages, and `List.ToArray` throws when the list grows during the copy. That fault stopped the display loop. Now the loop
copies the list once per frame with `DisplayPusher.StablePages`, which never throws, and passes that copy around.

Note `((current + step) % n + n) % n`: in C#, `%` can return a negative number, so this is the usual trick to wrap "previous" from page 0 to the last page.

**2. Skip identical frames.** A frame costs about 400 ms of USB time, so sending a clock that only changes once a second at "5 fps"
would waste most of the link. The loop compares the new frame with the last one sent and forces a refresh every 10 s, in case a frame
was ever lost:

```csharp
frame = FrameConverter.ToRgb565Be(bmp);   // in the draw step
// ... then the send step:
if (frame is not null && (lastSent is null || !frame.AsSpan().SequenceEqual(lastSent) || frameStart - lastSentAt > ForcedRefreshMs))
{
    _lcd.Blit(0, 0, width, height, frame);
    lastSent = frame; lastSentAt = frameStart;
    frames++;
    DeviceWorked();
}
```

`Span.SequenceEqual` is vectorized, so comparing 300 KB costs microseconds, which is very little next to 400 ms of USB time.
Drawing and sending are separate steps with separate errors: `LastRenderError` is a theme that fails to draw (shown to the user,
never a reason to reopen the display), `LastError` is USB trouble (the owner reopens through `DisplayPusher.ShouldReopen`).

**3. Cross-thread state without locks.** The UI thread changes brightness, the pinned page and next/prev, while the loop reads them.
These are `volatile int`s, and next/prev uses `Interlocked`, so a button press is consumed exactly once:

```csharp
public void NextPage() => Interlocked.Increment(ref _step);
// in the loop:
_pageIndex = NextPageIndex(pages, theme.AutoRotate, _pageIndex, ref pageSince, frameStart, _pinned, Interlocked.Exchange(ref _step, 0));
```

The theme itself is *not* thread-safe: the editor can change it in the middle of a render. The loop catches
`InvalidOperationException` ("collection was modified") and tries again on the next frame, at most 10 times in a row; after that
the error is reported. It is a pragmatic choice; section 6 suggests something better.

The theme is also scaled to fit the panel while keeping its proportions, which is how "other screen sizes" work. The clip keeps a
widget that sticks out of the theme from drawing into the black bars:

```csharp
canvas.Clear(SKColors.Black);
float s = Math.Min((float)width / theme.Width, (float)height / theme.Height);
canvas.Save();
canvas.Translate((width - theme.Width * s) / 2, (height - theme.Height * s) / 2);
canvas.Scale(s, s);
canvas.ClipRect(new SKRect(0, 0, theme.Width, theme.Height));
try { renderer.Render(canvas, theme, _sensors, null, page); }
finally { canvas.Restore(); }
```

`Stop(bool blank)` exists because "close the display" has two meanings. On exit or pause, the screen should go black. On reload or
error recovery, the display is reopened straight away, and blanking it would cause a visible flicker. The loop itself blanks and
closes the device, so `Stop(blank, timeout)` only asks it to and returns false if a transfer is still stuck; `IsClosed` turns true
when the loop lets go. Shutdown, sleep and sign-out use the short `QuickStopTimeout` (2 s): section 4.10.

### 4.4 The theme model

**Files:** `src/Glance.Core/Themes/{Theme,ThemePage,Widget}.cs`

A theme contains pages, and each page contains widgets. The key design decision is that **`Widget` is a single flat class** with a `Kind` enum,
not a class hierarchy:

```csharp
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WidgetKind { Text, Sensor, Clock, Bar, Gauge, Graph, Image, Panel }

public partial class Widget : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [ObservableProperty] private string _name = "Widget";
    [ObservableProperty] private WidgetKind _kind = WidgetKind.Text;
    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private string _sensorId = "";
    [ObservableProperty] private bool _italic;
    [ObservableProperty] private string _fontFile = "";
    [ObservableProperty] private string _group = "";
    // ... 39 observable properties in total

    [JsonIgnore] public SKRect LastBounds { get; set; }   // filled by the renderer, used for hit-testing
}
```

The trade-off:

- **Pros:** JSON is trivial, with no polymorphic serialization. The property editor can be reflection-based. Changing a widget's kind
  needs no conversion code. One `Clone()` covers everything.
- **Cons:** every widget carries properties it does not use, and nothing stops you setting `Sweep` on a `Text` widget.

`[ObservableProperty]` comes from CommunityToolkit.Mvvm. You write a private field, and a source generator writes the public
`Italic` property, raising `PropertyChanged`. The editor relies on those events for undo and repainting.

**JSON compatibility matters**, because users have saved themes. Enums are stored as strings (so reordering an enum is safe), new
properties get defaults, and old files are migrated. Theme files written before pages existed had a top-level `Widgets` array:

```csharp
/// <summary>Only used to read theme files written before pages existed (their widgets sat at the top level).</summary>
[JsonPropertyName("Widgets")] public List<Widget>? LegacyWidgets { get; set; }

internal void Normalize()
{
    Name ??= "Untitled";
    BackgroundColor ??= "#FF000000";
    Width = Math.Clamp(Width, 1, MaxScreenSide);
    Height = Math.Clamp(Height, 1, MaxScreenSide);
    Pages ??= new();
    for (int i = Pages.Count - 1; i >= 0; i--) if (Pages[i] is null) Pages.RemoveAt(i);
    if (LegacyWidgets is { Count: > 0 } legacy)
    {
        if (Pages.Count == 0) Pages.Add(new ThemePage { Name = "Page 1" });
        Pages[0].Widgets ??= new();
        foreach (var w in legacy) if (w is not null) Pages[0].Widgets.Add(w);
    }
    LegacyWidgets = null;                                    // never written back
    if (Pages.Count == 0) Pages.Add(new ThemePage { Name = "Page 1" });
    var ids = new HashSet<string>(StringComparer.Ordinal);
    for (int i = 0; i < Pages.Count; i++) NormalizePage(Pages[i], i, ids);
    ActivePageIndex = Math.Clamp(ActivePageIndex, 0, Pages.Count - 1);
}
```

`Normalize` grew from a page migration into **input hardening**. A theme file can come from a stranger (a `.glance` package) or be
edited by hand, and `System.Text.Json` happily produces `null` lists, `NaN` sizes and enum numbers that do not exist.
`NormalizePage` and `NormalizeWidget` give missing strings their defaults, fix bad enum values, make widget ids unique and clamp numbers,
so the renderer and the editor never meet a value they cannot handle.

Meanwhile `Theme.Widgets` is a `[JsonIgnore]` alias for *the page being edited*, so most editor and import code did not have to change
when pages were added.

**Saving adopts assets.** If a widget points at `C:\Users\me\Pictures\bg.gif`, saving copies it into the theme's `assets/` folder
and stores a relative path, so the theme folder is self-contained. The same local function handles images and font files:

```csharp
string Adopt(string stored)
{
    if (string.IsNullOrEmpty(stored)) return stored;
    var rooted = Path.IsPathRooted(stored);
    if (!rooted && sameFolder) return stored;
    var source = ResolveAsset(stored);
    if (source is null || !File.Exists(source)) return stored;
    source = Path.GetFullPath(source);
    if (adopted.TryGetValue(source, out var known)) return known;
    Directory.CreateDirectory(assets);
    var name = Path.GetFileName(source);
    var dest = Path.Combine(assets, name);
    for (var n = 1; File.Exists(dest) && !SameContent(source, dest); n++)          // name clash with a different file
        dest = Path.Combine(assets, $"{Path.GetFileNameWithoutExtension(name)}_{n}{Path.GetExtension(name)}");
    if (!File.Exists(dest)) { File.Copy(source, dest); created.Add(dest); }
    return adopted[source] = "assets/" + Path.GetFileName(dest);
}
```

Three details came from bugs found in review:

- **Name clashes compare content byte for byte** (`SameContent`). The first version treated "same name and same length" as the same
  file, so two different pictures of the same size could swap.
- **Save As copies relative assets too** (`sameFolder` is false then); before, a theme saved under a new name lost its pictures.
- **Saving is all or nothing.** `Save` collects the new paths, writes `theme.json` through `AtomicFile.WriteAllText` (a temporary file,
  then a replace, keeping a backup), and only then applies the new paths to the widgets. If anything fails, it deletes the files it
  copied and the open theme is unchanged. `ResolveAsset` also refuses network and device paths.

### 4.5 The renderer

**File:** `src/Glance.Core/Themes/ThemeRenderer.cs`

One `ThemeRenderer` draws one page onto any `SKCanvas`. It does not know whether the canvas belongs to the editor, the USB display,
the virtual display or a unit test. That is the main reason the tests can check real pixels.

The main loop is a `switch` on `Kind`:

```csharp
foreach (var w in page.Widgets)
{
    if (!w.Visible) { w.LastBounds = default; continue; }
    switch (w.Kind)
    {
        case WidgetKind.Panel: DrawPanel(canvas, w); break;
        case WidgetKind.Bar: DrawBar(canvas, w); break;
        case WidgetKind.Gauge: DrawGauge(canvas, w); break;
        case WidgetKind.Graph: DrawGraph(canvas, w); NotePeriod(SensorHistory.SampleMs); break;
        case WidgetKind.Image: DrawImage(canvas, theme, w); break;
        case WidgetKind.Text: DrawText(canvas, w, w.Text); break;
        case WidgetKind.Clock: DrawText(canvas, w, SafeDate(w.Text)); NoteClock(w.Text); break;
        case WidgetKind.Sensor: DrawText(canvas, w, w.Text + FormatValue(w), ColorFor(w, Value(w))); break;
    }
}
```

Every `Draw*` method writes `w.LastBounds`. The editor then uses those bounds for clicking, the selection outline and group outlines,
so hit-testing always matches what was drawn, including text, whose size depends on the font.

`NotePeriod` and `NoteClock` feed a `RedrawHint`: how soon this page needs drawing again even if no sensor changed (a clock every
second, a graph at its sample rate, and every frame while a GIF or video animates). The on-screen outputs use it to draw only when something
can have changed (section 4.9).

**Defensive formatting.** Users type format strings, so a bad one must never crash a frame:

```csharp
private string FormatNumber(Widget w)
{
    if (Value(w) is not { } v) return "--";
    try { return v.ToString(w.Format); } catch (FormatException) { return v.ToString("0"); }
}
```

**Thresholds** change colour as the value rises. This is used by sensor text, bars, gauges and graphs:

```csharp
private static SKColor ColorFor(Widget w, float? v)
{
    var normal = Parse(w.Color, SKColors.White);
    if (v is not { } x) return normal;
    if (w.CritAt > 0 && x >= w.CritAt) return Parse(w.CritColor, new SKColor(0xFF, 0x52, 0x52));
    if (w.WarnAt > 0 && x >= w.WarnAt) return Parse(w.WarnColor, new SKColor(0xFF, 0xC1, 0x07));
    return normal;
}
```

**Bars** clip to a rounded rectangle and then fill a plain rectangle, so a partly filled bar still has rounded ends:

```csharp
c.Save();
c.ClipRoundRect(new SKRoundRect(r, rad, rad), antialias: true);
c.DrawRect(w.Vertical ? new SKRect(r.Left, r.Bottom - r.Height * frac, r.Right, r.Bottom)
                      : new SKRect(r.Left, r.Top, r.Left + r.Width * frac, r.Bottom), fill);
c.Restore();
```

**Graphs** keep a per-renderer `SensorHistory` (throttled samples, capped at 15 minutes). They draw a line plus a gradient fill
under it, and auto-fit the Y range when `Max <= Min`. `SeedGraphHistory` fills a new graph with a gentle synthetic curve, so gallery
thumbnails do not look empty.

**Fonts and caches.** Typefaces are expensive to create, so they are cached per renderer, keyed by `(family, bold, italic)`. Custom
font files get their own cache. A font file holds only one style, so bold and italic are *synthesized* for it:

```csharp
private SKFont MakeFont(Widget w, double size, bool bold)
{
    var path = _theme?.ResolveAsset(w.FontFile);
    if (!string.IsNullOrEmpty(path) && FileFace(path) is { } custom)
        return new SKFont(custom, (float)size) { Edging = SKFontEdging.SubpixelAntialias, Embolden = bold, SkewX = w.Italic ? -0.25f : 0 };
    return new SKFont(Face(w.FontFamily, bold, w.Italic), (float)size) { Edging = SKFontEdging.SubpixelAntialias };
}
```

Because of these caches (images, GIF decoders, video processes, graph history, typefaces), **each consumer creates its own renderer and
disposes it**. Sharing one between the editor and the display thread would be a data race.

**Videos are swept.** A video widget starts an `ffmpeg` process. If a widget is deleted, resized or moved to another page, its
process must stop, so each render marks the videos it used, and anything not used for 3 s is killed:

```csharp
var now = Now();
foreach (var k in _videos.Where(kv => now - kv.Value.LastUsedTicks > 3000).Select(kv => kv.Key).ToList())
{
    _videos[k].Dispose();   // returns at once: ffmpeg is killed on the thread pool
    _videos.Remove(k);
}
```

This is a "lease" pattern: the renderer never has to be told that a widget went away.

### 4.6 Sensors and the service's feed

**Files:** `Core/Sensors/{SensorService,SensorPipeServer,PipeSensorClient,SensorHub}.cs`, `Core/Service/{ServicePipeSecurity,ServicePipeFactory}.cs`

`SensorService` wraps LibreHardwareMonitor and flattens its hardware tree into one immutable record type:

```csharp
public sealed record SensorInfo(string Id, string Hardware, string Name, string Type, float? Value, string Unit);
```

The `Id` is LibreHardwareMonitor's identifier, for example `/amdcpu/0/temperature/2`. Widgets store that string, so a theme survives
restarts and the order of sensors does not matter.

**The server** runs in the service (as SYSTEM) and writes the latest snapshot to every connected client: at once when a new
snapshot is read, otherwise once a second. Each line is `{"Seq","AgeMs","Sensors"}`, and NaN or infinite readings are sent as
"no value", because JSON has no NaN. Four design points:

1. **The pipe's rules** are built in one tested place, `ServicePipeSecurity`:

   ```csharp
   public static IReadOnlyList<Rule> Rules(SecurityIdentifier server) => new[]
   {
       // remote clients arrive with the NETWORK group in their token: refused by Windows before the service sees them
       new Rule(Network, PipeAccessRights.FullControl, AccessControlType.Deny),
       new Rule(server, PipeAccessRights.FullControl, AccessControlType.Allow),
       new Rule(Administrators, ClientRights, AccessControlType.Allow),
       // anyone signed in at this PC (console or remote desktop); which of them may draw is decided per request (DisplayAccess)
       new Rule(Interactive, ClientRights, AccessControlType.Allow),
   };
   ```

   `ClientRights` is read, write and wait only: a client may not create its own instance of the pipe, change its rules or take it
   over. Sensor readings are not secret, so every signed-in user may read them; only the display pipe adds a per-request check.
2. **Pipes are created through `ServicePipeFactory`.** The first instance uses `PipeOptions.FirstPipeInstance`, so if another program
   already created a pipe with that name (a "squatter" waiting for clients to send it data), Glance refuses to serve on it rather
   than joining it. Every instance is checked to be owned by the account that serves it.
3. **Each client is served on its own task**, and a client that stops reading for 5 s is dropped, so one stuck client cannot block the others.
4. The pipe **name is a constructor parameter**, so tests can use their own names and never collide with a real service.

**The client** handles staleness, which was a real bug twice. First, when the feed stopped, the editor kept showing the last values
as if they were live. Later, with the service, a sensor read that blocks could leave the pipe connected while no new values came,
so "connected" was not enough either. Now `HasData` is only true while fresh snapshots keep arriving, and the age counts from when the service *read* the values
(`_lastUpdateMs = _now() - feed.AgeMs`), not from when the line arrived:

```csharp
public bool HasData
{
    get { lock (_lock) return _snapshot.Count > 0 && _now() - _lastUpdateMs < _staleAfterMs; }
}
```

**`SensorHub`** (in Core, used by the tray app and the editor) picks the best source. It uses the service's feed when it is live,
and otherwise starts a local `SensorService`, which works without admin rights but gives fewer sensors. It switches only after two
checks in a row agree, so a feed that flickers does not make the sensors jump between sources. Drive-space sensors from
`DriveSensors` are merged in every 5 s:

```csharp
var baseList = _source switch
{
    Service => _pipe.Snapshot,
    Local => _local?.Snapshot ?? Array.Empty<SensorInfo>(),
    _ => _pipe.HasData ? _pipe.Snapshot : Array.Empty<SensorInfo>(),
};
if (Environment.TickCount64 - _drivesAt > 5000) { _drives = _readDrives(); _drivesAt = Environment.TickCount64; }
var next = baseList.Concat(_drives).ToList();
if (!SameReadings(_merged, next)) _merged = next;
```

Note that `_merged` is replaced wholesale and never mutated, and only when a reading actually changed. The renderer checks
`ReferenceEquals(snapshot, _indexedFor)` to decide whether to rebuild its id-to-sensor dictionary, so an immutable snapshot doubles
as a cheap "has anything changed?" check. The on-screen outputs use the same reference to skip frames (section 4.9).

### 4.7 The Windows service: a display and sensor server, nothing more

**Files:** `src/Glance.Service/{NativeService,ServiceRuntime}.cs`, `Core/Service/{DisplayServer,DisplayWire,DisplayAccess,RemoteFrameDisplay,DisplayConnector,PipeServerCheck}.cs`

The service exists for one reason (section 3.2): the work that needs administrator rights must never run with a user's environment
or read a user's files. So the design question for every feature became "does this need SYSTEM?", and the answer was almost always no.
The service reads sensors, owns the USB device and blanks it on shutdown and sleep. Everything else runs as the user.

**The display pipe is binary and strict** (`DisplayWire`), because the server is SYSTEM and the client is a normal user. A request is
one opcode byte, a 4-byte length and a payload, and every opcode has exactly one allowed length, checked *before* the payload is read:

```csharp
public static int? PayloadLength(DisplayOp op) => op switch
{
    DisplayOp.Hello => 4,
    DisplayOp.Frame => FrameBytes,          // exactly 480 x 320 x 2 bytes
    DisplayOp.Brightness => 1,
    DisplayOp.Blank or DisplayOp.Status => 0,
    _ => null,
};
```

So a client can never make the service allocate more than one frame, and there is no command that names a file, starts a process or
stops the service (stopping goes through Windows' Service Control Manager). Compare this with the tray's text protocol in section 4.8:
that one only ever talks to the same user, so it can afford to be friendlier.

**Who may draw** is decided per request, from the Windows session the client runs in (`GetNamedPipeClientSessionId`). Only the person
at the physical screen may draw; other sessions get a clear reason back. `STATUS` is open to everyone:

```csharp
public static string? Deny(DisplayOp op, int? clientSession, int? consoleSession)
{
    if (op == DisplayOp.Status) return null;
    if (op is not (DisplayOp.Hello or DisplayOp.Frame or DisplayOp.Brightness or DisplayOp.Blank)) return "Unknown request.";
    if (clientSession is not { } client) return "Glance could not tell which Windows session this program runs in, so it may not use the display.";
    if (client == 0) return "Programs in session 0 (services) may not draw on the display; only the user at the console may.";
    if (consoleSession is not { } console) return "Nobody is signed in at the console right now, so the display stays off.";
    if (client != console) return $"Another user is at the console. Only the session at the console (session {console}) may use the display, not session {client}.";
    return null;
}
```

Clients that came in over the network redirector (even `\\localhost`) are closed before a byte is read.

**Both ends check each other.** The server checks its pipe's owner when it creates it (section 4.6). The client checks the *server*:
`RemoteFrameDisplay` connects, then `PipeServerCheck.Verify` makes sure the pipe is owned by SYSTEM or Administrators before any frame
is sent, so a program that grabbed the name first never receives the user's screen. The client also connects at
`TokenImpersonationLevel.Anonymous`, so no server, real or fake, can act as the user. Then it says hello with the protocol version:

```csharp
var pipe = OpenVerified(pipeName, trustedOwners, connectTimeoutMs);   // connect, then PipeServerCheck.Verify
var display = new RemoteFrameDisplay(pipe, replyTimeout ?? DefaultReplyTimeout);
var version = new byte[4];
BinaryPrimitives.WriteInt32LittleEndian(version, DisplayWire.Version);
display.Request(DisplayOp.Hello, version);
```

`RemoteFrameDisplay` implements the same `IFrameDisplay` as `Ax206Display`, and its `Blit` returns only after the USB transfer, so
`DisplayPusher` keeps its timing, frame skipping and error handling unchanged. That reuse is why the split was cheap: the service did
not get a second display loop.

**Which display to use** is one tested rule, `DisplayConnector`:

- the service when it answers;
- USB directly only when the service is **not installed or stopped**;
- a service that is running or starting but does not answer yet is retried, never bypassed, because taking the device away from it
  would make the two fight over USB. The tray hands a directly opened display back to the service once it answers.

**`DisplayServer`** opens the device on the first frame and applies the last brightness. It blanks and releases it after 20 s
without a frame (clients refresh every 10 s), so AIDA64 can take the display when no Glance client draws. It allows at most 4
connections per session and 16 in all, and closes a connection that is silent for 30 s. Repeated log lines go through `LogLimiter`
(once a minute) into `%ProgramData%\Glance\service.log`, a folder the service creates with admin-only rights.

**The service entry** (`NativeService.cs`) calls `StartServiceCtrlDispatcher` and `RegisterServiceCtrlHandlerEx` through P/Invoke
instead of using `ServiceBase`, which cannot accept `SERVICE_CONTROL_PRESHUTDOWN`. Pre-shutdown is the notice Windows sends *before*
it starts closing things, and it is the service's chance to blank the display (section 4.10). Before anything else, `Main` restricts
DLL loading to System32 and the app folder, and `ServiceMain` refuses to run from a folder that anyone but administrators can change.

**The installer** (Inno Setup) creates the service with Windows' own `sc.exe`, so no Glance code runs elevated during setup. It sets
the service's rights (`sc sidtype unrestricted` and only two privileges), a DACL that lets signed-in users *start* the service but not
stop it, recovery actions and the pre-shutdown timeout (5 s). It always installs to Program Files and resets that folder's permissions
first, because the service's trust in its own files depends on them.

> **Review note:** none of this can be tested by an agent on a development PC: it needs an installed service and administrator
> rights. The tests cover the rules (pipe ACLs, access decisions, the connector, the wire format, the installer text) and run the
> display server over real pipes with a fake display. The service's real start, pre-shutdown timing and the installer steps are
> checked by hand.

### 4.8 The tray app and its control pipe

**Files:** `src/Glance.Runner/RunnerContext.cs`, `Core/Control/{TrayControlServer,TrayLiveState,ControlCommand,TrayLink,LiveSendGate}.cs`

The tray app is a WinForms `ApplicationContext` with no main window: a tray icon, a menu and some timers. Since 0.2 it runs with the
user's normal rights. One runs per session (mutex `Local\Glance.Runner`), started at sign-in by a shortcut in the Startup folder.
Its jobs:

- **Supervise the display.** Every 2 s, open the display if it is not open yet. If the display keeps failing for 6 s, reopen it.
  This handles unplugging, plugging back in, AIDA64 taking the device and the service restarting. The check runs on a worker, not the
  UI thread (section 4.11), and the rule itself is a tested static function:

  ```csharp
  bool alive = _pusher.IsAlive;
  if (DisplayPusher.ShouldReopen(alive, _pusher.LastError, ref _failingSince, DateTime.UtcNow, TimeSpan.FromSeconds(6)))
  {
      _lastError = _pusher.LastError ?? (_pusher.Faulted ? "the display loop failed" : "the display loop stopped");
      Log((alive ? "Display kept failing; reopening: " : "Display loop stopped; reopening: ") + _lastError);
      DisposePusher(blank: false);
  }
  ```

- **Watch files.** A `FileSystemWatcher` on `%AppData%\Glance` reloads the theme when the editor saves. Editors often write a file in
  several steps, so events are **debounced** with a 700 ms timer. Since the on-screen outputs (section 4.9) also live in
  `settings.json`, a reload first works out *what* changed (`SettingsReload.Decide`, a content compare): if only the outputs changed,
  the theme is not read again and the USB display is not restarted, and the tray's own writes are ignored.

  ```csharp
  FileSystemEventHandler h = (_, e) =>
  {
      _sync.FileChanged(e.FullPath);
      _ui.BeginInvoke(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
  };
  ```

- **Answer the control pipe.** This is a small line-based text protocol, which is easy to debug by hand: `STATUS`, `RELOAD`,
  `PAUSE`, `RESUME`, `EXIT`, `NEXT`, `PREV`, `PAGE <n>`, `BRIGHTNESS <0-7>`, `LIVE <base64 folder> <base64 theme json>`, `LIVE_KEEP`
  and `LIVE_CLEAR`. Both sides build and parse lines only through `ControlCommand`, which is tested, so the editor and the tray can
  never disagree on the format. Base64 makes the arguments safe in a space-separated, newline-terminated protocol.

  The pipe is named per session and user (`Glance.Runner.Control.<session>.<user SID>`), only that user may connect, and network
  clients are refused. `TrayControlServer` serves several commands per connection.

- **Show the editor's unsaved theme.** `LIVE` is how **Show edits live** works: only one process can draw on the USB display, so the
  editor sends its theme to the tray instead of opening the display itself. The live theme is **leased** to the connection that sent
  it (`TrayLiveState`):

  ```csharp
  case ControlVerb.Live:
  {
      var t = new Theme { BaseFolder = command.Folder };
      t.ApplySnapshot(command.ThemeJson!);
      Live = t; _owner = connection; _lastHeard = _now();
      return "OK";
  }
  ```

  The lease ends on `LIVE_CLEAR` from that connection, when the connection closes, or after 5 s without a command on it. This came
  from a review finding: an editor that crashed, was closed by the installer, or exited before its `LIVE_CLEAR` arrived could leave
  its unsaved theme on the display until the tray restarted, and saving did not help. Now the editor keeps the lease
  alive with `LIVE_KEEP` every 1.5 s over one ordered connection (`TrayLink`), and `LiveSendGate` sends only a changed snapshot, one
  at a time, always the newest. When a second editor takes over, the first one gets `ERR live taken` and stops instead of fighting.

- **Host the on-screen outputs** (section 4.9) and **blank on shutdown and sleep** (section 4.10).

Three Windows details worth knowing:

- **Never elevated.** A Glance 0.1 PC may still have the old "Glance Runner" logon task, which would start the tray elevated. The
  tray then relaunches itself with normal rights through `explorer.exe`, or refuses to run (`TrayStart`, tested). The service also
  deletes that task at every start. No Glance exe has a `requireAdministrator` manifest, and a test checks every manifest.
- **Is the tray there?** The editor decides that with a `STATUS` round trip (`TrayPresence`), never by looking for a process name.
  A tray process that does not answer, or belongs to another account, is reported, and the editor does not fight it for the display.
- **Marshalling onto the UI thread:** `_ = _ui.Handle;` forces a WinForms control handle to exist, so pipe and watcher threads can
  call `_ui.BeginInvoke(...)`.

### 4.9 On-screen outputs: the desktop widget and the screen display

**Files:** `Core/Outputs/{OutputPlan,FramePump,RenderGate,WidgetController,ScreenController,MonitorMath,FitPolicy}.cs`,
`src/Glance.Runner/Outputs/{OutputHost,WidgetForm,ScreenForm,NativeWin}.cs`, `App/Views/{ShowOnBar,VirtualDisplayWindow}.cs`

To make Glance useful without the USB display, version 0.3.0 added two more outputs, both hosted by the tray app and both showing
**the same theme as the LCD**: a **desktop widget** (a borderless window at the theme's size times a scale) and a **screen display**
(full screen on a chosen monitor, or a resizable window). It was built in three steps, each a separate change: a tested Core
foundation with "no LCD" mode first, then the widget, then the screen display.

**What runs is a pure decision.** The tray computes an `OutputPlan` from the settings and a few runtime facts, compares it with the
last plan (records compare by value) and only opens, closes or changes what differs:

```csharp
public static OutputPlan Decide(OutputSettings outputs, RuntimeFacts facts)
{
    if (facts.SessionEnding) return Nothing;
    bool suspended = facts.Asleep;
    bool runUsb = outputs.LcdEnabled && !facts.Paused && !facts.Asleep;
    var w = outputs.Widget;
    var widget = w.Enabled
        ? new WidgetPlan(w.Layer, w.ClickThrough, w.Placement with { }, suspended)   // a copy: later edits to the settings do not change this plan
        : null;
    // ... the screen display the same way
```

Note the decision that **Pause releases only the USB display**: pause exists to hand the device to AIDA64, so the widget keeps drawing.
And `LcdEnabled = false` is the **no-LCD mode**: the tray never touches USB, and the setup check stops asking about drivers.

**`FramePump`** is the on-screen sibling of `DisplayPusher`: a render loop on its own thread with its own renderer, for any size, that
hands BGRA frames to an `IFrameSink` (a window). It does not know about USB. `RenderGate` decides when a frame is needed at all: only
when the theme, the theme version, the sensor snapshot (compared by reference, section 4.6), the page or the size changed, when the
renderer's `RedrawHint` asks (a clock, an animation, section 4.5), or every 10 s. A widget showing a theme with no clock costs almost
nothing.

**Placement is relative to a monitor**, not absolute: `{ MonitorId: "\\.\DISPLAY2", X, Y, Scale }`. `MonitorMath` turns that into
screen coordinates and handles a monitor that is gone (fall back to the primary, keep the offset, stay inside the work area).
Absolute coordinates break as soon as someone unplugs a monitor or changes its order.

Some Win32 details in `Runner/Outputs`:

- **Desktop layer** without hacks: the widget is put at the bottom of the window order with the documented
  `SetWindowPos(HWND_BOTTOM)` and `WS_EX_NOACTIVATE`, raises are refused in `WM_WINDOWPOSCHANGING`, and the position is re-asserted
  every 2 s. The well-known alternative, parenting the window into Explorer's `WorkerW`, is undocumented and breaks between Windows
  builds. The trade-off is that Win+D hides the widget.
- **Per-pixel transparency:** the widget is always a layered window drawn with `UpdateLayeredWindow`, so a theme with
  **No background** (background alpha 0) shows the desktop through it. Click-through adds `WS_EX_TRANSPARENT`.
- **The screen display stops drawing** when it is minimised, fully covered by other windows, cloaked, or the PC is locked or asleep
  (`ScreenVisibility`, `Occlusion`). See-through windows never count as covering it.
- **Settings are shared** by the tray and the editor, so `Outputs` is only written with `AppSettings.Update` (read the file now,
  change, save, on a worker thread), and the editor saves its own long-lived copy with `SaveKeepingOutputs()`. Otherwise the editor
  would quietly undo a change the tray had just saved.

The editor's **Show on** bar (`ShowOnBar`) only writes those settings; it sends no command. The tray's file watcher applies them
within about a second. The editor's own preview window (`VirtualDisplayWindow`) is a `FramePump` too, drawn 1:1 at the window's
pixels, so it is sharp on high-DPI screens.

### 4.10 Blanking on shutdown, sleep and sign-out

**Files:** `Core/Display/{DisplayPowerPolicy,PowerBlank,SessionPowerWatcher,PusherSlot}.cs`, `Core/Service/ServiceControlMap.cs`

The display's USB port often stays powered when the PC shuts down or sleeps, so without care the last frame stays lit all night.
Blanking it sounds trivial; the hard parts are timing and races. Windows gives a program only a few seconds at shutdown, a USB transfer
can take 400 ms or hang for 3 s, and a shutdown, a quit and a sleep can arrive at the same time.

**Two lines of defence.** The service blanks on `PRESHUTDOWN`, `POWEREVENT` and `SESSIONCHANGE`. The user side (tray app or editor)
also blanks on its way out, through the service. Either one alone is enough; together they cover a crash of the other.

**The decision is pure state** (`DisplayPowerPolicy`), so it can be tested without Windows. It turns events into actions and
guarantees two things: the final blank happens once (a session end and a normal quit can race), and nothing reopens the display after
the session ended or while Windows sleeps:

```csharp
public enum PowerAction
{
    None,
    BlankAndStop,   // blank, release, never open again in this process (shutdown, sign-out, quit)
    BlankAndHold,   // blank, release, do not reopen until Reopen (sleep)
    Reopen,         // wake: continue showing the theme
}
```

Every owner checks `MayDrive` before opening the display *and right after*, so an open that was already under way when the PC went
to sleep is closed again.

**Everything has a budget.** `PowerBlank.BudgetFor` is 4 s for a session end and 1.5 s for sleep, and the owner works with 300 ms
less (`OwnerBudgetFor`), so the reply to Windows is never late. It waits for the display lock with a timeout, then calls
`DisplayPusher.Stop(true, timeout)` with what is left. If that returns false, the pusher is remembered as still closing and the display
is not reopened until it has really let go. The service sets its pre-shutdown timeout to 5 s for the same reason.

**Windows' notices are not reliable.** A wake-up notice can go missing (a vetoed or failed suspend, a missed broadcast). The policy
counts timer ticks, which only happen while the PC is awake, and clears a stuck "asleep" state after 30 s awake:

```csharp
public PowerAction NoteAwakeTick(int ticksToHeal = 15)   // 15 ticks of the 2 s supervisor
{
    lock (_lock)
    {
        if (_ended || !_suspended) { _awakeTicks = 0; return PowerAction.None; }
        if (++_awakeTicks < ticksToHeal) return PowerAction.None;
        _awakeTicks = 0;
        _suspended = false;
        return PowerAction.Reopen;
    }
}
```

On the user side, `SessionPowerWatcher` runs a hidden top-level window on its own thread and turns `WM_ENDSESSION` and
`WM_POWERBROADCAST` into events. The handler runs before the message is answered, because Windows waits for that answer, and it sets
a shutdown block reason while it works. Out of scope so far: Modern Standby timing and monitor-off or lock events.

### 4.11 Keeping the UI threads free

**Files:** `Core/Display/TrayDisplayOpener.cs`, `Core/Threading/{SerialWork,TaskObserver}.cs`, `Glance.Tests/{ConfigureAwaitGuardTests,UiThreadBlockingScanTests}.cs`

This section is a debugging story with a lasting rule. Right after the service arrived, Glance 0.2.0 shipped with a black display.
The tray app opened the display in its constructor, on the WinForms UI thread. Opening now meant a pipe request to the service:
`RemoteFrameDisplay.Request` blocked with `GetAwaiter().GetResult()` on async pipe I/O. Inside, the `await`s had no
`ConfigureAwait(false)`, so their continuations were posted back to the UI thread's `SynchronizationContext`, which was blocked
waiting for them. A permanent deadlock, which the reply timeout could not break, and no frame ever reached the service.

Unit tests did not catch it, because xUnit runs tests without a UI-style synchronization context: there, the same code simply works.
The fix had three layers:

1. **Every `await` in `Glance.Core` has `ConfigureAwait(false)`.** The analyzer rule CA2007 is a build error in that project, and
   `ConfigureAwaitGuardTests` scans the source as well. Blocking on a task (`.Result`, `.Wait()`, `GetResult()`) needs a timeout or a
   `// sync-wait: <why>` comment, and the same test looks for them.
2. **Tests run the client on a fake UI thread.** `UiLikeContext` is a synchronization context on a thread that is never pumped, like
   a busy UI thread. Against a fake service on a random pipe name, 9 tests failed before the fix (7 of them deadlocks) and pass now.
3. **Slow work never runs on a UI thread.** The tray opens the display with `TrayDisplayOpener`, the editor's display open and close go
   through `SerialWork` (ordered, never on the caller's thread), slow yes/no checks through `BackgroundProbe`, and Save through
   `ThemeSaveJob`. Helpers that block are marked `[WorkerThread]`, and fire-and-forget tasks go through `TaskObserver.Observe`, so an
   exception in one is logged instead of lost. `UiThreadBlockingScanTests` scans `Glance.App` and `Glance.Runner` for known blocking
   calls (pipes, processes, registry, USB, big files); a call that really must stay synchronous needs a `// ui-thread-ok: reason`.

Scanning source code in a test looks crude, but it is cheap and it catches the mistake where it is made. The lesson is general:
**library code that UI threads call must never resume on the caller's context**, and a test suite without a UI-like context will
not tell you.

### 4.12 Undo and redo with snapshots

**Files:** `src/Glance.Core/Editing/UndoManager.cs`, `MainWindow.cs` (`HookAll`, `OnModelChanged`)

Instead of the Command pattern (one undoable command class per kind of edit), Glance stores **whole-theme JSON snapshots**:

```csharp
public bool Commit(string snapshot)
{
    if (snapshot == _current) return false;   // no real change, no step
    _undo.Add(_current);
    if (_undo.Count > Limit) _undo.RemoveAt(0);
    _redo.Clear();
    _current = snapshot;
    return true;
}
```

Why this works well here: a theme is a few KB of JSON, so 200 snapshots are cheap. Every edit becomes undoable for free, including
page changes, imports and group scaling. Each new feature gets undo without extra work.

The editor subscribes to `PropertyChanged` on the theme, every page and every widget (`HookAll`), and **debounces** changes, so
typing "1234" into a box is one undo step, not four:

```csharp
private void OnModelChanged(object? s, PropertyChangedEventArgs e)
{
    Interlocked.Increment(ref _themeVersion);   // before the early return: drags show live in the preview window
    if (_restoring || _dragging || _handle != Handle.None) return;  // drags commit on release
    _commitTimer.Stop(); _commitTimer.Start();                       // 450 ms debounce
}
```

`_themeVersion` is how the editor's preview window (a `FramePump`, section 4.9) knows the theme changed: the theme object stays the
same, so comparing references is not enough, and a counter is cheaper than comparing JSON.

Notice the `_restoring` flag. Applying an undo snapshot raises `PropertyChanged` too, and without the guard, undoing would record a
new step. `ApplySnapshot` also keeps the same `Theme` *instance* (it copies fields and replaces pages), so references held by the
pusher and the renderer stay valid.

### 4.13 Groups: moving and resizing many widgets as one

**Files:** `src/Glance.Core/Themes/GroupOps.cs`, `Handles.cs`, `MainWindow.cs`

A premade "CPU card" is a panel, a label, a value and a bar. Users expect to drag and resize it as one object. The model is minimal:
widgets that share a `Group` string belong together. All the logic is in Core so it can be tested:

```csharp
public static List<Widget> Members(IEnumerable<Widget> page, Widget w)
{
    if (string.IsNullOrEmpty(w.Group)) return new List<Widget> { w };
    var list = page.Where(x => x.Group == w.Group).ToList();
    if (!list.Contains(w)) list.Add(w);
    return list;
}
```

**Resizing a group** uses `Scaler`. It takes a snapshot of every member when the drag starts, and each mouse move lays everything
out again *from that snapshot*:

```csharp
public void Apply(SKRect target)
{
    double sx = _box.Width > 0 ? target.Width / _box.Width : 1;
    double sy = _box.Height > 0 ? target.Height / _box.Height : 1;
    double s = Math.Min(sx, sy);   // text, line and corner sizes follow the smaller factor so nothing overflows

    foreach (var st in _start)
    {
        var w = st.W;
        w.X = Math.Round(target.Left + (st.X - _box.Left) * sx);
        w.Y = Math.Round(target.Top + (st.Y - _box.Top) * sy);
        if (Handles.IsFree(w))
        {
            w.Width = Math.Max(1, Math.Round(st.Width * sx));
            w.Height = Math.Max(1, Math.Round(st.Height * sy));
        }
        if (w.Kind is WidgetKind.Text or WidgetKind.Sensor or WidgetKind.Clock or WidgetKind.Gauge)
            w.FontSize = Math.Clamp(Math.Round(st.FontSize * s, 1), 4, 400);
        // ... gauge thickness, panel and bar corner radius
    }
}
```

**Why snapshot instead of applying small changes?** If each mouse move scaled the *current* values by a small factor, rounding
errors would add up, and dragging out and back would not return to the original layout. Recomputing from the start state makes the
operation *idempotent*. A test checks exactly this:

```csharp
[Fact]
public void Scaling_back_to_the_start_restores_the_original_layout()
{
    var (_, card, label, _) = Sample();
    var members = new[] { card, label };
    var box = GroupOps.Union(members);
    var scaler = new GroupOps.Scaler(members, box);
    scaler.Apply(new SKRect(box.Left, box.Top, box.Left + 333, box.Top + 77));
    scaler.Apply(box);
    Assert.Equal((20, 20, 100, 60, 10), (card.X, card.Y, card.Width, card.Height, card.CornerRadius));
    Assert.Equal((30, 30, 20), (label.X, label.Y, label.FontSize));
}
```

`DragRect` turns "which handle is being dragged, and where is the pointer" into a new rectangle, with an optional fixed aspect ratio
(Shift) and a minimum size. Both single widgets and groups use it, so they behave the same way.

The editor side stays thin. On pointer press it decides whether a handle was hit on the selection box (the group's outline, or the
widget's own bounds), then creates the scaler:

```csharp
var (box, free, members) = SelectionBox();
var h = Handles.HitTest(box, free, (float)p.X, (float)p.Y, ThemeRenderer.HandleSize, 3);
if (h != Handle.None)
{
    _handle = h; _startRect = box; _startFont = _selected.FontSize;
    _groupScaler = members.Count > 1 ? new GroupOps.Scaler(members, box) : null;
    e.Pointer.Capture(_preview);
    return;
}
```

**Picking a group by its box** (0.3.2). At first a group could only be dragged by pressing on one of its widgets, so a card with
empty space between its label and its value was hard to grab. `GroupOps.HitTest` now decides what a press picks, and it is tested
like the rest of the group logic:

- a press on a widget picks it (topmost first);
- otherwise, a press inside the selected widget's group box (`GroupOps.Union`) keeps that group;
- otherwise, the topmost group whose box contains the point is picked;
- with Alt held, only direct hits count, so a single member can still be picked out of a group.

**Group** and **Ungroup** use a multi-select layer list. The new name comes from `GroupOps.NewGroupName`, which fills the first free
`Group N` across *all* pages, so groups on different pages never merge by accident.

**Locked widgets** (`LockRules.cs`). `Widget.Locked` is an editor-only flag, written to `theme.json` only when true. `LockRules`
decides what it holds: a drag (`MoveDrag.Start`), the resize handles (`ResizeBlocker`) and arrow keys (`Nudge`) are refused when the set
they would move holds a locked widget, so one locked member holds its whole group, while Alt still moves an unlocked member alone. The
renderer draws a lock badge instead of handles on a locked selection, and draws the widget itself exactly as before. Typed values in
the inspector are not guarded: they are deliberate.

### 4.14 Sharing themes safely: the `.glance` package

**File:** `src/Glance.Core/Themes/ThemePackage.cs`

A `.glance` file is a zip containing `theme.json` and an `assets/` folder. **Export** works on a *copy* of the theme (made with
the snapshot functions), so the open theme keeps its own paths. It packs each referenced file once, renaming entries when names clash.

**Import** is the security-sensitive part, because the file may come from a stranger. A malicious zip can contain entries like
`../../AppData/Roaming/Microsoft/Windows/Start Menu/Programs/Startup/evil.bat` ("Zip Slip"). The importer validates every entry
**before writing anything**:

```csharp
var root = Path.GetFullPath(destFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
foreach (var entry in zip.Entries)
{
    var name = entry.FullName.Replace('\\', '/');
    if (name != ThemeEntry && !name.StartsWith("assets/", StringComparison.Ordinal))
        throw new InvalidDataException($"Unexpected file in theme: {name}");               // allow-list
    if (name.Contains("..") || Path.IsPathRooted(name) || name.Contains(':'))
        throw new InvalidDataException($"Unsafe path in theme: {name}");                   // cheap checks
    var target = Path.GetFullPath(Path.Combine(destFolder, name.Replace('/', Path.DirectorySeparatorChar)));
    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"Unsafe path in theme: {name}");                   // the real check
    total += entry.Length;   // declared size; also re-checked while copying, since it can lie
    if (total > MaxTotalBytes) throw new InvalidDataException("This theme file is too large.");
    plan.Add((entry, target));
}
```

Several layers of defence work together:

1. **Allow-list**: only `theme.json` and `assets/*` are accepted.
2. **Cheap rejections**: `..`, rooted paths and drive letters (`:`).
3. **The canonical check**: resolve the full path and make sure it is still inside the destination. Note the trailing separator on
   `root`, so `C:\Themes\abc` cannot match `C:\Themes\abcd-evil`.
4. **Zip-bomb limits**: at most 500 entries and 1 GB, checked against the declared sizes *and* again while copying, because the
   declared sizes can lie.
5. **Plan first, then write**, so a bad entry late in the archive leaves nothing half-extracted.
6. **Validate the result** by loading `theme.json` as a theme, which also runs `Normalize` (section 4.4).
7. **Clear foreign paths**: a widget in the imported theme that points outside its own `assets/` folder (for example at
   `C:\Windows\...`) has that path cleared, and the import says so. Otherwise a shared theme could make Glance read any file the user can.

The tests try each attack, including both slash styles:

```csharp
[Theory]
[InlineData("assets/../../evil.txt")]
[InlineData("assets/..\\..\\evil.txt")]
[InlineData("../evil.txt")]
public void Path_traversal_is_refused_and_nothing_is_written(string entry) { ... }
```

### 4.15 Importing AIDA64 themes

**Files:** `src/Glance.Core/Import/{AidaImporter,AidaSensorMap}.cs`

An `.axlcd` file is Latin-1 text with one item per line, using tags like `<ITMX>12</ITMX><ID>TCPU</ID>`. Colours are BGR integers.
The importer:

- parses each line with a source-generated regex (`[GeneratedRegex]` compiles it at build time):

  ```csharp
  [GeneratedRegex("<([A-Z0-9]+)>(.*?)</\\1>", RegexOptions.Singleline)] private static partial Regex TagRegex();
  ```

- turns each `<LCDPAGEn>` section into a Glance page,
- maps AIDA item codes (`TCPU`, `SGPU1UTI`, ...) to the sensors on this PC through `AidaSensorMap`, including unit conversion
  multipliers,
- returns a result object with notes (`AidaImportResult`), so the UI can show a **preview of what was mapped and skipped before
  anything is imported**.

One honest touch: AIDA64's fonts are narrower than Segoe UI, so right-aligned values sometimes overlapped their labels after
import. `SeparateLabelsFromValues` measures the widest likely value for each unit (`"100"` for %, `"0000"` for MHz) and moves values to
the right just enough, without pushing them off screen. It then reports what it moved in the notes.

### 4.16 Presets and templates

**Files:** `src/Glance.Core/Presets/{WidgetPresets,ThemeTemplates,LargePresets,PreviewSizing}.cs`

A **preset** (in the Widget gallery) is a function from "this PC's sensors and a style" to a group of widgets laid out from (0, 0):

```csharp
public PresetResult Build(IReadOnlyList<SensorInfo> sensors, PresetOptions options) => _builder(new Ctx(sensors, options));
public sealed record PresetResult(List<Widget> Widgets, double Width, double Height, List<string> Missing);
```

The `Ctx` helper finds sensors by hardware, type and name, from the most to the least specific, and records what it could not find:

```csharp
var candidates = Sensors.Where(s => s.Type == type && idHas.Any(h => s.Id.Contains(h, StringComparison.OrdinalIgnoreCase))).ToList();
foreach (var n in names)
{
    hit = candidates.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
          ?? candidates.FirstOrDefault(s => s.Name.Contains(n, StringComparison.OrdinalIgnoreCase));
    if (hit is not null) break;
}
hit ??= candidates.FirstOrDefault();
if (hit is null) { Missing.Add(what); return ("", 1); }
```

This is why a template "just works" on both AMD and Intel PCs. When something is missing, the user is told which sensor to assign
instead of seeing a silent `--`. **Templates** put presets together into whole themes. Tests build *every* preset on a realistic
fake PC and on a PC with no sensors, so no preset can crash on unusual hardware.

**Large presets** (0.3.2) are made for monitors and desktop widgets rather than the 480 x 320 panel, and use one shared
"instrument" look (`Instrument` in `LargePresets.cs`): numbers in Bahnschrift, muted labels, thin tracks and graphs without fill.
Three details are worth copying:

- **Text is placed by its baseline**, not its top edge. Text widgets are positioned by their top, so a 15 px label and a 48 px
  number never line up by eye. `Instrument` computes the top from measured font metrics so the baselines meet.
- **Resizable presets take a slot.** A template passes a `PresetFit` (width and optional height), so a drive list shows as many
  drives as fit instead of overflowing.
- **New options default to the old look.** Large graphs needed "no fill under the line", so `Widget.FillArea` was added with
  default `true`, and every saved theme still draws exactly as before (section 4.4 on JSON compatibility).

Templates now also set the theme's size: Essentials (480 x 320), Full HD monitor (1920 x 1080), Desktop sidebar (420 x 1080) and
Status strip (1600 x 110). `PreviewSizing` decides how big the gallery shows each one. A test renders every new preset and theme to
PNG files when `GLANCE_RENDER_DIR` is set, which is how they were reviewed by eye.

### 4.17 The setup check

**File:** `src/Glance.Core/Setup/SetupChecks.cs`

The first-run experience is often where a hardware app fails. The setup check reads the system (it never changes it) and returns
`CheckResult` records, each with an optional one-click fix (`winget install`, open a URL, or open the service dialog).

The decision logic is a **pure function**, separate from the I/O that gathers the facts:

```csharp
/// <summary>Pure decision logic for the display row, separated so it can be tested without hardware.</summary>
public static CheckResult DiagnoseDisplay(bool dllPresent, bool found, bool runnerRunning, string? openError, bool registered, string? driverService, bool lcdEnabled)
```

The I/O part reads `libusb0.dll`, enumerates USB, probes for an open, and reads the driver service from
`HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_1908&PID_0102`. It then passes plain booleans and strings to the function above. That
split turns "the display is plugged in but uses the wrong driver" into a one-line unit test.

The rows today are the USB display, AIDA64 (only when it runs and could hold the display), PawnIO, the sensors (from the service or
only the basic ones), the Glance service, and FFmpeg. Two of them changed with the architecture:

- **No USB display is a valid answer.** Every display problem offers "I don't have a Glance USB display". Choosing it sets
  `LcdEnabled = false` (section 4.9); from then on the display row is Info, not a problem, and probes nothing. Before this, a PC without
  the display was told to install Zadig every time the check ran.
- **FFmpeg can be per user.** The service never runs FFmpeg, so the setup check installs it for the current user, with no
  administrator prompt.

The editor runs the checks in `Task.Run`, because USB enumeration and registry reads must not block the UI thread.

### 4.18 The editor's look

**Files:** `src/Glance.App/App.axaml`, `App/Ui/Kit.cs`, `App/MainWindow.Layout.cs`, `App/Views/ShowOnBar.cs`, `Core/Appearance/AccentPalette.cs`

The 0.3.0 redesign changed how the editor looks, not how it works. Three ideas are worth copying:

- **One source for every visual value.** Colours, type and corner radii are tokens in `App.axaml` (`Glance.*` brushes, in dark and
  light versions); spacing, sizes and icon glyphs are in `Kit.cs` (`Tokens`, `Glyphs`), with small builders for text styles, icon
  buttons and rows. Code uses those names instead of hex colours or font sizes, so the dark and light themes cannot drift apart.
- **Follow Windows.** The editor follows the Windows light or dark setting and uses the Windows accent colour. `AccentPalette` (Core,
  tested) derives the shades and checks that text on the accent has a contrast of at least 4.5:1.
- **Even UI states are logic.** What the Show on buttons say ("Paused", "Not connected", "Tray app not running"), the screen size presets and the
  recent themes list are decided in Core (`ShowOnStatus`, `ScreenSizes`, `RecentThemes`) and tested there; the view only draws them.

The layout: a top bar (File and Help menus, the theme name and its saved state, Save, Undo, Redo, **Show edits live** and **Show on**),
a left column (Add, More widgets, Layers), the design in the middle inside a frame that matches its output (an LCD module for small
sizes, a monitor for big ones), and one inspector on the right that shows the selected widget, or the screen settings when nothing is
selected. The editor's code-built UI (no XAML beyond `App.axaml`) made this a change to `MainWindow.Layout.cs` and a few views.

### 4.19 Video backgrounds with FFmpeg

**Files:** `src/Glance.Core/Media/{VideoSource,VideoProcess,Ffmpeg}.cs`

Rather than binding a video library, Glance starts `ffmpeg`, asks it to scale and crop to the widget size, and reads raw BGRA frames from stdout:

```csharp
// -re reads the file at its native speed; without it ffmpeg decodes as fast as the CPU allows and the video plays far too fast
return new[] { "-hide_banner", "-loglevel", "error", "-stream_loop", "-1", "-re", "-i", _path, "-an",
               "-vf", $"{scale},fps={_fps}", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
```

Points to notice:

- **`ArgumentList`** instead of one argument string (in `VideoProcess`): the file path is passed exactly as it is, with no quoting or injection problems.
- **`-re`** was a real bug fix: without it the video played several times too fast.
- Fit modes are FFmpeg filter chains (`force_original_aspect_ratio=decrease,pad=...` for Contain, `increase,crop=...` for Cover), so
  the renderer draws the frame as it arrives.
- The reader loop fills a whole frame (`while (got < buf.Length)`) before it publishes one, because a pipe `Read` can return fewer bytes than asked for.
- Disposing a video kills ffmpeg on the thread pool, so disposing never blocks the render thread. `Kill()` is enough, not
  `Kill(true)`, because ffmpeg starts no child processes.
- **Frames are reference counted.** The decoder thread fills frames while the renderer draws them, so a frame is only drawn through an
  `AcquireFrame()` lease and disposed once it is neither the newest nor borrowed. Before, every frame was left to the garbage
  collector's finalizer, about 9 MB/s at 15 fps.
- **Resizing keeps one decoder.** While a video widget is being resized, the renderer stretches the running decoder's frames and starts
  a decoder for the new size only once the size has been stable for 500 ms. Before, a 50-step drag started 51 ffmpeg processes.
- **A stopped ffmpeg is restarted** after 5 s, then 10, 20, up to 60 s for each run that fails again, and the failure is logged once.
- **Which `ffmpeg.exe`** (`Ffmpeg.Find`): the first copy found in the app folder, `PATH` (absolute entries only) or winget's machine and
  user folders. Video is only ever decoded in the user's own processes (tray app, editor), as the user; the service never starts
  ffmpeg. An *elevated* caller would be dangerous, because any program running as the user could plant an `ffmpeg.exe` and get it
  started as administrator. So `Find` keeps a rule for that case: an elevated process only accepts a copy that only administrators can
  change (`FolderTrust.CheckExecutable`: the file, the files next to it, its folder and every folder above it, no links or junctions).
  Since 0.2 no Glance process runs elevated, so the rule is a safety net.

### 4.20 Tests and CI

**Folder:** `src/Glance.Tests` (about 1,490 tests, about 20 seconds, no hardware or installed service needed)

The test strategy follows from the architecture: **everything that can be decided without hardware is in Core, and Core is tested.**

- **`Fake.Typical()`**: a realistic LibreHardwareMonitor-style sensor list (Ryzen with 8 cores, RTX GPU, NVMe, network, drives)
  with real ID formats. Presets, templates and the importer are tested against it.
- **Pixel tests**: `Fake.Render(theme, sensors)` renders into an `SKBitmap`, and the tests check real pixel colours
  (`Fake.Near(color, r, g, b)`). For example, a bar at 50% is coloured up to the middle, and a value over `CritAt` turns red.
- **Pure-function tests** for page rotation, setup diagnosis, undo, group scaling and drag rectangles. Their names read like specifications:

  ```csharp
  [Fact]
  public void Each_page_uses_its_own_duration_and_wraps_around()
  {
      var t = ThreePages(); long since = 0; int page = 0;
      page = Next(t, page, ref since, 2100); Assert.Equal(1, page);          // A (2 s) -> B
      page = Next(t, page, ref since, 4000); Assert.Equal(1, page);          // B needs 3 s: not yet
      page = Next(t, page, ref since, 5200); Assert.Equal(2, page);          // B -> C
      page = Next(t, page, ref since, 6300); Assert.Equal(0, page);          // C (1 s) -> back to A
  }
  ```

- **Security tests** for `.glance` import, as shown above, and for the pipe rules and access decisions of section 4.7.
- **Pipe tests** use private pipe names, so they never interfere with a running service or tray app. `DisplayServiceTests` runs the
  real display server and client over real pipes, with a `FakeDisplay`, fake session lookups and a fake clock.
- **Fake time and sync points instead of sleeps.** Timing code takes a clock (`_now`, `PusherTiming`) so tests can jump forward.
  Tests that waited with `Thread.Sleep` failed now and then on a busy machine, so several were rewritten to wait for an event instead:
  the suite was run 3 at a time in a loop to find them.
- **UI-like threads.** `UiLikeContext` runs code on a thread that is never pumped, which is how the 0.2.0 deadlock was reproduced
  (section 4.11).
- **Source scans** check rules the compiler cannot: every `await` in Core has `ConfigureAwait(false)`, no known blocking call runs on
  a UI thread, no exe has a `requireAdministrator` manifest, and the installer text matches the tested service rules.

A useful habit used here is the **mutation check**: after writing a test, break the code on purpose and confirm the test fails. This
found a real gap: the rule that marks the sensor feed as stale after 5 s had no test.

CI (`.github/workflows/ci.yml`) is short: `windows-latest`, `setup-dotnet 10.0.x`, build, test. The FFmpeg video tests are skipped
there because the build machine has no FFmpeg. Anything involving the physical display, real sensors, drivers, the installed service or
the installer cannot run in CI. It was checked by hand, and is reported as unverified when it was not.

### 4.21 Packaging, signing and releasing

**Files:** `build/publish.ps1`, `build/make-installer.ps1`, `build/sign.ps1`, `installer/Glance.iss`

- **One version number**, in `src/Directory.Build.props`, read by every project and by the scripts:

  ```powershell
  [xml]$props = Get-Content (Join-Path $src 'Directory.Build.props')
  $version = $props.Project.PropertyGroup.Version
  ```

- **Editor, tray app and service are published into the same folder**, so shared DLLs exist only once and each process can find the
  others next to itself. The default is self-contained with ReadyToRun (about 174 MB folder, a 71 MB zip and a 52 MB installer for
  0.4.0, no .NET needed on the target PC). `global.json` pins the .NET 10 SDK.
- **Upgrades clean up.** Inno Setup only adds and replaces files, so files an old version shipped stay behind. The installer's
  `[InstallDelete]` section lists them: the old elevated `Glance.SensorHost`, and the .NET 8 runtime files that the .NET 10 build no
  longer ships. A test checks the list.
- **The zip step retries**, because antivirus scanners often lock freshly written DLLs for a moment. That is a real-world detail that
  is easy to miss.
- **Signing** (`-Sign`) uses a self-signed code-signing certificate stored in `CurrentUser\My`, or a real certificate chosen by
  thumbprint through `$env:GLANCE_SIGN_THUMBPRINT`. It tries a timestamp server first and signs without one when offline:

  ```powershell
  try { $r = Set-AuthenticodeSignature -FilePath $file -Certificate $cert -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com' }
  catch { }
  if (-not $r -or -not $r.SignerCertificate) {
      # no network for the timestamp server: sign without a timestamp
      $r = Set-AuthenticodeSignature -FilePath $file -Certificate $cert -HashAlgorithm SHA256
  }
  ```

  **Be honest about what this buys you:** a self-signed signature proves the files were not changed after signing, but Windows does
  not trust the certificate, so **SmartScreen still warns**. Removing that warning needs a certificate from a trusted authority
  (Azure Trusted Signing, an OV or EV certificate, or SignPath for open-source projects).

- **Releases**: bump the version, run the tests, build both packages with `-Sign`, tag `v0.4.0`, push, then
  `gh release create v0.4.0 <installer> <zip> --latest` with notes written for users. After uploading, the asset sizes (or SHA-256)
  are compared with the local files.

---

## 5. How the project evolved

The commit history shows the order in which things were built. Each step stood on the one before it:

| Commit | What it added | What drove it |
|---|---|---|
| `8375d3d` | Initial import (USB driver, renderer, editor, runner) | The core idea |
| `7b2dca9` | Rename MiniLcd to Glance (with a migration of `%AppData%\MiniLcd`) | Product name; existing users' data had to move with it |
| `f635e48` | Packaging: icon, version, publish script, installer | Making it installable |
| `5c73238` | Fix video playback speed (`-re`) | Bug found by watching the display |
| `5cd2095` | Skip identical frames; document that partial updates do not work | A measurement on the real hardware |
| `7d57f3b` | First-run setup check | Drivers are where most users get stuck |
| `6927fb2` | Starter themes, more premade widgets, `.glance` sharing | An empty canvas is daunting |
| `6e3405c` | `AGENTS.md`, README | Making the project easy to pick up |
| `9c4b821` | Test suite and CI | Locking in behaviour before more features |
| `06e9800` | Tutorial with screenshots; small-window and sensor-filter fixes | User-facing polish |
| `ff4e539` | Optional code signing | Release preparation |
| `ffcaba9` | Custom font files and italic | A user request |
| `525678e` | Scrollable panels; group resize; Group/Ungroup | User reports: "resizing only resizes one item" |
| `89744ed` | Version 0.1.1 | Release |
| `3b14f23` | A full-codebase review with remedial actions | Stepping back before adding more; it found the elevated-environment problem |
| `6f088ae` | The Windows service; the tray app loses its admin rights (0.2.0) | Review finding H6: an elevated process started with the user's environment |
| `d5a9f29` | Fix the deadlock that left the display black | 0.2.0 showed nothing: a UI thread blocked on an `await` (section 4.11) |
| (many) | Hardening: atomic saves, theme input, renderer memory, video frames, sensor feed, UI thread, live lease, pipe owners | One branch per review finding, each with a test that failed first |
| `ac7b5c9` | Core for on-screen outputs and "no LCD" mode | Glance without the USB display |
| `ce9de9c`, `a6f900a` | Desktop widget; screen display | The two on-screen outputs (section 4.9) |
| `55511ed` | Editor redesign | A clearer, native look, with the outputs in the editor (0.3.0) |
| `351152f` | Fix the undo/redo race in the display loop | A rare fault that stopped the display loop (0.3.1) |
| `8acf7c8`, `7ff8263` | Large presets and starter themes; drag a group by its box | Monitors and desktop widgets need bigger designs (0.3.2) |
| `0c8e124` | Move to .NET 10 (LTS) | .NET 8 support ended on 10 Nov 2026 (0.4.0) |

Two of the more instructive debugging stories from this work:

- **The properties panel would not scroll.** It was a `ScrollViewer` subclass. In Avalonia, a subclass does not automatically get the
  base control's template (styles are matched by exact type), so it rendered with no scrollbars and reported an extent of 0. The fix
  is one line: `protected override Type StyleKeyOverride => typeof(ScrollViewer);`. The diagnosis came from logging the extent in
  `LayoutUpdated`, rather than guessing.
- **The sensor filter showed stale or blank rows.** The first version hid and reused `ListBoxItem`s inside a virtualizing list, and
  the list did not reliably refresh them. The fix was to build fresh items for exactly the rows that pass the filter and replace
  `ItemsSource`. It is simpler, and with a few hundred rows it is fast enough. A comment in `SensorBrowser.cs` records why, so nobody
  "optimizes" it back.

---

## 6. Self-review: five ways to improve the code

These are the changes I would make next, roughly in order of value. Each names the place in the code and the reason. The list was
first written for 0.1.1; each item says what has happened to it since.

### 1. Break up `MainWindow.cs` and move editor interaction logic into Core (still open)

`MainWindow.cs` is about 1,480 lines, plus about 590 in `MainWindow.Layout.cs`, which the redesign split out. It still handles
selection, dragging, nudging, resizing, layer reordering, grouping, undo wiring, live push and file I/O. The pure parts moved out
(`GroupOps.DragRect`, `GroupOps.Scaler`, `GroupOps.HitTest`, `LiveSendGate`), which shows the way, but the interaction
*state machine* is still in the window:

```csharp
private void ResizeTo(Point p, bool keepAspect)
{
    var w = _selected!;
    ...
    bool left = _handle is Handle.TopLeft or Handle.Left or Handle.BottomLeft;   // computed, then unused on the group path
    bool top = _handle is Handle.TopLeft or Handle.Top or Handle.TopRight;
    if (_groupScaler is not null) { _groupScaler.Apply(GroupOps.DragRect(r, _handle, px, py, keepAspect, 8)); return; }
```

There are smaller signs of the same strain. The layer-list index mapping `_theme.Widgets[_theme.Widgets.Count - 1 - i]` is repeated
in `GroupSelected` and `UngroupSelected`. A leftover `<summary>` comment above `SelectionBox()` describes a different method.

**Suggestion:** add a `Glance.Core.Editing.EditorSession` (or `CanvasInteraction`) class that owns the selection, the
`Press/Move/Release(point, modifiers)` transitions, the drag members and the scaler. The window would then only translate Avalonia
events into calls on it. Those transitions, the most bug-prone code in the editor, would become unit-testable: "Alt-drag moves one
member", "Shift-corner keeps the aspect ratio", "release commits one undo step".

### 2. Render from immutable snapshots instead of the live, mutable theme (partly done)

`DisplayPusher` still renders `_theme()`, the same object the editor is changing on the UI thread. Since 0.3.1 it copies the page
list safely (`StablePages`, section 4.3), and other races are survived by catching `InvalidOperationException` and skipping the
frame, at most 10 times in a row:

```csharp
catch (InvalidOperationException ex) when (ex is not ObjectDisposedException && ++invalidOps < _timing.InvalidOperationLimit)
```

This only catches the races that happen to throw. A widget whose `X` has been updated but whose `Width` has not yet will render a
torn frame with no exception. **Suggestion:** give the pusher an immutable snapshot. Either publish a deep copy whenever the theme
changes, or reuse the JSON snapshot the editor already builds for undo and `LIVE`, and swap it in with a single `Volatile.Write`. The
tray's `LIVE` path already works this way: it builds its own `Theme` from each snapshot.

While in that loop:

- `FrameConverter.ToRgb565Be` still allocates a new 300 KB array for every frame, which creates Large Object Heap garbage several
  times a second. Converting into one of two reusable buffers (current and last sent) would remove the allocation and keep the comparison.
- *Done:* the loop used `Thread.Sleep` inside `Task.Run`, tying up a thread-pool thread. It now runs as a long-running task and waits
  on the cancellation token's wait handle, so `Stop` wakes it at once.

### 3. Make `Widget.Clone()` and the reflection-based property editor safer (still open)

`Widget.Clone()` uses `MemberwiseClone()`:

```csharp
public Widget Clone()
{
    var c = (Widget)MemberwiseClone();
    c.Id = Guid.NewGuid().ToString("N");
    c.Name = Name + " copy";
    return c;
}
```

`Widget` derives from `ObservableObject`, whose `PropertyChanged` event is a field-like event. `MemberwiseClone` copies its backing
delegate, so **a copy probably starts out with the original's subscribers attached**. The editor's change hooks and any bindings
would then hear the copy's changes as if they came from the original. It also copies `LastBounds`. No visible symptom has been
confirmed, and the only clone test checks the id and position, not subscribers. A test (clone a widget with a subscriber, change the
copy, assert the subscriber is not called) would settle it. The fix is to clone through the JSON serializer (which `ToSnapshot`
already does for whole themes), or to copy the observable properties explicitly.

Related: `PropertiesPanel` refers to `Widget` properties **by name, as strings**, and finds them with reflection. A rename such as
`FontFile` to `FontPath` would compile and then quietly drop a row. **Suggestion:** use `nameof(Widget.FontFile)` everywhere, and add
a test that every row's property name exists on `Widget` with a type the panel can edit.

### 4. Stop swallowing errors silently; add one small logger (partly done)

Logging has grown since 0.1.1, but piece by piece:

- the service writes `%ProgramData%\Glance\service.log`, and repeated lines go through `LogLimiter` (once a minute);
- the tray app writes `%AppData%\Glance\runner.log`;
- the editor writes unhandled errors to `editor.log` (`CrashLog`, `CrashGuard`);
- `VideoSource` now records why ffmpeg stopped instead of swallowing it.

There are still many bare `catch { }` blocks (about a hundred), reasonable at the edges but silent:

```csharp
catch { /* client left or stalled */ }                 // SensorPipeServer.Serve
try { Blit(...); } catch { /* best effort */ }         // Ax206Display.Blank
```

**Suggestion:** one tiny `Glance.Core.Diagnostics.Log` (a level and a category, writing to each process's existing file) instead of
three ways of appending to a file. Keep the `catch` blocks that protect the app, but log what they catch at Debug or Warning level.
Add a "Copy diagnostics" button to the setup check that bundles the setup results with the last lines of each log. `RunnerClient.Send`
returns `null` for "not reachable" and the reply text otherwise, which works; a small result type would make that explicit.

### 5. Version and harden the control-pipe protocol (partly done)

The tray's control protocol is a space-separated text line, and `LIVE` carries the **whole theme JSON as base64 on one line**.
Since 0.1.1, the editor sends everything over one ordered connection (`TrayLink`), sends `LIVE` only when the snapshot changed, one at a
time, and keeps a 5 s lease alive with `LIVE_KEEP` (section 4.8). Both sides build lines only through `ControlCommand`. What is left:

- There is **no version handshake** on the tray's pipe (the service's display pipe has one: `HELLO` with `DisplayWire.Version`). If the
  editor is updated and a tray app from the older version is still running, a new command or a changed theme schema fails as
  `ERR unknown command` or as a JSON error. `LiveSendGate` shows a "restart the tray app" hint when `LIVE` is refused, but that is a guess.
- **No size limit**: `TrayControlServer` reads a line of any length, so a big theme makes a big line, and a buggy client could make
  the tray allocate without bound. The pipe is limited to the current user, so this is robustness, not security, but it is still worth fixing.

**Suggestion:** start each connection with a `HELLO <protocolVersion> <appVersion>` exchange, as the display pipe does, and have the
editor say "please restart the tray app" when versions differ. Cap the line length (for example 8 MB). Move to one JSON message per
line (`{"cmd":"live","folder":...,"theme":{...}}`), which removes the base64 layer and makes adding fields backwards-compatible.

---

*Further reading in this repository:* [`docs/PROTOCOL.md`](PROTOCOL.md) for the display protocol and measured limits,
[`docs/TUTORIAL.md`](TUTORIAL.md) for the user guide, and [`AGENTS.md`](../AGENTS.md) for build commands, conventions and the known
gaps. The design notes and per-change reviews that this walkthrough draws on are no longer in the tree;
find them in git history with `git log --all -- docs/design docs/reviews docs/walkthroughs`.
