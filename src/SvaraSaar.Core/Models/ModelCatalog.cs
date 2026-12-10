namespace SvaraSaar.Core.Models;

/// <summary>A model file SvaraSaar downloads on first run (never bundled in the repo).</summary>
public sealed record ModelInfo(string Id, string FileName, Uri Url, long ApproxBytes, string License, string Purpose)
{
    /// <summary>Other places with the same file, tried in order when <see cref="Url"/> cannot be reached.</summary>
    public IReadOnlyList<Uri> Mirrors { get; init; } = [];

    /// <summary>When set, a download that does not match this SHA-256 is deleted instead of used.</summary>
    public string? Sha256 { get; init; }
}

/// <summary>Known models. URLs are pinned to a tag or a fixed file so a download is repeatable.</summary>
public static class ModelCatalog
{
    public static ModelInfo SileroVad { get; } = new(
        "silero-vad",
        "silero_vad_v6.2.3.onnx",
        new Uri("https://github.com/snakers4/silero-vad/raw/v6.2.3/src/silero_vad/data/silero_vad.onnx"),
        2_300_000,
        "MIT",
        "Speech detection (keeps only speech)");

    public static ModelInfo SpeakerCamPlus { get; } = new(
        "speaker-campplus",
        "3dspeaker_campplus_zh_en_advanced.onnx",
        new Uri("https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_campplus_sv_zh_en_16k-common_advanced.onnx"),
        28_000_000,
        "Apache-2.0 (3D-Speaker; confirm before shipping)",
        "Voice fingerprints (who is speaking)")
    {
        Mirrors = [new Uri("https://huggingface.co/csukuangfj/speaker-embedding-models/resolve/main/3dspeaker_speech_campplus_sv_zh_en_16k-common_advanced.onnx")],
    };

    // Meaning search ("Ask"): paraphrase-multilingual-MiniLM-L12-v2 (Apache-2.0, 50+ languages incl. Hindi; best of three
    // models on SvaraSaar's Hinglish meeting questions), 8-bit for x64 (AVX2) or ARM64, pinned to a commit.
    private const string MiniLm = "https://huggingface.co/sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2/resolve/e8f8c211226b894fcb81acc59f3b34ba3efd5f42/";

    public static ModelInfo MeaningModel { get; } =
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            ? new ModelInfo("meaning-minilm", "paraphrase-multilingual-minilm-l12-v2-qint8-arm64.onnx", new Uri(MiniLm + "onnx/model_qint8_arm64.onnx"),
                113_000_000, "Apache-2.0", "Meaning search: finds what was said in other words")
            {
                Sha256 = "783fea82d71a58179b830a4dbd2d58447e640609e98eedf9ffa12622d375a672",
            }
            : new ModelInfo("meaning-minilm", "paraphrase-multilingual-minilm-l12-v2-quint8-avx2.onnx", new Uri(MiniLm + "onnx/model_quint8_avx2.onnx"),
                113_000_000, "Apache-2.0", "Meaning search: finds what was said in other words")
            {
                Sha256 = "98a01d88b7de996cdea58c32ca71208c09968d143798814b2ea09d3439dc334f",
            };

    public static ModelInfo MeaningTokenizer { get; } = new(
        "meaning-tokenizer",
        "paraphrase-multilingual-minilm-l12-v2.sentencepiece.bpe.model",
        new Uri(MiniLm + "sentencepiece.bpe.model"),
        5_000_000,
        "Apache-2.0",
        "Meaning search: word pieces")
    {
        Sha256 = "cfc8146abe2a0488e9e2a0c56de7952f7c11ab059eca145a0a727afce0db2865",
    };

    public static IReadOnlyList<ModelInfo> Whisper { get; } =
    [
        WhisperGgml("small-q8_0", 264_000_000, "Default: PA's 'small' quality, 8-bit"),
        WhisperGgml("small", 488_000_000, "Full-precision small"),
        WhisperGgml("small-q5_1", 190_000_000, "Faster, slightly less accurate"),
        WhisperGgml("base", 148_000_000, "About 3x faster than small, more errors"),
        WhisperGgml("large-v3-turbo-q5_0", 574_000_000, "Best accuracy; needs a fast CPU or GPU"),
    ];

    public static ModelInfo WhisperModel(string name) =>
        Whisper.FirstOrDefault(m => m.Id == "whisper-" + name)
        ?? throw new ArgumentException($"Unknown Whisper model '{name}'. Known: {string.Join(", ", Whisper.Select(m => m.Id["whisper-".Length..]))}");

    private static ModelInfo WhisperGgml(string name, long bytes, string purpose) => new(
        "whisper-" + name,
        $"ggml-{name}.bin",
        new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{name}.bin"),
        bytes,
        "MIT",
        "Speech to text: " + purpose);
}
