using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;
using SvaraSaar.Speech;

namespace SvaraSaar.Cli;

internal sealed record BenchClip(string Id, string? Voice, int Rate, string Roman, string Mixed, IReadOnlyList<string> Keywords);

internal sealed record BenchManifest(string? About, string? Vocabulary, IReadOnlyList<BenchClip> Clips);

/// <summary>
/// Speech-to-text bench: which model and language setting understands office Hinglish best?
/// Each clip has two references (romanized, and Hindi in Devanagari with English kept in Latin, which is
/// what Whisper's "hi" mode writes); a clip's WER is the lower of the two. Key-word recall counts the
/// English technical words that matter for notes, so it is fair across scripts.
/// </summary>
internal static class Bench
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public static async Task<int> Run(DirectoryInfo folder, IReadOnlyList<string> configs, CancellationToken ct)
    {
        var manifest = Load(Path.Combine(folder.FullName, "clips.json"));
        var clips = manifest.Clips.Where(c => File.Exists(WavPath(folder, c))).ToList();
        if (clips.Count == 0)
        {
            Console.Error.WriteLine($"No clip WAV files in {folder.FullName}.");
            return 2;
        }

        var paths = new AppPaths();
        var store = Engines.Store(paths);
        var audio = clips.ToDictionary(c => c.Id, c => ReadAs16kMono(WavPath(folder, c)));
        var audioSeconds = audio.Values.Sum(a => a.Length) / (double)Segmenter.SampleRate;
        var summary = new List<string>();
        var detail = new StringBuilder();

        foreach (var config in configs)
        {
            var (model, language) = ParseConfig(config);
            var modelPath = await Engines.EnsureAsync(store, ModelCatalog.WhisperModel(model), ct).ConfigureAwait(false);
            using var engine = new WhisperNetEngine(modelPath, model);
            var router = new SpeechRouter(engine, null, new SpeechSettings
            {
                Language = language == "auto" ? "" : language,
                Vocabulary = manifest.Vocabulary ?? "",
            });

            Console.WriteLine($"== {config} on {WhisperRuntime.Describe()}");
            detail.AppendLine(CultureInfo.InvariantCulture, $"## {config}").AppendLine()
                  .AppendLine("| Clip | WER | Key words | Heard |").AppendLine("| --- | --- | --- | --- |");
            double werSum = 0, foreignSum = 0;
            int found = 0, total = 0;
            var sw = Stopwatch.StartNew();
            foreach (var clip in clips)
            {
                var result = await router.TranscribeAsync(audio[clip.Id], ct).ConfigureAwait(false);
                var heard = string.Join(' ', result.Segments.Select(s => s.Text.Trim()));
                var wer = Math.Min(SpeechScoring.WordErrorRate(clip.Roman, heard), SpeechScoring.WordErrorRate(clip.Mixed, heard));
                var (f, t) = SpeechScoring.KeywordRecall(clip.Keywords, heard);
                werSum += wer;
                foreignSum += SpeechScoring.ForeignScriptShare(heard);
                found += f;
                total += t;
                Console.WriteLine($"  {clip.Id,-28} WER {wer,4:P0}  keys {f}/{t}  {Shorten(heard, 90)}");
                detail.AppendLine(CultureInfo.InvariantCulture, $"| {clip.Id} | {wer:P0} | {f}/{t} | {heard.Replace("|", "/", StringComparison.Ordinal)} |");
            }

            var speed = audioSeconds / Math.Max(0.01, sw.Elapsed.TotalSeconds);
            var line = string.Create(CultureInfo.InvariantCulture,
                $"| {config} | {werSum / clips.Count:P0} | {(total == 0 ? 0 : (double)found / total):P0} | {foreignSum / clips.Count:P1} | {speed:0.0}x |");
            summary.Add(line);
            Console.WriteLine($"  mean WER {werSum / clips.Count:P0}, key words {found}/{total}, speed {speed:0.0}x real time");
            detail.AppendLine();
        }

        var report = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"# Speech-to-text bench: {folder.Name}").AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"{clips.Count} clips, {audioSeconds:0} s of audio, {DateTime.Now:yyyy-MM-dd HH:mm}, {Environment.ProcessorCount} logical CPUs, Whisper on {WhisperRuntime.Describe()}.")
            .AppendLine().AppendLine(manifest.About ?? "").AppendLine()
            .AppendLine("| Model:language | Mean WER (lower is better) | Key-word recall | Wrong-script letters | Speed |")
            .AppendLine("| --- | --- | --- | --- | --- |");
        summary.ForEach(s => report.AppendLine(s));
        report.AppendLine().Append(detail);
        var reportPath = Path.Combine(folder.FullName, "results.md");
        await File.WriteAllTextAsync(reportPath, report.ToString(), ct).ConfigureAwait(false);
        Console.WriteLine($"Report: {reportPath}");
        return 0;
    }

    /// <summary>Record real clips: shows each sentence, records the mic between two Enter presses.</summary>
    public static async Task<int> Record(DirectoryInfo folder, FileInfo from, CancellationToken ct)
    {
        var manifest = Load(from.FullName);
        folder.Create();
        var clips = manifest.Clips.Select(c => c with { Voice = "real", Rate = 0 }).ToList();
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "clips.json"), JsonSerializer.Serialize(
            manifest with { About = "Real recordings of the bench sentences (your voice). Not for sharing.", Clips = clips }, Json), ct).ConfigureAwait(false);

        await using var mic = new WasapiAudioCapture(AudioSourceKind.Me, CaptureTarget.Microphone());
        var samples = new List<float>();
        var recording = false;
        mic.AudioAvailable += (_, chunk) =>
        {
            if (recording)
            {
                lock (samples)
                {
                    samples.AddRange(chunk.Samples);
                }
            }
        };
        await mic.StartAsync(ct).ConfigureAwait(false);
        Console.WriteLine($"Microphone: {mic.DeviceName} ({mic.State}). Read each sentence naturally, as you would in a meeting.");

        foreach (var clip in clips)
        {
            Console.WriteLine();
            Console.WriteLine($"{clip.Id}:  {clip.Roman}");
            Console.Write("  Enter = start, s + Enter = skip > ");
            if (Console.ReadLine()?.Trim() == "s")
            {
                continue;
            }

            lock (samples)
            {
                samples.Clear();
            }

            recording = true;
            Console.Write("  Recording... Enter = stop > ");
            Console.ReadLine();
            await Task.Delay(300, ct).ConfigureAwait(false);
            recording = false;
            float[] audio;
            lock (samples)
            {
                audio = [.. samples];
            }

            await using var file = File.Create(WavPath(folder, clip));
            WavFile.Write(file, audio);
            Console.WriteLine($"  saved {audio.Length / (double)Segmenter.SampleRate:0.0} s");
        }

        Console.WriteLine($"Done. Run: svarasaar bench run \"{folder.FullName}\"");
        return 0;
    }

    private static (string Model, string Language) ParseConfig(string config)
    {
        var parts = config.Split(':', 2);
        return parts.Length == 2 ? (parts[0], parts[1]) : (parts[0], "hi");
    }

    private static BenchManifest Load(string path) =>
        JsonSerializer.Deserialize<BenchManifest>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException($"Empty manifest: {path}");

    private static string WavPath(DirectoryInfo folder, BenchClip clip) => Path.Combine(folder.FullName, clip.Id + ".wav");

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static float[] ReadAs16kMono(string path)
    {
        using var reader = new WaveFileReader(path);
        var converter = new PcmConverter(reader.WaveFormat);
        var output = new List<float>();
        var buffer = new byte[reader.WaveFormat.AverageBytesPerSecond];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.AddRange(converter.Convert(buffer.AsSpan(0, read)));
        }

        return [.. output];
    }
}
