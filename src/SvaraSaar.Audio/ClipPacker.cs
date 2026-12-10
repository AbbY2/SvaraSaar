namespace SvaraSaar.Audio;

/// <summary>
/// Whisper always works on a 30 s window, so short clips of the same source are joined into one
/// window (with a little silence between them) and transcribed in one pass. PA measured 2.9x real
/// time packed vs 0.6x clip by clip.
/// </summary>
public static class ClipPacker
{
    public static readonly TimeSpan Spacing = TimeSpan.FromSeconds(0.4);

    /// <summary>The oldest clip plus the next clips of the same source that fit in one window.</summary>
    public static IReadOnlyList<QueuedClip> NextGroup(
        IReadOnlyList<QueuedClip> pending, double maxWindowSeconds = 28, double maxGapSeconds = 120)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Count == 0)
        {
            return [];
        }

        var first = pending[0];
        var group = new List<QueuedClip> { first };
        var total = first.Duration;
        var lastEnd = first.End;
        foreach (var clip in pending.Skip(1))
        {
            if (clip.Source != first.Source ||
                (clip.Start - lastEnd).TotalSeconds > maxGapSeconds ||
                (total + clip.Duration + Spacing).TotalSeconds > maxWindowSeconds)
            {
                break;
            }

            group.Add(clip);
            total += clip.Duration + Spacing;
            lastEnd = clip.End;
        }

        return group;
    }
}
