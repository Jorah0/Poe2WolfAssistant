using System.Globalization;
using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Core.Rules;

public sealed record Tip(string Text, int Priority);

public sealed record RulesInput(Func<Stat, Reading?> Get, int? LogLevel, int? PobLevel, int DeathsInZoneLast30Min,
    string? Zone, bool ApiTreeDiffers);

/// <summary>Instant, deterministic next steps. Thresholds are the builder's call (spec "Left to the builder").</summary>
public static class RulesEngine
{
    public const double ElementalCap = 75;
    const int ChaosTipFromLevel = 60;

    public static IReadOnlyList<Tip> Evaluate(RulesInput i)
    {
        var tips = new List<Tip>();
        int? behind = i.LogLevel is { } l && i.PobLevel is { } p && l > p ? l - p : null;
        if (behind >= 3) tips.Add(new($"PoB out of date ({behind} levels behind), re-export", 90));
        if (i.ApiTreeDiffers) tips.Add(new("PoB out of date: tree changed in game", 90));

        foreach (var (stat, name) in new[] { (Stat.FireRes, "fire"), (Stat.ColdRes, "cold"), (Stat.LightningRes, "lightning") })
            if (i.Get(stat)?.Value is { } v && v < ElementalCap)
                tips.Add(new($"Cap {name} resistance: {N(v)}/{N(ElementalCap)} (+{N(ElementalCap - v)})", 80));

        if (behind >= 1) tips.Add(new($"~{behind} new passive points since last export", 70));
        if (i.DeathsInZoneLast30Min >= 2)
            tips.Add(new($"Died {i.DeathsInZoneLast30Min}× in {i.Zone ?? "this zone"}: favour defence", 60));
        if ((i.LogLevel ?? i.PobLevel) >= ChaosTipFromLevel && i.Get(Stat.ChaosRes)?.Value is { } c && c < 0)
            tips.Add(new($"Chaos resistance {N(c)}: raise it toward 0 for endgame", 40));

        return tips.OrderByDescending(t => t.Priority).ToList();
    }

    static string N(double v) => Math.Round(v).ToString(CultureInfo.InvariantCulture);
}
