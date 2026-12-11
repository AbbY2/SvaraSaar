using SvaraSaar.Core;
using SvaraSaar.Core.Settings;
using SvaraSaar.Integrations;

namespace SvaraSaar.App;

/// <summary>
/// "SvaraSaar 0.3.30 is ready": once a day, if the user said yes, ask GitHub for the latest release. Nothing is
/// downloaded or installed on its own; Today shows the notice and the user chooses. The MSIX updates itself, so a
/// packaged copy never checks.
/// </summary>
public sealed partial class AppHost
{
    private static readonly TimeSpan UpdateCheckEvery = TimeSpan.FromHours(24);
    private static readonly HttpClient UpdateHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private DateTimeOffset _updateCheckedAt = DateTimeOffset.MinValue;

    /// <summary>This copy's version (from the build), for example 0.3.29.</summary>
    public static Version CurrentVersion { get; } = typeof(AppHost).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>The installer and the zip can check; the MSIX is kept up to date by Windows.</summary>
    public static bool CanCheckForUpdates => !AppStartup.IsPackaged;

    /// <summary>Installed with the Setup.exe (its uninstaller sits next to the app), so the update is the next Setup.exe.</summary>
    public static bool InstalledWithSetup { get; } =
        Environment.ProcessPath is { } exe && File.Exists(Path.Combine(Path.GetDirectoryName(exe) ?? "", "unins000.exe"));

    /// <summary>A newer version the user has not skipped, or null.</summary>
    public AvailableUpdate? Update { get; private set; }

    /// <summary>Why the last check failed (no network, GitHub busy), or null. Shown in Settings only.</summary>
    public string? UpdateError { get; private set; }

    /// <summary>When the last check finished, or null before the first one.</summary>
    public DateTimeOffset? UpdateCheckedAt => _updateCheckedAt == DateTimeOffset.MinValue ? null : _updateCheckedAt;

    /// <summary>Today asks once whether to check, after the user has used the app (the welcome is done).</summary>
    public bool ShouldOfferUpdateChecks => CanCheckForUpdates && !Settings.Updates.Asked && !Settings.Updates.Check;

    /// <summary>The answer to Today's one-time question. Yes checks straight away.</summary>
    public void AnswerUpdateOffer(bool check)
    {
        SaveSettings(Settings with { Updates = Settings.Updates with { Check = check, Asked = true } });
        Events.Log("update_check_setting", check ? "on" : "off");
        if (check)
        {
            _ = CheckForUpdateAsync(force: true);
        }
    }

    /// <summary>"Skip this version": it is not offered again; a later one is.</summary>
    public void SkipUpdate(AvailableUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        SaveSettings(Settings with { Updates = Settings.Updates with { Skipped = update.Number } });
        Update = null;
        Raise();
    }

    /// <summary>Ask GitHub now (Settings' "Check now", or the daily loop). Returns the update or null; never throws.</summary>
    public async Task<AvailableUpdate?> CheckForUpdateAsync(bool force = false)
    {
        if (!CanCheckForUpdates || (!force && !Settings.Updates.Check))
        {
            return null;
        }

        await _updateGate.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            Update = await ReleaseFeed.CheckAsync(UpdateHttp, CurrentVersion, Settings.Updates.Skipped, _stop.Token).ConfigureAwait(false);
            UpdateError = null;
            AppLog.Info(Update is { } u ? $"update available: {u.Number}" : $"up to date ({Updates.Format(CurrentVersion)})");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !_stop.IsCancellationRequested)
        {
            UpdateError = e is TaskCanceledException ? "GitHub did not answer in time." : e.Message;
            AppLog.Info($"update check failed: {UpdateError}");
        }
        finally
        {
            _updateCheckedAt = DateTimeOffset.Now;
            _updateGate.Release();
        }

        Raise();
        return Update;
    }

    /// <summary>Once a day while the app runs, when the user turned the check on.</summary>
    private async Task RunUpdateLoopAsync()
    {
        if (!CanCheckForUpdates)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), _stop.Token).ConfigureAwait(false);   // let start-up work finish first
            do
            {
                if (Settings.Updates.Check && DateTimeOffset.Now - _updateCheckedAt >= UpdateCheckEvery)
                {
                    await CheckForUpdateAsync().ConfigureAwait(false);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // SvaraSaar is closing.
        }
    }
}
