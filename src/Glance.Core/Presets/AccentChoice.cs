namespace Glance.Core.Presets;

/// <summary>
/// The accent chosen in the More widgets window: one of <see cref="PresetAccents.Swatches"/> or a custom colour. Both are kept, so a
/// custom colour stays one click away after a swatch is picked. The window keeps one for the editor session (not saved).
/// </summary>
public sealed class AccentChoice
{
    /// <summary>The last swatch picked (<see cref="PresetAccents.Default"/> at first).</summary>
    public string Preset { get; private set; } = PresetAccents.Default;

    /// <summary>The custom colour as opaque <c>#FFRRGGBB</c>, or null until one is picked.</summary>
    public string? Custom { get; private set; }

    /// <summary>True when the custom colour is the accent.</summary>
    public bool UseCustom { get; private set; }

    /// <summary>The accent to build presets with (they draw <see cref="PresetAccents.Readable"/> of it).</summary>
    public string Accent => UseCustom && Custom is not null ? Custom : Preset;

    /// <summary>The colour the presets actually draw.</summary>
    public string Drawn => PresetAccents.Readable(Accent);

    /// <summary>True when the custom colour is the accent and the presets draw a lighter shade of it.</summary>
    public bool Lightened => UseCustom && Drawn != Accent;

    /// <summary>The colour a picker should show: the custom colour, or the chosen swatch until a custom one exists (so it starts from there).</summary>
    public string PickerColour => Custom ?? Preset;

    /// <summary>Picks a swatch. Returns true when the accent changed.</summary>
    public bool PickSwatch(string argb)
    {
        var before = Accent;
        if (!PresetAccents.TryRead(argb, out var hex)) return false;
        Preset = hex; UseCustom = false;
        return Accent != before;
    }

    /// <summary>Makes <paramref name="colour"/> the custom colour and the accent. Text that is not a colour changes nothing. Returns true when the accent changed.</summary>
    public bool PickCustom(string colour)
    {
        if (!PresetAccents.TryRead(colour, out var hex)) return false;
        var before = Accent;
        Custom = hex; UseCustom = true;
        return Accent != before;
    }

    /// <summary>Brings back the custom colour picked before (opening the picker again). Returns true when the accent changed.</summary>
    public bool ReuseCustom()
    {
        if (Custom is null || UseCustom) return false;
        var before = Accent;
        UseCustom = true;
        return Accent != before;
    }
}
