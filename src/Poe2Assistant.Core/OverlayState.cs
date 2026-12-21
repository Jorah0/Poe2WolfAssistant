using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Rules;

namespace Poe2Assistant.Core;

/// <summary>One stat row: label, formatted value ("—" when unknown) and where it came from ("PoB 12m").</summary>
public sealed record StatLine(string Label, string Value, string SourceTag);

/// <summary>Everything the overlay draws, computed by <see cref="AssistantEngine.Snapshot"/>.</summary>
public sealed record OverlayState(string Header, IReadOnlyList<StatLine> Stats, IReadOnlyList<string> Warnings,
    IReadOnlyList<Tip> Tips, string? AiLine, string AiStatus, IReadOnlyList<string> Notices, Advice? LastLocal,
    Advice? LastClaude, decimal ClaudeSessionCostUsd, string? GuideLine = null, string? NextStep = null,
    string? MathLine = null)
{
    /// <summary>Everything the overlay draws, as one string: equal keys mean the overlay needn't redraw.</summary>
    public string DrawnKey() => string.Join('\u001f', new[] { Header }
        .Concat(Stats.Select(l => $"{l.Label}={l.Value}[{l.SourceTag}]")).Append("|").Concat(Warnings).Append("|")
        .Concat(Tips.Take(2).Select(t => t.Text)).Append(GuideLine ?? "").Append(NextStep ?? "").Append(MathLine ?? "").Append(AiLine ?? "").Append(AiStatus).Append("|")
        .Concat(Notices.TakeLast(3)));
}
