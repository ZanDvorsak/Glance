using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Glance.Core.Appearance;

namespace Glance.App;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // light and dark follow Windows' app mode; --light / --dark force one (for screenshots and checks)
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--light")) RequestedThemeVariant = ThemeVariant.Light;
        else if (args.Contains("--dark")) RequestedThemeVariant = ThemeVariant.Dark;

        ApplyAccent();
        if (PlatformSettings is { } platform) platform.ColorValuesChanged += (_, _) => ApplyAccent();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The Windows accent colour (or a calm teal, <see cref="AccentPalette.Fallback"/>) as Fluent's <c>SystemAccentColor*</c> and
    /// Glance's own accent brushes, per light/dark (<see cref="AccentPalette"/> picks the shades and keeps accent text readable).
    /// </summary>
    private void ApplyAccent()
    {
        Argb? fromWindows = null;
        try
        {
            if (PlatformSettings?.GetColorValues() is { } values)
            {
                var c = values.AccentColor1;
                fromWindows = new Argb(c.A, c.R, c.G, c.B);
            }
        }
        catch { /* no accent from the platform: the fallback */ }

        var p = AccentPalette.From(fromWindows);
        static Color C(Argb a) => Color.FromArgb(a.A, a.R, a.G, a.B);
        Resources["SystemAccentColor"] = C(p.Accent);
        Resources["SystemAccentColorLight1"] = C(p.Light1);
        Resources["SystemAccentColorLight2"] = C(p.Light2);
        Resources["SystemAccentColorLight3"] = C(p.Light3);
        Resources["SystemAccentColorDark1"] = C(p.Dark1);
        Resources["SystemAccentColorDark2"] = C(p.Dark2);
        Resources["SystemAccentColorDark3"] = C(p.Dark3);

        foreach (var (variant, dark) in new[] { (ThemeVariant.Dark, true), (ThemeVariant.Light, false) })
        {
            if (!Resources.ThemeDictionaries.TryGetValue(variant, out var provider) || provider is not ResourceDictionary dict) continue;
            dict["Glance.AccentFill"] = new SolidColorBrush(C(p.Fill(dark)));
            dict["Glance.OnAccent"] = new SolidColorBrush(C(p.OnFill(dark)));
            dict["Glance.AccentText"] = new SolidColorBrush(C(p.Text(dark)));
            dict["Glance.AccentSubtle"] = new SolidColorBrush(C(p.Subtle(dark)));
        }
    }
}
