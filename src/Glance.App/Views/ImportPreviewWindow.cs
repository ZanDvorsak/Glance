using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glance.App.Ui;
using Glance.Core.Import;
using Glance.Core.Sensors;

namespace Glance.App.Views;

/// <summary>Shows what an AIDA64 import would look like (with live sensor values) and asks for confirmation.</summary>
public sealed class ImportPreviewWindow : Window
{
    private readonly PreviewSurface _surface;

    public ImportPreviewWindow(string fileName, AidaImportResult result, ISensorSource sensors, bool helperRunning)
    {
        Title = "Import preview: " + fileName;
        Width = 1240; Height = 700; MinWidth = 900; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _surface = new PreviewSurface(result.Theme, sensors, 1.5);
        Closed += (_, _) => _surface.Dispose();

        // left: the screen, framed like the display, on the same backdrop as the editor's stage
        var screen = new Border { Child = _surface, CornerRadius = new CornerRadius(2), ClipToBounds = true, Background = Brushes.Black };
        var bezel = new Border { Child = screen, Padding = new Thickness(14), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center };
        bezel.Res(Border.BackgroundProperty, "Glance.Bezel").Res(Border.BorderBrushProperty, "Glance.BezelEdge");
        var caption = Kit.Text("Live preview with this PC's sensors", "caption");
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        caption.Margin = new Thickness(0, Tokens.S3, 0, 0);
        var left = new Border { Padding = new Thickness(Tokens.S4), CornerRadius = new CornerRadius(Tokens.RadiusPanel) };
        left.Classes.Add("stage");
        left.Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { bezel, caption } };

        // right: summary and notes
        var headline = Kit.Text($"{result.Imported} AIDA64 items became {result.Theme.Widgets.Count} widgets", "subtitle");
        headline.TextWrapping = TextWrapping.Wrap;
        headline.Margin = new Thickness(0, 0, 0, Tokens.S1);
        var sub = Kit.Text(result.Unmapped == 0 ? "Every value was matched to a sensor on this PC."
            : $"{result.Unmapped} value(s) have no matching sensor and show \"--\" until you choose one.", "secondary");
        sub.TextWrapping = TextWrapping.Wrap;
        sub.Margin = new Thickness(0, 0, 0, Tokens.S4);

        var items = new StackPanel { Spacing = Tokens.S2 };
        if (!helperRunning)
        {
            var warn = Kit.Text("The Glance service is not running, so CPU and motherboard sensors may not be matched. Start it (Help > Background service) and import again for a fuller match.", "caption");
            warn.TextWrapping = TextWrapping.Wrap;
            warn.Res(TextBlock.ForegroundProperty, "Glance.Warn");
            items.Children.Add(warn);
        }
        foreach (var n in result.Notes)
        {
            var line = Kit.Text(n, "caption");
            line.TextWrapping = TextWrapping.Wrap;
            if (n.StartsWith("No matching")) line.Res(TextBlock.ForegroundProperty, "Glance.Warn");   // never set Foreground to null: that makes the text invisible
            items.Children.Add(line);
        }
        var notes = Kit.Surface(new ScrollViewer { Content = items, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, Tokens.S3);

        var cancel = Kit.Button("Cancel", () => Close(false));
        var import = Kit.Button("Import this theme", () => Close(true), accent: true);
        var buttons = Kit.DialogButtons(cancel, import);
        buttons.Margin = new Thickness(0, Tokens.S4, 0, 0);

        var right = new DockPanel { Width = 420, Margin = new Thickness(Tokens.S5, 0, 0, 0) };
        var notesCap = Kit.Text("What was matched", "section");
        notesCap.Margin = new Thickness(0, 0, 0, Tokens.S2);
        DockPanel.SetDock(headline, Dock.Top); DockPanel.SetDock(sub, Dock.Top); DockPanel.SetDock(notesCap, Dock.Top); DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(headline); right.Children.Add(sub); right.Children.Add(notesCap); right.Children.Add(buttons); right.Children.Add(notes);

        var root = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(right);
        root.Children.Add(left);
        Content = root;
    }
}
