using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;
using SvaraSaar.Ai;
using SvaraSaar.Core;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Settings;
using SvaraSaar.Audio;

namespace SvaraSaar.App;

/// <summary>Where the built-in notes model stands, for Settings and Today.</summary>
public sealed record BuiltInState(string Text, double? Percent = null, bool Ready = false);

/// <summary>
/// Built-in notes: a small model from the Foundry Local catalog, downloaded once into SvaraSaar's models folder and run
/// inside this process (Foundry Local picks the NPU, graphics chip or processor). It is served on 127.0.0.1 only, so
/// the notes, recap, Ask and translation code talks to it like any OpenAI-compatible endpoint. Finished conversations
/// get notes by themselves while no call is being noted (and, with "wait for the charger", only when plugged in).
/// </summary>
public sealed partial class AppHost
{
    private static readonly TimeSpan NotesEvery = TimeSpan.FromMinutes(5);
    private Uri? _builtInEndpoint;
    private string? _builtInModelId;
    private string? _builtInLoaded;
    private readonly SemaphoreSlim _builtInWake = new(0, 1);

    /// <summary>Settings were saved: look at the notes engine again now.</summary>
    private void WakeBuiltIn()
    {
        if (_builtInWake.CurrentCount == 0)
        {
            try
            {
                _builtInWake.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    public BuiltInState BuiltIn { get; private set; } = new("Not started.");

    private ChatClientNoteModel BuiltInModel() =>
        ChatClientNoteModel.ForOpenAiCompatible(_builtInEndpoint!, _builtInModelId!, null, TimeSpan.FromMinutes(20));

    private void SetBuiltIn(BuiltInState state)
    {
        BuiltIn = state;
        Raise();
    }

    /// <summary>Start (or switch) the built-in model when it is chosen, then make notes for finished conversations.</summary>
    private async Task RunBuiltInLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var delay = NotesEvery;
                try
                {
                    if (Settings.Notes.Engine != NotesEngine.BuiltIn)
                    {
                        delay = Timeout.InfiniteTimeSpan;   // until Settings are saved
                        if (BuiltIn.Ready)
                        {
                            SetBuiltIn(new BuiltInState("Off (another engine makes notes). The model stays downloaded."));
                        }
                    }
                    else
                    {
                        var wanted = Settings.Notes.BuiltInModel;
                        if (_builtInLoaded != wanted)
                        {
                            await StartBuiltInAsync(wanted).ConfigureAwait(false);
                        }

                        await MakeBuiltInNotesAsync().ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
                {
                    delay = TimeSpan.FromMinutes(5);    // waiting for the charger before a large download
                }
                catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
                {
                    AppLog.Error("built-in notes model", e);
                    SetBuiltIn(new BuiltInState("Not available: " + e.Message + " SvaraSaar tries again in 10 minutes."));
                    _builtInLoaded = null;
                    delay = TimeSpan.FromMinutes(10);
                }

                await _builtInWake.WaitAsync(delay, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task StartBuiltInAsync(string alias)
    {
        var choice = BuiltInModels.Find(alias);
        SetBuiltIn(new BuiltInState($"Starting {choice.Label}…"));
        var manager = await LocalModels.ManagerAsync(Path.Combine(Paths.ModelsDir, "foundry")).ConfigureAwait(false);
        var catalog = await manager.GetCatalogAsync(_stop.Token).ConfigureAwait(false);
        var model = await catalog.GetModelAsync(choice.Alias, _stop.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The model {choice.Alias} is not in the Foundry Local catalog.");
        if (!await model.IsCachedAsync(_stop.Token).ConfigureAwait(false))
        {
            if (Settings.Schedule.DeferOnBattery && !PowerStatus.Read().OnAc)
            {
                SetBuiltIn(new BuiltInState($"{choice.Label}: the download waits for the charger."));
                throw new OperationCanceledException("waiting for the charger");
            }

            SetBuiltIn(new BuiltInState($"Downloading {choice.Label}: 0%", 0));
            var shown = -1;
            await model.DownloadAsync(p =>
            {
                if ((int)p != shown)
                {
                    shown = (int)p;
                    SetBuiltIn(new BuiltInState($"Downloading {choice.Label}: {shown}%", shown));
                }
            }, _stop.Token).ConfigureAwait(false);
        }

        SetBuiltIn(new BuiltInState($"Loading {choice.Label}…"));
        if (_builtInModelId is { } previous && previous != model.Id &&
            await catalog.GetModelVariantAsync(previous, _stop.Token).ConfigureAwait(false) is { } old)
        {
            await old.UnloadAsync(_stop.Token).ConfigureAwait(false);   // switching models: free the memory first
        }

        await model.LoadAsync(_stop.Token).ConfigureAwait(false);
        var endpoint = await LocalModels.ServeAsync(manager).ConfigureAwait(false);
        _builtInEndpoint = endpoint;
        _builtInModelId = model.Id;
        _builtInLoaded = alias;
        AppLog.Info($"built-in notes model ready: {model.Id} at {endpoint}");
        SetBuiltIn(new BuiltInState($"Ready: {choice.Label}. Runs on this PC; notes are made after each conversation.", null, true));
    }

    /// <summary>Notes for finished conversations, while no call is being noted and (if asked) on the charger.</summary>
    private async Task MakeBuiltInNotesAsync()
    {
        if (!BuiltIn.Ready || Session?.Listening == true || (Settings.Schedule.DeferOnBattery && !PowerStatus.Read().OnAc))
        {
            return;
        }

        if (DateTimeOffset.UtcNow < _builtInRetryAfter)
        {
            return;
        }

        var summary = await MakePendingNotesAsync().ConfigureAwait(false);
        if (summary.Processed.Count > 0 || summary.Failed.Count > 0)
        {
            AppLog.Info($"built-in notes: {summary.Processed.Count} conversation(s) processed, {summary.Failed.Count} failed.");
        }

        // A meeting the model keeps failing on is tried again later and later (5, 10, 20 … minutes, at most 2 hours),
        // so a small model on a slow PC does not keep the processor busy all day.
        _builtInFailures = summary.Failed.Any(f => f.ConversationId > 0) ? _builtInFailures + 1 : 0;
        _builtInRetryAfter = _builtInFailures == 0
            ? DateTimeOffset.MinValue
            : DateTimeOffset.UtcNow + Core.Backoff.After(_builtInFailures, NotesEvery, TimeSpan.FromHours(2));
    }

    private int _builtInFailures;
    private DateTimeOffset _builtInRetryAfter = DateTimeOffset.MinValue;
}

/// <summary>The one Foundry Local manager of this process, and its local web service.</summary>
internal static class LocalModels
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static FoundryLocalManager? _manager;
    private static Uri? _endpoint;

    public static async Task<FoundryLocalManager> ManagerAsync(string cacheDir)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_manager is null)
            {
                Directory.CreateDirectory(cacheDir);
                var port = FreePort();
                // Everything Foundry Local keeps (models, its own state and logs) lives in SvaraSaar's models folder,
                // so "delete all my data" and uninstalling behave as for the other models.
                await FoundryLocalManager.CreateAsync(
                    new Configuration
                    {
                        AppName = "SvaraSaar",
                        AppDataDir = Path.Combine(cacheDir, "app"),
                        ModelCacheDir = cacheDir,
                        LogsDir = Path.Combine(cacheDir, "logs"),
                        DisableNonessentialTelemetry = true,
                        Web = new Configuration.WebService { Urls = $"http://127.0.0.1:{port}" },
                    },
                    NullLogger.Instance, null).ConfigureAwait(false);
                _manager = FoundryLocalManager.Instance;
            }

            return _manager;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Start the OpenAI-compatible service on 127.0.0.1 (once) and return its /v1 address.</summary>
    public static async Task<Uri> ServeAsync(FoundryLocalManager manager)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_endpoint is null)
            {
                await manager.StartWebServiceAsync(null).ConfigureAwait(false);
                var url = manager.Urls?.FirstOrDefault() ?? throw new InvalidOperationException("The local model service did not start.");
                _endpoint = new Uri(url.TrimEnd('/') + "/v1");
            }

            return _endpoint;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        return ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
    }
}
