namespace SvaraSaar.Core.Model;

// Stored times are UTC instants (DateTimeOffset). LocalDay is the user's calendar day when the item
// started; it is for display and filtering only, never for grouping conversations.

public sealed record Conversation(
    long Id,
    DateOnly LocalDay,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    ConversationStatus Status,
    string? Title = null,
    string? Summary = null,
    string? Project = null,
    ConversationCategory? Category = null,
    string? SourceApp = null,
    string? Error = null);

/// <summary>One transcript line.</summary>
public sealed record Segment(
    long Id,
    long ConversationId,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    AudioSourceKind Source,
    string Text,
    string? Language = null,
    double? AvgLogProb = null,
    long? SpeakerId = null,
    double? SpeakerScore = null,
    string? SourceApp = null);

public sealed record Speaker(
    long Id,
    string Name,
    SpeakerKind Kind,
    int Samples,
    double Seconds,
    long? MergedInto = null,
    DateTimeOffset? LastHeard = null);

/// <summary>A subject that can span many conversations and days.</summary>
public sealed record Topic(
    long Id,
    string Title,
    string Project,
    string Summary,
    DateOnly FirstDay,
    DateOnly LastDay,
    bool Closed = false,
    bool Pinned = false);

/// <summary>One dated section of a topic. Never edited after it is written.</summary>
public sealed record TopicUpdate(
    long Id,
    long TopicId,
    DateOnly LocalDay,
    long? ConversationId,
    string Summary,
    IReadOnlyList<string> Points,
    IReadOnlyList<string> People);

public sealed record Note(
    long Id,
    DateOnly LocalDay,
    NoteType Type,
    string Title,
    string BodyJson,
    string Project,
    long? ConversationId = null,
    long? TopicId = null,
    string? Evidence = null,
    bool EvidenceFound = false,
    bool Pinned = false,
    ItemOrigin Origin = ItemOrigin.Ai,
    bool EditedByUser = false);

public sealed record Todo(
    long Id,
    DateOnly LocalDay,
    string Title,
    string Detail,
    TodoKind Kind,
    string Priority,
    string Owner,
    DateOnly? Due,
    string Project,
    TodoStatus Status,
    TodoStage Stage = TodoStage.Todo,
    double Confidence = 1.0,
    string? Evidence = null,
    long? ConversationId = null,
    long? TopicId = null,
    ItemOrigin Origin = ItemOrigin.Ai,
    bool EditedByUser = false,
    string? ExternalId = null,
    DateTimeOffset? RemindAt = null)
{
    /// <summary>True when the user must do it; otherwise the user is waiting on <see cref="Owner"/>.</summary>
    public bool IsMine => string.Equals(Owner, "me", StringComparison.OrdinalIgnoreCase);
}
