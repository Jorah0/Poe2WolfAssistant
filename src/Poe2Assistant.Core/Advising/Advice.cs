using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Rules;
using Poe2Assistant.Core.Stats;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core.Advising;

public enum AdviceKind { NextSteps, FullAnalysis, Upgrade, Question }

public sealed record AdviceRequest(AdviceKind Kind, BuildSnapshot? Build, IReadOnlyList<FrontierNode> Frontier,
    IReadOnlyDictionary<Stat, Reading> Stats, IReadOnlyList<string> RecentEvents, IReadOnlyList<Tip> RuleTips,
    string? Question = null, string? CopiedItem = null, string? EquippedItem = null, string? GuideContext = null,
    string? MathContext = null, Agent.PatchSummary? LatestPatch = null);

public sealed record NodePick(int NodeId, string Name, string Why, int PointCost);

public sealed record Advice(string Summary, IReadOnlyList<NodePick> NodePicks, IReadOnlyList<string> NextSteps,
    IReadOnlyList<string> GearPriorities, string Tier, DateTimeOffset At, decimal CostUsd, string? RanOn = null);
// RanOn: the paid AI that answered when this tier was down (null when the tier itself answered).

/// <summary>One AI tier: local Ollama (routine) or Claude (detailed, on request).</summary>
public interface IAdvisor
{
    string Tier { get; }
    Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct);
}

/// <summary>The AI tier can't answer right now; Message is shown to the player as is.</summary>
public class AdvisorUnavailableException(string userMessage, Exception? inner = null) : Exception(userMessage, inner)
{
    /// <summary>Dollars a paid call was billed before it failed, so the daily cap still counts them.</summary>
    public decimal CostUsd { get; init; }
}
