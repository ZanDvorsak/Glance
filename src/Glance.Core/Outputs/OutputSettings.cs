using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glance.Core.Outputs;

/// <summary>
/// Where the theme is shown: the USB display, a desktop widget and a screen display (settings.json <c>Outputs</c>).
/// Every property has a default, so a settings file from before outputs existed loads as "USB display on, nothing else".
/// A <c>null</c> in the file reads as the default too, never as a null object.
/// </summary>
public sealed class OutputSettings
{
    private WidgetOutputSettings _widget = new();
    private ScreenOutputSettings _screen = new();

    /// <summary>Drive the USB display. False for people without one: no driver check nags them, and the tray app never opens USB.</summary>
    public bool LcdEnabled { get; set; } = true;

    public WidgetOutputSettings Widget { get => _widget; set => _widget = value ?? new(); }

    public ScreenOutputSettings Screen { get => _screen; set => _screen = value ?? new(); }
}

/// <summary>How a desktop widget window is layered among other windows.</summary>
[JsonConverter(typeof(LenientEnumConverter<WidgetLayer>))]
public enum WidgetLayer
{
    /// <summary>Kept below normal windows, on the desktop (re-asserted with <c>SetWindowPos(HWND_BOTTOM)</c>).</summary>
    Desktop,
    /// <summary>An ordinary window.</summary>
    Normal,
    /// <summary>Always on top of other windows.</summary>
    TopMost,
}

/// <summary>How the screen display is shown.</summary>
[JsonConverter(typeof(LenientEnumConverter<ScreenMode>))]
public enum ScreenMode
{
    Off,
    /// <summary>Borderless, covering a whole monitor.</summary>
    FullScreen,
    /// <summary>A resizable window.</summary>
    Window,
}

public sealed class WidgetOutputSettings
{
    private WidgetPlacement _placement = new();

    public bool Enabled { get; set; }
    public WidgetLayer Layer { get; set; } = WidgetLayer.Desktop;
    /// <summary>Mouse clicks go through the widget to what is below it.</summary>
    public bool ClickThrough { get; set; }
    public WidgetPlacement Placement { get => _placement; set => _placement = value ?? new(); }
}

/// <summary>
/// Where the widget sits: an offset from the top-left corner of a monitor (its bounds), and that monitor's device name
/// (for example <c>\\.\DISPLAY2</c>). Relative, so a monitor that moves in the Windows layout takes the widget with it;
/// see <see cref="MonitorMath.Resolve"/>.
/// </summary>
public sealed record WidgetPlacement
{
    private double _scale = 1.0;

    /// <summary>The monitor's device name; null means the primary monitor.</summary>
    public string? MonitorId { get; set; }
    /// <summary>Pixels from the monitor's left edge (its bounds, not its work area).</summary>
    public int X { get; set; }
    /// <summary>Pixels from the monitor's top edge.</summary>
    public int Y { get; set; }
    /// <summary>Size of the widget relative to the theme's pixel size. Anything that is not a sane positive number reads as 1.</summary>
    public double Scale { get => _scale; set => _scale = NormalizeScale(value); }

    public const double MinScale = 0.1, MaxScale = 10;

    public static double NormalizeScale(double value) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, MinScale, MaxScale) : 1.0;
}

public sealed class ScreenOutputSettings
{
    public ScreenMode Mode { get; set; } = ScreenMode.Off;
    /// <summary>The monitor's device name; null means the primary monitor.</summary>
    public string? MonitorId { get; set; }
    /// <summary>Start the screen display when the user signs in (with the tray app).</summary>
    public bool StartAtSignIn { get; set; } = true;
    /// <summary>For <see cref="ScreenMode.Window"/>: the window's last size and place, relative to <see cref="MonitorId"/>'s top-left; null = not placed yet.</summary>
    public PixelRect? WindowBounds { get; set; }
}

/// <summary>A rectangle in physical pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>
/// Reads an enum from a string (any case) or a defined number, and writes it as a string. Anything else (a name from a
/// newer version, a comma list, a wrong type) reads as the enum's first value instead of failing the whole settings file.
/// Only enums are lenient: a wrong type for a bool or a number (<c>"LcdEnabled": "no"</c>) still makes the file WrongContent.
/// </summary>
public sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                var text = reader.GetString();
                // a comma list ("Desktop, TopMost") would parse as the two values or-ed together: not a value of its own
                return text is not null && !text.Contains(',') && !int.TryParse(text, out _)
                    && Enum.TryParse<T>(text, ignoreCase: true, out var named) && Enum.IsDefined(named) ? named : default;
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var n) && Enum.IsDefined(typeof(T), n) ? (T)Enum.ToObject(typeof(T), n) : default;
            default:
                reader.Skip();   // an object or array where a name belongs: skip all of it
                return default;
        }
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
