using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core.Guides;

/// <summary>How far a build is from the guide stage it is following. Stage is null when the guide has no stages.</summary>
public sealed record GuideProgress(string? Stage, int NodesToGo, IReadOnlyList<PassiveNode> NextNodes, int OffGuideNodes,
    IReadOnlyList<string> MissingGems, IReadOnlyList<string> GearNotes);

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

        // Next nodes: the earliest node in guide order that touches what is taken; repeat.
        var taken = new HashSet<int>(mine);
        var next = new List<PassiveNode>();
        while (next.Count < 3)
        {
            var node = stage.Nodes.Where(n => !taken.Contains(n)).Select(n => tree.Nodes.GetValueOrDefault(n))
                .FirstOrDefault(n => n is not null && n.Neighbours.Any(taken.Contains));
            if (node is null) break;
            next.Add(node);
            taken.Add(node.Id);
        }

        var want = stage.Nodes.ToHashSet();
        var off = mine.Count(n => !want.Contains(n)
            && !(tree.Nodes.TryGetValue(n, out var node) && node.Kind is NodeKind.ClassStart or NodeKind.AscendancyStart));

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

        return new(stage.Name, stage.Nodes.Count(n => !mine.Contains(n)), next, off, missingGems, gear);
    }

    static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
