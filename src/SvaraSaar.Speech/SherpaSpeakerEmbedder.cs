using SherpaOnnx;
using SvaraSaar.Core.Ports;

namespace SvaraSaar.Speech;

/// <summary>
/// Voice fingerprints with sherpa-onnx and the multilingual 3D-Speaker CAM++ "advanced" model (512 numbers).
/// PA measured it at 100% on Hindi speech-only halves and 99% on 2-second pieces, ~0.1 s per piece on a
/// laptop CPU. Pieces shorter than <see cref="MinSeconds"/> give unreliable fingerprints and return null.
/// </summary>
public sealed class SherpaSpeakerEmbedder : ISpeakerEmbedder, IDisposable
{
    private readonly SpeakerEmbeddingExtractor _extractor;
    private readonly Lock _gate = new();

    public SherpaSpeakerEmbedder(string modelPath, double minSeconds = 1.2, int threads = 2)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("Voice model missing (run `svarasaar models download`).", modelPath);
        }

        _extractor = new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig { Model = modelPath, NumThreads = threads, Provider = "cpu" });
        MinSeconds = minSeconds;
    }

    public double MinSeconds { get; }

    public int Dimension => _extractor.Dim;

    public float[]? Embed(ReadOnlySpan<float> audio16kMono)
    {
        if (audio16kMono.Length < MinSeconds * 16000)
        {
            return null;
        }

        var samples = audio16kMono.ToArray();
        lock (_gate)
        {
            using var stream = _extractor.CreateStream();
            stream.AcceptWaveform(16000, samples);
            stream.InputFinished();
            if (!_extractor.IsReady(stream))
            {
                return null;
            }

            return Core.Speakers.SpeakerMatcher.Normalize(_extractor.Compute(stream));
        }
    }

    public void Dispose() => _extractor.Dispose();
}
