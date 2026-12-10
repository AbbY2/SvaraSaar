using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using SvaraSaar.Core.Meetings;

namespace SvaraSaar.Audio;

/// <summary>A process with an active capture (microphone) session.</summary>
public sealed record MicUser(uint ProcessId, string ProcessName, string Device);

/// <summary>
/// Which apps are using a microphone right now: the active audio sessions on every capture endpoint,
/// the same information behind the Windows microphone indicator. SvaraSaar's own process is left out.
/// </summary>
public sealed class MicUsageProbe(IReadOnlyCollection<string>? callApps = null) : IMicUsageSource
{
    private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

    public IReadOnlyCollection<string> CallApps { get; } = callApps ?? AudioCatalog.KnownCallApps;

    public static IReadOnlyList<MicUser> ActiveMicUsers()
    {
        var users = new List<MicUser>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
            {
                var manager = device.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    using var s = sessions[i];
                    var pid = s.GetProcessID;
                    if (pid == 0 || pid == OwnProcessId || s.State != AudioSessionState.AudioSessionStateActive)
                    {
                        continue;
                    }

                    users.Add(new MicUser(pid, NameOf(pid), device.FriendlyName));
                }
            }
        }

        return users;
    }

    /// <summary>Call apps (resolved to their root process) that use a microphone now, best-known app first.</summary>
    public IReadOnlyList<CallAppUse> CallAppsUsingMic()
    {
        var users = ActiveMicUsers();
        if (users.Count == 0)
        {
            return [];
        }

        var table = ProcessTree.Snapshot();
        var order = CallApps.ToList();
        var roots = users
            .Select(u => ProcessTree.CallAppRoot(u.ProcessId, table, CallApps))
            .OfType<ProcessRow>()
            .DistinctBy(r => r.ProcessId)
            .OrderBy(r => order.IndexOf(r.Name))
            .ToList();
        if (roots.Count == 0)
        {
            return [];
        }

        var playing = AudioCatalog.AppsPlayingAudio();
        return [.. roots.Select(r => new CallAppUse(r.ProcessId, r.Name, AudioProcessIn(r.ProcessId, playing, table)))];
    }

    /// <summary>True while a process in the app's tree has an active speaker session (the call is still playing).</summary>
    public bool IsPlayingAudio(CallAppUse app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var table = ProcessTree.Snapshot();
        return AudioCatalog.AppsPlayingAudio().Any(a => a.Active && (a.ProcessId == app.CaptureProcessId || ProcessTree.IsInTree(a.ProcessId, app.ProcessId, table)));
    }

    /// <summary>The process in the app's tree that owns a speaker audio session (an active one first), or null.</summary>
    public static uint? AudioProcessIn(uint rootId, IReadOnlyList<AudioApp> playing, IReadOnlyDictionary<uint, ProcessRow> table) =>
        playing.Where(a => ProcessTree.IsInTree(a.ProcessId, rootId, table))
               .OrderByDescending(a => a.Active)
               .Select(a => (uint?)a.ProcessId)
               .FirstOrDefault();

    private static string NameOf(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName.ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return "?";
        }
        catch (InvalidOperationException)
        {
            return "?";
        }
    }
}
