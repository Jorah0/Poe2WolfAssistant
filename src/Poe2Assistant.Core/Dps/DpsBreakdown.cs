using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Core.Dps;

/// <summary>A party member's PoB code, pasted by the player for the DPS meter.</summary>
public sealed record PartyMember(string Name, string Code);

/// <summary>One ability's calculated DPS and its share of the total. MainSkillOnly: PoB had no Full DPS list.</summary>
public sealed record AbilityRow(string Name, double Dps, double Share, bool MainSkillOnly);

public sealed record PartyRow(string Name, string Class, int Level, double? Dps, double? Life, double? Es, string? Error);

/// <summary>The calculated side of the DPS meter: PoB's own numbers per ability and per party member.</summary>
public static class DpsBreakdown
{
    public static IReadOnlyList<AbilityRow> Of(BuildSnapshot b)
    {
        var skills = (b.SkillDps ?? []).Where(s => s.Dps > 0).ToList();
        if (skills.Count == 0)
            return Main(b) is { } dps ? [new AbilityRow("Main skill (tick \"Include in Full DPS\" in PoB for each ability)", dps, 1, true)] : [];
        var total = skills.Sum(s => s.Dps);
        return skills.OrderByDescending(s => s.Dps)
            .Select(s => new AbilityRow(s.Part.Length > 0 ? $"{s.Name} ({s.Part})" : s.Name, s.Dps, s.Dps / total, false)).ToList();
    }

    public static IReadOnlyList<PartyRow> Party(IEnumerable<PartyMember> members) => members.Select(m =>
    {
        try
        {
            var b = PobCode.Decode(m.Code);
            return new PartyRow(m.Name, b.ClassName, b.Level, (b.SkillDps ?? []).Sum(s => s.Dps) is > 0 and var full ? full : Main(b),
                Stat(b, "Life"), Stat(b, "EnergyShield"), null);
        }
        catch (Exception e) when (e is FormatException or System.Xml.XmlException or InvalidDataException or ArgumentException)
        {
            return new PartyRow(m.Name, "", 0, null, null, null, "can't read this PoB code (copy it again from Path of Building)");
        }
    }).ToList();

    static double? Main(BuildSnapshot b) => Stat(b, "CombinedDPS") ?? Stat(b, "TotalDPS");

    static double? Stat(BuildSnapshot b, string name) => b.PlayerStats.TryGetValue(name, out var v) && v > 0 ? v : null;
}
