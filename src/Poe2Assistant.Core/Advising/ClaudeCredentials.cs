using Anthropic;
using Anthropic.Credentials;

namespace Poe2Assistant.Core.Advising;

/// <summary>
/// Whether Claude can be called at all. <c>new AnthropicClient()</c> never throws without credentials (Anthropic
/// 13.23.0): it fails only at the first request. So "available" means a credential was really found: ANTHROPIC_API_KEY,
/// ANTHROPIC_AUTH_TOKEN, or an "ant auth login" profile (%APPDATA%\Anthropic\configs).
/// </summary>
public static class ClaudeCredentials
{
    public static bool Available(AnthropicClient client, HttpClient http) =>
        Found(client.ApiKey, client.AuthToken, () => AnthropicCredentials.Resolve(null, null, http));

    /// <summary><paramref name="profile"/>: the SDK's profile lookup; null or an error means none.</summary>
    public static bool Found(string? apiKey, string? authToken, Func<object?> profile)
    {
        if (!string.IsNullOrEmpty(apiKey) || !string.IsNullOrEmpty(authToken)) return true;
        try { return profile() is not null; }
        catch (Exception) { return false; } // a named profile that is missing or broken: Claude can't be used
    }
}
