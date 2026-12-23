namespace Poe2Assistant.Core.Guides;

/// <summary>One gear slot of a guide stage. Name is null when the source only has internal ids (Maxroll uniques).</summary>
public sealed record GuideItem(string Slot, string Rarity, string? Name);

/// <summary>One stage of a guide (Campaign, Mapping, Endgame…): its passive nodes in the order the guide takes them.</summary>
public sealed record GuideStage(string Name, IReadOnlyList<int> Nodes, IReadOnlyList<string> Gems, IReadOnlyList<GuideItem> Items)
{
    /// <summary>Node id → weapon set, for the points the guide spends in one set only; empty when it doesn't say.</summary>
    public IReadOnlyDictionary<int, int> WeaponSets { get; init; } = new Dictionary<int, int>();
}

public sealed record Guide(string Title, string? Source, IReadOnlyList<GuideStage> Stages, string Notes)
{
    /// <summary>Notes over this length are cut before they go to the AI.</summary>
    public const int MaxNotes = 6000;

    public Guide Merge(Guide other) => this with
    {
        Stages = [.. Stages, .. other.Stages],
        Notes = string.Join("\n\n", new[] { Notes, other.Notes }.Where(n => n.Length > 0)),
    };
}

/// <summary>A guide couldn't be loaded; Message is shown to the player as is.</summary>
public class GuideException(string message, Exception? inner = null) : Exception(message, inner);
