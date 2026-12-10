namespace SvaraSaar.Core.Settings;

/// <summary>
/// Recording other people needs their knowledge (and in many places their consent). By default SvaraSaar
/// asks before every meeting and offers a ready notice to paste into the meeting chat.
/// </summary>
public sealed record ConsentSettings
{
    /// <summary>Wait for the user's OK at the start of every meeting before capturing anything.</summary>
    public bool AskEachMeeting { get; init; } = true;

    /// <summary>The line copied for the meeting chat.</summary>
    public string Notice { get; init; } =
        "Heads-up: I'm taking automatic notes of this call with SvaraSaar. Audio is transcribed on my PC and not kept. " +
        "Tell me if you'd rather I didn't, and I'll stop.";
}
