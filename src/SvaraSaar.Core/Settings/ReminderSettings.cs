namespace SvaraSaar.Core.Settings;

/// <summary>To-do reminders: a notification at a to-do's reminder time, and a morning summary of what is due.</summary>
public sealed record ReminderSettings
{
    /// <summary>Show a notification when a to-do's reminder time comes.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Each morning, one notification with my to-dos due today and those overdue (none when nothing is due).</summary>
    public bool MorningSummary { get; init; } = true;

    /// <summary>When the morning summary comes (local time). Shown at the first chance after this, once a day.</summary>
    public TimeOnly MorningAt { get; init; } = new(9, 30);
}
