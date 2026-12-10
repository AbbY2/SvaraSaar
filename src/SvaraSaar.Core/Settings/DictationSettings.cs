namespace SvaraSaar.Core.Settings;

/// <summary>
/// Dictation mode: speak into any app. Hold <see cref="HoldKey"/> (or press <see cref="Toggle"/> to start and
/// again to stop), speak, let go: the words are typed where the cursor is. Audio and text are not kept.
/// </summary>
public sealed record DictationSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>Hold this key to dictate: "RightCtrl", "RightAlt", "RightShift", "CapsLock", "ScrollLock", or "" for none.</summary>
    public string HoldKey { get; init; } = "RightCtrl";

    /// <summary>Press to start, press again to stop, for example "Ctrl+Alt+D" ("" for none).</summary>
    public string Toggle { get; init; } = "Ctrl+Alt+D";

    /// <summary>Whisper language for dictation: "" uses the meeting language; "en" types English, "hi" Hindi.</summary>
    public string Language { get; init; } = "";

    /// <summary>Drop "um", "uh", "hmm" and similar fillers.</summary>
    public bool RemoveFillers { get; init; } = true;

    /// <summary>Longest dictation; it stops and types by itself after this.</summary>
    public int MaxSeconds { get; init; } = 120;
}
