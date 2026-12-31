namespace Simplz.Upscale.Web.Restore;

/// <summary>What the owner chose, as plain numbers. The worker turns them into processing steps.</summary>
public sealed record RestoreSettings
{
    /// <summary>How far each scene is pulled towards neutral colour, 0 to 100.</summary>
    public int Colour { get; init; }
    public int Brighten { get; init; }
    public int Saturation { get; init; } = 100;

    /// <summary>0 = light, 1 = medium, 2 = strong, 3 = very strong.</summary>
    public int Noise { get; init; }

    /// <summary>How much of the AI picture to mix in, 0 to 100.</summary>
    public int Detail { get; init; } = 50;

    /// <summary>0 = leave the sound alone, 1 = light clean-up, 2 = strong.</summary>
    public int Sound { get; init; }
    public int Left { get; init; }
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }

    /// <summary>Opens dark areas, stretches the contrast, tames strong tints and adds local contrast, 0 to 100.</summary>
    public int Clarity { get; init; }

    /// <summary>Look for a fine vertical stripe pattern, as some tape copies have, and remove it.</summary>
    public bool Stripes { get; init; }

    /// <summary>Even out brightness that pulses, where it does.</summary>
    public bool Steady { get; init; }

    /// <summary>Let a much heavier AI model redraw fine detail. Slow, needs the sharpener beside the worker, and it guesses what the tape does not show.</summary>
    public bool Redraw { get; init; }

    /// <summary>The oldest worker program that knows every setting used here.</summary>
    public int WorkerVersion => Redraw ? 4 : Steady ? 3 : Clarity > 0 || Stripes ? 2 : 1;

    public static readonly RestoreSettings Tape = new() { Colour = 35, Clarity = 90, Noise = 2, Sound = 1, Stripes = true, Steady = true };
    public static readonly RestoreSettings Film = new() { Colour = 85, Clarity = 100, Noise = 2 };
    public static readonly RestoreSettings UpscaleOnly = new();

    public bool IsValid(int width, int height) =>
        Colour is >= 0 and <= 100 && Brighten is >= 0 and <= 50 && Saturation is >= 50 and <= 150 && Noise is >= 0 and <= 3 &&
        Clarity is >= 0 and <= 100 && Detail is >= 0 and <= 100 && Sound is >= 0 and <= 2 && Math.Min(Math.Min(Left, Right), Math.Min(Top, Bottom)) >= 0 &&
        Left + (long)Right <= width / 4 && Top + (long)Bottom <= height / 4;

    private static readonly string[] NoiseNames = ["light", "medium", "strong", "very strong"];

    public string Summary() => string.Join(" · ", ((string?[])
    [
        Clarity > 0 ? $"clearer {Clarity}%" : null, Colour > 0 ? $"colour {Colour}%" : null, Brighten > 0 ? $"brighter {Brighten}%" : null, Saturation != 100 ? $"saturation {Saturation}%" : null,
        $"noise {NoiseNames[Noise]}", Redraw ? $"detail redrawn {Detail}%" : $"AI detail {Detail}%",
        Stripes ? "stripes removed" : null, Steady ? "steady brightness" : null, Sound > 0 ? "sound cleaned" : null, Left + Top + Right + Bottom > 0 ? "edges trimmed" : null
    ]).Where(p => p is not null));
}
