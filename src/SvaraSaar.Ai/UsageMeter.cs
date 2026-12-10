using System.Globalization;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>One engine's use over a period, with its cost and the share of its daily limit used today.</summary>
public sealed record EngineUsage(string Kind, string Engine, int Requests, double AudioMinutes, long InputTokens, long OutputTokens, decimal? Cost, double? LimitShareToday, string? LimitText);

/// <summary>A limit close to (or over) its daily cap.</summary>
public sealed record UsageWarning(string Engine, string Message, double Share);

/// <summary>
/// The usage and cost meter: minutes of speech and model tokens per engine, today and over the last 30 days,
/// costs from the prices the user set, and warnings before a daily limit (for example a free tier) runs out.
/// </summary>
public static class UsageMeter
{
    public static IReadOnlyList<EngineUsage> Summarise(IEnumerable<UsageRow> rows, UsageSettings settings, IEnumerable<UsageRow>? today = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var todayRows = (today ?? []).ToList();
        return [.. (rows ?? []).GroupBy(r => (r.Kind, r.Engine)).Select(g =>
        {
            var limit = LimitFor(g.Key.Engine, settings);
            var seconds = g.Sum(r => r.AudioSeconds);
            var input = g.Sum(r => r.InputTokens);
            var output = g.Sum(r => r.OutputTokens);
            var now = todayRows.Where(r => r.Kind == g.Key.Kind && r.Engine == g.Key.Engine).ToList();
            var (share, text) = limit is null ? ((double?)null, (string?)null) : Share(limit, now);
            return new EngineUsage(g.Key.Kind, g.Key.Engine, g.Sum(r => r.Requests), seconds / 60, input, output, Cost(limit, seconds, input, output), share, text);
        }).OrderBy(u => u.Kind).ThenByDescending(u => u.Requests)];
    }

    /// <summary>Limits at or past the warning share today.</summary>
    public static IReadOnlyList<UsageWarning> Warnings(IEnumerable<UsageRow> today, UsageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var rows = (today ?? []).ToList();
        var warnings = new List<UsageWarning>();
        foreach (var group in rows.GroupBy(r => r.Engine))
        {
            if (LimitFor(group.Key, settings) is not { } limit)
            {
                continue;
            }

            var (share, text) = Share(limit, [.. group]);
            if (share is { } s && s * 100 >= settings.WarnAtPercent)
            {
                warnings.Add(new UsageWarning(group.Key,
                    s >= 1 ? $"{group.Key} is over today's limit ({text}). SvaraSaar keeps working with the local engine where it can."
                           : string.Create(CultureInfo.InvariantCulture, $"{group.Key} has used {s * 100:0}% of today's limit ({text})."), s));
            }
        }

        return warnings;
    }

    public static UsageLimit? LimitFor(string engine, UsageSettings settings) =>
        settings.Limits.FirstOrDefault(l => l.Engine.Length > 0 && engine.Contains(l.Engine, StringComparison.OrdinalIgnoreCase));

    private static (double? Share, string? Text) Share(UsageLimit limit, IReadOnlyList<UsageRow> today)
    {
        var parts = new List<(double Share, string Text)>();
        var minutes = today.Sum(r => r.AudioSeconds) / 60;
        var tokens = today.Sum(r => r.Tokens);
        var requests = today.Sum(r => r.Requests);
        if (limit.DailyAudioMinutes > 0)
        {
            parts.Add((minutes / limit.DailyAudioMinutes, string.Create(CultureInfo.InvariantCulture, $"{minutes:0.#} of {limit.DailyAudioMinutes:0.#} min")));
        }

        if (limit.DailyTokens > 0)
        {
            parts.Add(((double)tokens / limit.DailyTokens, string.Create(CultureInfo.InvariantCulture, $"{tokens:N0} of {limit.DailyTokens:N0} tokens")));
        }

        if (limit.DailyRequests > 0)
        {
            parts.Add(((double)requests / limit.DailyRequests, string.Create(CultureInfo.InvariantCulture, $"{requests} of {limit.DailyRequests} requests")));
        }

        if (parts.Count == 0)
        {
            return (null, null);
        }

        var worst = parts.MaxBy(p => p.Share);
        return (worst.Share, worst.Text);
    }

    private static decimal? Cost(UsageLimit? limit, double seconds, long input, long output)
    {
        if (limit is null || (limit.PricePerAudioHour == 0 && limit.PricePerMillionInputTokens == 0 && limit.PricePerMillionOutputTokens == 0))
        {
            return null;
        }

        return ((decimal)seconds / 3600 * limit.PricePerAudioHour) + (input / 1_000_000m * limit.PricePerMillionInputTokens) +
               (output / 1_000_000m * limit.PricePerMillionOutputTokens);
    }
}

/// <summary>Counts the tokens of every call to a note model (notes, ask, recap, translation, topic merge) in the usage meter.</summary>
public sealed class MeteredNoteModel(INoteModel inner, Action<string, long, long> record) : INoteModel
{
    public string Name => inner.Name;

    public bool RequiresEvidence => inner.RequiresEvidence;

    public async Task<ModelAnswer> ExtractAsync(string systemPrompt, string input, JsonObject schema, CancellationToken cancellationToken)
    {
        var answer = await inner.ExtractAsync(systemPrompt, input, schema, cancellationToken).ConfigureAwait(false);
        record(inner.Name, answer.InputTokens ?? 0, answer.OutputTokens ?? 0);
        return answer;
    }
}
