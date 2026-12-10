using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SvaraSaar.Data;

/// <summary>
/// API keys for opt-in cloud engines, sealed with Windows DPAPI for the current user in one file.
/// An environment variable SVARASAAR_KEY_&lt;NAME&gt; (upper case) wins, for development.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecretStore(string path)
{
    private static readonly byte[] Entropy = "SvaraSaar.Secrets.v1"u8.ToArray();

    public string? Get(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var env = Environment.GetEnvironmentVariable("SVARASAAR_KEY_" + name.ToUpperInvariant().Replace('-', '_'));
        return !string.IsNullOrEmpty(env) ? env : Load().GetValueOrDefault(name);
    }

    public void Set(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var all = Load();
        if (string.IsNullOrWhiteSpace(value))
        {
            all.Remove(name);
        }
        else
        {
            all[name] = value.Trim();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(all)), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public IReadOnlyCollection<string> Names => Load().Keys;

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var json = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser));
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
    }
}
