using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Glance.App.Ui;
using Glance.Core.Presets;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.App.Views;

/// <summary>Premade widgets bound to this PC's sensors. Pick a style and colour, then add them to the screen in one click.</summary>
public sealed class GalleryWindow : Window
{
    private static readonly (string name, string argb)[] Accents =
    {
        ("Blue", "#FF40C4FF"), ("Green", "#FF34D399"), ("Orange", "#FFFF9F43"), ("Purple", "#FFA78BFA"),
        ("Pink", "#FFF472B6"), ("Red", "#FFFF6B6B"), ("White", "#FFFFFFFF"),
    };

    /// <summary>Width of a one-column card.</summary>
    private const double CardWidth = 300;

    private readonly ISensorSource _sensors;
    private readonly Action<WidgetPreset, PresetOptions> _onAdd;
    private readonly WrapPanel _cards = new() { Margin = new Thickness(2) };
    private readonly WrapPanel _accentPanel = new();
    private readonly WrapPanel _categoryPanel = new();
    private readonly ComboBox _panelStyle = new() { ItemsSource = Enum.GetValues<PanelStyle>(), SelectedItem = PanelStyle.Glass, MinWidth = 110 };
    private string _accent = Accents[0].argb;
    private string? _category;

    public GalleryWindow(ISensorSource sensors, Action<WidgetPreset, PresetOptions> onAdd)
    {
        _sensors = sensors; _onAdd = onAdd;
        Title = "More widgets";
        Width = 1040; Height = 740; MinWidth = 700; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        BuildAccentChips();
        BuildCategoryChips();
        _panelStyle.SelectionChanged += (_, _) => Rebuild();

        var title = Kit.Text("More widgets", "title");
        var subtitle = Kit.Text("Ready-made widgets wired to this PC's sensors. Add as many as you like, then fine-tune them in the editor.", "hint");
        subtitle.Margin = new Thickness(0, Tokens.S1, 0, Tokens.S4);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S5, Margin = new Thickness(0, 0, 0, Tokens.S3) };
        options.Children.Add(Labeled("Accent", _accentPanel));
        options.Children.Add(Labeled("Card style", _panelStyle));
        var cats = Labeled("Show", _categoryPanel);

        var scroll = new ScrollViewer { Content = _cards, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        var dock = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(subtitle, Dock.Top); DockPanel.SetDock(options, Dock.Top); DockPanel.SetDock(cats, Dock.Top);
        dock.Children.Add(title); dock.Children.Add(subtitle); dock.Children.Add(options); dock.Children.Add(cats);
        cats.Margin = new Thickness(0, 0, 0, Tokens.S4);
        dock.Children.Add(scroll);
        Content = dock;

        Rebuild();
    }

    private static Control Labeled(string label, Control c)
    {
        var cap = Kit.Text(label, "secondary");
        cap.VerticalAlignment = VerticalAlignment.Center;
        cap.Margin = new Thickness(0, 0, Tokens.S3, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { cap, c } };
    }

    private void BuildAccentChips()
    {
        _accentPanel.Children.Clear();
        foreach (var (name, argb) in Accents)
        {
            var color = Color.Parse(argb);
            bool selected = argb == _accent;
            var chip = new Button
            {
                Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(color), BorderThickness = new Thickness(2),
            };
            if (selected) chip.Res(Button.BorderBrushProperty, "Glance.Text1"); else chip.BorderBrush = Brushes.Transparent;
            Avalonia.Automation.AutomationProperties.SetName(chip, name + (selected ? ", chosen" : ""));
            ToolTip.SetTip(chip, name);
            chip.Click += (_, _) => { _accent = argb; BuildAccentChips(); Rebuild(); };
            _accentPanel.Children.Add(chip);
        }
    }

    private void BuildCategoryChips()
    {
        _categoryPanel.Children.Clear();
        var all = new List<ToggleButton>();
        ToggleButton Chip(string text, string? value)
        {
            var chip = new ToggleButton { Content = text, IsChecked = _category == value, Margin = new Thickness(0, 0, Tokens.S1, 0) };
            chip.Classes.Add("chip");
            chip.Click += (_, _) => { foreach (var c in all) c.IsChecked = ReferenceEquals(c, chip); _category = value; Rebuild(); };
            all.Add(chip); _categoryPanel.Children.Add(chip);
            return chip;
        }
        Chip("All", null);
        foreach (var c in PresetLibrary.Categories) Chip(c, c);
    }

    private void Rebuild()
    {
        _cards.Children.Clear();
        var snapshot = _sensors.Snapshot;
        var options = new PresetOptions(_accent, _panelStyle.SelectedItem is PanelStyle s ? s : PanelStyle.Glass);
        using var renderer = new ThemeRenderer();

        foreach (var preset in PresetLibrary.All.Where(p => _category is null || p.Category == _category))
        {
            var result = preset.Build(snapshot, options);
            _cards.Children.Add(MakeCard(preset, result, options, renderer));
        }
    }

    private Control MakeCard(WidgetPreset preset, PresetResult result, PresetOptions options, ThemeRenderer renderer)
    {
        // shown at real size, but scaled down (never up) when a widget is wider than the card; large presets get a card half a
        // row or a whole row wide (PreviewSizing) so they keep a readable size instead of shrinking into a one-column card
        int span = PreviewSizing.GallerySpan(result.Width);
        var image = new Image { Source = Thumbnail(result, renderer), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center };
        // shown on a plain dark screen, the way the widgets look on a display
        var stage = new Border { Child = image, CornerRadius = new CornerRadius(Tokens.RadiusControl), Padding = new Thickness(Tokens.S3), ClipToBounds = true };
        if (span == 1) stage.Height = 190;
        else { stage.MinHeight = 190; stage.MaxHeight = 360; }
        stage.Res(Border.BackgroundProperty, "Glance.Bezel");
        var name = Kit.Text(preset.Name, "section");
        name.Margin = new Thickness(0, Tokens.S3, 0, 2);
        var desc = Kit.Text(preset.Description, "hint");
        desc.Margin = new Thickness(0, 0, 0, Tokens.S3);
        var add = Kit.Button("Add to screen", () => { }, Glyphs.Add, accent: true);
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        add.HorizontalContentAlignment = HorizontalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(add, "Add " + preset.Name);
        add.Click += async (_, _) =>
        {
            _onAdd(preset, options);
            var original = add.Content;
            add.Content = "Added. Click to add another";
            await Task.Delay(1500);
            add.Content = original;
        };

        var stack = new StackPanel { Children = { stage, name, desc } };
        if (result.Missing.Count > 0)
        {
            var missing = Kit.Text("No sensor found for: " + string.Join(", ", result.Missing) + ". You can assign one after adding.", "caption");
            missing.TextWrapping = TextWrapping.Wrap;
            missing.Margin = new Thickness(0, 0, 0, Tokens.S3);
            missing.Res(TextBlock.ForegroundProperty, "Glance.Warn");
            stack.Children.Add(missing);
        }
        stack.Children.Add(add);

        var card = Kit.Surface(stack, Tokens.S3);
        // a three-column card takes what the window has room for (MaxWidth), so a narrow window shrinks it instead of cutting it off
        if (span < 3) card.Width = PreviewSizing.GalleryCardWidth(result.Width, CardWidth, Tokens.S3);
        else card.MaxWidth = PreviewSizing.GalleryCardWidth(result.Width, CardWidth, Tokens.S3);
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 0, Tokens.S3, Tokens.S3);
        return card;
    }

    /// <summary>Renders the preset with this PC's current values (graphs get a pre-filled history) into an Avalonia bitmap.</summary>
    private Bitmap Thumbnail(PresetResult result, ThemeRenderer renderer)
    {
        var theme = new Theme { Width = (int)Math.Ceiling(result.Width), Height = (int)Math.Ceiling(result.Height), BackgroundColor = "#00000000" };
        foreach (var w in result.Widgets) theme.Widgets.Add(w);
        renderer.SeedGraphHistory(theme.ActivePage, _sensors);

        using var bmp = new SKBitmap(new SKImageInfo(theme.Width, theme.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        renderer.Render(canvas, theme, _sensors);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return new Bitmap(new MemoryStream(data.ToArray()));
    }
}
