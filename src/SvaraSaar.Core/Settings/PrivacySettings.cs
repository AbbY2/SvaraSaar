namespace SvaraSaar.Core.Settings;

/// <summary>What SvaraSaar keeps and for how long (0 days = keep until you delete it).</summary>
public sealed record PrivacySettings
{
    /// <summary>Mask phone numbers, emails, PAN, Aadhaar, card numbers and OTPs before transcript lines are saved.</summary>
    public bool RedactTranscripts { get; init; } = true;

    /// <summary>Delete transcript lines older than this (notes, topics and to-dos stay). Default 90 days.</summary>
    public int KeepTranscriptDays { get; init; } = 90;

    /// <summary>Delete notes and topics last discussed longer ago than this. 0 = keep.</summary>
    public int KeepNotesDays { get; init; }

    /// <summary>Delete done and dropped to-dos older than this. 0 = keep.</summary>
    public int KeepFinishedTodosDays { get; init; } = 180;

    /// <summary>Ask for Windows Hello (face, fingerprint or PIN) before the window shows your meetings.</summary>
    public bool HelloLock { get; init; }

    /// <summary>With <see cref="HelloLock"/>: lock again after the window has been hidden or in the background this long.</summary>
    public int LockAfterMinutes { get; init; } = 5;
}
