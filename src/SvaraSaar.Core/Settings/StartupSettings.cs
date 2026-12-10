namespace SvaraSaar.Core.Settings;

public sealed record StartupSettings
{
    /// <summary>Start SvaraSaar in the tray when you sign in to Windows.</summary>
    public bool StartAtLogin { get; init; }

    /// <summary>Run below normal CPU priority so builds and calls stay smooth (audio capture keeps its own priority).</summary>
    public bool LowPriority { get; init; } = true;
}
