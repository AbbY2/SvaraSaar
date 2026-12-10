using System.Text.Json;
using System.Text.Json.Serialization;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Data;

/// <summary>
/// settings.json in the data folder. Missing keys keep their defaults, so the file only needs what the
/// user changed. Written with every key on first run so it is easy to edit.
/// </summary>
public static class SettingsFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static SvaraSaarSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            var defaults = new SvaraSaarSettings();
            Save(path, defaults);
            return defaults;
        }

        return JsonSerializer.Deserialize<SvaraSaarSettings>(File.ReadAllText(path), Options) ?? new SvaraSaarSettings();
    }

    public static void Save(string path, SvaraSaarSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(settings, Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
