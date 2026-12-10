using SvaraSaar.Core.Settings;

namespace SvaraSaar.Core;

/// <summary>Decides from the schedule alone whether listening must be off.</summary>
public static class ListeningSchedule
{
    /// <summary>Why listening is off right now because of the schedule, or null when it may run.</summary>
    public static string? OffReason(ScheduleSettings schedule, DateTime localNow)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var time = TimeOnly.FromDateTime(localNow);
        if (schedule.WorkHours.Enabled &&
            (!schedule.WorkDays.Contains(localNow.DayOfWeek) || !schedule.WorkHours.Contains(time)))
        {
            return "outside work hours";
        }

        return schedule.Lunch.Enabled && schedule.Lunch.Contains(time) ? "lunch break" : null;
    }
}
