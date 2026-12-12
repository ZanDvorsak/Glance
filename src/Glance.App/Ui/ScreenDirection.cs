using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Glance.Core.Editing;

namespace Glance.App.Ui;

/// <summary>
/// Number fields that place something vertically on the screen (Y counts pixels down from the top): their ^ button, the Up key
/// and the mouse wheel turned up move the thing up the screen, so the number gets smaller; v moves it down. The number shown and
/// saved is unchanged. The rule is <see cref="ScreenAxis"/> (Core, tested). Use it for every such field, for example
/// <c>if (ScreenAxis.IsVertical(name)) ScreenDirection.Apply(nud);</c>.
/// </summary>
public static class ScreenDirection
{
    private static ControlTheme? s_theme;

    /// <summary>Gives the field Fluent's own look with a spinner whose directions follow the screen.</summary>
    public static void Apply(NumericUpDown nud) => nud.Theme = s_theme ??= CreateTheme();

    /// <summary>Fluent's NumericUpDown theme (Avalonia 12.2) with <see cref="ScreenVerticalSpinner"/> in place of its ButtonSpinner.</summary>
    private static ControlTheme CreateTheme()
    {
        var fluent = Application.Current!.TryFindResource(typeof(NumericUpDown), out var r) ? r as ControlTheme : null;
        return new ControlTheme(typeof(NumericUpDown))
        {
            BasedOn = fluent,
            Setters = { new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<NumericUpDown>(Build)) },
        };
    }

    // The same parts and bindings as Fluent's template; NumericUpDown finds them by name (PART_Spinner, PART_TextBox).
    private static Control Build(NumericUpDown nud, INameScope scope)
    {
        var text = new TextBox
        {
            Name = "PART_TextBox", Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Margin = new Thickness(-1),
            MinWidth = 0, AcceptsReturn = false, TextWrapping = TextWrapping.NoWrap,
            [!TemplatedControl.PaddingProperty] = nud[!TemplatedControl.PaddingProperty],
            [!TextBox.ForegroundProperty] = nud[!TemplatedControl.ForegroundProperty],
            [!TextBox.PlaceholderTextProperty] = nud[!NumericUpDown.PlaceholderTextProperty],
            [!TextBox.PlaceholderForegroundProperty] = nud[!NumericUpDown.PlaceholderForegroundProperty],
            [!TextBox.IsReadOnlyProperty] = nud[!NumericUpDown.IsReadOnlyProperty],
            [!TextBox.VerticalContentAlignmentProperty] = nud[!ContentControl.VerticalContentAlignmentProperty],
            [!TextBox.HorizontalContentAlignmentProperty] = nud[!ContentControl.HorizontalContentAlignmentProperty],
            [!TextBox.TextProperty] = nud[!NumericUpDown.TextProperty],
            [!TextBox.TextAlignmentProperty] = nud[!NumericUpDown.TextAlignmentProperty],
            [!TextBox.InnerLeftContentProperty] = nud[!NumericUpDown.InnerLeftContentProperty],
            [!TextBox.InnerRightContentProperty] = nud[!NumericUpDown.InnerRightContentProperty],
        };
        var spinner = new ScreenVerticalSpinner
        {
            Name = "PART_Spinner", IsTabStop = false, Padding = new Thickness(0), MinWidth = 0,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = text,
            [!TemplatedControl.BackgroundProperty] = nud[!TemplatedControl.BackgroundProperty],
            [!TemplatedControl.BorderThicknessProperty] = nud[!TemplatedControl.BorderThicknessProperty],
            [!TemplatedControl.BorderBrushProperty] = nud[!TemplatedControl.BorderBrushProperty],
            [!TemplatedControl.CornerRadiusProperty] = nud[!TemplatedControl.CornerRadiusProperty],
            [!ButtonSpinner.AllowSpinProperty] = nud[!NumericUpDown.AllowSpinProperty],
            [!ButtonSpinner.ShowButtonSpinnerProperty] = nud[!NumericUpDown.ShowButtonSpinnerProperty],
            [!ButtonSpinner.ButtonSpinnerLocationProperty] = nud[!NumericUpDown.ButtonSpinnerLocationProperty],
        };
        text.RegisterInNameScope(scope);
        spinner.RegisterInNameScope(scope);
        return new DataValidationErrors { Content = spinner };
    }
}

/// <summary>
/// A ButtonSpinner for a vertical screen position: ^, the Up key and the wheel turned up ask the number to get smaller, and ^ is
/// enabled while it can (and v while it can grow). NumericUpDown still does the stepping, clamping and its own checks.
/// </summary>
internal sealed class ScreenVerticalSpinner : ButtonSpinner
{
    private Button? _up, _down;

    protected override Type StyleKeyOverride => typeof(ButtonSpinner);

    protected override void OnSpin(SpinEventArgs e)
    {
        var bigger = ScreenAxis.Step(up: e.Direction == SpinDirection.Increase, vertical: true) > 0;
        var mirrored = new SpinEventArgs(SpinEvent, bigger ? SpinDirection.Increase : SpinDirection.Decrease, e.UsingMouseWheel);
        base.OnSpin(mirrored);
        e.Handled = mirrored.Handled;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _up = e.NameScope.Find<Button>("PART_IncreaseButton");
        _down = e.NameScope.Find<Button>("PART_DecreaseButton");
        SetButtons();
    }

    // ButtonSpinner enables each button from ValidSpinDirection in these three places; correct it right after each.
    protected override void OnValidSpinDirectionChanged(ValidSpinDirections oldValue, ValidSpinDirections newValue)
    {
        base.OnValidSpinDirectionChanged(oldValue, newValue);
        SetButtons();
    }

    protected override void OnAllowSpinChanged(bool oldValue, bool newValue)
    {
        base.OnAllowSpinChanged(oldValue, newValue);
        SetButtons();
    }

    private void SetButtons()
    {
        var (up, down) = ScreenAxis.Buttons(canGrow: ValidSpinDirection.HasFlag(ValidSpinDirections.Increase),
            canShrink: ValidSpinDirection.HasFlag(ValidSpinDirections.Decrease), vertical: true);
        if (_up is not null) _up.IsEnabled = AllowSpin && up;
        if (_down is not null) _down.IsEnabled = AllowSpin && down;
    }
}
