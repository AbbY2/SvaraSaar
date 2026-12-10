using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

public sealed record ProcessFailure(long ConversationId, string Error);

public sealed record ProcessSummary(IReadOnlyList<ImportResult> Processed, IReadOnlyList<ProcessFailure> Failed);

/// <summary>
/// Makes notes for finished conversations with an <see cref="INoteModel"/>. Short talk (fewer words than
/// <see cref="ConversationSettings.MinWordsForNotes"/>) is marked small talk without calling any model.
/// Long transcripts are sent in parts and the answers merged. Every call is logged in processing_runs.
/// </summary>
public sealed class NotesProcessor(ConversationStore conversations, NotesStore notes, SvaraSaarSettings settings, INoteModel model, TimeZoneInfo? zone = null)
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;
    private readonly ExtractionImporter _importer = new(conversations, notes, settings, zone);

    public async Task<ProcessSummary> ProcessPendingAsync(DateOnly? day, CancellationToken cancellationToken)
    {
        var done = new List<ImportResult>();
        var failed = new List<ProcessFailure>();
        foreach (var conv in conversations.AwaitingNotes(day))
        {
            try
            {
                done.Add(await ProcessAsync(conv.Id, force: false, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
#pragma warning disable CA1031 // One failed conversation is recorded and the rest still get notes.
            catch (Exception e)
#pragma warning restore CA1031
            {
                failed.Add(new ProcessFailure(conv.Id, e.Message));
            }
        }

        if (done.Any(r => !r.Skipped))
        {
            // As PA did after each batch: one card per subject, across days.
            var merger = new TopicMerger(notes, Events);
            merger.MergeObvious();
            try
            {
                await merger.MergeWithModelAsync(model, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed.Add(new ProcessFailure(0, "topic merge skipped: " + e.Message));   // a nice-to-have; notes are saved
            }
        }

        return new ProcessSummary(done, failed);
    }

    /// <summary>The synced calendar, for meeting titles and attendees in the context (optional).</summary>
    public CalendarStore? Calendar { get; init; }

    /// <summary>Where topic merges are logged (optional).</summary>
    public EventLog? Events { get; init; }

    /// <summary>Make (or remake) notes for one conversation. <paramref name="force"/> = even if short or not work talk.</summary>
    public async Task<ImportResult> ProcessAsync(long conversationId, bool force, CancellationToken cancellationToken)
    {
        var conv = conversations.GetConversation(conversationId) ?? throw new KeyNotFoundException($"conversation {conversationId} not found");
        if (!force && conversations.WordCount(conversationId) < settings.Conversations.MinWordsForNotes)
        {
            return _importer.Import(conversationId, ShortTalk, ItemOrigin.Ai);
        }

        conversations.SetStatus(conversationId, ConversationStatus.Processing);
        var run = notes.StartRun(conversationId, "notes", model.Name);
        try
        {
            var system = ExtractionPrompt.System(settings.Notes, settings.Speech.Language);
            var schema = ExtractionSchema.Build(settings.Notes.Projects);
            var parts = ExtractionPrompt.Split(conversations.Transcript(conversationId), settings.Notes.ChunkTokens);
            var answers = new List<ExtractionResult>();
            long input = 0, output = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var answer = await model.ExtractAsync(system, ExtractionPrompt.Input(conv, parts[i], notes, _zone, (i + 1, parts.Count), Calendar?.At(conv.StartedAt)), schema, cancellationToken)
                    .ConfigureAwait(false);
                input += answer.InputTokens ?? 0;
                output += answer.OutputTokens ?? 0;
                answers.Add(ExtractionJson.Parse(answer.Json));
            }

            var result = _importer.Import(conversationId, answers.Count == 1 ? answers[0] : MergeParts(answers), ItemOrigin.Ai, force, model.RequiresEvidence);
            notes.FinishRun(run, "ok", input, output);
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            notes.FinishRun(run, "error", error: Trim(e.Message));
            conversations.SetStatus(conversationId, ConversationStatus.Error, Trim(e.Message));
            throw;
        }
    }

    /// <summary>Join the answers for the parts of one long conversation: same subject = one topic, points in order.</summary>
    public static ExtractionResult MergeParts(IReadOnlyList<ExtractionResult> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var work = parts.Where(p => p.Conversation?.Category == "work").ToList();
        var head = (work.Count > 0 ? work : parts)[0].Conversation;
        var people = parts.SelectMany(p => p.Conversation?.People ?? []).Distinct().ToList();
        var summary = string.Join(' ', (work.Count > 0 ? work : parts).Select(p => p.Conversation?.Summary).Where(s => !string.IsNullOrWhiteSpace(s)));
        var topics = new List<TopicDraft>();
        foreach (var t in parts.SelectMany(p => p.Topics ?? []))
        {
            var i = topics.FindIndex(x => (x.SameAs is not null && x.SameAs == t.SameAs) || TextMatching.Similar(x.Title, t.Title) >= 0.8);
            if (i < 0)
            {
                topics.Add(t);
            }
            else
            {
                var existing = topics[i];
                topics[i] = existing with
                {
                    Points = [.. existing.Points ?? [], .. (t.Points ?? []).Where(p => !(existing.Points ?? []).Contains(p))],
                    Summary = string.IsNullOrWhiteSpace(t.Summary) ? existing.Summary : t.Summary,   // the latest part knows the latest state
                    SameAs = existing.SameAs ?? t.SameAs,
                };
            }
        }

        return new ExtractionResult(
            head with { People = people, Summary = Trim(summary, 1500), Category = work.Count > 0 ? "work" : head.Category },
            topics,
            [.. parts.SelectMany(p => p.Notes ?? [])],
            [.. parts.SelectMany(p => p.Todos ?? [])]);
    }

    private static readonly ExtractionResult ShortTalk = new(
        new ConversationMeta("Short talk", "Too short to make notes.", [], "Other", "small_talk"), [], [], []);

    private static string Trim(string s, int max = 500) => s.Length <= max ? s : s[..max];
}
