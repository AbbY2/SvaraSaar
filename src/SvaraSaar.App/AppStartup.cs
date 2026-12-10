using Microsoft.Windows.AppLifecycle;
using StartupTask = Windows.ApplicationModel.StartupTask;
using StartupTaskState = Windows.ApplicationModel.StartupTaskState;

namespace SvaraSaar.App;

/// <summary>
/// Start at login. Installed from the MSIX package, SvaraSaar uses the package's StartupTask, which the user
/// can also turn off in Settings → Apps → Startup. Run unpackaged (dotnet run, zip), it uses the HKCU Run value.
/// </summary>
public static partial class AppStartup
{
    /// <summary>Must match the TaskId in Package.appxmanifest.</summary>
    public const string TaskId = "SvaraSaarStartup";

    private const int AppModelErrorNoPackage = 15700;

    // GetCurrentPackageFullName answers without throwing (Package.Current throws a COM error when unpackaged).
    private static readonly unsafe Lazy<bool> Packaged = new(() =>
    {
        var length = 0;
        return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
    });

    /// <summary>True when running from the installed MSIX package.</summary>
    public static bool IsPackaged => Packaged.Value;

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    private static unsafe partial int GetCurrentPackageFullName(ref int packageFullNameLength, char* packageFullName);

    /// <summary>True when Windows started SvaraSaar at sign-in, so it should stay in the tray.</summary>
    public static bool StartedInBackground()
    {
        if (Environment.GetCommandLineArgs().Contains(Pipeline.LoginStartup.BackgroundArgument))
        {
            return true;
        }

        try
        {
            return IsPackaged && Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind == ExtendedActivationKind.StartupTask;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <summary>
    /// At launch: a Run value written by SvaraSaar 0.3.6 or older for this very exe gets its missing "enabled" flag, so
    /// Windows starts it at the next sign-in. Other copies (test builds) leave it alone. Logged when it happens.
    /// </summary>
    public static void RepairSignInStart()
    {
        if (IsPackaged || Environment.ProcessPath is not { } exe)
        {
            return;
        }

        try
        {
            var login = new Pipeline.LoginStartup();
            if (login.Command is { } command && command.Contains($"\"{exe}\"", StringComparison.OrdinalIgnoreCase) && login.RepairApproval())
            {
                Core.AppLog.Info("start at sign-in: added the missing \"enabled\" flag Windows needs");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Core.AppLog.Error("could not repair start at sign-in", ex);
        }
    }

    public static async Task<bool> IsEnabledAsync()
    {
        if (!IsPackaged)
        {
            return new Pipeline.LoginStartup().IsEnabled;
        }

        var task = await StartupTask.GetAsync(TaskId);
        return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
    }

    /// <summary>Turn start at login on or off. Returns a message when Windows would not allow the change.</summary>
    public static async Task<string?> SetAsync(bool on)
    {
        if (!IsPackaged)
        {
            var login = new Pipeline.LoginStartup();
            if (on && Environment.ProcessPath is { } exe)
            {
                login.Enable(exe);
            }
            else if (!on)
            {
                login.Disable();
            }

            return null;
        }

        var task = await StartupTask.GetAsync(TaskId);
        if (!on)
        {
            if (task.State is StartupTaskState.Enabled)
            {
                task.Disable();
            }

            return task.State is StartupTaskState.EnabledByPolicy ? "Your organisation keeps SvaraSaar starting at sign-in." : null;
        }

        var state = task.State is StartupTaskState.Disabled ? await task.RequestEnableAsync() : task.State;
        return state switch
        {
            StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => null,
            StartupTaskState.DisabledByUser => "Start at sign-in was turned off in Windows Settings → Apps → Startup. Turn it on there.",
            StartupTaskState.DisabledByPolicy => "Your organisation does not allow apps to start at sign-in.",
            _ => "Windows did not allow start at sign-in.",
        };
    }
}
