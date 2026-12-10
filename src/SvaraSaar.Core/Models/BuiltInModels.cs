namespace SvaraSaar.Core.Models;

/// <summary>A model the built-in notes engine can run (a Foundry Local catalog alias).</summary>
public sealed record BuiltInModel(string Alias, string Label, string License);

/// <summary>
/// The models offered for built-in notes: Qwen 3.5 (Apache-2.0), chosen for Hindi and Hinglish. Foundry Local picks
/// the build for this PC (processor, or graphics chip / NPU when their runtimes are present) and downloads it once.
/// Sizes are the processor builds in the November 2026 catalog. On an i7-1255U the quick model writes about
/// 10 tokens a second: notes for a meeting take a minute or two, in the background.
/// </summary>
public static class BuiltInModels
{
    public static IReadOnlyList<BuiltInModel> All { get; } =
    [
        new("qwen3.5-2b-text", "Quick: Qwen 3.5 2B (about 1.5 GB, works on most PCs)", "Apache-2.0"),
        new("qwen3.5-4b", "Better notes: Qwen 3.5 4B (about 3.1 GB, slower)", "Apache-2.0"),
        new("qwen3.5-9b", "Best notes: Qwen 3.5 9B (about 5.6 GB, needs 16 GB memory)", "Apache-2.0"),
    ];

    public static BuiltInModel Find(string alias) => All.FirstOrDefault(m => m.Alias == alias) ?? All[0];
}
