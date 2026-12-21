using System.Text.Json.Serialization;
using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Core.BuildMath;

[JsonConverter(typeof(JsonStringEnumConverter<Mitigation>))]
public enum Mitigation { Auto, Armour, Evasion, EnergyShield, ArmourEvasion, ArmourEnergyShield, EvasionEnergyShield, Block, LifeAndResists }
[JsonConverter(typeof(JsonStringEnumConverter<DamageType>))]
public enum DamageType { Auto, Physical, Fire, Cold, Lightning, Chaos, Elemental }
[JsonConverter(typeof(JsonStringEnumConverter<BuildType>))]
public enum BuildType { Auto, Attack, Spell, Minion, DamageOverTime }
[JsonConverter(typeof(JsonStringEnumConverter<CritChoice>))]
public enum CritChoice { Auto, Yes, No }
[JsonConverter(typeof(JsonStringEnumConverter<Focus>))]
public enum Focus { Auto, Campaign, Mapping, Bossing }
[JsonConverter(typeof(JsonStringEnumConverter<Priority>))]
public enum Priority { Balanced, DamageFirst, DefenceFirst }

/// <summary>
/// What the player says the build is, per character. Auto values are detected from the PoB code: the class gives the
/// mitigation default, the build's own numbers correct it.
/// </summary>
public sealed record BuildProfile(
    Mitigation Mitigation = Mitigation.Auto, DamageType DamageType = DamageType.Auto, BuildType BuildType = BuildType.Auto,
    CritChoice Crit = CritChoice.Auto, Focus Focus = Focus.Auto, Priority Priority = Priority.Balanced, double? ReferenceHitPct = null)
{
    static readonly Dictionary<string, Mitigation> ClassDefault = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Warrior"] = Mitigation.Armour, ["Ranger"] = Mitigation.Evasion, ["Huntress"] = Mitigation.Evasion,
        ["Mercenary"] = Mitigation.ArmourEvasion, ["Monk"] = Mitigation.EvasionEnergyShield, ["Witch"] = Mitigation.EnergyShield,
        ["Sorceress"] = Mitigation.EnergyShield, ["Druid"] = Mitigation.ArmourEnergyShield,
    };

    public ResolvedProfile Resolve(BuildSnapshot b, ModSums mods)
    {
        double S(string name) => b.PlayerStats.TryGetValue(name, out var v) ? v : 0;
        var detected = new List<string>();

        var mitigation = Mitigation;
        if (mitigation == Mitigation.Auto)
        {
            var (armour, evasion, es) = (S("Armour"), S("Evasion"), S("EnergyShield"));
            var byClass = ClassDefault.GetValueOrDefault(b.ClassName, Mitigation.Auto);
            mitigation = Keep(byClass, armour, evasion, es);
            if (mitigation == Mitigation.Auto)
                mitigation = armour + evasion + es <= 0 ? Mitigation.LifeAndResists
                    : armour >= evasion && armour >= es ? Mitigation.Armour : evasion >= es ? Mitigation.Evasion : Mitigation.EnergyShield;
            detected.Add(mitigation == byClass ? $"mitigation from class ({b.ClassName})" : "mitigation from your defences");
        }

        var buildType = BuildType;
        if (buildType == BuildType.Auto)
        {
            buildType = S("ActiveMinionLimit") > 0 ? BuildType.Minion
                : Math.Max(S("TotalDotDPS"), S("TotalDot")) > S("TotalDPS") ? BuildType.DamageOverTime
                : b.PlayerStats.ContainsKey("HitChance") || b.PlayerStats.ContainsKey("AccuracyHitChanceUncapped") ? BuildType.Attack
                : BuildType.Spell;
            detected.Add("build type");
        }

        var damageType = DamageType;
        if (damageType == DamageType.Auto)
        {
            var ele = mods.Sum(ModKind.IncDamage, t => t == "Elemental" ? 1 : 0);
            var found = new[] { DamageType.Physical, DamageType.Fire, DamageType.Cold, DamageType.Lightning, DamageType.Chaos }
                .Select(t => (t, sum: mods.Sum(ModKind.IncDamage, tag => tag == t.ToString() ? 1 : 0) + (t is DamageType.Fire or DamageType.Cold or DamageType.Lightning ? ele : 0)))
                .Where(x => x.sum > 0).OrderByDescending(x => x.sum).Select(x => (DamageType?)x.t).FirstOrDefault();
            detected.Add(found is null ? "damage type: no damage lines found, so Physical is assumed (pick yours)" : "damage type");
            damageType = found ?? DamageType.Physical;
        }

        var crit = Crit == CritChoice.Auto ? S("CritChance") >= 20 : Crit == CritChoice.Yes;
        if (Crit == CritChoice.Auto) detected.Add("crit");

        var focus = Focus;
        if (focus == Focus.Auto) { focus = b.Level < 65 ? Focus.Campaign : Focus.Mapping; detected.Add("focus from level"); }

        // ponytail: reference hit by focus (many small hits while levelling, slams when bossing); the tab can override it.
        var refPct = ReferenceHitPct ?? focus switch { Focus.Campaign => 0.2, Focus.Bossing => 0.6, _ => 0.3 };
        return new ResolvedProfile(mitigation, damageType, buildType, crit, focus, Priority, refPct, detected);
    }

    /// <summary>The class default, unless the build has none of that layer (then Auto = decide from the numbers).</summary>
    static Mitigation Keep(Mitigation m, double armour, double evasion, double es) => m switch
    {
        Mitigation.Armour when armour > 0 => m,
        Mitigation.Evasion when evasion > 0 => m,
        Mitigation.EnergyShield when es > 0 => m,
        Mitigation.ArmourEvasion => armour > 0 && evasion > 0 ? m : armour > 0 ? Mitigation.Armour : evasion > 0 ? Mitigation.Evasion : Mitigation.Auto,
        Mitigation.ArmourEnergyShield => armour > 0 && es > 0 ? m : armour > 0 ? Mitigation.Armour : es > 0 ? Mitigation.EnergyShield : Mitigation.Auto,
        Mitigation.EvasionEnergyShield => evasion > 0 && es > 0 ? m : evasion > 0 ? Mitigation.Evasion : es > 0 ? Mitigation.EnergyShield : Mitigation.Auto,
        _ => Mitigation.Auto,
    };
}

/// <summary>The profile with every Auto decided. Detected lists what was worked out rather than chosen.</summary>
public sealed record ResolvedProfile(Mitigation Mitigation, DamageType DamageType, BuildType BuildType, bool Crit, Focus Focus,
    Priority Priority, double ReferenceHitPct, IReadOnlyList<string> Detected)
{
    public bool Uses(Mitigation layer) => Mitigation == layer || (Mitigation, layer) switch
    {
        (Mitigation.ArmourEvasion, Mitigation.Armour or Mitigation.Evasion) => true,
        (Mitigation.ArmourEnergyShield, Mitigation.Armour or Mitigation.EnergyShield) => true,
        (Mitigation.EvasionEnergyShield, Mitigation.Evasion or Mitigation.EnergyShield) => true,
        _ => false,
    };
}
