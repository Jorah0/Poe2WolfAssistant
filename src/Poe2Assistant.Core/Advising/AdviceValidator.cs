using System.Text.Json;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core.Advising;

/// <summary>Parses the AI's JSON answer and drops any passive node that is not actually reachable.</summary>
public static class AdviceValidator
{
    public static Advice Parse(string text, string tier, DateTimeOffset at, decimal cost, IReadOnlyList<FrontierNode> frontier)
    {
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        try
        {
            if (start < 0 || end <= start) throw new JsonException("no JSON object");
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            var root = doc.RootElement;
            var summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()! : throw new JsonException("no summary");

            var byId = frontier.ToDictionary(f => f.Node.Id);
            var picks = Array(root, "nodePicks")
                .Where(p => p.ValueKind == JsonValueKind.Object && NodeId(p) is { } n && byId.ContainsKey(n))
                .Select(p =>
                {
                    var f = byId[NodeId(p)!.Value];
                    var why = !p.TryGetProperty("why", out var w) ? "" : w.ValueKind == JsonValueKind.String ? w.GetString() ?? "" : w.ToString();
                    return new NodePick(f.Node.Id, f.Node.Name, why, f.PointCost);
                })
                .DistinctBy(p => p.NodeId).ToList();

            return new Advice(summary, picks, Strings(root, "nextSteps"), Strings(root, "gearPriorities"), tier, at, cost);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new AdvisorUnavailableException("local AI returned bad output", e); }
    }

    // Models sometimes quote the id ("12345"); accept a number or a numeric string.
    static int? NodeId(JsonElement pick) => !pick.TryGetProperty("nodeId", out var id) ? null
        : id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var n) ? n
        : id.ValueKind == JsonValueKind.String && int.TryParse(id.GetString(), out var m) ? m : null;

    static IEnumerable<JsonElement> Array(JsonElement root, string name) =>
        root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    static List<string> Strings(JsonElement root, string name) =>
        Array(root, name).Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
}
