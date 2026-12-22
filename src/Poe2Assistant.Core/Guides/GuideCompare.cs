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
                .FirstOrDefault(n => n is not null && n.Neighbours.Any(taken.Contains));
            if (node is null) break;
            path.Add(node);
            taken.Add(node.Id);
        }
        var next = path.Take(3).ToList();

        var want = stage.Nodes.ToHashSet();
        var offGuide = mine.Where(n => !want.Contains(n)
            && !(tree.Nodes.TryGetValue(n, out var node) && node.Kind is NodeKind.ClassStart or NodeKind.AscendancyStart)).ToList();
        var off = offGuide.Count;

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

        return new(stage.Name, want.Count(n => !mine.Contains(n)), next, off, missingGems, gear)
        {
            Path = path.Select(n => n.Id).ToList(),
            Unreached = want.Where(n => !taken.Contains(n)).ToList(),
            OffGuide = offGuide,
            Taken = want.Count(mine.Contains),
            Total = want.Count,
        };
    }

    static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
