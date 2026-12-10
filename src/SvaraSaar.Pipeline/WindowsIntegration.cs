using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SvaraSaar.Pipeline;

/// <summary>
/// Start at login for the unpackaged app: a value under HKCU\...\Run (no admin rights), plus its "enabled" flag under
/// Explorer\StartupApproved\Run, which is what Task Manager's Startup tab and Settings › Apps › Startup switch. Found live
/// (Windows 26H2 build 26300, 25 and 26 Nov): with the Run value alone Windows started every approved entry but skipped
/// SvaraSaar without a word, two sign-ins in a row. The MSIX package uses a StartupTask instead. Key paths can be
/// changed for tests.
/// </summary>
public sealed class LoginStartup(
    string runKeyPath = LoginStartup.DefaultRunKey,
    string valueName = "SvaraSaar",
    string approvedKeyPath = LoginStartup.DefaultApprovedKey)
{
    public const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>The argument that makes SvaraSaar start quietly in the tray.</summary>
    public const string BackgroundArgument = "--background";

    // Task Manager's format: 4 bytes of state (an odd first byte means turned off), then the FILETIME it was turned off.
    private static readonly byte[] Approved = [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>True when the Run value exists and the user has not turned SvaraSaar off in Task Manager or Settings.</summary>
    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKeyPath);
            return key?.GetValue(valueName) is string && !TurnedOffInWindows;
        }
    }

    /// <summary>True when Task Manager's Startup tab (or Settings › Apps › Startup) has SvaraSaar turned off.</summary>
    public bool TurnedOffInWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(approvedKeyPath);
            return key?.GetValue(valueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
        }
    }

    public string? Command
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKeyPath);
            return key?.GetValue(valueName) as string;
        }
    }

    /// <summary>
    /// Start at sign-in was turned on by an older SvaraSaar that wrote only the Run value: add the "enabled" flag, unless
    /// Windows already has a choice for SvaraSaar (the user turned it off in Task Manager: that stays off). Returns true
    /// when the flag was added.
    /// </summary>
    public bool RepairApproval()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(runKeyPath))
        {
            if (run?.GetValue(valueName) is not string)
            {
                return false;
            }
        }

        using var approved = Registry.CurrentUser.CreateSubKey(approvedKeyPath, writable: true);
        if (approved.GetValue(valueName) is not null)
        {
            return false;
        }

        approved.SetValue(valueName, Approved, RegistryValueKind.Binary);
        return true;
    }

    /// <summary>The user turned it on in SvaraSaar: the Run value and the "enabled" flag (as Task Manager's Enable sets it).</summary>
    public void Enable(string exePath)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(runKeyPath, writable: true))
        {
            key.SetValue(valueName, $"\"{exePath}\" {BackgroundArgument}", RegistryValueKind.String);
        }

        using var approved = Registry.CurrentUser.CreateSubKey(approvedKeyPath, writable: true);
        approved.SetValue(valueName, Approved, RegistryValueKind.Binary);
    }

    public void Disable()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true))
        {
            key?.DeleteValue(valueName, throwOnMissingValue: false);
        }

        using var approved = Registry.CurrentUser.OpenSubKey(approvedKeyPath, writable: true);
        approved?.DeleteValue(valueName, throwOnMissingValue: false);
    }
}

/// <summary>
/// Ask Windows to restart SvaraSaar (in the tray) if it crashes or hangs after running for at least a minute.
/// A normal quit is not restarted.
/// </summary>
public static partial class CrashRestart
{
    public static bool Register() => RegisterApplicationRestart(LoginStartup.BackgroundArgument, 0) == 0;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string commandLine, int flags);
}
