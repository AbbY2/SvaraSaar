using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

public sealed record TopicMergeGroup(long KeepId, IReadOnlyList<long> MergeIds, string Reason);

public sealed record TopicMergeResult(IReadOnlyList<TopicMergeGroup> Merged);

/// <summary>
/// Keeps one card per subject across days. Two passes, as PA did after each batch of notes:
/// 1. near-identical titles in the same project are merged without asking any model;
/// 2. a model (or Claude Code over MCP) groups topics that are the same subject in different words
///    (a bug, its cause and its fix are one subject; two names for one feature are one subject).
/// The kept card gets every dated section, note and to-do, so no history is lost. Each merge is logged.
/// </summary>
public sealed class TopicMerger(NotesStore notes, EventLog? events = null)
{
    public const double SameTitle = 0.85;

    public const string Prompt =
        "You clean a list of discussion topics from someone's work meetings. Find topics that are the SAME subject: " +
        "the same bug, feature, decision or piece of work said in different words, or a bug together with its cause and its " +
        "fix. Do not group topics that are only related or share a word. For each group choose keep_id: the topic with the " +
        "clearest title. Answer only with JSON matching the schema; when nothing should be merged, return {\"groups\": []}.";

    public static JsonObject Schema { get; } = JsonNode.Parse("""
        {"type":"object","additionalProperties":false,"required":["groups"],"properties":{"groups":{"type":"array","items":
        {"type":"object","additionalProperties":false,"required":["keep_id","merge_ids","reason"],"properties":
        {"keep_id":{"type":"integer"},"merge_ids":{"type":"array","items":{"type":"integer"}},"reason":{"type":"string"}}}}}}
        """)!.AsObject();

    /// <summary>Recent active topics, as the lines a model (or Claude Code) reads: "id: [project] title: summary".</summary>
    public string Listing(int days = 30, int limit = 80, DateOnly? today = null)
    {
        var since = (today ?? DateOnly.FromDateTime(DateTime.Now)).AddDays(-days);
        return string.Join('\n', Candidates(since, limit).Select(t =>
            string.Create(CultureInfo.InvariantCulture, $"{t.Id}: [{t.Project}] {t.Title}: {Short(t.Summary, 160)} (last {t.LastDay:yyyy-MM-dd})")));
    }

    /// <summary>Pass 1: merge near-identical titles in the same project (no model needed).</summary>
    public TopicMergeResult MergeObvious(int days = 30, DateOnly? today = null)
    {
        var since = (today ?? DateOnly.FromDateTime(DateTime.Now)).AddDays(-days);
        var topics = Candidates(since, 200).OrderBy(t => t.FirstDay).ThenBy(t => t.Id).ToList();
        var merged = new List<TopicMergeGroup>();
        var gone = new HashSet<long>();
        foreach (var keep in topics)
        {
            if (gone.Contains(keep.Id))
            {
                continue;
            }

            var same = topics.Where(o => o.Id != keep.Id && !gone.Contains(o.Id) && o.Project == keep.Project &&
                                         TextMatching.Similar(o.Title, keep.Title) >= SameTitle)
                             .Select(o => o.Id).ToList();
            if (same.Count > 0)
            {
                merged.Add(Apply(new TopicMergeGroup(keep.Id, same, "near-identical title")));
                gone.UnionWith(same);
            }
        }

        return new TopicMergeResult(merged);
    }

    /// <summary>Pass 2: ask a model which topics are the same subject, then merge them.</summary>
    public async Task<TopicMergeResult> MergeWithModelAsync(INoteModel model, CancellationToken cancellationToken, int days = 30)
    {
        ArgumentNullException.ThrowIfNull(model);
        var listing = Listing(days);
        if (listing.Split('\n').Length < 2)
        {
            return new TopicMergeResult([]);
        }

        var answer = await model.ExtractAsync(Prompt, "Topics (id: [project] title: summary):\n" + listing, Schema, cancellationToken).ConfigureAwait(false);
        return ApplyGroups(answer.Json);
    }

    /// <summary>Apply a model's (or Claude Code's) JSON answer: {"groups":[{"keep_id":..,"merge_ids":[..],"reason":".."}]}.</summary>
    public TopicMergeResult ApplyGroups(string json)
    {
        var groups = JsonSerializer.Deserialize<GroupsAnswer>(json, ExtractionJson.Options)?.Groups ?? [];
        var known = notes.RecentTopics(500).Select(t => t.Id).ToHashSet();
        var merged = new List<TopicMergeGroup>();
        foreach (var g in groups)
        {
            var ids = (g.MergeIds ?? []).Where(id => id != g.KeepId && known.Contains(id)).Distinct().ToList();
            if (known.Contains(g.KeepId) && ids.Count > 0)
            {
                merged.Add(Apply(new TopicMergeGroup(g.KeepId, ids, g.Reason ?? "")));
                known.ExceptWith(ids);
            }
        }

        return new TopicMergeResult(merged);
    }

    private TopicMergeGroup Apply(TopicMergeGroup group)
    {
        foreach (var id in group.MergeIds)
        {
            var title = notes.GetTopic(id)?.Title;
            notes.MergeTopics(id, group.KeepId);
            events?.Log("topic_merged", $"#{id} {title} -> #{group.KeepId} ({Short(group.Reason, 100)})");
        }

        return group;
    }

    private IEnumerable<Topic> Candidates(DateOnly since, int limit) =>
        notes.RecentTopics(limit).Where(t => !t.Closed && t.LastDay >= since && t.Title != "Other points");

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max];

    private sealed record GroupsAnswer(IReadOnlyList<GroupAnswer>? Groups);

    private sealed record GroupAnswer(long KeepId, IReadOnlyList<long>? MergeIds, string? Reason);
}
