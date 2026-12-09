using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Glance.App.Ui;
using Glance.Core.Presets;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.App.Views;

/// <summary>"New theme": pick a starter layout, an accent colour and a card style. Previews use this PC's real sensor values.</summary>
public sealed class TemplatesWindow : Window
{
    private static readonly (string name, string argb)[] Accents =
    {
        ("Blue", "#FF40C4FF"), ("Green", "#FF34D399"), ("Orange", "#FFFF9F43"), ("Purple", "#FFA78BFA"),
        ("Pink", "#FFF472B6"), ("Red", "#FFFF6B6B"), ("White", "#FFFFFFFF"),
    };

    private readonly ISensorSource _sensors;
    private readonly Action<ThemeTemplate, PresetOptions> _onPick;
    private readonly StackPanel _cards = new() { Margin = new Thickness(2) };   // one heading and one wrap panel of cards per group
    private readonly WrapPanel _accentPanel = new();
    private readonly ComboBox _panelStyle = new() { ItemsSource = Enum.GetValues<PanelStyle>(), SelectedItem = PanelStyle.Glass, MinWidth = 110 };
    private string _accent = Accents[0].argb;

    public TemplatesWindow(ISensorSource sensors, Action<ThemeTemplate, PresetOptions> onPick)
    {
        _sensors = sensors; _onPick = onPick;
        Title = "New theme";
        Width = 1090; Height = 760; MinWidth = 700; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        BuildAccentChips();
        _panelStyle.SelectionChanged += (_, _) => Rebuild();

        var title = Kit.Text("New theme", "title");
        var subtitle = Kit.Text("Start from a ready-made layout wired to this PC's sensors, then change anything you like. Your current theme is not touched until you save over it.", "hint");
        subtitle.Margin = new Thickness(0, Tokens.S1, 0, Tokens.S4);

        Control Labeled(string label, Control c)
        {
            var cap = Kit.Text(label, "secondary");
            cap.VerticalAlignment = VerticalAlignment.Center;
            cap.Margin = new Thickness(0, 0, Tokens.S3, 0);
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { cap, c } };
        }
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S5, Margin = new Thickness(0, 0, 0, Tokens.S4) };
        options.Children.Add(Labeled("Accent", _accentPanel));
        options.Children.Add(Labeled("Card style", _panelStyle));

        var cancel = Kit.DialogButtons(Kit.Button("Cancel", Close));
        cancel.Margin = new Thickness(0, Tokens.S3, 0, 0);

        var dock = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(subtitle, Dock.Top); DockPanel.SetDock(options, Dock.Top); DockPanel.SetDock(cancel, Dock.Bottom);
        dock.Children.Add(title); dock.Children.Add(subtitle); dock.Children.Add(options); dock.Children.Add(cancel);
        dock.Children.Add(new ScrollViewer { Content = _cards, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = dock;
        Rebuild();
    }

    private void BuildAccentChips()
    {
        _accentPanel.Children.Clear();
        foreach (var (name, argb) in Accents)
        {
            bool selected = argb == _accent;
            var chip = new Button
            {
                Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.Parse(argb)), BorderThickness = new Thickness(2),
            };
            if (selected) chip.Res(Button.BorderBrushProperty, "Glance.Text1"); else chip.BorderBrush = Brushes.Transparent;
            Avalonia.Automation.AutomationProperties.SetName(chip, name + (selected ? ", chosen" : ""));
            ToolTip.SetTip(chip, name);
            chip.Click += (_, _) => { _accent = argb; BuildAccentChips(); Rebuild(); };
            _accentPanel.Children.Add(chip);
        }
    }

    private void Rebuild()
    {
        _cards.Children.Clear();
        var options = new PresetOptions(_accent, _panelStyle.SelectedItem is PanelStyle s ? s : PanelStyle.Glass);
        using var renderer = new ThemeRenderer();
        // two groups: the Glance display's own size first, then monitors and desktop widgets
        var built = ThemeTemplates.All.Select(t => (template: t, theme: t.Build(_sensors.Snapshot, options))).ToList();
        foreach (var group in built.GroupBy(b => PreviewSizing.IsDisplaySize(b.theme.Width, b.theme.Height)).OrderByDescending(g => g.Key))
        {
            var heading = Kit.Text(group.Key ? "For the Glance display" : "For monitors and desktop widgets", "section");
            heading.Margin = new Thickness(0, _cards.Children.Count == 0 ? 0 : Tokens.S4, 0, Tokens.S3);
            _cards.Children.Add(heading);
            var row = new WrapPanel();
            foreach (var (template, theme) in group) row.Children.Add(MakeCard(template, theme, options, renderer));
            _cards.Children.Add(row);
        }
    }

    /// <summary>Width of a one-column card, and the preview inside it.</summary>
    private const double CardWidth = 324, PreviewWidth = 300, PreviewHeight = 200;

    private Control MakeCard(ThemeTemplate template, Theme theme, PresetOptions options, ThemeRenderer renderer)
    {
        // monitor-sized themes get a card two or three columns wide, and a tall one a taller preview, so they are not shown tiny
        int span = PreviewSizing.TemplateSpan(theme.Width, theme.Height);
        var (boxW, boxH) = PreviewSizing.TemplatePreview(theme.Width, theme.Height, CardWidth, Tokens.S3, CardWidth - PreviewWidth, PreviewHeight);
        var image = new Image { Source = Thumbnail(theme, renderer, boxW, boxH), MaxWidth = boxW, Height = boxH, Stretch = Stretch.Uniform };
        var stage = new Border { Child = image, CornerRadius = new CornerRadius(Tokens.RadiusControl), ClipToBounds = true, Background = Brushes.Black };
        var name = Kit.Text(template.Name, "section");
        var pages = Kit.Text(PreviewSizing.TemplateCaption(theme.Width, theme.Height, theme.Pages.Count), "caption");
        var head = new DockPanel { Margin = new Thickness(0, Tokens.S3, 0, 2) };
        DockPanel.SetDock(pages, Dock.Right);
        head.Children.Add(pages); head.Children.Add(name);
        var desc = Kit.Text(template.Description, "hint");
        desc.Margin = new Thickness(0, 0, 0, Tokens.S3);
        desc.MinHeight = 32;
        var use = Kit.Button("Use this theme", () => { _onPick(template, options); Close(); }, accent: true);
        use.HorizontalAlignment = HorizontalAlignment.Stretch;
        use.HorizontalContentAlignment = HorizontalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(use, "Use " + template.Name);

        var card = Kit.Surface(new StackPanel { Children = { stage, head, desc, use } }, Tokens.S3);
        if (span < 3) card.Width = PreviewSizing.SpanWidth(span, CardWidth, Tokens.S3);
        else card.MaxWidth = PreviewSizing.SpanWidth(span, CardWidth, Tokens.S3);   // a narrow window shrinks it rather than cutting it off
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 0, Tokens.S3, Tokens.S3);
        return card;
    }

    /// <summary>
    /// The theme drawn at the size of its preview box (times the window's scaling), not at its own size: a 1920 x 1080 theme drawn
    /// whole and PNG-encoded on every accent click cost about 90 ms on the UI thread.
    /// </summary>
    private Bitmap Thumbnail(Theme theme, ThemeRenderer renderer, double boxW, double boxH)
    {
        renderer.SeedGraphHistory(theme.Pages[0], _sensors);
        double scale = Math.Min(1, Math.Min(boxW / theme.Width, boxH / theme.Height) * Math.Max(1, RenderScaling));
        int w = Math.Max(1, (int)Math.Round(theme.Width * scale)), h = Math.Max(1, (int)Math.Round(theme.Height * scale));
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Scale((float)(w / (double)theme.Width), (float)(h / (double)theme.Height));
        for (int i = 0; i < 2; i++) renderer.Render(canvas, theme, _sensors, null, theme.Pages[0]);   // twice: the first pass measures text
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return new Bitmap(new MemoryStream(data.ToArray()));
    }
}
