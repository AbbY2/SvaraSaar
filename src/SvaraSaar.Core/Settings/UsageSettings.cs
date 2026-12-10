namespace SvaraSaar.Core.Settings;

/// <summary>
/// A daily limit and price for one engine, for the usage meter. <see cref="Engine"/> matches any engine name
/// that contains it (case-insensitive), for example "groq" or "gpt-4o-mini". Leave a limit at 0 for none.
/// Prices are what your provider charges; SvaraSaar ships no prices because they change.
/// </summary>
public sealed record UsageLimit
{
    public string Engine { get; init; } = "";

    /// <summary>Speech-to-text minutes per day (for example a free tier's audio limit).</summary>
    public double DailyAudioMinutes { get; init; }

    /// <summary>Model tokens (input + output) per day.</summary>
    public long DailyTokens { get; init; }

    /// <summary>Requests per day.</summary>
    public int DailyRequests { get; init; }

    public decimal PricePerAudioHour { get; init; }

    public decimal PricePerMillionInputTokens { get; init; }

    public decimal PricePerMillionOutputTokens { get; init; }
}

public sealed record UsageSettings
{
    /// <summary>Engines with limits or prices. Local engines (Whisper on this PC) are free and need none.</summary>
    public IReadOnlyList<UsageLimit> Limits { get; init; } = [];

    /// <summary>Warn once a day when a limit reaches this share.</summary>
    public int WarnAtPercent { get; init; } = 80;

    /// <summary>Shown next to costs, for example "$" or "₹".</summary>
    public string Currency { get; init; } = "$";
}

/// <summary>Keyboard shortcuts that work anywhere in Windows, for example "Ctrl+Alt+P". Empty = off.</summary>
public sealed record HotkeySettings
{
    public bool Enabled { get; init; } = true;

    public string Pause { get; init; } = "Ctrl+Alt+P";

    public string PrivateMode { get; init; } = "Ctrl+Alt+H";

    public string MarkMoment { get; init; } = "Ctrl+Alt+M";

    /// <summary>Opens the quick add box: type a to-do in one line, with "kal 10 baje", "friday", "@Ravi".</summary>
    public string QuickAdd { get; init; } = "Ctrl+Alt+T";

    /// <summary>"Start notes" for the call waiting for your OK, from any app (the same as the meeting bar's button).</summary>
    public string StartNotes { get; init; } = "Ctrl+Alt+N";
}

/// <summary>The commitments tracker: promises you made and promises made to you, with a weekly digest.</summary>
public sealed record CommitmentSettings
{
    public bool WeeklyDigest { get; init; } = true;

    public DayOfWeek DigestDay { get; init; } = DayOfWeek.Monday;

    /// <summary>Hour of the day (local) from which the digest notification is shown.</summary>
    public int DigestHour { get; init; } = 9;

    /// <summary>An open promise with no due date counts as going stale after this many days.</summary>
    public int StaleAfterDays { get; init; } = 14;
}
