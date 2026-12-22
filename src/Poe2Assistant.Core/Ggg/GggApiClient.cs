using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Core.Ggg;

public sealed record ApiCharacter(string Name, string ClassName, int Level, IReadOnlySet<int> Passives, IReadOnlyList<EquippedItem> Items);

public class RateLimitedException(TimeSpan retryAfter) : Exception($"GGG API rate-limited, retry in {retryAfter.TotalSeconds:0}s")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

public class ApiAuthException(string message) : Exception(message);

/// <summary>Any other 4xx: the same call would fail again, and GGG counts every 4xx against the app.</summary>
public class ApiRequestException(string message) : Exception(message);

/// <summary>GGG's rate-limit headers (developer docs, "Rate Limits"): how long to wait before the next request.</summary>
public static class GggRateLimit
{
    /// <summary>
    /// For each rule in X-Rate-Limit-Rules: X-Rate-Limit-{rule} is "hits:period:restricted,..." and its -State
    /// "current:period:restricted,...". A restricted rule waits its restriction; a full one waits its period.
    /// </summary>
    public static TimeSpan Wait(HttpResponseHeaders h)
    {
        if (!h.TryGetValues("X-Rate-Limit-Rules", out var rules)) return TimeSpan.Zero;
        var wait = 0;
        foreach (var rule in string.Join(',', rules).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!h.TryGetValues("X-Rate-Limit-" + rule, out var lim) || !h.TryGetValues("X-Rate-Limit-" + rule + "-State", out var st)) continue;
            var limits = Triples(string.Join(',', lim));
            var states = Triples(string.Join(',', st));
            for (var i = 0; i < Math.Min(limits.Count, states.Count); i++)
            {
                if (states[i][2] > 0) wait = Math.Max(wait, states[i][2]);
                else if (states[i][0] >= limits[i][0]) wait = Math.Max(wait, limits[i][1]);
            }
        }
        return TimeSpan.FromSeconds(wait);
    }

    static List<int[]> Triples(string v) =>
        v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Split(':'))
            .Where(p => p.Length == 3 && p.All(x => int.TryParse(x, out _)))
            .Select(p => p.Select(int.Parse).ToArray()).ToList();
}

/// <summary>GGG's official character endpoint (the route PoB-PoE2 uses), read-only.</summary>
public sealed class GggApiClient(HttpClient http, string clientId, string appVersion, string contact)
{
    /// <summary>The identifiable User-Agent GGG requires on every API call: "OAuth {clientId}/{version} (contact: {contact})".</summary>
    public static string UserAgent(string clientId, string appVersion, string contact) => $"OAuth {clientId}/{appVersion} (contact: {contact})";

    /// <summary>After a call: how long GGG's rate-limit headers say to wait before the next one (zero when there's room).</summary>
    public TimeSpan NextWait { get; private set; }

    internal static readonly Dictionary<string, string> PobSlot = new() // also used for Maxroll planner slots
    {
        ["BodyArmour"] = "Body Armour", ["Helm"] = "Helmet", ["Gloves"] = "Gloves", ["Boots"] = "Boots", ["Belt"] = "Belt",
        ["Amulet"] = "Amulet", ["Ring"] = "Ring 1", ["Ring2"] = "Ring 2", ["Weapon"] = "Weapon 1", ["Offhand"] = "Weapon 2",
        ["Weapon2"] = "Weapon 1 Swap", ["Offhand2"] = "Weapon 2 Swap",
    };

    /// <summary>
    /// GGG's List Characters (scope account:characters): the name of the one marked <c>"current": true</c> (the
    /// character being played), or null when none is marked.
    /// </summary>
    public async Task<string?> CurrentCharacterAsync(string accessToken, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await GetAsync("https://api.pathofexile.com/character/poe2", accessToken,
            "GGG found no PoE2 characters on your account", ct));
        return doc.RootElement.TryGetProperty("characters", out var list)
            ? list.EnumerateArray().Where(c => c.TryGetProperty("current", out var cur) && cur.ValueKind == JsonValueKind.True)
                .Select(c => Str(c, "name")).FirstOrDefault(n => n.Length > 0)
            : null;
    }

    public async Task<ApiCharacter> GetCharacterAsync(string name, string accessToken, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await GetAsync("https://api.pathofexile.com/character/poe2/" + Uri.EscapeDataString(name),
            accessToken, $"GGG has no PoE2 character named {name} on your account (check the name in Settings)", ct));
        var c = doc.RootElement.GetProperty("character");
        var items = c.TryGetProperty("equipment", out var eq)
            ? eq.EnumerateArray().Select(i =>
            {
                var inv = i.TryGetProperty("inventoryId", out var v) ? v.GetString() ?? "" : "";
                var text = $"{Str(i, "name")} {Str(i, "typeLine")}".Trim();
                return new EquippedItem(PobSlot.GetValueOrDefault(inv, inv), text);
            }).ToList()
            : [];
        var passives = c.TryGetProperty("passives", out var p) && p.TryGetProperty("hashes", out var h)
            ? h.EnumerateArray().Select(x => x.GetInt32()).ToHashSet()
            : [];
        return new ApiCharacter(Str(c, "name"), Str(c, "class"), c.TryGetProperty("level", out var l) ? l.GetInt32() : 0, passives, items);
    }

    /// <summary>One GET with the bearer token and GGG's User-Agent; GGG's errors become the app's exceptions.</summary>
    async Task<string> GetAsync(string url, string accessToken, string notFound, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent(clientId, appVersion, contact));
        using var resp = await http.SendAsync(req, ct);
        NextWait = GggRateLimit.Wait(resp.Headers);

        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // Retry-After comes as seconds or as an HTTP date
            var after = resp.Headers.RetryAfter is { } ra ? ra.Delta ?? (ra.Date is { } at ? at - DateTimeOffset.UtcNow : null) : null;
            throw new RateLimitedException(after is { } d && d > NextWait ? d : NextWait > TimeSpan.Zero ? NextWait : TimeSpan.FromSeconds(60));
        }
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ApiAuthException("GGG sign-in expired or lacks the characters scope");
        if (resp.StatusCode == HttpStatusCode.NotFound) throw new ApiRequestException(notFound);
        if ((int)resp.StatusCode is >= 400 and < 500)
            throw new ApiRequestException($"GGG API refused the request ({(int)resp.StatusCode})");
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
