namespace SvaraSaar.Core;

/// <summary>
/// Which conversation a new transcript line belongs to. Grouping uses silence gaps only, never the
/// calendar day, so a call that runs past midnight stays one conversation (PA split it).
/// </summary>
public static class ConversationGrouping
{
    /// <summary>True when a line starting at <paramref name="lineStart"/> continues the last conversation.</summary>
    public static bool Continues(
        DateTimeOffset lastStart, DateTimeOffset lastEnd, DateTimeOffset lineStart, double gapMinutes, double maxPartMinutes)
    {
        var gap = lineStart - lastEnd;
        var length = lineStart - lastStart;
        return gap <= TimeSpan.FromMinutes(gapMinutes) && length < TimeSpan.FromMinutes(maxPartMinutes);
    }
}
