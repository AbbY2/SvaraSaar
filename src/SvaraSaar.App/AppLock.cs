using Microsoft.Win32;
using Windows.Security.Credentials.UI;

namespace SvaraSaar.App;

/// <summary>
/// The Windows Hello lock. While locked, the main window shows only an unlock screen, the meeting bar shows no
/// captions and notifications carry no meeting text. Listening is not affected. It locks when SvaraSaar starts, when
/// Windows is locked, and when the window has been hidden or in the background for the chosen time.
/// </summary>
public sealed class AppLock : IDisposable
{
    private readonly Func<(bool On, int Minutes)> _settings;
    private DateTimeOffset? _awaySince;

    public AppLock(Func<(bool On, int Minutes)> settings)
    {
        _settings = settings;
        Locked = settings().On;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    /// <summary>Raised on the thread that changed the state; listeners marshal to the UI thread themselves.</summary>
    public event EventHandler? Changed;

    public bool Locked { get; private set; }

    public bool Enabled => _settings().On;

    public void Lock()
    {
        if (Enabled && !Locked)
        {
            Locked = true;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Lock off (setting turned off): show everything again.</summary>
    public void Release()
    {
        if (Locked)
        {
            Locked = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The window went to the background or was hidden.</summary>
    public void WindowAway(DateTimeOffset now) => _awaySince ??= now;

    /// <summary>The window is in front again: lock if it was away for the chosen time.</summary>
    public void WindowBack(DateTimeOffset now)
    {
        var (on, minutes) = _settings();
        if (Core.LockPolicy.ShouldLock(on, minutes, _awaySince, now))
        {
            Lock();
        }

        _awaySince = null;
    }

    /// <summary>Null when Windows Hello can be used on this PC, otherwise why not (in plain words).</summary>
    public static async Task<string?> UnavailableReasonAsync()
    {
        try
        {
            return await UserConsentVerifier.CheckAvailabilityAsync() switch
            {
                UserConsentVerifierAvailability.Available => null,
                UserConsentVerifierAvailability.NotConfiguredForUser => "Windows Hello is not set up. Add a PIN, face or fingerprint in Windows Settings → Accounts → Sign-in options.",
                UserConsentVerifierAvailability.DisabledByPolicy => "Windows Hello is turned off by your organisation's policy.",
                UserConsentVerifierAvailability.DeviceBusy => "Windows Hello is busy. Try again in a moment.",
                _ => "This PC has no Windows Hello sign-in.",
            };
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return "Windows Hello could not be reached: " + e.Message;
        }
    }

    /// <summary>Ask Windows Hello for the person at the PC. Null when verified, otherwise why not (in plain words).</summary>
    public static async Task<string?> VerifyAsync(nint window, string message)
    {
        // Desktop apps must name the window the Hello prompt belongs to (the plain RequestVerificationAsync is for UWP).
        var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, message);
        Core.AppLog.Info($"windows hello: {result}");
        return result switch
        {
            UserConsentVerificationResult.Verified => null,
            UserConsentVerificationResult.Canceled => "Windows Hello was cancelled.",
            UserConsentVerificationResult.RetriesExhausted => "Too many tries. Wait a moment and try again.",
            UserConsentVerificationResult.DeviceBusy => "Windows Hello is busy. Try again in a moment.",
            UserConsentVerificationResult.NotConfiguredForUser => "Windows Hello is not set up. Add a PIN, face or fingerprint in Windows Settings → Accounts → Sign-in options.",
            UserConsentVerificationResult.DisabledByPolicy => "Windows Hello is turned off by your organisation's policy.",
            _ => $"Windows Hello is not available ({result}).",
        };
    }

    /// <summary>
    /// Set by the app: turn the lock setting off. Used when Windows Hello is no longer set up on this PC, so you are
    /// never shut out of your own meetings (Windows sign-in still guards the PC, as with the lock off).
    /// </summary>
    public Action<string>? TurnOff { get; set; }

    /// <summary>Unlock after Windows Hello says yes. Returns (unlocked, what to tell the person).</summary>
    public async Task<(bool Unlocked, string? Message)> UnlockAsync(nint window)
    {
        if (!Locked)
        {
            return (true, null);
        }

        if (await UnavailableReasonAsync().ConfigureAwait(true) is { } gone && !gone.Contains("busy", StringComparison.Ordinal))
        {
            TurnOff?.Invoke(gone);
            Release();
            return (true, "The lock was turned off because Windows Hello is no longer available: " + gone);
        }

        if (await VerifyAsync(window, "Unlock SvaraSaar to see your meetings").ConfigureAwait(true) is { } why)
        {
            return (false, why);
        }

        Locked = false;
        _awaySince = null;
        Changed?.Invoke(this, EventArgs.Empty);
        return (true, null);
    }

    public void Dispose() => SystemEvents.SessionSwitch -= OnSessionSwitch;

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            Lock();
        }
    }
}
