using System.Text.RegularExpressions;
using Glance.Core.Themes;

namespace Glance.Tests;

/// <summary>
/// The editor's colour picker used to store Avalonia's <c>Color.ToString()</c>, which writes a colour *name*
/// ("White", "Red") for named colours at full alpha. The renderer only read hex, so it fell back: a white
/// background turned black. Themes saved that way must render as meant, and the editor must write hex.
/// </summary>
public class NamedColourTests
{
    [Fact]
    public void A_background_saved_as_a_colour_name_renders_in_that_colour()
    {
        var t = Fake.Canvas();
        t.BackgroundColor = "White";
        using var bmp = Fake.Render(t, null);
        Assert.True(Fake.Near(bmp.GetPixel(50, 50), 255, 255, 255), $"expected white, got {bmp.GetPixel(50, 50)}");
    }

    [Fact]
    public void Colour_names_are_read_whatever_their_case()
    {
        var t = Fake.Canvas();
        t.BackgroundColor = "wHITE";
        using var bmp = Fake.Render(t, null);
        Assert.True(Fake.Near(bmp.GetPixel(50, 50), 255, 255, 255), $"expected white, got {bmp.GetPixel(50, 50)}");
    }

    [Fact]
    public void A_widget_colour_saved_as_a_name_renders_in_that_colour()
    {
        var t = Fake.Canvas();
        t.Widgets.Add(new Widget { Kind = WidgetKind.Panel, X = 10, Y = 10, Width = 80, Height = 80, Color = "Red", CornerRadius = 0 });
        using var bmp = Fake.Render(t, null);
        Assert.True(Fake.Near(bmp.GetPixel(50, 50), 255, 0, 0), $"expected red, got {bmp.GetPixel(50, 50)}");
    }

    [Fact]
    public void A_threshold_colour_saved_as_a_name_renders_in_that_colour()
    {
        var t = Fake.Canvas();
        t.Widgets.Add(new Widget
        {
            Kind = WidgetKind.Bar, X = 0, Y = 40, Width = 100, Height = 20, SensorId = "v", Min = 0, Max = 100, CornerRadius = 0,
            Color = "#FF00FF00", BackColor = "#FF404040", WarnAt = 50, WarnColor = "Blue",
        });
        var src = new FakeSource(new[] { new Glance.Core.Sensors.SensorInfo("v", "hw", "v", "Load", 80, "%") });
        using var bmp = Fake.Render(t, src);
        Assert.True(Fake.Near(bmp.GetPixel(20, 50), 0, 0, 255), $"expected blue, got {bmp.GetPixel(20, 50)}");
    }

    [Fact]
    public void Unreadable_colour_text_still_falls_back()
    {
        var t = Fake.Canvas();
        t.BackgroundColor = "not a colour";
        using var bmp = Fake.Render(t, null);
        Assert.True(Fake.Near(bmp.GetPixel(50, 50), 0, 0, 0));
    }

    [Theory]
    [InlineData("White", 0xFF, 0xFF, 0xFF, 0xFF)]
    [InlineData("red", 0xFF, 0xFF, 0x00, 0x00)]
    [InlineData("BLACK", 0xFF, 0x00, 0x00, 0x00)]
    [InlineData("CornflowerBlue", 0xFF, 0x64, 0x95, 0xED)]
    [InlineData(" Lime ", 0xFF, 0x00, 0xFF, 0x00)]
    [InlineData("Transparent", 0x00, 0xFF, 0xFF, 0xFF)]
    [InlineData("DarkSeaGreen", 0xFF, 0x8F, 0xBC, 0x8F)]   // Avalonia/CSS value, not SkiaSharp's #8FBC8B
    [InlineData("#FF8800", 0xFF, 0xFF, 0x88, 0x00)]
    [InlineData("#80FF8800", 0x80, 0xFF, 0x88, 0x00)]
    [InlineData("#feffffff", 0xFE, 0xFF, 0xFF, 0xFF)]
    public void ColorText_reads_names_and_hex(string text, byte a, byte r, byte g, byte b)
    {
        Assert.True(ColorText.TryParse(text, out var c));
        Assert.Equal(new SkiaSharp.SKColor(r, g, b, a), c);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a colour")]
    [InlineData("Empty")]          // an SKColors field, but no colour name
    [InlineData("#GG0000")]
    [InlineData("#12345")]
    [InlineData("FF0000 junk")]
    public void ColorText_refuses_junk(string? text)
    {
        Assert.False(ColorText.TryParse(text, out _));
        Assert.Equal(SkiaSharp.SKColors.Magenta, ColorText.Parse(text, SkiaSharp.SKColors.Magenta));
    }

    [Theory]
    [InlineData(0xFF, 0xFF, 0xFF, 0xFF, "#FFFFFFFF")]
    [InlineData(0xFF, 0xFF, 0x00, 0x00, "#FFFF0000")]
    [InlineData(0x00, 0x00, 0x00, 0x00, "#00000000")]
    [InlineData(0x0A, 0x1B, 0x2C, 0x3D, "#0A1B2C3D")]
    public void ColorText_ToHex_always_writes_eight_hex_digits_and_reads_back(byte a, byte r, byte g, byte b, string expected)
    {
        var hex = ColorText.ToHex(a, r, g, b);
        Assert.Equal(expected, hex);
        Assert.Matches("^#[0-9A-F]{8}$", hex);
        Assert.True(ColorText.TryParse(hex, out var c));
        Assert.Equal(new SkiaSharp.SKColor(r, g, b, a), c);
    }

    [Fact]
    public void ColorText_ToHex_round_trips_every_alpha_and_channel_value()
    {
        for (int v = 0; v <= 255; v++)
        {
            var x = (byte)v;
            Assert.True(ColorText.TryParse(ColorText.ToHex(x, (byte)(255 - v), x, (byte)(v ^ 0x5A)), out var c));
            Assert.Equal(new SkiaSharp.SKColor((byte)(255 - v), x, (byte)(v ^ 0x5A), x), c);
        }
    }

    [Fact]
    public void The_editor_never_turns_a_picked_colour_into_text_with_ToString()
    {
        // Avalonia's Color.ToString() writes "White" for #FFFFFFFF. Colour text in a theme goes through ColorText.ToHex.
        var app = Path.Combine(SourceRoot(), "Glance.App");
        var hits = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, line, i)))
            .Where(x => Regex.IsMatch(x.line, @"(\.Color|\bColors\.\w+)\.ToString\(|\{[\w.]*\.Color\}|Convert\.ToString\([\w.]*\.Color\)"))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        Assert.True(hits.Count == 0, "A colour turned into text without ColorText.ToHex: " + string.Join(", ", hits));

        // And every value the colour row writes into the theme is ColorText.ToHex(...) (review N1).
        var panel = File.ReadAllText(Path.Combine(app, "Views", "PropertiesPanel.cs"));
        var row = Regex.Match(panel, @"void ColorRow\(.*?\n    \}", RegexOptions.Singleline);
        Assert.True(row.Success, "ColorRow not found in PropertiesPanel.cs");
        var writes = Regex.Matches(row.Value, @"Set\(prop,\s*(?<value>[^;]*)\);").Select(m => m.Groups["value"].Value.Trim()).ToList();
        Assert.NotEmpty(writes);
        Assert.All(writes, v => Assert.StartsWith("ColorText.ToHex(", v));
    }

    private static string SourceRoot()
    {
        for (var d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Glance.sln"))) return d;
        throw new DirectoryNotFoundException("Glance.sln not found above " + AppContext.BaseDirectory);
    }
}
