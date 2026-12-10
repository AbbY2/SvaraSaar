using SvaraSaar.Audio;
using SvaraSaar.Core.Meetings;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Pipeline;

/// <summary>The captures for one call: the mic (with Windows echo cancellation when available) and only the call app.</summary>
public static class CallCaptures
{
    public static IReadOnlyList<IAudioCapture> For(CallAppUse? app, CaptureSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var list = new List<IAudioCapture> { new WasapiAudioCapture(AudioSourceKind.Me, CaptureTarget.Microphone()) };
        if (settings.CaptureCalls)
        {
            list.Add(new WasapiAudioCapture(AudioSourceKind.Call, app is null
                ? CaptureTarget.Speakers()
                : CaptureTarget.Process(app.CaptureProcessId, $"{app.AppName} (pid {app.CaptureProcessId})")));
        }

        return list;
    }
}
