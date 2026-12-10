using System.Text.Json;
using System.Text.Json.Serialization;

namespace SvaraSaar.Ai;

// The JSON a model returns for one conversation. Property names are snake_case on the wire.
// Every note and to-do must carry an evidence quote copied from the transcript; the importer checks it.

public sealed record ExtractionResult(
    ConversationMeta Conversation,
    IReadOnlyList<TopicDraft> Topics,
    IReadOnlyList<NoteDraft> Notes,
    IReadOnlyList<TodoDraft> Todos);

public sealed record ConversationMeta(
    string Title,
    string Summary,
    IReadOnlyList<string> People,
    string Project,
    string Category);

/// <summary>One subject of the talk. <see cref="Points"/> keeps every detail said about it, in order.</summary>
public sealed record TopicDraft(string Title, string? SameAs, string Summary, IReadOnlyList<string> Points);

/// <summary>
/// One flat note shape for every note type (fields that do not apply are null or empty), because flat
/// schemas work with every provider's strict JSON mode.
/// </summary>
public sealed record NoteDraft(
    string Type,
    string Project,
    string Topic,
    string Title,
    string? Problem,
    string? RootCause,
    string? Fix,
    IReadOnlyList<string>? ModulesOrFiles,
    string? HowToVerify,
    string? What,
    string? Why,
    IReadOnlyList<string>? AcceptanceCriteria,
    IReadOnlyList<string>? ScreensApisDb,
    string? Decision,
    string? ByWhom,
    string? Reason,
    string? Text,
    string? Question,
    string? WaitingOn,
    string EvidenceQuote);

public sealed record TodoDraft(
    string Title,
    string Detail,
    string Kind,
    string Priority,
    string Owner,
    string? Due,
    string Project,
    string Topic,
    string Status,
    string? SameAs,
    string EvidenceQuote,
    double Confidence);

public static class ExtractionJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true,
    };

    public static ExtractionResult Parse(string json) =>
        JsonSerializer.Deserialize<ExtractionResult>(json, Options)
        ?? throw new JsonException("Extraction JSON was empty.");
}
