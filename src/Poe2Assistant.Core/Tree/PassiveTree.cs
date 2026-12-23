using System.Text.Json;

namespace Poe2Assistant.Core.Tree;

public enum NodeKind { Small, Notable, Keystone, JewelSocket, Attribute, ClassStart, AscendancyStart, Image }

/// <summary>A passive. <paramref name="Pos"/> is its place in tree coordinates (null when the data has no group for it).
/// <paramref name="Free"/>: a quest or ascendancy gift that costs no point, so there is nothing to refund.
/// <paramref name="Classes"/>: who begins here, for a class start.</summary>
public sealed record PassiveNode(int Id, string Name, IReadOnlyList<string> Stats, NodeKind Kind, string? Ascendancy,
    IReadOnlyList<int> Neighbours, (double X, double Y)? Pos = null, bool Free = false,
    IReadOnlyList<string>? Classes = null);

public sealed record FrontierNode(PassiveNode Node, int PointCost, IReadOnlyList<int> Path);

/// <summary>PoB-PoE2 tree.json: nodes, undirected adjacency, and the nodes reachable from an allocation.</summary>
public sealed class PassiveTree
{
    public IReadOnlyDictionary<int, PassiveNode> Nodes { get; }

    PassiveTree(IReadOnlyDictionary<int, PassiveNode> nodes) => Nodes = nodes;

    public static PassiveTree Load(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var raw = doc.RootElement.GetProperty("nodes").EnumerateObject()
            .Where(p => int.TryParse(p.Name, out _)).ToDictionary(p => int.Parse(p.Name), p => p.Value);

        // tree.json lists each connection once (one way), so build both directions.
        var adj = raw.Keys.ToDictionary(k => k, _ => new HashSet<int>());
        foreach (var (id, n) in raw)
            if (n.TryGetProperty("connections", out var cs))
                foreach (var c in cs.EnumerateArray())
                    if (c.GetProperty("id").GetInt32() is var other && adj.ContainsKey(other) && other != id)
                    { adj[id].Add(other); adj[other].Add(id); }

        var root = doc.RootElement;
        return new PassiveTree(raw.ToDictionary(kv => kv.Key, kv => new PassiveNode(
            kv.Key,
            kv.Value.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
            kv.Value.TryGetProperty("stats", out var st) ? st.EnumerateArray().Select(s => s.GetString() ?? "").ToList() : [],
            KindOf(kv.Value),
            kv.Value.TryGetProperty("ascendancyName", out var a) ? a.GetString() : null,
            adj[kv.Key].Order().ToList(),
            PosOf(root, kv.Value),
            kv.Value.TryGetProperty("isFreeAllocate", out var free) && free.ValueKind == JsonValueKind.True,
            kv.Value.TryGetProperty("classesStart", out var cl) && cl.ValueKind == JsonValueKind.Array ? cl.EnumerateArray().Select(x => x.ToString()).ToList() : null)));
    }

    // PoB-PoE2 PassiveTree.lua: angle = orbitAnglesByOrbit[orbit][orbitIndex]; x = group.x + sin(angle) * orbitRadii[orbit];
    // y = group.y - cos(angle) * orbitRadii[orbit]. Group ids are 1-based positions in the "groups" list.
    static (double X, double Y)? PosOf(JsonElement root, JsonElement n)
    {
        if (!n.TryGetProperty("group", out var g) || !g.TryGetInt32(out var gid) ||
            !root.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array ||
            gid < 1 || gid > groups.GetArrayLength() || groups[gid - 1] is not { ValueKind: JsonValueKind.Object } group ||
            !root.TryGetProperty("constants", out var c) ||
            !c.TryGetProperty("orbitRadii", out var radii) || !c.TryGetProperty("orbitAnglesByOrbit", out var angles))
            return null;
        var orbit = n.TryGetProperty("orbit", out var o) && o.TryGetInt32(out var ov) ? ov : 0;
        var index = n.TryGetProperty("orbitIndex", out var i) && i.TryGetInt32(out var iv) ? iv : 0;
        if (orbit < 0 || orbit >= radii.GetArrayLength() || orbit >= angles.GetArrayLength() ||
            index < 0 || index >= angles[orbit].GetArrayLength())
            return null;
        var a = angles[orbit][index].GetDouble();
        var r = radii[orbit].GetDouble();
        return (group.GetProperty("x").GetDouble() + Math.Sin(a) * r, group.GetProperty("y").GetDouble() - Math.Cos(a) * r);
    }

    static NodeKind KindOf(JsonElement n)
    {
        bool Flag(string name) => n.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        if (Flag("isOnlyImage")) return NodeKind.Image;
        if (n.TryGetProperty("classesStart", out _)) return NodeKind.ClassStart;
        if (Flag("isAscendancyStart")) return NodeKind.AscendancyStart;
        if (Flag("isKeystone")) return NodeKind.Keystone;
        if (Flag("isNotable")) return NodeKind.Notable;
        if (Flag("isJewelSocket")) return NodeKind.JewelSocket;
        if (Flag("isAttribute")) return NodeKind.Attribute;
        return NodeKind.Small;
    }

    /// <summary>
    /// Every unallocated node one point away, plus notables, keystones and jewel sockets within
    /// <paramref name="maxDepth"/> points, each with its cheapest path. Paths never cross between the main tree and
    /// an ascendancy, and never enter another class's ascendancy.
    /// </summary>
    public IReadOnlyList<FrontierNode> Frontier(IReadOnlySet<int> allocated, string? ascendancy, int maxDepth = 4)
    {
        var (dist, prev) = Reach(allocated, ascendancy, maxDepth);
        return dist.Where(kv => kv.Value > 0 && (kv.Value == 1 || Nodes[kv.Key].Kind is NodeKind.Notable or NodeKind.Keystone or NodeKind.JewelSocket))
            .OrderBy(kv => kv.Value).ThenBy(kv => kv.Key)
            .Select(kv => new FrontierNode(Nodes[kv.Key], kv.Value, PathTo(kv.Key, prev, allocated)))
            .ToList();
    }

    // Breadth-first from every allocated node: points to each node within maxDepth, and the step it came from.
    (Dictionary<int, int> Dist, Dictionary<int, int> Prev) Reach(IReadOnlySet<int> allocated, string? ascendancy, int maxDepth)
    {
        var prev = new Dictionary<int, int>();
        var dist = new Dictionary<int, int>();
        var queue = new Queue<int>();
        foreach (var a in allocated.Where(Nodes.ContainsKey)) { dist[a] = 0; queue.Enqueue(a); }

        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            if (dist[u] >= maxDepth) continue;
            foreach (var v in Nodes[u].Neighbours)
            {
                if (dist.ContainsKey(v) || !CanStep(Nodes[u], Nodes[v], ascendancy)) continue;
                dist[v] = dist[u] + 1; prev[v] = u; queue.Enqueue(v);
            }
        }
        return (dist, prev);
    }

    /// <summary>
    /// The nodes to take, in order, to reach each pick from <paramref name="allocated"/>: every pick's cheapest path,
    /// walked one pick after another, no node twice. Picks no path reaches (within 8 points) are listed apart.
    /// </summary>
    public (IReadOnlyList<int> Route, IReadOnlyList<int> Unreachable) Route(IReadOnlySet<int> allocated, string? ascendancy, IEnumerable<int> picks)
    {
        var have = new HashSet<int>(allocated);
        var route = new List<int>();
        var unreachable = new List<int>();
        foreach (var pick in picks)
        {
            if (have.Contains(pick)) continue;
            // ponytail: one BFS per pick; fine for the handful of picks a checklist holds.
            var (dist, prev) = Reach(have, ascendancy, maxDepth: 8);
            if (!dist.ContainsKey(pick)) { unreachable.Add(pick); continue; }
            foreach (var n in PathTo(pick, prev, have)) { have.Add(n); route.Add(n); }
        }
        return (route, unreachable);
    }

    static bool CanStep(PassiveNode from, PassiveNode to, string? ascendancy) =>
        to.Kind is not (NodeKind.Image or NodeKind.ClassStart)
        && from.Ascendancy == to.Ascendancy
        && (to.Ascendancy is null || to.Ascendancy == ascendancy);

    static List<int> PathTo(int id, Dictionary<int, int> prev, IReadOnlySet<int> allocated)
    {
        var path = new List<int>();
        for (var n = id; !allocated.Contains(n); n = prev[n]) path.Add(n);
        path.Reverse();
        return path;
    }
}
