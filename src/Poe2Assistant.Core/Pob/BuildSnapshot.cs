namespace Poe2Assistant.Core.Pob;

public sealed record EquippedItem(string Slot, string Text);
/// <param name="WeaponSet">The one weapon set this skill is tied to, or 0 when every set uses it.</param>
public sealed record SkillGroup(string? Label, bool Enabled, bool IsMain, IReadOnlyList<string> Gems, int WeaponSet = 0);

/// <summary>One ability's DPS from PoB's "Full DPS" list (only skills the player ticked "Include in Full DPS").</summary>
public sealed record SkillDps(string Name, double Dps, string Part, string Source);

/// <summary>Everything we take from one PoB export. Fingerprint changes when the tree or the gear changes.</summary>
public sealed record BuildSnapshot(
    int Level, string ClassName, string AscendancyName, string TreeVersion,
    IReadOnlySet<int> AllocatedNodes, IReadOnlyDictionary<string, double> PlayerStats,
    IReadOnlyList<EquippedItem> Items, IReadOnlyList<SkillGroup> Skills, string Fingerprint,
    IReadOnlyList<SkillDps>? SkillDps = null)
{
    /// <summary>Taken node id → the weapon set (1, 2…) its point is spent in. Nodes every set shares aren't listed.</summary>
    public IReadOnlyDictionary<int, int> WeaponSets { get; init; } = new Dictionary<int, int>();

    /// <summary>A weapon set by its weapon and its own skills ("Rending Staff · Soulrend"), or "Weapon set 2".</summary>
    public string WeaponLineName(int set)
    {
        // PoB's item text: rarity, then name and base for a rare or unique, one name line for the rest
        var slot = set switch { 1 => "Weapon 1", 2 => "Weapon 1 Swap", _ => $"Weapon 1 Set {set}" };
        var item = Items.FirstOrDefault(i => i.Slot == slot)?.Text.Split('\n');
        var weapon = item is null ? null
            : item[0].EndsWith("RARE", StringComparison.OrdinalIgnoreCase) || item[0].EndsWith("UNIQUE", StringComparison.OrdinalIgnoreCase)
                ? item.ElementAtOrDefault(2) : item.ElementAtOrDefault(1);
        var skills = Skills.Where(s => s.Enabled && s.WeaponSet == set).Select(s => s.Gems.FirstOrDefault()).Distinct().Take(2);
        var parts = skills.Prepend(weapon).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count > 0 ? string.Join(" · ", parts) : $"Weapon set {set}";
    }
}

public class PobCodeException(string message) : FormatException(message);
