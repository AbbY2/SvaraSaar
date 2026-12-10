namespace SvaraSaar.Core.Settings;

/// <summary>Calendar link (the private ICS address itself is kept in the encrypted secret store).</summary>
public sealed record CalendarSettings
{
    /// <summary>Show a brief this many minutes before a meeting starts.</summary>
    public int BriefMinutesBefore { get; init; } = 2;
}
