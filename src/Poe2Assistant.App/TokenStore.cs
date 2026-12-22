using System.Security.Cryptography;
using System.Text.Json;
using Poe2Assistant.Core.Ggg;

namespace Poe2Assistant.App;

/// <summary>GGG tokens on disk, encrypted for the current Windows user (DPAPI).</summary>
static class TokenStore
{
    public static void Save(TokenSet t, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(t), null, DataProtectionScope.CurrentUser));
    }

    public static TokenSet? Load(string path)
    {
        try { return JsonSerializer.Deserialize<TokenSet>(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static void Clear(string path) => File.Delete(path);
}

/// <summary>One secret string (the agent's API key) on disk, encrypted for the current Windows user (DPAPI).</summary>
static class SecretStore
{
    public static void Save(string? secret, string path)
    {
        if (string.IsNullOrEmpty(secret)) { if (File.Exists(path)) File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser));
    }

    public static string? Load(string path)
    {
        try { return System.Text.Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }
}
