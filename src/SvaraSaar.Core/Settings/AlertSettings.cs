namespace SvaraSaar.Core.Settings;

/// <summary>"Someone said your name": a notification when someone on a live call says your name or a watched word.</summary>
public sealed record AlertSettings
{
    /// <summary>Your name (and first name) from Settings › your name.</summary>
    public bool OnMyName { get; init; } = true;

    /// <summary>More words or phrases, comma separated, for example "deadline, production down, एबी".</summary>
    public string Words { get; init; } = "";
}
