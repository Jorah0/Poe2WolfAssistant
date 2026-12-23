namespace Poe2Assistant.Core.Stats;

public enum Source { Log, Pob, Api, Ocr }

public enum Stat { Level, Life, EnergyShield, Mana, Spirit, FireRes, ColdRes, LightningRes, ChaosRes, Armour, Evasion, Block, Dps,
    Strength, Dexterity, Intelligence, PhysReduction, EvadeChance }

public sealed record Reading(Stat Stat, double Value, Source Source, DateTimeOffset At);

public sealed record Conflict(Stat Stat, Reading A, Reading B);

/// <summary>
/// Holds the latest reading of each stat per source and decides which one to show (spec, "Ranking when sources
/// conflict"). A build epoch starts at each build change; inside an epoch the game's own panel (OCR) wins for
/// defences, otherwise the newest reading wins. DPS only comes from PoB.
/// </summary>
public sealed class StatBoard
{
    public static readonly IReadOnlyDictionary<string, Stat> PobNames = new Dictionary<string, Stat>
    {
        ["Life"] = Stat.Life, ["EnergyShield"] = Stat.EnergyShield, ["Mana"] = Stat.Mana, ["Spirit"] = Stat.Spirit,
        ["FireResist"] = Stat.FireRes, ["ColdResist"] = Stat.ColdRes, ["LightningResist"] = Stat.LightningRes,
        ["ChaosResist"] = Stat.ChaosRes, ["Armour"] = Stat.Armour, ["Evasion"] = Stat.Evasion,
        ["Str"] = Stat.Strength, ["Dex"] = Stat.Dexterity, ["Int"] = Stat.Intelligence,
        ["PhysicalDamageReduction"] = Stat.PhysReduction, ["EvadeChance"] = Stat.EvadeChance,
        ["EffectiveBlockChance"] = Stat.Block, ["FullDPS"] = Stat.Dps, ["CombinedDPS"] = Stat.Dps, ["TotalDPS"] = Stat.Dps,
    };

    /// <summary>PoB writes several DPS figures; the first one present is used.</summary>
    public static readonly IReadOnlyList<string> PobDpsPreference = ["FullDPS", "CombinedDPS", "TotalDPS"];

    readonly Dictionary<(Stat, Source), (Reading R, int Epoch)> _latest = [];
    int _epoch;

    public void BuildChanged(DateTimeOffset at) => _epoch++;

    public void Record(Reading r)
    {
        if (r.Stat == Stat.Dps && r.Source != Source.Pob) return;
        if (_latest.TryGetValue((r.Stat, r.Source), out var old) && old.R.At > r.At) return;
        _latest[(r.Stat, r.Source)] = (r, _epoch);
    }

    public Reading? Get(Stat s)
    {
        var all = _latest.Where(kv => kv.Key.Item1 == s).Select(kv => kv.Value).ToList();
        if (all.Count == 0) return null;
        if (s == Stat.Level) return all.Select(x => x.R).MaxBy(r => r.Value); // levels never go down: an old PoB paste must not lower it
        if (s == Stat.Dps) return all.Single().R;

        var current = all.Where(x => x.Epoch == _epoch).Select(x => x.R).ToList();
        if (current.Count == 0) return Newest(all.Select(x => x.R));
        return current.FirstOrDefault(r => r.Source == Source.Ocr) ?? Newest(current);
    }

    public IReadOnlyList<Conflict> Conflicts()
    {
        var result = new List<Conflict>();
        foreach (var group in _latest.Where(kv => kv.Value.Epoch == _epoch && kv.Key.Item1 is not (Stat.Level or Stat.Dps))
                     .GroupBy(kv => kv.Key.Item1))
        {
            var rs = group.Select(kv => kv.Value.R).OrderBy(r => r.Source).ToList();
            for (var i = 0; i < rs.Count; i++)
                for (var j = i + 1; j < rs.Count; j++)
                    if (Differs(group.Key, rs[i].Value, rs[j].Value)) result.Add(new Conflict(group.Key, rs[i], rs[j]));
        }
        return result;
    }

    static bool Differs(Stat s, double a, double b) => s is Stat.FireRes or Stat.ColdRes or Stat.LightningRes or Stat.ChaosRes
            or Stat.Block or Stat.PhysReduction or Stat.EvadeChance
        ? Math.Abs(a - b) > 2
        : Math.Abs(a - b) > 0.05 * Math.Max(Math.Abs(a), Math.Abs(b));

    static Reading Newest(IEnumerable<Reading> rs) => rs.MaxBy(r => r.At)!;
}
