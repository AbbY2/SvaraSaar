using NAudio.Wave;

namespace SvaraSaar.Audio;

/// <summary>
/// Reads recordings as 16 kHz mono floats: WAV directly, and MP3, M4A, AAC, WMA and MP4 audio through Windows'
/// own Media Foundation decoders (no extra codecs shipped). Streams in one-second chunks, so long files do not
/// have to fit in memory.
/// </summary>
public static class AudioFiles
{
    public static IReadOnlyList<string> Extensions { get; } = [".wav", ".mp3", ".m4a", ".aac", ".wma", ".mp4"];

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

    /// <summary>The recording's length, read from the file header (no decoding).</summary>
    public static TimeSpan Duration(string path)
    {
        using var reader = Open(path);
        return reader.TotalTime;
    }

    /// <summary>Decode chunk by chunk; <paramref name="chunk"/> gets 16 kHz mono samples and the offset they end at.</summary>
    public static void Read16kMono(string path, Action<float[], TimeSpan> chunk, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        using var reader = Open(path);
        var converter = new PcmConverter(reader.WaveFormat);
        var buffer = new byte[reader.WaveFormat.AverageBytesPerSecond];
        long samples = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var floats = converter.Convert(buffer.AsSpan(0, read));
            samples += floats.Length;
            chunk(floats, TimeSpan.FromSeconds(samples / 16000.0));
        }
    }

    /// <summary>The whole file at once (the command line's transcribe).</summary>
    public static float[] ReadAll16kMono(string path)
    {
        var all = new List<float>();
        Read16kMono(path, (floats, _) => all.AddRange(floats));
        return [.. all];
    }

    private static WaveStream Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Recording not found.", path);
        }

        if (!IsSupported(path))
        {
            throw new NotSupportedException($"{Path.GetExtension(path)} files are not supported. Use WAV, MP3, M4A, AAC, WMA or MP4.");
        }

        return Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            ? new WaveFileReader(path)
            : new MediaFoundationReader(path);
    }
}
