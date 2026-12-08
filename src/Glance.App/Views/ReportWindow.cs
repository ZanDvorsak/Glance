using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glance.App.Ui;

namespace Glance.App.Views;

/// <summary>Simple modal dialog: a headline plus a scrollable list of lines.</summary>
public sealed class ReportWindow : Window
{
    public ReportWindow(string title, string headline, IEnumerable<string> lines)
    {
        Title = title;
        Width = 680; Height = 520; MinWidth = 480; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var list = new StackPanel { Spacing = Tokens.S2 };
        foreach (var l in lines) list.Children.Add(new TextBlock { Text = l, TextWrapping = TextWrapping.Wrap });
        var scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var ok = Kit.DialogButtons(Kit.Button("Close", Close, accent: true));
        ok.Margin = new Thickness(0, Tokens.S4, 0, 0);

        var head = Kit.Text(headline, "subtitle");
        head.TextWrapping = TextWrapping.Wrap;
        head.Margin = new Thickness(0, 0, 0, Tokens.S4);
        var dock = new DockPanel { Margin = new Thickness(Tokens.S5) };
        DockPanel.SetDock(head, Dock.Top); DockPanel.SetDock(ok, Dock.Bottom);
        dock.Children.Add(head); dock.Children.Add(ok); dock.Children.Add(Kit.Surface(scroll));
        Content = dock;
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
    }
}
