using Microsoft.UI.Dispatching;

namespace SvaraSaar.App;

/// <summary>
/// Runs work queued onto the UI thread (DispatcherQueue callbacks, timer ticks) so that an error is logged and the app
/// keeps running. An exception escaping such a callback never reaches Application.UnhandledException: WinUI ends the
/// process at once (0xc000027b in CoreMessagingXP.dll) and nothing is logged. Found live: SvaraSaar vanished that way on
/// 12 Nov and 14 Nov with an empty error log.
/// </summary>
internal static class UiGuard
{
    public static void Run(string where, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Core.AppLog.Error($"UI error in {where} (kept running)", e);
        }
    }

    /// <summary>Queue <paramref name="action"/> on the UI thread, guarded.</summary>
    public static bool Enqueue(this DispatcherQueue queue, string where, Action action) =>
        queue.TryEnqueue(() => Run(where, action));

    /// <summary>Queue <paramref name="action"/> on the UI thread at a priority, guarded.</summary>
    public static bool Enqueue(this DispatcherQueue queue, DispatcherQueuePriority priority, string where, Action action) =>
        queue.TryEnqueue(priority, () => Run(where, action));

    /// <summary>Queue async UI work, guarded (an async lambda passed to TryEnqueue is async void).</summary>
    public static bool Enqueue(this DispatcherQueue queue, DispatcherQueuePriority priority, string where, Func<Task> work) =>
        queue.TryEnqueue(priority, async () =>
        {
            try
            {
                await work().ConfigureAwait(true);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Core.AppLog.Error($"UI error in {where} (kept running)", e);
            }
        });
}
