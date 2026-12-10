namespace SvaraSaar.Core.Model;

/// <summary>Priority labels, most urgent first. "none" means no priority was said.</summary>
public static class Priorities
{
    public const string None = "none";

    private static readonly string[] OrderArray = ["P0", "P0-1", "P0-2", "P0-3", "P1", "P2", "P3", None];

    public static IReadOnlyList<string> Order => OrderArray;

    public static bool IsValid(string? value) => value is not null && Array.IndexOf(OrderArray, value) >= 0;

    /// <summary>Sort key: lower is more urgent; unknown labels sort last.</summary>
    public static int Rank(string? value)
    {
        var i = value is null ? -1 : Array.IndexOf(OrderArray, value);
        return i < 0 ? OrderArray.Length : i;
    }
}
