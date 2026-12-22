using System.Text.Json;
using System.Text.Json.Serialization;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Items;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core.Planner;

public enum ChecklistKind { Passive, Gear, Step }

/// <summary>One to-do from the advice. Tier is the advisor that gave it ("local" or "claude").</summary>
public sealed record ChecklistItem(ChecklistKind Kind, string Text, int? NodeId, string Tier, bool Done);

/// <summary>
/// The character's to-do list. New advice from a tier replaces that tier's unticked items of each kind it gives
/// (passives, gear, steps); ticked items stay at the end (the
/// oldest dropped past <see cref="MaxDone"/>). Saved to its file after every change when it has one.
/// </summary>
public sealed class Checklist
{
    public const int MaxDone = 30;
    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    readonly List<ChecklistItem> _items = [];
    string? _path;

    public IReadOnlyList<ChecklistItem> Items => _items;

    /// <summary>Why the last save failed (null when it worked); the list itself is still right in memory.</summary>
    public string? SaveError { get; private set; }

    public static string PathFor(string dir, string? character)
    {
        var name = string.IsNullOrWhiteSpace(character) ? "_default"
            : string.Concat(character.Trim().Select(c => c == '.' || Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' or ':' ? '_' : c));
        return Path.Combine(dir, name + ".json");
    }

    /// <summary>The list saved at <paramref name="path"/>; empty when the file is missing or unreadable.</summary>
    public static Checklist Load(string path)
    {
        var c = new Checklist { _path = path };
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<List<ChecklistItem>>(File.ReadAllText(path), Json) is { } items)
                c._items.AddRange(items.Where(i => i?.Text is not null));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return c;
    }

    public void Merge(Advice a)
    {
        var fresh = a.NodePicks.Select(p => new ChecklistItem(ChecklistKind.Passive, $"Take {p.Name} ({p.PointCost} pts): {p.Why}", p.NodeId, a.Tier, false))
            .Concat(a.GearPriorities.Select(g => new ChecklistItem(ChecklistKind.Gear, g, null, a.Tier, false)))
            .Concat(a.NextSteps.Select(s => new ChecklistItem(ChecklistKind.Step, s, null, a.Tier, false))).ToList();
        var kinds = fresh.Select(f => f.Kind).ToHashSet(); // a list the advice left empty keeps its to-dos
        _items.RemoveAll(i => !i.Done && i.Tier == a.Tier && kinds.Contains(i.Kind));
        foreach (var f in fresh)
            if (!_items.Any(i => Same(i, f))) _items.Add(f);
        Changed();
    }

    /// <summary>
    /// Ticks or unticks <paramref name="item"/>, found by what it says (its Done flag may be out of date, as in a
    /// window that has not redrawn yet). A ticked item moves to the end, so the oldest tick is the first one trimmed.
    /// </summary>
    public void SetDone(ChecklistItem item, bool done)
    {
        var index = _items.FindIndex(i => i with { Done = false } == item with { Done = false });
        if (index < 0 || _items[index].Done == done) return;
        var changed = _items[index] with { Done = done };
        if (done) { _items.RemoveAt(index); _items.Add(changed); }
        else _items[index] = changed;
        Changed();
    }

    /// <summary>
    /// Ticks passive picks the build now has. With <paramref name="untick"/> (live character data only) it also
    /// unticks picks the build no longer has, so a respecced node can be suggested again. True when anything changed.
    /// </summary>
    public bool AutoTick(IReadOnlySet<int> allocated, bool untick = false)
    {
        var ticked = new List<ChecklistItem>();
        var unticked = false;
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i] is not { Kind: ChecklistKind.Passive, NodeId: { } id } it) continue;
            if (!it.Done && allocated.Contains(id)) { ticked.Insert(0, it with { Done = true }); _items.RemoveAt(i); }
            else if (untick && it.Done && !allocated.Contains(id)) { _items[i] = it with { Done = false }; unticked = true; }
        }
        _items.AddRange(ticked);
        var any = unticked || ticked.Count > 0;
        if (any) Changed();
        return any;
    }

    public ChecklistItem? Next() => _items.FirstOrDefault(i => !i.Done);

    static bool Same(ChecklistItem a, ChecklistItem b) => a.Kind == b.Kind &&
        (a.NodeId is { } x && b.NodeId is { } y ? x == y : string.Equals(a.Text, b.Text, StringComparison.OrdinalIgnoreCase));

    void Changed()
    {
        while (_items.Count(i => i.Done) > MaxDone) _items.RemoveAt(_items.FindIndex(i => i.Done));
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, Json));
            File.Move(tmp, _path, overwrite: true); // no half-written list after a crash
            SaveError = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveError = e.Message; }
    }
}

/// <summary>
/// How the route picture marks a node, in drawing order (later on top). Allocated: taken. OffGuide: taken, but not
/// in the guide's stage. GuideLater: in the stage, not reachable yet. Route: the AI's pick. GuideNext: the guide's path.
/// </summary>
public enum NodeState { Open, Allocated, OffGuide, GuideLater, Route, GuideNext }

/// <summary>A node in the route picture; Order is its place on its path, the guide's or the AI's (1 = take first), 0 when on neither.</summary>
public sealed record ViewNode(int Id, string Name, double X, double Y, NodeKind Kind, NodeState State, int Order,
    IReadOnlyList<string>? Stats = null, string? Ascendancy = null);

/// <summary>
/// What the passive route picture draws: the tree area around the route (or the whole build without one), or with
/// <c>whole</c> the full tree as laid out in the game. <see cref="Focus"/> is the route's (or build's) area, where
/// the picture opens zoomed in.
/// </summary>
public sealed record RouteView(double Left, double Top, double Width, double Height, IReadOnlyList<ViewNode> Nodes, IReadOnlyList<(int A, int B)> Edges)
{
    public (double X, double Y, double W, double H) Focus { get; init; }

    public static RouteView Of(PassiveTree tree, IReadOnlySet<int> allocated, IReadOnlyList<int> route, double pad = 600,
        bool whole = false, string? ascendancy = null, IReadOnlyList<int>? guidePath = null,
        IReadOnlySet<int>? guideLater = null, IReadOnlySet<int>? offGuide = null)
    {
        guidePath ??= [];
        var ahead = guidePath.Concat(route).ToList();
        var focus = (ahead.Count > 0 ? ahead : (IEnumerable<int>)allocated).Select(id => tree.Nodes.GetValueOrDefault(id)?.Pos).Where(p => p is not null).Select(p => p!.Value).ToList();
        if (focus.Count is 0) return new RouteView(0, 0, 0, 0, [], []);
        var area = (X: focus.Min(p => p.X), Y: focus.Min(p => p.Y), W: focus.Max(p => p.X) - focus.Min(p => p.X), H: focus.Max(p => p.Y) - focus.Min(p => p.Y));

        // The whole tree: every placed node but other classes' ascendancies (each would sit on top of the others).
        var placed = tree.Nodes.Values.Where(n => n.Kind != NodeKind.Image && n.Pos is not null
            && (!whole || n.Ascendancy is null || string.Equals(n.Ascendancy, ascendancy, StringComparison.OrdinalIgnoreCase))).ToList();
        double left, top, right, bottom;
        if (whole) (left, top, right, bottom) = (placed.Min(n => n.Pos!.Value.X) - pad, placed.Min(n => n.Pos!.Value.Y) - pad,
            placed.Max(n => n.Pos!.Value.X) + pad, placed.Max(n => n.Pos!.Value.Y) + pad);
        else (left, top, right, bottom) = (area.X - pad, area.Y - pad, area.X + area.W + pad, area.Y + area.H + pad);

        var guideOrder = guidePath.Distinct().Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i + 1);
        // the AI numbers only its own picks: one the guide also takes is shown as the guide's, with no gap left for it
        var order = route.Distinct().Where(id => !guideOrder.ContainsKey(id)).Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i + 1);
        // the guide decides what is "supposed to be taken": its path wins over an AI pick of the same node
        (NodeState, int) Mark(int id) =>
            guideOrder.TryGetValue(id, out var g) ? (NodeState.GuideNext, g)
            : order.TryGetValue(id, out var r) ? (NodeState.Route, r)
            : offGuide?.Contains(id) == true && allocated.Contains(id) ? (NodeState.OffGuide, 0)
            : allocated.Contains(id) ? (NodeState.Allocated, 0)
            : guideLater?.Contains(id) == true ? (NodeState.GuideLater, 0) : (NodeState.Open, 0);
        var nodes = placed
            .Where(n => n.Pos is { } p && p.X >= left && p.X <= right && p.Y >= top && p.Y <= bottom)
            .Select(n =>
            {
                var (state, at) = Mark(n.Id);
                return new ViewNode(n.Id, n.Name, n.Pos!.Value.X, n.Pos.Value.Y, n.Kind, state, at, n.Stats, n.Ascendancy);
            })
            .ToList();
        var inView = nodes.Select(n => n.Id).ToHashSet();
        var edges = nodes.SelectMany(n => tree.Nodes[n.Id].Neighbours.Where(m => m > n.Id && inView.Contains(m)).Select(m => (n.Id, m))).ToList();
        return new RouteView(left, top, right - left, bottom - top, nodes, edges) { Focus = area };
    }
}

public sealed record CollectedItem(ParsedItem Item, string Text);

/// <summary>Items copied in game with Ctrl+C while "Collect gear" is on, each kept once.</summary>
public sealed class GearCollector
{
    readonly List<CollectedItem> _items = [];

    public IReadOnlyList<CollectedItem> Items => _items;

    /// <summary>True when <paramref name="clipboard"/> is an item not collected yet.</summary>
    public bool Add(string clipboard)
    {
        if (ItemText.Parse(clipboard) is not { } item) return false;
        var text = string.Join('\n', clipboard.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        if (_items.Any(i => i.Text == text)) return false;
        _items.Add(new CollectedItem(item, text));
        return true;
    }

    public void Clear() => _items.Clear();
}
