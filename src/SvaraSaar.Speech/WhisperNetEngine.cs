using SvaraSaar.Core.Ports;
using Whisper.net;

namespace SvaraSaar.Speech;

/// <summary>
/// Local speech-to-text with Whisper.net (whisper.cpp) on the GPU (Vulkan) or the CPU (see <see cref="WhisperRuntime"/>). Same settings as PA's tested setup:
/// greedy decoding (beam 1), no carried context between windows, language from settings, vocabulary
/// as the prompt. Not thread-safe: the transcription worker calls it one window at a time.
/// </summary>
public sealed class WhisperNetEngine : ISpeechToTextEngine, IDisposable
{
    private readonly WhisperFactory _factory;
    private readonly int _threads;
    private readonly Dictionary<(string? Language, string? Prompt), WhisperProcessor> _processors = [];

    public WhisperNetEngine(string modelPath, string modelName, int? threads = null)
    {
        WhisperRuntime.Configure(null);    // no-op when the app already chose (SpeechEngines); "auto" otherwise
        _factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = WhisperRuntime.UseGpu });
        _threads = threads ?? Math.Clamp(Environment.ProcessorCount - 2, 1, 8);
        Name = "local:" + modelName;
    }

    public string Name { get; }

    public bool IsCloud => false;

    /// <summary>Which whisper.cpp runtime loaded (CPU, Vulkan, ...), for the status bar.</summary>
    public static string RuntimeInfo => WhisperFactory.GetRuntimeInfo() ?? "unknown";

    public async Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<float> audio16kMono, TranscriptionOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var processor = Processor(options);
        var segments = new List<TranscribedSegment>();
        string? language = null;
        await foreach (var s in processor.ProcessAsync(audio16kMono, cancellationToken).ConfigureAwait(false))
        {
            language ??= s.Language;
            // Whisper.net reports the average token probability; PA's filters use its log.
            var logProb = Math.Log(Math.Max(s.Probability, 1e-6));
            segments.Add(new TranscribedSegment(s.Start.TotalSeconds, s.End.TotalSeconds, s.Text, logProb, s.NoSpeechProbability));
        }

        return new TranscriptionResult(segments, language ?? options.Language, Name);
    }

    public void Dispose()
    {
        foreach (var p in _processors.Values)
        {
            p.Dispose();
        }

        _processors.Clear();
        _factory.Dispose();
    }

    private WhisperProcessor Processor(TranscriptionOptions options)
    {
        var key = (options.Language, options.Prompt);
        if (_processors.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var builder = _factory.CreateBuilder()
            .WithThreads(_threads)
            .WithNoContext()
            .WithProbabilities()
            .WithTemperature(0f);
        builder = options.Language is null ? builder.WithLanguageDetection() : builder.WithLanguage(options.Language);
        if (!string.IsNullOrWhiteSpace(options.Prompt))
        {
            builder = builder.WithPrompt(options.Prompt);
        }

        var processor = builder.Build();
        _processors[key] = processor;
        return processor;
    }
}
