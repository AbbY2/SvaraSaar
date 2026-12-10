namespace SvaraSaar.Core;

/// <summary>When the Windows Hello lock closes again after the window was away.</summary>
public static class LockPolicy
{
    /// <summary>
    /// True when the lock is on and the window has been hidden or in the background at least the chosen minutes
    /// (1 minute at the least, so a file picker or the Hello prompt itself never locks you out).
    /// </summary>
    public static bool ShouldLock(bool lockOn, int minutes, DateTimeOffset? awaySince, DateTimeOffset now) =>
        lockOn && awaySince is { } since && now - since >= TimeSpan.FromMinutes(Math.Max(1, minutes));
}
