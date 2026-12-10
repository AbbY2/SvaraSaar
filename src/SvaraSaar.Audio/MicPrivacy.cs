using Microsoft.Win32;

namespace SvaraSaar.Audio;

/// <summary>
/// Windows' microphone privacy switches (Settings › Privacy › Microphone), read only: "Microphone access" for the PC
/// and "Let desktop apps access your microphone". When either says Deny, a desktop app like SvaraSaar hears silence.
/// </summary>
public static class MicPrivacy
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>False when Windows denies the microphone to desktop apps; null when it cannot be told.</summary>
    public static bool? AllowedForDesktopApps()
    {
        try
        {
            if (Value(Registry.LocalMachine, Store) == "Deny" || Value(Registry.CurrentUser, Store) == "Deny" ||
                Value(Registry.CurrentUser, Store + @"\NonPackaged") == "Deny")
            {
                return false;
            }

            return Value(Registry.CurrentUser, Store) is null ? null : true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static string? Value(RegistryKey hive, string path)
    {
        using var key = hive.OpenSubKey(path);
        return key?.GetValue("Value") as string;
    }
}
