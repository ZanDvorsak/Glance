using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Glance.App.Ui;
using Glance.Core.Presets;
using Glance.Core.Sensors;
using Glance.Core.Themes;
using SkiaSharp;

namespace Glance.App.Views;

/// <summary>Premade widgets bound to this PC's sensors. Pick a style and colour, then add them to the screen in one click.</summary>
public sealed class GalleryWindow : Window
{
    // The accent last chosen here and the last custom colour, kept while the editor runs (not saved in settings.json):
    // the window opens again with the same colour, and a custom colour stays one click away after picking a swatch.
    private static readonly AccentChoice s_accent = new();

    /// <summary>Width of a one-column card.</summary>
    private const double CardWidth = 300;

    private readonly ISensorSource _sensors;
    private readonly Action<WidgetPreset, PresetOptions> _onAdd;
    private readonly WrapPanel _cards = new() { Margin = new Thickness(2) };
    private readonly WrapPanel _accentPanel = new();
    private readonly WrapPanel _categoryPanel = new();
    private readonly ComboBox _panelStyle = new() { ItemsSource = Enum.GetValues<PanelStyle>(), SelectedItem = PanelStyle.Glass, MinWidth = 110 };
    private readonly List<(Button chip, AccentSwatch swatch)> _chips = new();
    /// <summary>The same colour picker as the properties panel's colour rows (spectrum, palette, hex), opaque only.</summary>
    private readonly ColorPicker _customPicker = new() { IsAlphaEnabled = false, IsAlphaVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _customRing = new()
    {
        BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(Tokens.RadiusControl + 3), Padding = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
    };
    /// <summary>The picker's own drop-down button (from its template): the control screen readers and tooltips see.</summary>
    private Button? _customButton;
    private readonly TextBlock _accentNote = Kit.Text("", "hint");
    /// <summary>Coalesces the picker's colour changes (a drag across the spectrum sends many) into a few preview redraws a second.</summary>
    private readonly DispatcherTimer _recolour = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _syncingPicker;
    private string? _category;
    /// <summary>The preview images on show, so a rebuild (several a second while a custom colour is dragged) frees their bitmaps.</summary>
    private readonly List<Image> _thumbnails = new();


    public GalleryWindow(ISensorSource sensors, Action<WidgetPreset, PresetOptions> onAdd)
    {
        _sensors = sensors; _onAdd = onAdd;
        Title = "More widgets";
        Width = 1040; Height = 740; MinWidth = 700; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        BuildAccentChips();
        BuildCategoryChips();
        _panelStyle.SelectionChanged += (_, _) => Rebuild();
        _recolour.Tick += (_, _) => { _recolour.Stop(); Rebuild(); };
        Closed += (_, _) => { _recolour.Stop(); ReleaseThumbnails(); };

        var title = Kit.Text("More widgets", "title");
        var subtitle = Kit.Text("Ready-made widgets wired to this PC's sensors. Add as many as you like, then fine-tune them in the editor.", "hint");
        subtitle.Margin = new Thickness(0, Tokens.S1, 0, Tokens.S4);

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.S5, Margin = new Thickness(0, 0, 0, Tokens.S3) };
        options.Children.Add(Labeled("Accent", _accentPanel));
        options.Children.Add(Labeled("Card style", _panelStyle));
        _accentNote.Margin = new Thickness(0, 0, 0, Tokens.S3);
        _accentNote.TextWrapping = TextWrapping.Wrap;
        var cats = Labeled("Show", _categoryPanel);

        var scroll = new ScrollViewer { Content = _cards, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        var dock = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(title, Dock.Top); DockPanel.SetDock(subtitle, Dock.Top); DockPanel.SetDock(options, Dock.Top); DockPanel.SetDock(_accentNote, Dock.Top); DockPanel.SetDock(cats, Dock.Top);
        dock.Children.Add(title); dock.Children.Add(subtitle); dock.Children.Add(options); dock.Children.Add(_accentNote); dock.Children.Add(cats);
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

    /// <summary>
    /// The swatches and, after them, the custom colour. Built once and updated in place (<see cref="ShowAccent"/>), so the picker's
    /// flyout stays open while its colour changes.
    /// </summary>
    private void BuildAccentChips()
    {
        foreach (var swatch in PresetAccents.Swatches)
        {
            var chip = new Button
            {
                Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.Parse(swatch.Argb)), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(chip, swatch.Name);
            chip.Click += (_, _) => { bool changed = s_accent.PickSwatch(swatch.Argb); ShowAccent(); if (changed) Rebuild(); };
            _chips.Add((chip, swatch));
            _accentPanel.Children.Add(chip);
        }

        _customRing.Child = _customPicker;
        _customPicker.TemplateApplied += (_, _) =>
        {
            _customButton = _customPicker.GetVisualDescendants().OfType<Button>().FirstOrDefault();
            if (_customButton is not null) ToolTip.SetTip(_customButton, "Custom colour");
            ShowAccent();
        };
        // a colour picked or typed becomes the accent at once; the previews follow a moment later (_recolour)
        _customPicker.PropertyChanged += (_, e) =>
        {
            if (e.Property != ColorPicker.ColorProperty || _syncingPicker) return;
            if (!PresetAccents.TryRead(ColorText.ToHex(255, _customPicker.Color.R, _customPicker.Color.G, _customPicker.Color.B), out var hex)) return;   // never Color.ToString(): it writes names
            bool changed = s_accent.PickCustom(hex);
            ShowAccent();
            if (changed && !_recolour.IsEnabled) _recolour.Start();
        };
        // opening the picker again brings back the custom colour chosen before, as a click on a swatch would; only its own drop-down
        // button counts (clicks inside the open flyout bubble up here too)
        _customPicker.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (_customButton is null || !ReferenceEquals(e.Source, _customButton)) return;
            bool changed = s_accent.ReuseCustom();
            ShowAccent();
            if (changed) Rebuild();
        }, handledEventsToo: true);
        _accentPanel.Children.Add(_customRing);
        ShowAccent();
    }

    /// <summary>Marks the chosen swatch (or the custom colour) and says when the presets lighten a custom colour.</summary>
    private void ShowAccent()
    {
        foreach (var (chip, swatch) in _chips)
        {
            bool selected = !s_accent.UseCustom && swatch.Argb == s_accent.Preset;
            if (selected) chip.Res(Button.BorderBrushProperty, "Glance.Text1"); else chip.BorderBrush = Brushes.Transparent;
            Avalonia.Automation.AutomationProperties.SetName(chip, swatch.Name + (selected ? ", chosen" : ""));
        }

        if (s_accent.UseCustom) _customRing.Res(Border.BorderBrushProperty, "Glance.Text1"); else _customRing.BorderBrush = Brushes.Transparent;
        var customName = "Custom colour" + (s_accent.UseCustom ? ", chosen" : "");
        Avalonia.Automation.AutomationProperties.SetName(_customPicker, customName);
        if (_customButton is not null) Avalonia.Automation.AutomationProperties.SetName(_customButton, customName);

        // the picker shows the custom colour, or the chosen swatch's colour until a custom one is picked (so it starts from there)
        var shown = Color.Parse(s_accent.PickerColour);
        if (_customPicker.Color != shown)
        {
            _syncingPicker = true;
            try { _customPicker.Color = shown; } finally { _syncingPicker = false; }
        }

        _accentNote.IsVisible = s_accent.Lightened;
        if (s_accent.Lightened)
            _accentNote.Text = $"This colour would not stand out on the dark cards and level tracks, so the widgets use a lighter shade of it ({s_accent.Drawn.Replace("#FF", "#")}).";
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
        ReleaseThumbnails();
        var snapshot = _sensors.Snapshot;
        var options = new PresetOptions(s_accent.Accent, _panelStyle.SelectedItem is PanelStyle s ? s : PanelStyle.Glass);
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
        _thumbnails.Add(image);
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

    /// <summary>Frees the bitmaps of previews that are no longer shown (called after they leave the window).</summary>
    private void ReleaseThumbnails()
    {
        foreach (var image in _thumbnails)
        {
            var bitmap = image.Source as Bitmap;
            image.Source = null;
            bitmap?.Dispose();
        }
        _thumbnails.Clear();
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
