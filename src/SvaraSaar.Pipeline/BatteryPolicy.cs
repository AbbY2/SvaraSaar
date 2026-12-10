using SvaraSaar.Audio;

namespace SvaraSaar.Pipeline;

/// <summary>
/// PA's battery rule: on battery, local speech-to-text waits for the charger (it is the heaviest work SvaraSaar
/// does). Capture continues, so nothing is lost: clips wait in the crash-safe spool. When a cloud engine is
/// doing the work there is nothing to save, so it never waits.
/// </summary>
public static class BatteryPolicy
{
    public const string OnBattery = "on battery: transcribing when you plug in";

    public static string? HoldReason(bool deferOnBattery, PowerState power, bool cloudDoesTheWork) =>
        deferOnBattery && !power.OnAc && !cloudDoesTheWork ? OnBattery : null;
}
