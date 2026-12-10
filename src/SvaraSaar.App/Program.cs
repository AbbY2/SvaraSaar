using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace SvaraSaar.App;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN) so only one SvaraSaar runs: two copies would fight over
/// the microphone and the database. A second launch passes its activation to the running copy, which shows
/// its window, and then exits.
/// </summary>
public static partial class Program
{
    private const string InstanceKey = "SvaraSaar.Main";

    [STAThread]
    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        WaitForPreviousCopy(args);
        var instance = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!instance.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // This copy was just started by the user, so it may bring a window forward: pass that right on to the
            // running copy, so its window (or the quick add box) comes to the front instead of flashing in the taskbar.
            AllowSetForegroundWindow(unchecked((int)instance.ProcessId));
            // Redirect from a thread-pool thread: blocking this STA thread on the call can deadlock.
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }

        QuickAddAtStart = WantsQuickAdd(Environment.GetCommandLineArgs());
        instance.Activated += (_, e) => App.OnRedirectedActivation(
            e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch && WantsQuickAdd(launch.Arguments.Split(' ')));
        Application.Start(init =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    /// <summary>"SvaraSaar.exe --quick-add" opens the quick add box (for a pinned shortcut, Win+R or PowerToys).</summary>
    public const string QuickAddArgument = "--quick-add";

    /// <summary>This first copy was started with --quick-add.</summary>
    public static bool QuickAddAtStart { get; private set; }

    private static bool WantsQuickAdd(IEnumerable<string> args) => args.Any(a => string.Equals(a.Trim('"'), QuickAddArgument, StringComparison.OrdinalIgnoreCase));

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    /// <summary>The argument a restart passes: the process id of the copy that is closing.</summary>
    public const string AfterArgument = "--after";

    /// <summary>
    /// A restart (after a restore or "delete all") starts this copy while the old one is still closing. Without
    /// waiting, the old copy would still own the single-instance key and this one would hand itself over and exit.
    /// </summary>
    private static void WaitForPreviousCopy(string[] args)
    {
        var i = Array.IndexOf(args, AfterArgument);
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pid))
        {
            return;
        }

        try
        {
            using var previous = System.Diagnostics.Process.GetProcessById(pid);
            if (previous.ProcessName.Equals(System.Diagnostics.Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                previous.WaitForExit(TimeSpan.FromSeconds(30));
            }
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }
}
