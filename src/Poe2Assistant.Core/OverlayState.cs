using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Rules;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core;

/// <summary>One stat row: label, formatted value ("—" when unknown) and where it came from ("PoB 12m").</summary>
public sealed record StatLine(string Label, string Value, string SourceTag);

/// <summary>A talent the tracker shows, by name and kind (the tile's shape).</summary>
/// <param name="Toward">For a small talent, the notable or keystone it leads to on the guide's path (many share a name like "Dexterity").</param>
/// <param name="Id">The tree node id when known (places the glow on the in-game tree).</param>
/// <param name="Set">The weapon set to take it in (or move it to), 0 for every set.</param>
public sealed record TrackerNode(string Name, NodeKind Kind, string? Toward = null, int? Id = null, int Set = 0);

/// <summary>
/// The talent tracker: the guide stage's progress (Stage null without a guide) and its next talents in order, plus
/// the AI's own top pick that the guide doesn't already make (AiTier: "local" or "claude").
/// </summary>
public sealed record TalentTracker(string? Stage, int Taken, int Total, IReadOnlyList<TrackerNode> Next, TrackerNode? AiPick, string? AiTier)
{
    /// <summary>Talents to refund, outermost first (the guide doesn't use them now or later).</summary>
    public IReadOnlyList<TrackerNode> Remove { get; init; } = [];
    /// <summary>Taken talents the guide spends in another weapon set (<see cref="TrackerNode.Set"/>).</summary>
    public IReadOnlyList<TrackerNode> Changes { get; init; } = [];
    /// <summary>Taken node id → weapon set, for the points one set owns.</summary>
    public IReadOnlyDictionary<int, int> TakenSets { get; init; } = new Dictionary<int, int>();
    /// <summary>The weapon sets' lines through the tree and the way ahead.</summary>
    public IReadOnlyList<TrackLine> Lines { get; init; } = [];

    public string Key() => $"{Stage}:{Taken}/{Total}:{PulseKey()}:{AiTier}:{string.Join(',', Remove.Select(n => n.Id))}:{string.Join(',', Changes.Select(n => $"{n.Id}>{n.Set}"))}";

    /// <summary>What to take next, guide's and AI's: a change here (not progress alone) is what makes the next talent pulse.</summary>
    public string PulseKey() => $"{string.Join(',', Next.Select(n => n.Name))}:{AiPick?.Name}";
}

/// <summary>Everything the overlay draws, computed by <see cref="AssistantEngine.Snapshot"/>.</summary>
public sealed record OverlayState(string Header, IReadOnlyList<StatLine> Stats, IReadOnlyList<string> Warnings,
    IReadOnlyList<Tip> Tips, string? AiLine, string AiStatus, IReadOnlyList<string> Notices, Advice? LastLocal,
    Advice? LastClaude, decimal ClaudeSessionCostUsd, string? GuideLine = null, string? NextStep = null,
    string? MathLine = null, TalentTracker? Tracker = null)
{
    /// <summary>Everything the overlay draws, as one string: equal keys mean the overlay needn't redraw.</summary>
    public string DrawnKey() => string.Join('\u001f', new[] { Header }
        .Concat(Stats.Select(l => $"{l.Label}={l.Value}[{l.SourceTag}]")).Append("|").Concat(Warnings).Append("|")
        .Concat(Tips.Take(2).Select(t => t.Text)).Append(GuideLine ?? "").Append(NextStep ?? "").Append(MathLine ?? "").Append(AiLine ?? "").Append(AiStatus).Append("|")
        .Append(Tracker?.Key() ?? "").Concat(Notices.TakeLast(3)));
}
