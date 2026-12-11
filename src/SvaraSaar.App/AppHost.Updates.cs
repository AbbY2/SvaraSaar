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

    /// <summary>"Update now" can be offered: installed with the Setup.exe and the release has a checked installer.</summary>
    public bool CanInstallUpdate => InstalledWithSetup && Update is { CanInstall: true };

    /// <summary>Why "Update now" has to wait right now (a call is being noted), or null.</summary>
    public string? UpdateBlockedReason =>
        Session?.Listening == true ? "A call is being noted. SvaraSaar updates once it ends, so nothing is lost." : null;

    private Task<string>? _download;

    /// <summary>How far the installer download is (for Today's bar), or null when none is running.</summary>
    public DownloadProgress? UpdateDownload { get; private set; }

    /// <summary>
    /// Download the new installer into the data folder's updates folder and check its SHA-256. One download at a time:
    /// asking again while it runs (say after leaving Today and coming back) waits for the same one. Returns the path;
    /// throws with a readable message when it can't (no network, stalled, checksum mismatch).
    /// </summary>
    public Task<string> DownloadUpdateAsync()
    {
        if (_download is { IsCompleted: false } running)
        {
            return running;
        }

        if (Update is not { CanInstall: true } update)
        {
            return Task.FromException<string>(new InvalidOperationException("There is no update to install."));
        }

        return _download = Task.Run(async () =>
        {
            UpdateDownload = new DownloadProgress(0, null);
            try
            {
                var folder = Path.Combine(Paths.DataDir, "updates");
                var progress = new SyncProgress(p => UpdateDownload = p);
                var path = await UpdateDownloader.DownloadSetupAsync(DownloadHttp, update, folder, progress, _stop.Token).ConfigureAwait(false);
                Events.Log("update_downloaded", update.Number);
                AppLog.Info($"update {update.Number} downloaded and checked: {path}");
                return path;
            }
            finally
            {
                UpdateDownload = null;
            }
        });
    }

    private sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    /// <summary>
    /// Start the checked installer silently; it replaces this copy and starts the new one (Setup's /RELAUNCH=1). The
    /// caller quits SvaraSaar right after, so the files are free.
    /// </summary>
    public void StartInstaller(string setupPath)
    {
        ArgumentNullException.ThrowIfNull(setupPath);
        Events.Log("update_install", Path.GetFileName(setupPath));
        AppLog.Info($"starting installer {setupPath}");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setupPath)
        {
            Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1",
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(setupPath)!,
        })?.Dispose();
    }

    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(30) };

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
