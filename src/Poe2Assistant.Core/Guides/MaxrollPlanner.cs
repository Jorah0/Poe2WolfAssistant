using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Poe2Assistant.Core.Ggg;

namespace Poe2Assistant.Core.Guides;

/// <summary>
/// A Maxroll PoE2 planner (planners.maxroll.gg/profiles/poe2/{id}): each profile is a stage. The passive variant's
/// "history" replays to the node list in the guide's order: an int adds, {"remove":[…]} removes, {"id":n,"set":k}
/// adds a weapon-set point. Format read from a live planner on 2026-12-20; it is undocumented and may change.
/// </summary>
public static partial class MaxrollPlanner
{
    public static Guide Parse(string json, string? source)
    {
        try
        {
            using var outer = JsonDocument.Parse(json);
            if (!outer.RootElement.TryGetProperty("data", out var dataStr) || dataStr.ValueKind != JsonValueKind.String)
                throw new GuideException("That Maxroll link has no planner data.");
            using var doc = JsonDocument.Parse(dataStr.GetString()!);
            var d = doc.RootElement;
            var items = d.TryGetProperty("items", out var it) ? it : default;

            var stages = d.GetProperty("profiles").EnumerateArray().Select(p =>
            {
                var (nodes, sets) = Nodes(Active(p, "passives"));
                return new GuideStage(Str(p, "name") ?? "Stage", nodes, Gems(p), Gear(Active(p, "equipment"), items)) { WeaponSets = sets };
            }).ToList();

            var notes = new List<string>();
            CollectText(d, notes);
            return new Guide(Str(outer.RootElement, "name") ?? "Maxroll guide", source, stages, string.Join(" ", notes)); // Lexical splits sentences into spans
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new GuideException("That Maxroll planner couldn't be read: " + e.Message, e);
        }
    }

    // {"variants":[…],"active":n} → the active variant (first if unset).
    static JsonElement Active(JsonElement profile, string name)
    {
        if (!profile.TryGetProperty(name, out var p) || !p.TryGetProperty("variants", out var vs) || vs.GetArrayLength() == 0) return default;
        var i = p.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 0;
        return vs[Math.Clamp(i, 0, vs.GetArrayLength() - 1)];
    }

    static (List<int> Order, Dictionary<int, int> Sets) Nodes(JsonElement variant)
    {
        var order = new List<int>();
        var sets = new Dictionary<int, int>();
        if (variant.ValueKind != JsonValueKind.Object || !variant.TryGetProperty("history", out var h)) return (order, sets);
        foreach (var step in h.EnumerateArray())
        {
            if (step.ValueKind == JsonValueKind.Number) Add(step.GetInt32());
            else if (step.TryGetProperty("remove", out var rm)) foreach (var r in rm.EnumerateArray()) { order.Remove(r.GetInt32()); sets.Remove(r.GetInt32()); }
            else if (step.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
            {
                Add(id.GetInt32());
                if (step.TryGetProperty("set", out var k) && k.ValueKind == JsonValueKind.Number && k.GetInt32() is > 0 and var set) sets[id.GetInt32()] = set;
            }
        }
        return (order, sets);
        void Add(int n) { if (!order.Contains(n)) order.Add(n); }
    }

    static List<string> Gems(JsonElement profile)
    {
        if (!profile.TryGetProperty("skills", out var s) || !s.TryGetProperty("steps", out var steps) || steps.GetArrayLength() == 0) return [];
        var i = s.TryGetProperty("step", out var st) && st.ValueKind == JsonValueKind.Number ? st.GetInt32() : steps.GetArrayLength() - 1;
        var step = steps[Math.Clamp(i, 0, steps.GetArrayLength() - 1)];
        return step.GetProperty("skills").EnumerateArray()
            .SelectMany(g => g.TryGetProperty("gems", out var gs) ? gs.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .Select(g => Str(g, "id") ?? "").Where(id => id.Length > 0 && !id.Contains("PlayerDefault", StringComparison.Ordinal))
            .Select(GemName).Distinct().ToList();
    }

    // ponytail: "…/SupportGemControlledDestructionTwo" → "Controlled Destruction II" by splitting the id; a gem
    // name table (poe2db) would be exact if the ids ever stop matching PoB's names.
    static string GemName(string id)
    {
        var tail = id[(id.LastIndexOf('/') + 1)..];
        foreach (var p in new[] { "SkillGem", "SupportGem", "MetaGem", "SpiritGem" })
            if (tail.StartsWith(p, StringComparison.Ordinal)) { tail = tail[p.Length..]; break; }
        var words = CamelRe().Replace(tail, " ");
        return words.EndsWith(" Two", StringComparison.Ordinal) ? words[..^4] + " II"
             : words.EndsWith(" Three", StringComparison.Ordinal) ? words[..^6] + " III" : words;
    }

    static List<GuideItem> Gear(JsonElement variant, JsonElement items)
    {
        if (variant.ValueKind != JsonValueKind.Object || !variant.TryGetProperty("items", out var slots)) return [];
        return slots.EnumerateObject().Select(s =>
        {
            var key = s.Value.ValueKind == JsonValueKind.Number ? s.Value.GetInt32().ToString(CultureInfo.InvariantCulture) : s.Value.GetString() ?? "";
            var rarity = items.ValueKind == JsonValueKind.Object && items.TryGetProperty(key, out var item) ? Str(item, "rarity") ?? "" : "";
            var r = rarity.Length > 0 ? char.ToUpperInvariant(rarity[0]) + rarity[1..].ToLowerInvariant() : "Unknown";
            return new GuideItem(GggApiClient.PobSlot.GetValueOrDefault(s.Name, s.Name), r, null);
        }).ToList();
    }

    // Notes are Lexical editor trees: every "text" field, in document order.
    static void CollectText(JsonElement e, List<string> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                    if (p.Name == "text" && p.Value.ValueKind == JsonValueKind.String) { if (p.Value.GetString() is { Length: > 0 } t) into.Add(t); }
                    else if (p.Name is not ("items" or "passives" or "equipment" or "atlas" or "genesis")) CollectText(p.Value, into);
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray()) CollectText(x, into);
                break;
        }
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])")] private static partial Regex CamelRe();
}
