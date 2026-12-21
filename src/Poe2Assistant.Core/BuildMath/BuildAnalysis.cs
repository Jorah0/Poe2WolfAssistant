using System.Globalization;
using System.Text;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core.BuildMath;

public sealed record MathLine(string Label, string Value);

/// <summary>One what-if: its DPS gain and EHP gain in percent, a short note, and its weighted score (per point for nodes).</summary>
public sealed record Gain(string Change, double DamagePct, double SurvivalPct, string Note, double Score);

public sealed record NodeGain(int Id, string Name, int PointCost, double DamagePct, double SurvivalPct, double Score);

public sealed record MathReport(ResolvedProfile Profile, IReadOnlyList<MathLine> Survival, IReadOnlyList<MathLine> Damage,
    IReadOnlyList<Gain> Gains, IReadOnlyList<NodeGain> Nodes, IReadOnlyList<string> Missing)
{
    static string P(double x) => x.ToString("0.#", CultureInfo.InvariantCulture);

    public string BestLine => Nodes.FirstOrDefault(n => n.Score > 0) is { } n
        ? $"Best by the numbers: take {n.Name} ({Both(n.DamagePct, n.SurvivalPct)})"
        : Gains.FirstOrDefault() is { } g ? $"Best by the numbers: {g.Change} ({Both(g.DamagePct, g.SurvivalPct)})"
        : "Best by the numbers: load a PoB code for the math";

    static string Both(double d, double s) =>
        string.Join(", ", new[] { d > 0.05 ? $"+{P(d)}% DPS" : null, s > 0.05 ? $"+{P(s)}% EHP" : null }.OfType<string>()) is { Length: > 0 } t ? t : "small gain";

    /// <summary>What the AI is given, so its advice rests on the same numbers.</summary>
    public string PromptText()
    {
        var p = Profile;
        var sb = new StringBuilder();
        sb.AppendLine("Build math (estimate from the PoB numbers, using Path of Building's PoE2 formulas):");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Profile: Mitigation {p.Mitigation}, main damage {p.DamageType}, {p.BuildType}, crit {(p.Crit ? "yes" : "no")}, focus {p.Focus}, priority {p.Priority}, reference hit {P(p.ReferenceHitPct * 100)}% of life+ES");
        foreach (var l in Survival) sb.AppendLine(CultureInfo.InvariantCulture, $"Survival · {l.Label}: {l.Value}");
        foreach (var l in Damage) sb.AppendLine(CultureInfo.InvariantCulture, $"Damage · {l.Label}: {l.Value}");
        if (Gains.Count > 0) sb.AppendLine("Biggest gains by the numbers (estimate):");
        foreach (var g in Gains.Take(6)) sb.AppendLine(CultureInfo.InvariantCulture, $"- {g.Change}: {Both(g.DamagePct, g.SurvivalPct)}{(g.Note.Length > 0 ? " (" + g.Note + ")" : "")}");
        if (Nodes.Count > 0) sb.AppendLine("Reachable passives ranked by the numbers (estimate):");
        foreach (var n in Nodes.Take(5)) sb.AppendLine(CultureInfo.InvariantCulture, $"- {n.Id}: {n.Name} ({n.PointCost} pts): {Both(n.DamagePct, n.SurvivalPct)}");
        if (Missing.Count > 0) sb.AppendLine("Not known: " + string.Join("; ", Missing));
        sb.AppendLine("Cite these numbers when you recommend passives or gear, and respect the player's profile.");
        return sb.ToString();
    }
}

/// <summary>
/// Survivability and damage maths. Exact current values come from Path of Building; what-ifs use PathOfBuilding-PoE2's
/// own formulas (dev 4ca8cb203a, v0.27.0): armour DR = A/(A+10·hit) capped 90%, evade = 0.95·E/(E+4·accuracy) capped
/// 95%, resistances capped 75%.
/// </summary>
public static class BuildAnalysis
{
    const double ArmourRatio = 10, ArmourCap = 0.9, EvadeCap = 0.95, ResistCap = 75;
    static readonly string[] Types = ["Physical", "Fire", "Cold", "Lightning", "Chaos"];

    // ponytail: assumed incoming mix (phys-heavy, as PoE2 monsters are) and attack share of hits; knobs if they mislead.
    static readonly Dictionary<string, double> Share = new() { ["Physical"] = 0.4, ["Fire"] = 0.15, ["Cold"] = 0.15, ["Lightning"] = 0.15, ["Chaos"] = 0.15 };
    const double AttackShare = 0.6;

    public static double ArmourReduction(double armour, double hit) =>
        armour <= 0 ? 0 : Math.Min(armour / (armour + ArmourRatio * Math.Max(hit, 0)), ArmourCap);

    public static double EvadeChance(double evasion, double accuracy) =>
        evasion <= 0 ? 0 : Math.Min(0.95 * evasion / (evasion + 4 * Math.Max(accuracy, 0)), EvadeCap);

    /// <summary>The enemy accuracy that gives evade chance <paramref name="p"/> (0..1) at this evasion.</summary>
    public static double EnemyAccuracy(double evasion, double p) => p <= 0 ? double.PositiveInfinity : evasion * (0.95 - p) / (4 * p);

    public static MathReport Analyse(BuildSnapshot b, PassiveTree? tree, IReadOnlyList<FrontierNode> frontier, BuildProfile profile)
    {
        var lines = (tree is null ? [] : b.AllocatedNodes.Where(tree.Nodes.ContainsKey).SelectMany(id => tree.Nodes[id].Stats))
            .Concat(b.Items.SelectMany(GlobalLines));
        var sums = ModSums.Of(lines);
        var p = profile.Resolve(b, sums);
        // No tree yet (offline, new tree version): its bonuses are unknown, so "increased" sums and their what-ifs would be wrong.
        var treeMissing = tree is null && b.AllocatedNodes.Count > 0;
        var c = new Calc(b.PlayerStats, sums, p) { TreeMissing = treeMissing };
        if (treeMissing) c.Missing.Add("passive tree (not loaded yet, so increased-damage sums and their what-ifs are left out)");

        var gains = Candidates(c).Where(x => !treeMissing || x.Mods.All(m => m.Kind != ModKind.IncDamage)).Select(x => c.Gain(x.Change, x.Mods, x.Note)).Where(g => g.DamagePct > 0.05 || g.SurvivalPct > 0.05)
            .OrderByDescending(g => g.Score).ToList();
        var nodes = frontier.Select(f =>
            {
                var (d, s) = c.Effect(f.Node.Stats.SelectMany(ModLines.Parse).ToList());
                return new NodeGain(f.Node.Id, f.Node.Name, f.PointCost, d * 100, s * 100, c.Score(d, s) / Math.Max(f.PointCost, 1));
            })
            .OrderByDescending(n => n.Score).ToList();
        return new MathReport(p, c.SurvivalLines(), c.DamageLines(), gains, nodes, c.Missing);
    }

    /// <summary>Item lines that count build-wide: defences on armour pieces and physical damage/speed/crit on weapons are local.</summary>
    static IEnumerable<string> GlobalLines(EquippedItem item)
    {
        var armourSlot = item.Slot is "Body Armour" or "Helmet" or "Gloves" or "Boots" || item.Slot.StartsWith("Weapon 2", StringComparison.Ordinal);
        var weaponSlot = item.Slot.StartsWith("Weapon", StringComparison.Ordinal);
        foreach (var line in item.Text.Split('\n'))
        {
            var mods = ModLines.Parse(line).ToList();
            if (armourSlot && mods.Any(m => m.Kind is ModKind.FlatArmour or ModKind.IncArmour or ModKind.FlatEvasion or ModKind.IncEvasion or ModKind.FlatEs or ModKind.IncEs)) continue;
            if (weaponSlot && mods.Any(m => m.Kind is ModKind.IncAttackSpeed or ModKind.IncCritChance || (m.Kind == ModKind.IncDamage && m.Tag == "Physical"))) continue;
            yield return line;
        }
    }

    static IEnumerable<(string Change, List<Mod> Mods, string Note)> Candidates(Calc c)
    {
        var p = c.P;
        var type = p.DamageType.ToString();
        if (p.BuildType == BuildType.Minion) yield return ("+10% increased Minion Damage", [new(ModKind.IncDamage, "Minion", 10)], "");
        else yield return ($"+10% increased {type} Damage", [new(ModKind.IncDamage, type, 10)], "");
        if (p.BuildType == BuildType.Attack) yield return ("+10% increased Attack Speed", [new(ModKind.IncAttackSpeed, "", 10)], "");
        if (p.BuildType == BuildType.Spell) yield return ("+10% increased Cast Speed", [new(ModKind.IncCastSpeed, "", 10)], "");
        if (c.CritApplies)
        {
            yield return ("+50% increased Critical Hit Chance", [new(ModKind.IncCritChance, "", 50)], "");
            yield return ("+20% increased Critical Damage Bonus", [new(ModKind.IncCritBonus, "", 20)], "");
        }
        foreach (var t in Types.Skip(1))
            if (c.Res(t) is { } r && r < ResistCap)
            {
                var add = Math.Min(10, ResistCap - r);
                var cut = 1 - (1 - (r + add) / 100) / (1 - r / 100);
                yield return ($"+{add:0}% to {t} Resistance", [new(ModKind.Resist, t, add)], $"{cut * 100:0.0}% less {t.ToLowerInvariant()} damage taken");
            }
        if (c.Life > 0) yield return ("+10% increased maximum Life", [new(ModKind.IncLife, "", 10)], "");
        if (p.Uses(Mitigation.EnergyShield) || c.Es > 0)
            yield return c.Es > 0 ? ("+10% increased maximum Energy Shield", [new(ModKind.IncEs, "", 10)], "") : ("+100 to maximum Energy Shield", [new(ModKind.FlatEs, "", 100)], "");
        if (p.Uses(Mitigation.Armour))
            yield return c.Armour > 0 ? ("+20% increased Armour", [new(ModKind.IncArmour, "", 20)], c.HitNote) : ("+500 to Armour", [new(ModKind.FlatArmour, "", 500)], c.HitNote);
        if (p.Uses(Mitigation.Evasion) && c.CanEvadeMath)
            yield return ("+20% increased Evasion Rating", [new(ModKind.IncEvasion, "", 20)], "against attacks");
        if (p.Mitigation == Mitigation.Block && c.Block > 0)
            yield return ("+20% increased Block chance", [new(ModKind.IncBlock, "", 20)], "against attacks");
    }

    /// <summary>The build's numbers and the what-if formulas.</summary>
    sealed class Calc
    {
        readonly IReadOnlyDictionary<string, double> _stats;
        readonly ModSums _sums;
        public ResolvedProfile P { get; }
        public List<string> Missing { get; } = [];
        public bool TreeMissing { get; init; }
        public double Life, Es, Armour, Evasion, Evade, Block, Hit;

        public Calc(IReadOnlyDictionary<string, double> stats, ModSums sums, ResolvedProfile p)
        {
            (_stats, _sums, P) = (stats, sums, p);
            Life = Get("Life") ?? 0;
            Es = Get("EnergyShield") ?? 0;
            Armour = Get("Armour") ?? 0;
            Evasion = Get("Evasion") ?? 0;
            Evade = (Get("EvadeChance") ?? 0) / 100;
            Block = (Get("EffectiveBlockChance") ?? 0) / 100;
            Hit = (Life + Es) * p.ReferenceHitPct;
            if (Get("Life") is null) Missing.Add("Life and the other PoB totals (load a PoB code)");
            foreach (var t in Types.Skip(1).Take(3))
                if (Res(t) is null) Missing.Add($"{t} resistance");
            if (Dps is null) Missing.Add("DPS (PoB export without damage numbers)");
            if (p.Uses(Mitigation.Evasion) && !CanEvadeMath) Missing.Add("evade chance (needed for the evasion what-if)");
        }

        double? Get(string name) => _stats.TryGetValue(name, out var v) && double.IsFinite(v) ? v : null;
        public double? Res(string type) => Get(type + "Resist");
        double? Dps => Get("FullDPS") ?? Get("CombinedDPS") ?? Get("TotalDPS");
        double CritC => Math.Clamp((Get("CritChance") ?? 0) / 100, 0, 1);
        double CritBonus => Get("CritMultiplier") is { } m ? (m > 10 ? m / 100 : m) - 1 : 1; // PoB gives ×2.0 (or 200)
        public bool CritApplies => P.Crit && P.BuildType is BuildType.Attack or BuildType.Spell && Get("CritChance") is not null;
        public bool CanEvadeMath => Evasion > 0 && Evade > 0;
        public string HitNote => $"vs a {Hit:0} hit ({P.ReferenceHitPct * 100:0}% of life+ES)";

        double DamageWeight(string tag)
        {
            if (P.BuildType == BuildType.Minion) return tag == "Minion" ? 1 : 0;
            var type = P.DamageType.ToString();
            var elemental = P.DamageType is DamageType.Fire or DamageType.Cold or DamageType.Lightning or DamageType.Elemental;
            return tag switch
            {
                "" => 1,
                "Elemental" => elemental ? 1 : 0,
                "Spell" => P.BuildType == BuildType.Spell ? 1 : 0,
                "Attack" => P.BuildType == BuildType.Attack ? 1 : 0,
                "Fire" or "Cold" or "Lightning" when P.DamageType == DamageType.Elemental => 1.0 / 3,
                _ => tag == type ? 1 : 0,
            };
        }

        double SpeedSum(IEnumerable<Mod> mods) => P.BuildType switch
        {
            BuildType.Attack => mods.Where(m => m.Kind is ModKind.IncAttackSpeed or ModKind.IncSkillSpeed).Sum(m => m.Value),
            BuildType.Spell => mods.Where(m => m.Kind is ModKind.IncCastSpeed or ModKind.IncSkillSpeed).Sum(m => m.Value),
            _ => 0,
        };

        /// <summary>DPS and EHP change (as fractions) from adding <paramref name="mods"/> to the build.</summary>
        public (double Damage, double Survival) Effect(IReadOnlyList<Mod> mods)
        {
            double Add(ModKind k, Func<string, double>? w = null) => mods.Where(m => m.Kind == k).Sum(m => m.Value * (w?.Invoke(m.Tag) ?? 1));
            static double Grow(double current, double add) => (100 + current + add) / (100 + current);

            // Damage: (1 + Σinc) × Π(1 + more) × speed × crit, each relative to now.
            var d = Grow(_sums.Sum(ModKind.IncDamage, DamageWeight), Add(ModKind.IncDamage, DamageWeight))
                    * mods.Where(m => m.Kind == ModKind.MoreDamage).Aggregate(1.0, (f, m) => f * (1 + m.Value / 100))
                    * Grow(SpeedSum(_sums.Mods), SpeedSum(mods));
            if (CritApplies)
            {
                var c2 = Math.Min(1, CritC * Grow(_sums.Sum(ModKind.IncCritChance), Add(ModKind.IncCritChance)));
                var b2 = CritBonus * Grow(_sums.Sum(ModKind.IncCritBonus), Add(ModKind.IncCritBonus));
                d *= (1 + c2 * b2) / (1 + CritC * CritBonus);
            }

            // Survival: EHP ∝ pool / (damage taken per unit incoming) / (share of hits that land).
            double Pool(double cur, ModKind flat, ModKind inc) =>
                cur + cur * Add(inc) / (100 + _sums.Sum(inc)) + Add(flat) * (100 + _sums.Sum(inc)) / 100;
            var pool = Life + Es;
            var pool2 = Pool(Life, ModKind.FlatLife, ModKind.IncLife) + Pool(Es, ModKind.FlatEs, ModKind.IncEs);
            var armour2 = Pool(Armour, ModKind.FlatArmour, ModKind.IncArmour);
            var evasion2 = Pool(Evasion, ModKind.FlatEvasion, ModKind.IncEvasion);

            double Taken(string t, double resAdd, double armour)
            {
                var r = Math.Min((Res(t) ?? 0) + resAdd, ResistCap) / 100;
                return (1 - r) * (t == "Physical" ? 1 - ArmourReduction(armour, Hit) : 1);
            }
            double ResAdd(string t) => Add(ModKind.Resist, tag => tag == t || (tag == "AllElemental" && t is "Fire" or "Cold" or "Lightning") ? 1 : 0);
            var taken = Types.Sum(t => Share[t] * Taken(t, 0, Armour));
            var taken2 = Types.Sum(t => Share[t] * Taken(t, ResAdd(t), armour2));

            var evade2 = CanEvadeMath ? EvadeChance(evasion2, EnemyAccuracy(Evasion, Evade)) : Evade;
            var block2 = Math.Min(Block * Grow(_sums.Sum(ModKind.IncBlock), Add(ModKind.IncBlock)), Math.Max(Block, 0.5));
            double Lands(double ev, double bl) => AttackShare * (1 - ev) * (1 - bl) + (1 - AttackShare);

            var s = pool > 0 && taken2 > 0 ? pool2 / pool * (taken / taken2) * (Lands(Evade, Block) / Lands(evade2, block2)) : 1;
            return (Finite(d - 1), Finite(s - 1));
        }

        static double Finite(double x) => double.IsFinite(x) ? x : 0;

        public double Score(double d, double s)
        {
            var (wd, ws) = P.Priority switch { Priority.DamageFirst => (1.5, 0.6), Priority.DefenceFirst => (0.6, 1.5), _ => (1.0, 1.0) };
            return (wd * d + ws * s) * 100;
        }

        public Gain Gain(string change, List<Mod> mods, string note)
        {
            var (d, s) = Effect(mods);
            return new Gain(change, d * 100, s * 100, note, Score(d, s));
        }

        public List<MathLine> SurvivalLines()
        {
            var l = new List<MathLine>();
            if (Get("Life") is null) return l;
            l.Add(new("Life + Energy Shield", $"{Life:0} + {Es:0} = {Life + Es:0}"));
            if (Get("TotalEHP") is { } ehp) l.Add(new("EHP (PoB)", $"{ehp:0}"));
            var hits = Types.Select(t => (t, v: Get(t + "MaximumHitTaken"))).Where(x => x.v is not null).ToList();
            if (hits.Count > 0)
            {
                var weakest = hits.MinBy(x => x.v!.Value);
                l.Add(new("Biggest hit you survive (PoB)", string.Join(", ", hits.Select(x => $"{x.t} {x.v:0}")) + $" · weakest: {weakest.t}"));
            }
            foreach (var t in Types.Skip(1))
                if (Res(t) is { } r) l.Add(new($"{t} Resistance", r >= ResistCap ? $"{r:0}% (capped)" : $"{r:0}% ({ResistCap - r:0} below cap)"));
            if (Armour > 0) l.Add(new("Armour", $"{Armour:0}: {ArmourReduction(Armour, Hit) * 100:0}% less physical damage {HitNote}"));
            if (Get("EvadeChance") is { } ev) l.Add(new("Evade chance (PoB)", $"{ev:0}% of attack hits"));
            if (Get("DeflectChance") is { } df && df > 0) l.Add(new("Deflect chance (PoB)", $"{df:0}% of hits take 40% less damage"));
            if (Get("EffectiveBlockChance") is { } bl && bl > 0) l.Add(new("Block chance (PoB)", $"{bl:0}%"));
            return l;
        }

        public List<MathLine> DamageLines()
        {
            var l = new List<MathLine>();
            if (Dps is { } dps) l.Add(new("DPS (PoB)", $"{dps:0}"));
            if (Get("AverageHit") is { } hit && Get("Speed") is { } sp)
                l.Add(new("Baseline", $"average hit {hit:0} × {sp:0.##}/s" + (Get("HitChance") is { } hc ? $" × {hc:0}% hit chance" : "")));
            var inc = _sums.Sum(ModKind.IncDamage, DamageWeight);
            var what = P.BuildType == BuildType.Minion ? "minion" : P.DamageType.ToString().ToLowerInvariant();
            if (!TreeMissing) l.Add(new($"Increased {what} damage (estimate)", $"{inc:0}% from {_sums.Mods.Count(m => m.Kind == ModKind.IncDamage && DamageWeight(m.Tag) > 0)} lines on your tree and gear"));
            var more = _sums.Mods.Where(m => m.Kind == ModKind.MoreDamage).Aggregate(1.0, (f, m) => f * (1 + m.Value / 100));
            if (more > 1) l.Add(new("More multipliers (estimate)", $"×{more:0.00}"));
            if (CritApplies) l.Add(new("Crit", $"{CritC * 100:0.#}% chance × {1 + CritBonus:0.##} multiplier = ×{1 + CritC * CritBonus:0.00} average"));
            if (!TreeMissing) l.Add(new("Lever check", $"each +10% increased = +{10 / (100 + inc) * 100:0.#}% DPS; each 10% more = +10% DPS"));
            return l;
        }
    }
}
