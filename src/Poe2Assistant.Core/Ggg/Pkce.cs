using System.Security.Cryptography;
using System.Text;

namespace Poe2Assistant.Core.Ggg;

/// <summary>PKCE (RFC 7636, S256) for GGG's public-client OAuth flow.</summary>
public static class Pkce
{
    public static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32)); // 43 chars

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
