using System.Globalization;
using System.Text;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Session;

namespace Poe2Assistant.Core;

/// <summary>
/// The report window's text. It holds no ticking clock, so the window can skip re-assigning identical text every second
/// (re-assigning reset the reader's scroll and selection).
/// </summary>
public static class ReportText
{
    public static string Build(OverlayState s, SessionTracker session, IReadOnlyList<AgentNote>? agentNotes = null, string? agentStatus = null)
    {
        var sb = new StringBuilder();
        if (agentNotes is { Count: > 0 } || agentStatus is not null)
        {
            sb.AppendLine("AGENT UPDATES");
            if (agentStatus is not null) sb.AppendLine("  " + agentStatus);
            foreach (var n in (agentNotes ?? []).OrderByDescending(n => n.At))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {n.At.LocalDateTime:g}  {n.Headline}");
                if (n.Body.Length > 0) foreach (var line in n.Body.Split('\n')) sb.AppendLine("    " + line.TrimEnd());
            }
            sb.AppendLine();
        }
        if (s.LastClaude is { } c) Section(sb, $"Claude report ({c.At.LocalDateTime:t}, ${c.CostUsd.ToString("0.00", CultureInfo.InvariantCulture)})", c);
        if (s.LastLocal is { } l) Section(sb, $"Local AI ({l.At.LocalDateTime:t})", l);
        if (s.LastClaude is null && s.LastLocal is null) sb.AppendLine("No AI advice yet. Load a PoB code, or press \"Full report (Claude)\".\n");

        if (s.GuideLine is not null) sb.AppendLine("GUIDE").AppendLine("  " + s.GuideLine).AppendLine();

        sb.AppendLine("SOURCES");
        foreach (var line in s.Stats.Where(x => x.SourceTag.Length > 0)) sb.AppendLine(CultureInfo.InvariantCulture, $"  {line.Label}: {line.Value}  [{line.SourceTag}]");
        foreach (var w in s.Warnings) sb.AppendLine("  ⚠ " + w);

        sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"SESSION  {session.Deaths.Count} deaths");
        foreach (var d in session.Deaths) sb.AppendLine(CultureInfo.InvariantCulture, $"  ✝ {d.At.LocalDateTime:t}  {d.Zone ?? "?"}  (level {d.Level?.ToString(CultureInfo.InvariantCulture) ?? "?"})");
        foreach (var (lvl, span) in session.TimePerLevel.OrderBy(k => k.Key)) sb.AppendLine(CultureInfo.InvariantCulture, $"  Level {lvl} → {lvl + 1}: {span:h\\:mm\\:ss}");
        foreach (var (zone, span) in session.TimePerZone.OrderByDescending(k => k.Value).Take(10)) sb.AppendLine(CultureInfo.InvariantCulture, $"  {zone}: {span:h\\:mm\\:ss}");
        return sb.ToString();
    }

    static void Section(StringBuilder sb, string title, Advice a)
    {
        sb.AppendLine(title.ToUpperInvariant()).AppendLine(a.Summary).AppendLine();
        if (a.NodePicks.Count > 0)
        {
            sb.AppendLine("Passive picks:");
            foreach (var p in a.NodePicks) sb.AppendLine(CultureInfo.InvariantCulture, $"  • {p.Name} ({p.PointCost} pts): {p.Why}");
        }
        if (a.NextSteps.Count > 0) { sb.AppendLine("Next steps:"); foreach (var x in a.NextSteps) sb.AppendLine("  • " + x); }
        if (a.GearPriorities.Count > 0) { sb.AppendLine("Gear priorities:"); foreach (var x in a.GearPriorities) sb.AppendLine("  • " + x); }
        sb.AppendLine();
    }
}
