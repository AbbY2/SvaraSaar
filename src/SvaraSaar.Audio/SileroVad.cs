using Microsoft.ML.OnnxRuntime;
using SvaraSaar.Core.Ports;

namespace SvaraSaar.Audio;

/// <summary>
/// Silero VAD (v5/v6 ONNX, MIT) on ONNX Runtime, CPU, one thread. Each call takes 512 samples of 16 kHz
/// audio (32 ms) plus the last 64 samples of the previous frame as context, and keeps the model's
/// recurrent state between calls, as the official Python wrapper does.
/// </summary>
public sealed class SileroVad : IVoiceActivityDetector, IDisposable
{
    private const int Frame = 512;
    private const int Context = 64;

    private readonly InferenceSession _session;
    private readonly RunOptions _runOptions = new();
    private readonly float[] _input = new float[Context + Frame];
    private readonly long[] _sampleRate = [Segmenter.SampleRate];
    private float[] _state = new float[2 * 1 * 128];

    public SileroVad(string modelPath)
    {
        using var options = new SessionOptions
        {
            InterOpNumThreads = 1,
            IntraOpNumThreads = 1,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        _session = new InferenceSession(modelPath, options);
        var inputs = _session.InputMetadata.Keys.ToHashSet();
        if (!inputs.SetEquals(["input", "state", "sr"]))
        {
            _session.Dispose();
            throw new NotSupportedException(
                $"Unexpected Silero VAD inputs ({string.Join(", ", inputs)}); expected input, state, sr (v5/v6 model).");
        }
    }

    public int FrameSamples => Frame;

    public float SpeechProbability(ReadOnlySpan<float> frame)
    {
        if (frame.Length != Frame)
        {
            throw new ArgumentException($"Frame must be {Frame} samples.", nameof(frame));
        }

        frame.CopyTo(_input.AsSpan(Context));
        using var input = OrtValue.CreateTensorValueFromMemory(_input, [1, Context + Frame]);
        using var state = OrtValue.CreateTensorValueFromMemory(_state, [2, 1, 128]);
        using var sr = OrtValue.CreateTensorValueFromMemory(_sampleRate, [1]);
        using var outputs = _session.Run(
            _runOptions, ["input", "state", "sr"], [input, state, sr], ["output", "stateN"]);

        var probability = outputs[0].GetTensorDataAsSpan<float>()[0];
        _state = outputs[1].GetTensorDataAsSpan<float>().ToArray();
        frame[^Context..].CopyTo(_input);
        return probability;
    }

    public void Reset()
    {
        Array.Clear(_input);
        _state = new float[2 * 1 * 128];
    }

    public void Dispose()
    {
        _runOptions.Dispose();
        _session.Dispose();
    }
}
