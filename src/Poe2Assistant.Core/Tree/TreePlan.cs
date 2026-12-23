namespace Poe2Assistant.Core.Tree;

/// <summary>
/// One connection on a build's tree. <paramref name="Set"/>: the weapon set it belongs to, 0 for the points every set
/// shares. <paramref name="Planned"/>: still to take.
/// </summary>
public sealed record TrackLine(int A, int B, int Set, bool Planned);

/// <summary>What to take out of a build's tree, and the lines each weapon set draws through it.</summary>
public static class TreePlan
{
    /// <summary>
    /// The taken nodes not in <paramref name="keep"/> that can be refunded without cutting anything else off, outermost
    /// first. One that a kept node still hangs on is left out until the build no longer needs it. Nodes that aren't
    /// connected at all (taken through a jewel) neither block nor are blocked, but a jewel socket stays while there are
    /// any: it may be what grants them. <paramref name="sets"/>: node → weapon
    /// set; a set's nodes connect only through the shared points and their own set.
    /// </summary>
    // ponytail: one search per spare node per round (a build has ~150 nodes); callers cache the result
    public static IReadOnlyList<int> Removable(PassiveTree tree, IReadOnlySet<int> taken, IReadOnlySet<int> keep, IReadOnlyDictionary<int, int> sets)
    {
        var left = taken.Where(tree.Nodes.ContainsKey).ToHashSet();
        var spare = left.Where(id => !keep.Contains(id) && !IsStart(tree.Nodes[id])).Order().ToList();
        var reached = Reached(tree, left, sets);
        var result = new List<int>();
        for (var again = true; again;)
        {
            again = false;
            foreach (var id in spare.ToList())
            {
                if (tree.Nodes[id].Kind is NodeKind.JewelSocket && left.Any(n => !reached.Contains(n) && !tree.Nodes[n].Free)) continue;
                left.Remove(id);
                var now = Reached(tree, left, sets);
                // fine when only the node itself is gone from what the start reaches
                if (reached.Count - now.Count > (reached.Contains(id) ? 1 : 0)) { left.Add(id); continue; }
                reached = now;
                spare.Remove(id);
                result.Add(id);
                again = true;
            }
        }
        return result;
    }

    /// <summary>
    /// Of the moves to another weapon set in <paramref name="wanted"/> (node → set), the ones that together cut nothing
    /// off. A move that would leave a talent hanging in the air waits until another way to it is taken.
    /// </summary>
    public static IReadOnlyDictionary<int, int> Moves(PassiveTree tree, IReadOnlySet<int> taken, IReadOnlyDictionary<int, int> wanted, IReadOnlyDictionary<int, int> sets)
    {
        var have = taken.Where(tree.Nodes.ContainsKey).ToHashSet();
        var before = Reached(tree, have, sets);
        var moves = wanted.Where(w => have.Contains(w.Key)).ToDictionary();
        while (moves.Count > 0)
        {
            var after = Reached(tree, have, have.ToDictionary(id => id, id => moves.TryGetValue(id, out var to) ? to : sets.GetValueOrDefault(id)));
            var lost = before.Except(after).ToList();
            if (lost.Count == 0) break;
            var cause = lost.SelectMany(id => tree.Nodes[id].Neighbours.Append(id)).Where(moves.ContainsKey).ToHashSet();
            if (cause.Count == 0) return new Dictionary<int, int>();
            foreach (var id in cause) moves.Remove(id);
        }
        return moves;
    }

    /// <summary>
    /// Every weapon set's own connections among the taken nodes, each from where it leaves the shared points, then the
    /// way ahead (<paramref name="path"/>, in take order), each node joined to what is taken by then. Main tree only.
    /// </summary>
    public static IReadOnlyList<TrackLine> Lines(PassiveTree tree, IReadOnlySet<int> taken, IReadOnlyDictionary<int, int> sets,
        IReadOnlyList<int> path, IReadOnlyDictionary<int, int> pathSets)
    {
        var lines = new List<TrackLine>();
        foreach (var a in taken.Where(id => OnMainTree(tree, id)).Order())
            foreach (var b in tree.Nodes[a].Neighbours.Where(n => n > a && taken.Contains(n) && OnMainTree(tree, n)))
                if ((sets.GetValueOrDefault(a), sets.GetValueOrDefault(b)) is var (sa, sb) && Math.Max(sa, sb) is > 0 and var s && Joins(sa, sb))
                    lines.Add(new(a, b, s, false));

        var have = taken.Where(id => OnMainTree(tree, id)).ToDictionary(id => id, id => sets.GetValueOrDefault(id));
        foreach (var id in path.Where(id => OnMainTree(tree, id)))
        {
            var s = pathSets.GetValueOrDefault(id);
            if (tree.Nodes[id].Neighbours.Where(n => have.TryGetValue(n, out var o) && Joins(s, o)).Cast<int?>().FirstOrDefault() is { } from)
                lines.Add(new(from, id, s, true));
            have[id] = s;
        }
        return lines;
    }

    static bool Joins(int a, int b) => a == b || a == 0 || b == 0;
    static bool OnMainTree(PassiveTree tree, int id) => tree.Nodes.TryGetValue(id, out var n) && n.Ascendancy is null;
    static bool IsStart(PassiveNode n) => n.Kind is NodeKind.ClassStart or NodeKind.AscendancyStart;

    // From the taken class start (another class's start holds nothing up), or from beside any when the list has none: the
    // shared points first, then each weapon set outward from them.
    static HashSet<int> Reached(PassiveTree tree, HashSet<int> taken, IReadOnlyDictionary<int, int> sets)
    {
        var listed = taken.Any(id => tree.Nodes[id].Kind is NodeKind.ClassStart);
        var seen = taken.Where(id => sets.GetValueOrDefault(id) == 0
            && (IsStart(tree.Nodes[id]) || tree.Nodes[id].Neighbours.Any(n => tree.Nodes[n].Kind is NodeKind.AscendancyStart
                || !listed && tree.Nodes[n].Kind is NodeKind.ClassStart))).ToHashSet();
        Spread(0);
        foreach (var s in taken.Select(id => sets.GetValueOrDefault(id)).Where(s => s > 0).Distinct().ToList()) Spread(s);
        return seen;

        void Spread(int set)
        {
            var queue = new Queue<int>(seen.Where(id => sets.GetValueOrDefault(id) == 0));
            while (queue.TryDequeue(out var at))
                foreach (var n in tree.Nodes[at].Neighbours)
                    if (taken.Contains(n) && sets.GetValueOrDefault(n) == set && seen.Add(n)) queue.Enqueue(n);
        }
    }
}
