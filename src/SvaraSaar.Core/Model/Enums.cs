namespace SvaraSaar.Core.Model;

/// <summary>Where a piece of speech was heard.</summary>
public enum AudioSourceKind
{
    /// <summary>The user's microphone.</summary>
    Me,

    /// <summary>The call app's audio (the other side of Teams, Zoom or a browser call).</summary>
    Call,
}

public enum ConversationStatus
{
    Open,
    Ended,
    Processing,
    Processed,
    Skipped,
    Error,
}

public enum ConversationCategory
{
    Work,
    Personal,
    SmallTalk,
}

public enum NoteType
{
    BugExplanation,
    FeatureRequirement,
    Decision,
    Info,
    Question,
}

public enum TodoKind
{
    BugFix,
    Enhancement,
    Deploy,
    Git,
    TestVerify,
    FollowUp,
    DecisionPending,
    Learning,
    Personal,
    Other,
}

public enum TodoStatus
{
    Open,
    Done,
    Dropped,
}

/// <summary>Board column for an open to-do. Done to-dos use <see cref="TodoStatus.Done"/>.</summary>
public enum TodoStage
{
    Todo,
    Doing,
    Blocked,
}

public enum SpeakerKind
{
    /// <summary>The user's own voice.</summary>
    Me,

    /// <summary>Named by the user.</summary>
    Named,

    /// <summary>Placeholder name the user has not checked yet.</summary>
    Auto,
}

/// <summary>Who or what made an item, so re-processing never overwrites the user's own work.</summary>
public enum ItemOrigin
{
    Ai,
    Assistant,
    Manual,
}
