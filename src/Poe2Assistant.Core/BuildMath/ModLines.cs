using System.Globalization;
using System.Text.RegularExpressions;

namespace Poe2Assistant.Core.BuildMath;

public enum ModKind
{
    IncDamage, MoreDamage, IncAttackSpeed, IncCastSpeed, IncSkillSpeed, IncCritChance, IncCritBonus, Resist,
    FlatLife, IncLife, FlatEs, IncEs, FlatArmour, IncArmour, FlatEvasion, IncEvasion, IncBlock,
}

/// <summary>One understood modifier. Tag: damage qualifier ("" = all damage, "Fire", "Spell", "Minion" …) or resistance type.</summary>
public sealed record Mod(ModKind Kind, string Tag, double Value);

/// <summary>
/// Reads PoE2 modifier lines as the tree and items word them. Only unconditional lines are understood: anything with
/// "while", "with Bows", "against …" and so on is left out rather than counted wrongly.
/// </summary>
public static class ModLines
{
    const string N = @"(\d+(?:\.\d+)?)";

    static readonly (Regex Re, Func<Match, IEnumerable<Mod>> Make)[] Rules =
    [
        (R($@"^{N}% increased (?:(Fire|Cold|Lightning|Chaos|Physical|Elemental|Spell|Attack) )?Damage$"), m => [new(ModKind.IncDamage, Title(m.Groups[2].Value), V(m))]),
        (R($@"^Minions deal {N}% increased Damage$"), m => [new(ModKind.IncDamage, "Minion", V(m))]),
        (R($@"^{N}% more Damage$"), m => [new(ModKind.MoreDamage, "", V(m))]),
        (R($@"^{N}% increased Attack Speed$"), m => [new(ModKind.IncAttackSpeed, "", V(m))]),
        (R($@"^{N}% increased Cast Speed$"), m => [new(ModKind.IncCastSpeed, "", V(m))]),
        (R($@"^{N}% increased Skill Speed$"), m => [new(ModKind.IncSkillSpeed, "", V(m))]),
        (R($@"^{N}% increased Critical Hit Chance$"), m => [new(ModKind.IncCritChance, "", V(m))]),
        (R($@"^{N}% increased Critical Damage Bonus$"), m => [new(ModKind.IncCritBonus, "", V(m))]),
        (R($@"^\+{N}% to (Fire|Cold|Lightning|Chaos) Resistance$"), m => [new(ModKind.Resist, Title(m.Groups[2].Value), V(m))]),
        (R($@"^\+{N}% to all Elemental Resistances$"), m => [new(ModKind.Resist, "AllElemental", V(m))]),
        (R($@"^\+{N} to maximum Life$"), m => [new(ModKind.FlatLife, "", V(m))]),
        (R($@"^{N}% increased maximum Life$"), m => [new(ModKind.IncLife, "", V(m))]),
        (R($@"^\+{N} to maximum Energy Shield$"), m => [new(ModKind.FlatEs, "", V(m))]),
        (R($@"^{N}% increased maximum Energy Shield$"), m => [new(ModKind.IncEs, "", V(m))]),
        (R($@"^{N}% increased maximum Life, Mana and Energy Shield$"), m => [new(ModKind.IncLife, "", V(m)), new(ModKind.IncEs, "", V(m))]),
        (R($@"^\+{N} to Armour$"), m => [new(ModKind.FlatArmour, "", V(m))]),
        (R($@"^\+{N} to Evasion Rating$"), m => [new(ModKind.FlatEvasion, "", V(m))]),
        (R($@"^{N}% increased (Armour|Evasion Rating|Energy Shield|Armour and Evasion Rating|Armour and Energy Shield|Evasion Rating and Energy Shield|Armour, Evasion and Energy Shield)$"), Defences),
        (R($@"^{N}% increased Block chance$"), m => [new(ModKind.IncBlock, "", V(m))]),
    ];

    public static IEnumerable<Mod> Parse(string line)
    {
        var t = line.Trim();
        foreach (var (re, make) in Rules)
            if (re.Match(t) is { Success: true } m) return make(m);
        return [];
    }

    static IEnumerable<Mod> Defences(Match m)
    {
        var what = m.Groups[2].Value;
        if (what.Contains("Armour", StringComparison.OrdinalIgnoreCase)) yield return new(ModKind.IncArmour, "", V(m));
        if (what.Contains("Evasion", StringComparison.OrdinalIgnoreCase)) yield return new(ModKind.IncEvasion, "", V(m));
        if (what.Contains("Energy Shield", StringComparison.OrdinalIgnoreCase)) yield return new(ModKind.IncEs, "", V(m));
    }

    static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static double V(Match m) => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    static string Title(string s) => s.Length == 0 ? "" : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
}

/// <summary>The understood modifiers of a set of lines, summed by kind.</summary>
public sealed class ModSums(IReadOnlyList<Mod> mods)
{
    public IReadOnlyList<Mod> Mods => mods;

    public static ModSums Of(IEnumerable<string> lines) => new(lines.SelectMany(ModLines.Parse).ToList());

    public double Sum(ModKind kind, Func<string, double>? weight = null) =>
        mods.Where(m => m.Kind == kind).Sum(m => m.Value * (weight?.Invoke(m.Tag) ?? 1));

    public int Count(ModKind kind) => mods.Count(m => m.Kind == kind);
}
