using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core.Guides;

/// <summary>
/// How far a build is from the guide stage it is following. Stage is null when the guide has no stages. Path is every
/// stage node still to take, in the order to take it; Unreached the rest of the stage (not connected to the path);
/// OffGuide the taken nodes the stage doesn't use; Taken/Total count the stage's distinct nodes.
/// </summary>
public sealed record GuideProgress(string? Stage, int NodesToGo, IReadOnlyList<PassiveNode> NextNodes, int OffGuideNodes,
    IReadOnlyList<string> MissingGems, IReadOnlyList<string> GearNotes)
{
    public IReadOnlyList<int> Path { get; init; } = [];
    public IReadOnlyList<int> Unreached { get; init; } = [];
    public IReadOnlyList<int> OffGuide { get; init; } = [];
    /// <summary>Of <see cref="OffGuide"/>: what no later stage uses and can be refunded now, outermost first.</summary>
    public IReadOnlyList<int> Remove { get; init; } = [];
    /// <summary>Taken nodes the guide spends in another weapon set → that set (0: shared by every set).</summary>
    public IReadOnlyDictionary<int, int> SetChanges { get; init; } = new Dictionary<int, int>();
    /// <summary>Node → weapon set, as the guide's stage has it (for the nodes on <see cref="Path"/>).</summary>
    public IReadOnlyDictionary<int, int> WeaponSets { get; init; } = new Dictionary<int, int>();
    /// <summary>False when the stage shares no talent with the build: probably another build's guide, so nothing is said about refunds.</summary>
    public bool Related { get; init; } = true;
    public int Taken { get; init; }
    public int Total { get; init; }
}

public static class GuideCompare
{
    public static GuideProgress Compare(BuildSnapshot b, Guide g, PassiveTree tree, string? pinnedStage)
    {
        if (g.Stages.Count == 0) return new(null, 0, [], 0, [], []);
        var mine = b.AllocatedNodes;

        // Stage: pinned by name, else the first one still ahead of the build, else the last.
        var stage = g.Stages.FirstOrDefault(s => string.Equals(s.Name, pinnedStage, StringComparison.OrdinalIgnoreCase))
                    ?? g.Stages.FirstOrDefault(s => s.Nodes.Distinct().Count() > mine.Count)
                    ?? g.Stages[^1];

        // Path: the earliest node in guide order that touches what is taken; repeat.
        // ponytail: O(n²) in the stage's nodes (a hundred or so); fine.
        var taken = new HashSet<int>(mine);
        var path = new List<PassiveNode>();
        while (true)
        {
            var node = stage.Nodes.Where(n => !taken.Contains(n)).Select(n => tree.Nodes.GetValueOrDefault(n))
                .FirstOrDefault(n => n is not null && n.Neighbours.Any(m => taken.Contains(m) && Leads(m, n.Id)));
            if (node is null) break;
            path.Add(node);
            taken.Add(node.Id);
        }
        var next = path.Take(3).ToList();

        // Points of one weapon set hang on shared points or on their own set; only checked when the guide says which is which.
        bool Leads(int from, int to) => stage.WeaponSets.Count == 0
            || (mine.Contains(from) ? b.WeaponSets : stage.WeaponSets).GetValueOrDefault(from) is var set && (set == 0 || set == stage.WeaponSets.GetValueOrDefault(to));

        var want = stage.Nodes.ToHashSet();
        var later = g.Stages.SkipWhile(s => s != stage).SelectMany(s => s.Nodes).ToHashSet(); // a later stage takes it: refunding it is wasted
        // a guide that lists no ascendancy talent has no opinion on yours
        var ascendancy = later.Any(n => tree.Nodes.TryGetValue(n, out var x) && x is { Ascendancy: not null, Kind: not NodeKind.AscendancyStart });
        bool Judged(int n) => ascendancy || tree.Nodes.GetValueOrDefault(n)?.Ascendancy is null;
        var offGuide = mine.Where(n => !want.Contains(n) && Judged(n)
            && !(tree.Nodes.TryGetValue(n, out var node) && (node.Free || node.Kind is NodeKind.ClassStart or NodeKind.AscendancyStart))).ToList();
        var off = offGuide.Count;
        var keep = later.Concat(mine.Where(n => !Judged(n) || tree.Nodes.GetValueOrDefault(n)?.Free == true)).ToHashSet();
        // some lists leave the class start out; the class says which one holds the tree
        var held = mine.Concat(tree.Nodes.Values.Where(n => n.Classes?.Contains(b.ClassName, StringComparer.OrdinalIgnoreCase) == true).Select(n => n.Id)).ToHashSet();
        // a guide that shares no talent with the build is the wrong guide, not a whole tree to refund
        var related = mine.Any(n => want.Contains(n) && tree.Nodes.TryGetValue(n, out var x) && x.Kind is not (NodeKind.ClassStart or NodeKind.AscendancyStart));

        var haveGems = b.Skills.SelectMany(s => s.Gems).Select(Norm).ToHashSet();
        var missingGems = stage.Gems.Where(gm => !haveGems.Contains(Norm(gm))).ToList();

        var gear = new List<string>();
        foreach (var gi in stage.Items)
        {
            var worn = b.Items.FirstOrDefault(i => i.Slot == gi.Slot);
            var unique = gi.Rarity.Equals("Unique", StringComparison.OrdinalIgnoreCase);
            if (worn is null) gear.Add($"{gi.Slot}: empty" + (unique ? $" (guide uses {gi.Name ?? "a unique"})" : ""));
            else if (unique && gi.Name is { } n && !worn.Text.Contains(n, StringComparison.OrdinalIgnoreCase)) gear.Add($"{gi.Slot}: guide uses {n}");
            else if (unique && gi.Name is null && !worn.Text.Contains("Rarity: UNIQUE", StringComparison.OrdinalIgnoreCase)) gear.Add($"{gi.Slot}: guide uses a unique");
        }

        // main tree first: the in-game layer numbers only that part
        IReadOnlyList<int> remove = related ? [.. TreePlan.Removable(tree, held, keep, b.WeaponSets).OrderBy(n => tree.Nodes[n].Ascendancy is not null)] : [];
        var moves = stage.WeaponSets.Count == 0 ? [] : mine.Where(n => want.Contains(n) && b.WeaponSets.GetValueOrDefault(n) != stage.WeaponSets.GetValueOrDefault(n))
            .ToDictionary(n => n, n => stage.WeaponSets.GetValueOrDefault(n));

        return new(stage.Name, want.Count(n => !mine.Contains(n)), next, off, missingGems, gear)
        {
            Path = path.Select(n => n.Id).ToList(),
            Unreached = want.Where(n => !taken.Contains(n)).ToList(),
            OffGuide = offGuide,
            Remove = remove,
            SetChanges = TreePlan.Moves(tree, held.Except(remove).ToHashSet(), moves, b.WeaponSets),
            Related = related,
            WeaponSets = stage.WeaponSets,
            Taken = want.Count(mine.Contains),
            Total = want.Count,
        };
    }

    static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
