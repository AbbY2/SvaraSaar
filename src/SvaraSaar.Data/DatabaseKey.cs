using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace SvaraSaar.Data;

/// <summary>
/// The database key: 32 random bytes, sealed with Windows DPAPI for the current user and kept next to
/// the database. Another Windows account, or a copied file on another PC, cannot open the database.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DatabaseKey
{
    private static readonly byte[] Entropy = "SvaraSaar.DatabaseKey.v1"u8.ToArray();

    public static string GetOrCreate(string keyPath)
    {
        if (File.Exists(keyPath))
        {
            var sealedKey = File.ReadAllBytes(keyPath);
            return Convert.ToHexString(ProtectedData.Unprotect(sealedKey, Entropy, DataProtectionScope.CurrentUser));
        }

        var key = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyPath))!);
        var tmp = keyPath + ".tmp";
        File.WriteAllBytes(tmp, ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser));
        File.Move(tmp, keyPath, overwrite: false);
        return Convert.ToHexString(key);
    }
}
