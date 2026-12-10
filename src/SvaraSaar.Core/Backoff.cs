namespace SvaraSaar.Core;

/// <summary>How long to wait before trying again after repeated failures.</summary>
public static class Backoff
{
    /// <summary>first, 2×first, 4×first … after each failure in a row, never more than <paramref name="max"/>; zero with no failures.</summary>
    public static TimeSpan After(int failures, TimeSpan first, TimeSpan max)
    {
        if (failures <= 0)
        {
            return TimeSpan.Zero;
        }

        var wait = first * Math.Pow(2, Math.Min(failures - 1, 20));
        return wait > max ? max : wait;
    }
}
