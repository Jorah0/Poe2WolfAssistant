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

/// <summary>GGG's official character endpoint (the route PoB-PoE2 uses), read-only.</summary>
public sealed class GggApiClient(HttpClient http, string clientId, string appVersion, string contact)
{
    internal static readonly Dictionary<string, string> PobSlot = new() // also used for Maxroll planner slots
    {
        ["BodyArmour"] = "Body Armour", ["Helm"] = "Helmet", ["Gloves"] = "Gloves", ["Boots"] = "Boots", ["Belt"] = "Belt",
        ["Amulet"] = "Amulet", ["Ring"] = "Ring 1", ["Ring2"] = "Ring 2", ["Weapon"] = "Weapon 1", ["Offhand"] = "Weapon 2",
        ["Weapon2"] = "Weapon 1 Swap", ["Offhand2"] = "Weapon 2 Swap",
    };

    public async Task<ApiCharacter> GetCharacterAsync(string name, string accessToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.pathofexile.com/character/poe2/" + Uri.EscapeDataString(name));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.TryAddWithoutValidation("User-Agent", $"OAuth {clientId}/{appVersion} (contact: {contact})");
        using var resp = await http.SendAsync(req, ct);

        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            throw new RateLimitedException(resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60));
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ApiAuthException("GGG sign-in expired or lacks the characters scope");
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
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

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
