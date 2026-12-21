namespace Poe2Assistant.Core.Pob;

public sealed record EquippedItem(string Slot, string Text);
public sealed record SkillGroup(string? Label, bool Enabled, bool IsMain, IReadOnlyList<string> Gems);

/// <summary>One ability's DPS from PoB's "Full DPS" list (only skills the player ticked "Include in Full DPS").</summary>
public sealed record SkillDps(string Name, double Dps, string Part, string Source);

/// <summary>Everything we take from one PoB export. Fingerprint changes when the tree or the gear changes.</summary>
public sealed record BuildSnapshot(
    int Level, string ClassName, string AscendancyName, string TreeVersion,
    IReadOnlySet<int> AllocatedNodes, IReadOnlyDictionary<string, double> PlayerStats,
    IReadOnlyList<EquippedItem> Items, IReadOnlyList<SkillGroup> Skills, string Fingerprint,
    IReadOnlyList<SkillDps>? SkillDps = null);

public class PobCodeException(string message) : FormatException(message);
