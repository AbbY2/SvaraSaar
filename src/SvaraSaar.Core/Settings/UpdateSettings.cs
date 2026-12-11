namespace SvaraSaar.Core.Settings;

/// <summary>
/// "Tell me about new versions" for the installer and the portable zip (the MSIX updates itself). Off until the user
/// says yes: the check asks GitHub for the latest version number, which is a request off the PC.
/// </summary>
public sealed record UpdateSettings
{
    /// <summary>Ask GitHub once a day whether a newer version is out.</summary>
    public bool Check { get; init; }

    /// <summary>The user answered the one-time question on Today (yes or no), so it is not asked again.</summary>
    public bool Asked { get; init; }

    /// <summary>A version the user chose to skip ("0.3.30"); it is not offered again, a later one is.</summary>
    public string? Skipped { get; init; }
}
