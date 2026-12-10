namespace SvaraSaar.Core.Settings;

/// <summary>Automatic encrypted copies of the database, so a broken disk file or a lost PC does not lose every meeting.</summary>
public sealed record BackupSettings
{
    /// <summary>Make a copy once a day while no call is being noted.</summary>
    public bool Automatic { get; init; } = true;

    /// <summary>How many copies to keep (the oldest are removed). Copies hold transcripts, so keep this small.</summary>
    public int Keep { get; init; } = 7;

    /// <summary>Where copies go; null = the backups folder next to the database. A OneDrive or USB folder keeps them off this PC.</summary>
    public string? Folder { get; init; }
}
