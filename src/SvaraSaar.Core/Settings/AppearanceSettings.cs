namespace SvaraSaar.Core.Settings;

public enum LookStyle
{
    /// <summary>Translucent frosted glass: Desktop Acrylic window, glass panels with a rim light.</summary>
    Glass,

    /// <summary>Plain Windows look: Mica window, standard cards.</summary>
    Standard,
}

public sealed record AppearanceSettings
{
    public LookStyle Look { get; init; } = LookStyle.Glass;

    /// <summary>Where the meeting bar was dragged to (screen pixels); null = top centre.</summary>
    public int? BarX { get; init; }

    public int? BarY { get; init; }

    /// <summary>Show the newest line of the call under the meeting bar while taking notes.</summary>
    public bool LiveCaptions { get; init; } = true;

    /// <summary>The first-run welcome was completed.</summary>
    public bool WelcomeDone { get; init; }
}
