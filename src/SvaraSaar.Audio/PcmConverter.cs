using NAudio.Dsp;
using NAudio.Wave;

namespace SvaraSaar.Audio;

/// <summary>
/// Streaming conversion of any WASAPI buffer (16/24/32-bit PCM or 32-bit float, any channel count, any
/// rate) to 16 kHz mono float, the format the VAD and Whisper need. Keeps resampler state between calls.
/// </summary>
public sealed class PcmConverter
{
    /// <summary>KSDATAFORMAT_SUBTYPE_IEEE_FLOAT, used by WAVEFORMATEXTENSIBLE float formats.</summary>
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private readonly WaveFormat _format;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly WdlResampler? _resampler;
    private float[] _mono = [];

    public PcmConverter(WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        _format = format;
        _bytesPerSample = format.BitsPerSample / 8;
        _isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                   (format is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubFormat);
        if (!_isFloat && _bytesPerSample is not (2 or 3 or 4))
        {
            throw new NotSupportedException($"Unsupported capture format: {format}");
        }

        if (format.SampleRate != Segmenter.SampleRate)
        {
            _resampler = new WdlResampler();
            _resampler.SetMode(true, 2, false);
            _resampler.SetFilterParms();
            _resampler.SetFeedMode(true);   // input driven: we push what the device gives us
            _resampler.SetRates(format.SampleRate, Segmenter.SampleRate);
        }
    }

    /// <summary>Convert one buffer. Returns 16 kHz mono samples (may be empty while the resampler fills).</summary>
    public float[] Convert(ReadOnlySpan<byte> buffer, bool silent = false)
    {
        var channels = _format.Channels;
        var frames = buffer.Length / (_bytesPerSample * channels);
        if (_mono.Length < frames)
        {
            _mono = new float[frames];
        }

        if (silent)
        {
            Array.Clear(_mono, 0, frames);
        }
        else
        {
            for (var f = 0; f < frames; f++)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++)
                {
                    sum += Sample(buffer.Slice(((f * channels) + c) * _bytesPerSample, _bytesPerSample));
                }

                _mono[f] = sum / channels;
            }
        }

        if (_resampler is null)
        {
            return _mono.AsSpan(0, frames).ToArray();
        }

        var needed = _resampler.ResamplePrepare(frames, 1, out var inBuffer);
        _mono.AsSpan(0, Math.Min(needed, frames)).CopyTo(inBuffer);
        var capacity = (int)((long)frames * Segmenter.SampleRate / _format.SampleRate) + 64;
        var output = new float[capacity];
        var produced = _resampler.ResampleOut(output, frames, capacity, 1);
        return output.AsSpan(0, produced).ToArray();
    }

    private float Sample(ReadOnlySpan<byte> b)
    {
        if (_isFloat)
        {
            return BitConverter.ToSingle(b);
        }

        return _bytesPerSample switch
        {
            2 => BitConverter.ToInt16(b) / 32768f,
            3 => ((b[2] << 24) | (b[1] << 16) | (b[0] << 8)) / 2147483648f,
            _ => BitConverter.ToInt32(b) / 2147483648f,
        };
    }
}
