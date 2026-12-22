using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Poe2Assistant.Core.Ggg;

public sealed record TokenSet(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>GGG OAuth 2.1 for a desktop (public) client: authorization code + PKCE, no client secret.</summary>
public sealed class GggOAuth(HttpClient http, string clientId, string? userAgent = null)
{
    public const string Scope = "account:profile account:characters";
    const string AuthorizeEndpoint = "https://www.pathofexile.com/oauth/authorize";
    const string TokenEndpoint = "https://www.pathofexile.com/oauth/token";

    public string AuthorizeUrl(string redirectUri, string state, string challenge) =>
        AuthorizeEndpoint + "?" + string.Join('&', new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["response_type"] = "code", ["scope"] = Scope, ["state"] = state,
            ["redirect_uri"] = redirectUri, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
        }.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));

    public Task<TokenSet> ExchangeAsync(string code, string redirectUri, string verifier, DateTimeOffset now, CancellationToken ct) =>
        PostAsync(new()
        {
            ["client_id"] = clientId, ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = redirectUri, ["scope"] = Scope, ["code_verifier"] = verifier,
        }, now, ct);

    public Task<TokenSet> RefreshAsync(string refreshToken, DateTimeOffset now, CancellationToken ct) =>
        PostAsync(new() { ["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, now, ct);

    sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] long ExpiresIn,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken);

    async Task<TokenSet> PostAsync(Dictionary<string, string> form, DateTimeOffset now, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        if (userAgent is not null) req.Headers.TryAddWithoutValidation("User-Agent", userAgent); // GGG's identifiable User-Agent rule
        using var resp = await http.SendAsync(req, ct);
        if ((int)resp.StatusCode is 400 or 401 or 403)
            throw new ApiAuthException($"GGG sign-in failed ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync(ct)}");
        resp.EnsureSuccessStatusCode();
        var t = await resp.Content.ReadFromJsonAsync<TokenResponse>(ct) ?? throw new ApiAuthException("GGG sign-in returned no token");
        return new TokenSet(t.AccessToken, t.RefreshToken ?? "", now.AddSeconds(t.ExpiresIn));
    }
}
