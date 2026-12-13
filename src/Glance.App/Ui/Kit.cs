using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Glance.Core.Outputs;
using Glance.Core.Themes;

namespace Glance.App.Ui;

/// <summary>
/// Sizes and spacing of the editor (colours, type and radii live in <c>App.axaml</c>). Spacing is a 4 px grid; radii are
/// 4 for controls and 8 for flyouts, dialogs and the stage frame.
/// </summary>
public static class Tokens
{
    public const double S1 = 4, S2 = 8, S3 = 12, S4 = 16, S5 = 24;
    public const double RadiusControl = 4, RadiusPanel = 8;
    public const double LeftColumn = 236, RightColumn = 340;
    public const double RowLabel = 96;   // label column of the inspector's rows
}

/// <summary>Segoe Fluent Icons code points (Windows 11; Segoe MDL2 Assets on Windows 10 has the same ones).</summary>
public static class Glyphs
{
    public const string
        Add = "", Text = "", Sensor = "", Clock = "", Gauge = "", Graph = "", Image = "",
        Panel = "", Gallery = "", Layers = "", Up = "", Down = "", Duplicate = "", Delete = "",
        Group = "", Ungroup = "", Hidden = "", Undo = "", Redo = "", Save = "", Open = "",
        Export = "", Import = "", New = "", Usb = "", Widget = "", FullScreen = "",
        Window = "", More = "", ChevronDown = "", Info = "", Warning = "", Help = "",
        Setup = "", Service = "", Brightness = "", Power = "", Live = "", Rename = "",
        Monitor = "", Lock = "", ChevronRight = "\uE76C";
}

public static class Kit
{
    /// <summary>A text block with the given style classes from <c>App.axaml</c> (title, subtitle, section, secondary, caption, hint).</summary>
    public static TextBlock Text(string text, params string[] classes)
    {
        var t = new TextBlock { Text = text };
        foreach (var c in classes) t.Classes.Add(c);
        return t;
    }

    /// <summary>A Segoe Fluent Icons glyph.</summary>
    public static TextBlock Glyph(string glyph, double size = 16)
    {
        var t = new TextBlock { Text = glyph, FontSize = size };
        t.Classes.Add("glyph");
        return t;
    }

    /// <summary>The icon of a widget type (the Add list, the layer list and the inspector's title).</summary>
    public static Control KindIcon(WidgetKind kind, double size = 16)
    {
        if (kind == WidgetKind.Bar)   // no bar glyph in the font: a small drawn bar in the text colour
        {
            var track = new Border
            {
                Width = size, Height = Math.Round(size * 0.45), CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(2),
            };
            var fill = new Border { CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Round(size * 0.5) };
            track.Bind(Border.BorderBrushProperty, track.GetResourceObservable("Glance.Text1"));
            fill.Bind(Border.BackgroundProperty, fill.GetResourceObservable("Glance.Text1"));
            track.Child = fill;
            return new Border { Width = size + 2, Height = size + 2, Child = track };
        }
        return Glyph(KindGlyph(kind), size);
    }

    public static string KindGlyph(WidgetKind kind) => kind switch
    {
        WidgetKind.Text => Glyphs.Text,
        WidgetKind.Sensor => Glyphs.Sensor,
        WidgetKind.Clock => Glyphs.Clock,
        WidgetKind.Gauge => Glyphs.Gauge,
        WidgetKind.Graph => Glyphs.Graph,
        WidgetKind.Image => Glyphs.Image,
        WidgetKind.Panel => Glyphs.Panel,
        _ => Glyphs.Panel,
    };

    /// <summary>What the user calls a widget type.</summary>
    public static string KindName(WidgetKind kind) => kind switch
    {
        WidgetKind.Sensor => "Sensor value",
        WidgetKind.Image => "Picture or video",
        WidgetKind.Panel => "Panel",
        _ => kind.ToString(),
    };

    /// <summary>The short name on the Add buttons (two columns in a narrow panel; the tooltip says more).</summary>
    public static string KindShortName(WidgetKind kind) => kind == WidgetKind.Image ? "Picture" : kind == WidgetKind.Sensor ? "Sensor" : KindName(kind);

    /// <summary>One line about a widget type (tooltips of the Add list, the inspector's subtitle).</summary>
    public static string KindHint(WidgetKind kind) => kind switch
    {
        WidgetKind.Text => "Fixed text, such as a label or a title.",
        WidgetKind.Sensor => "A live reading, such as a temperature or a fan speed.",
        WidgetKind.Clock => "The time or date, in a format you choose.",
        WidgetKind.Bar => "A bar that fills with a sensor's value.",
        WidgetKind.Gauge => "A round dial for a sensor's value.",
        WidgetKind.Graph => "A sensor's history as a line.",
        WidgetKind.Image => "A picture, animated GIF or video.",
        WidgetKind.Panel => "A coloured box to group other widgets.",
        _ => "",
    };

    /// <summary>An icon-only button. The tooltip says what it does; it is also the name screen readers read.</summary>
    public static Button IconButton(string glyph, string tip, Action click, double size = 16)
    {
        var b = new Button { Content = Glyph(glyph, size) };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A quiet row button: an icon and a label, left aligned (the Add list, menus in flyouts).</summary>
    public static Button QuietButton(Control icon, string text, string? tip, Action click)
    {
        icon.Width = Math.Max(icon.Width is double.NaN ? 0 : icon.Width, 20);
        var b = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { icon, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } },
        };
        b.Classes.Add("quiet");
        if (tip is not null) ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A plain button with text (and an optional icon before it).</summary>
    public static Button Button(string text, Action click, string? glyph = null, bool accent = false)
    {
        object content = glyph is null ? text
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Glyph(glyph, 14), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } };
        var b = new Button { Content = content };
        if (accent) b.Classes.Add("accent");
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A 1 px line in the divider colour.</summary>
    public static Border Divider(bool vertical = false)
    {
        var d = vertical ? new Border { Width = 1 } : new Border { Height = 1 };
        d.Classes.Add("divider");
        return d;
    }

    /// <summary>Binds a property to a resource of <c>App.axaml</c>, so it follows light and dark mode.</summary>
    public static T Res<T>(this T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }

    /// <summary>A small round state marker, coloured by the tone (on, waiting, problem, off).</summary>
    public static Ellipse Dot(double size = 8) => new() { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

    public static void SetTone(Ellipse dot, OutputTone tone) => dot.Res(Shape.FillProperty, ToneKey(tone));

    /// <summary>A raised surface (a list row, a group in a dialog): told apart by its tone, not by a border or a shadow.</summary>
    public static Border Surface(Control child, double padding = Tokens.S4)
    {
        var b = new Border { Child = child, Padding = new Thickness(padding) };
        b.Classes.Add("raised");
        return b;
    }

    /// <summary>Buttons at the bottom right of a dialog, the main one last.</summary>
    public static StackPanel DialogButtons(params Control[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S2, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }

    /// <summary>The colour key of a status: Ok, Warn, Error or Idle (App.axaml, light and dark).</summary>
    public static string ToneKey(OutputTone tone) => tone switch
    {
        OutputTone.On => "Glance.Ok",
        OutputTone.Problem => "Glance.Error",
        OutputTone.Waiting => "Glance.Warn",
        _ => "Glance.Idle",
    };

    /// <summary>A labelled row: label on the left (fixed width), control on the right.</summary>
    public static Grid Row(string label, Control editor, double labelWidth = Tokens.RowLabel)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions($"{labelWidth},*") };
        var l = Text(label, "secondary");
        l.VerticalAlignment = VerticalAlignment.Center;
        l.TextWrapping = TextWrapping.Wrap;
        g.Children.Add(l);
        Grid.SetColumn(editor, 1);
        g.Children.Add(editor);
        return g;
    }
}
