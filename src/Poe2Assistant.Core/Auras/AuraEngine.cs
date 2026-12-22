using System.Globalization;

namespace Poe2Assistant.Core.Auras;

/// <summary>
/// Pure: the latest readings (screen, log, build) and the switches in, the auras to show out. Keeps only which ids
/// showed last call, for <see cref="ActiveAura.JustStarted"/>. Single-threaded, like <see cref="AssistantEngine"/>.
/// </summary>
public sealed class AuraEngine(IReadOnlyList<Mechanic> catalog)
{
    public const int MaxTiles = 8;
    /// <summary>A screen reading older than this is unknown (aura off), never the last value.</summary>
    public static readonly TimeSpan ScreenMaxAge = TimeSpan.FromSeconds(2);

    readonly record struct Hit(AuraSeverity Severity, double? Progress = null, string? Value = null, string? Label = null);

    static readonly IReadOnlyDictionary<string, (AuraSource Source, Func<AuraInputs, Hit?> Fire)> Triggers = BuildTriggers();

    /// <summary>Every mechanic id the engine can trigger; a catalogue entry with a source must be one of these.</summary>
    public static IReadOnlySet<string> TriggerIds { get; } = Triggers.Keys.ToHashSet();

    HashSet<string> _shownLast = [];

    public AuraFrame Evaluate(AuraInputs input, Func<Mechanic, bool> isOn, bool masterOn)
    {
        if (!masterOn)
        {
            _shownLast = [];
            return AuraFrame.Empty;
        }
        var screenFresh = input.Screen is { } s && input.Now - s.At <= ScreenMaxAge;
        var active = new List<ActiveAura>();
        foreach (var m in catalog)
        {
            if (!Triggers.TryGetValue(m.Id, out var t) || !isOn(m)) continue;
            if (t.Source == AuraSource.Screen && !screenFresh) continue;
            if (t.Fire(input) is not { } hit) continue;
            active.Add(new(m.Id, hit.Label ?? m.Name, m.Icon, hit.Severity, hit.Progress, hit.Value, !_shownLast.Contains(m.Id)));
        }
        // OrderByDescending is stable: same severity keeps catalogue order
        var shown = active.OrderByDescending(a => a.Severity).Take(MaxTiles).ToList();
        _shownLast = shown.Select(a => a.Id).ToHashSet();
        return new(shown, active.Count - shown.Count);
    }

    static string N(double v) => v.ToString("0", CultureInfo.InvariantCulture);

    static Hit? Low(double? pct, double low, AuraSeverity sev) => pct is { } p && p < low ? new Hit(sev, Value: N(p) + "%") : null;

    static Hit? Recent(DateTimeOffset? at, DateTimeOffset now, double seconds, AuraSeverity sev, string? value = null, string? label = null)
    {
        if (at is not { } t) return null;
        var age = now - t;
        if (age < TimeSpan.Zero || age.TotalSeconds >= seconds) return null;
        return new Hit(sev, 1 - age.TotalSeconds / seconds, value, label);
    }

    static Dictionary<string, (AuraSource, Func<AuraInputs, Hit?>)> BuildTriggers()
    {
        var t = new Dictionary<string, (AuraSource, Func<AuraInputs, Hit?>)>
        {
            ["life-low"] = (AuraSource.Screen, i => Low(i.Screen!.LifePct, i.LowPct, AuraSeverity.Danger)),
            ["mana-low"] = (AuraSource.Screen, i => Low(i.Screen!.ManaPct, i.LowPct, AuraSeverity.Warning)),
            ["es-low"] = (AuraSource.Screen, i => Low(i.Screen!.EsPct, i.LowPct, AuraSeverity.Warning)),
            ["flask-ready"] = (AuraSource.Screen, i => i.Screen!.Flasks.Count(f => f >= 0.99) is > 0 and var n
                ? new Hit(AuraSeverity.Info, Value: n.ToString(CultureInfo.InvariantCulture)) : null),
            ["flask-empty"] = (AuraSource.Screen, i => i.Screen!.Flasks.Count(f => f < 0.05) is > 0 and var n
                ? new Hit(AuraSeverity.Warning, Value: n.ToString(CultureInfo.InvariantCulture)) : null),
            ["boss"] = (AuraSource.Screen, i => i.Screen!.Boss is { Active: true } b
                ? new Hit(AuraSeverity.Info, Math.Clamp(b.Percent / 100, 0, 1), b.SecondsLeft is { } s ? N(s) + "s" : N(b.Percent) + "%")
                : null),

            ["zone-timer"] = (AuraSource.Log, i => i.Session.ZoneSince is { } z && i.Now - z is { Ticks: >= 0 } since
                ? new Hit(AuraSeverity.Info, Value: $"{(int)since.TotalMinutes}:{since.Seconds:00}") : null),
            ["level-up"] = (AuraSource.Log, i => Recent(i.Session.LastLevelUp, i.Now, 10, AuraSeverity.Info,
                i.Session.Level?.ToString(CultureInfo.InvariantCulture))),
            ["deaths"] = (AuraSource.Log, i => Recent(i.Session.LastDeath, i.Now, 30, AuraSeverity.Warning,
                i.Session.Deaths.ToString(CultureInfo.InvariantCulture))),
            ["whisper"] = (AuraSource.Log, i => Recent(i.Session.LastWhisper, i.Now, 15, AuraSeverity.Info, label: i.Session.WhisperFrom)),

            ["resist-gap"] = (AuraSource.Build, i => i.Build.ResistGaps.Count > 0 && i.Build.ResistGaps.MinBy(g => g.Value) is var (name, gap)
                ? new Hit(AuraSeverity.Warning, Value: N(gap) + "%", Label: name + " res") : null),
            ["unspent-points"] = (AuraSource.Build, i => i.Build.UnspentPoints > 0
                ? new Hit(AuraSeverity.Info, Value: i.Build.UnspentPoints.ToString(CultureInfo.InvariantCulture)) : null),
            ["guide-step"] = (AuraSource.Build, i => i.Build.NextStep is { Length: > 0 } s ? new Hit(AuraSeverity.Info, Label: s) : null),
            ["next-talent"] = (AuraSource.Build, i => i.Build.NextTalent is { Length: > 0 } s ? new Hit(AuraSeverity.Info, Label: s) : null),
            // drawn on the game's own tree by the app's TreeWatcher, never as a tile: its switch is all the engine holds
            ["tree-highlight"] = (AuraSource.Screen, _ => null),
        };
        // ailments and charges on the player: matched on the buff bar, keyed by mechanic id
        foreach (var id in new[] { "ignited", "chilled", "frozen", "shocked", "electrocuted", "bleeding", "poisoned", "cursed",
                     "power-charges", "frenzy-charges", "endurance-charges" })
        {
            var sev = id is "frozen" or "electrocuted" ? AuraSeverity.Danger
                : id.EndsWith("-charges", StringComparison.Ordinal) ? AuraSeverity.Info : AuraSeverity.Warning;
            t[id] = (AuraSource.Screen, i => i.Screen!.Buffs.TryGetValue(id, out var left) ? new Hit(sev, left) : null);
        }
        return t;
    }
}
