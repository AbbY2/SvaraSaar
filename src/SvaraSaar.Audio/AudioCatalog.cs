using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SvaraSaar.Audio;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>An app that has an audio session on a speaker endpoint (it is playing or has played sound).</summary>
public sealed record AudioApp(uint ProcessId, string ProcessName, string DisplayName, bool Active, string Endpoint);

/// <summary>Lists microphones, speakers and the apps that play audio, and finds the call app.</summary>
public static class AudioCatalog
{
    /// <summary>Process names of call apps, in the order SvaraSaar prefers them when several are open.</summary>
    public static IReadOnlyList<string> KnownCallApps { get; } =
        ["ms-teams", "teams", "zoom", "webex", "ciscocollabhost", "slack", "discord", "msedge", "chrome", "firefox", "brave",
         // Other browsers people run Teams, Meet and Zoom in (the process name of the browser's exe):
         "zen", "vivaldi", "opera", "arc", "librewolf", "floorp", "waterfox", "thorium", "chromium", "yandex"];

    public static IReadOnlyList<AudioDevice> Microphones() => Devices(DataFlow.Capture, Role.Communications);

    public static IReadOnlyList<AudioDevice> Speakers() => Devices(DataFlow.Render, Role.Multimedia);

    public static IReadOnlyList<AudioApp> AppsPlayingAudio()
    {
        var apps = new List<AudioApp>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                var manager = device.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    using var s = sessions[i];
                    if (s.IsSystemSoundsSession || s.GetProcessID == 0)
                    {
                        continue;
                    }

                    apps.Add(new AudioApp(s.GetProcessID, ProcessName(s.GetProcessID), s.DisplayName ?? "",
                        s.State == AudioSessionState.AudioSessionStateActive, device.FriendlyName));
                }
            }
        }

        return apps;
    }

    /// <summary>
    /// The process to capture for <paramref name="app"/>: a process id, a process-name fragment, or "auto"
    /// (the first known call app with an audio session). Apps playing sound right now win.
    /// </summary>
    public static AudioApp? FindCallApp(string app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var apps = AppsPlayingAudio();
        if (uint.TryParse(app, out var pid))
        {
            return apps.FirstOrDefault(a => a.ProcessId == pid)
                   ?? new AudioApp(pid, ProcessName(pid), "", false, "");
        }

        IEnumerable<AudioApp> matches = app.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? apps.Where(a => KnownCallApps.Contains(a.ProcessName.ToLowerInvariant()))
                  .OrderBy(a => KnownCallApps.ToList().IndexOf(a.ProcessName.ToLowerInvariant()))
            : apps.Where(a => a.ProcessName.Contains(app, StringComparison.OrdinalIgnoreCase));
        return matches.OrderByDescending(a => a.Active).FirstOrDefault();
    }

    private static List<AudioDevice> Devices(DataFlow flow, Role role)
    {
        using var enumerator = new MMDeviceEnumerator();
        string? defaultId = null;
        if (enumerator.TryGetDefaultAudioEndpoint(flow, role, out var def))
        {
            using (def)
            {
                defaultId = def.ID;
            }
        }

        var list = new List<AudioDevice>();
        foreach (var d in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (d)
            {
                list.Add(new AudioDevice(d.ID, d.FriendlyName, d.ID == defaultId));
            }
        }

        return list;
    }

    private static string ProcessName(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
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
