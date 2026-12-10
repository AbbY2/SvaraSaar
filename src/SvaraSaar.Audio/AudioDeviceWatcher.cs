using NAudio.CoreAudioApi;

namespace SvaraSaar.Audio;

/// <summary>
/// Raises <see cref="DefaultDeviceChanged"/> when Windows changes the default microphone or speakers
/// (headset plugged in, Bluetooth connects). Event-driven through IMMNotificationClient instead of PA's
/// 4-second polling, so the first seconds after a switch are not lost.
/// </summary>
public sealed class AudioDeviceWatcher : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _client;

    public AudioDeviceWatcher()
    {
        _client = _enumerator.CreateNotificationClient(false);
        _client.DefaultDeviceChanged += (_, e) => DefaultDeviceChanged?.Invoke(this, e.Flow);
    }

    public event EventHandler<DataFlow>? DefaultDeviceChanged;

    public void Dispose()
    {
        _client.Dispose();
        _enumerator.Dispose();
    }
}
