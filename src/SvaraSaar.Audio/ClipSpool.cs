using System.Globalization;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Audio;

/// <summary>A queued clip: its file and the times and source encoded in its name.</summary>
public sealed record QueuedClip(string Path, DateTimeOffset Start, DateTimeOffset End, AudioSourceKind Source)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Crash-safe hand-off between capture and speech-to-text. Each utterance is written to a ".part"
/// file and then renamed, so a crash or sleep never leaves a half-written clip in the queue. Files are
/// named "{startMs}_{endMs}_{source}.wav" (Unix milliseconds), so sorting by name sorts by time.
/// </summary>
public sealed class ClipSpool
{
    private const string Extension = ".wav";

    public ClipSpool(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
    }

    public string Directory { get; }

    public QueuedClip Enqueue(Utterance utterance)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"{utterance.Start.ToUnixTimeMilliseconds()}_{utterance.End.ToUnixTimeMilliseconds()}_{utterance.Source.ToString().ToLowerInvariant()}");
        var path = Path.Combine(Directory, name + Extension);
        var part = Path.Combine(Directory, name + ".part");
        using (var file = File.Create(part))
        {
            WavFile.Write(file, utterance.Audio);
        }

        File.Move(part, path, overwrite: true);
        return Parse(path);
    }

    /// <summary>Clips waiting for speech-to-text, oldest first.</summary>
    public IReadOnlyList<QueuedClip> Pending() =>
        System.IO.Directory.EnumerateFiles(Directory, "*" + Extension)
            .Order(StringComparer.Ordinal)
            .Select(Parse)
            .OrderBy(c => c.Start)
            .ToList();

    public int Count => System.IO.Directory.EnumerateFiles(Directory, "*" + Extension).Count();

    public static float[] ReadAudio(QueuedClip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        using var file = File.OpenRead(clip.Path);
        return WavFile.Read(file);
    }

    /// <summary>The clip became text: delete it, or move it to <paramref name="keepDirectory"/> when audio is kept.</summary>
    public static void Complete(QueuedClip clip, string? keepDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (keepDirectory is null)
        {
            File.Delete(clip.Path);
            return;
        }

        System.IO.Directory.CreateDirectory(keepDirectory);
        File.Move(clip.Path, Path.Combine(keepDirectory, Path.GetFileName(clip.Path)), overwrite: true);
    }

    /// <summary>Set a clip aside so one bad file never blocks the queue.</summary>
    public static void MarkFailed(QueuedClip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        File.Move(clip.Path, Path.ChangeExtension(clip.Path, ".failed"), overwrite: true);
    }

    public static QueuedClip Parse(string path)
    {
        var parts = Path.GetFileNameWithoutExtension(path).Split('_', 3);
        if (parts.Length != 3 ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var end) ||
            !Enum.TryParse<AudioSourceKind>(parts[2], ignoreCase: true, out var source))
        {
            throw new FormatException($"Not a queue clip name: {Path.GetFileName(path)}");
        }

        return new QueuedClip(
            path, DateTimeOffset.FromUnixTimeMilliseconds(start), DateTimeOffset.FromUnixTimeMilliseconds(end), source);
    }
}
