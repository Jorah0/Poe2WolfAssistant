namespace Poe2Assistant.Core.Items;

public sealed record ParsedItem(string ItemClass, string Rarity, string Name, string BaseType, IReadOnlyList<string> Mods);

/// <summary>Parses item text copied in game with Ctrl+C (sections split by "--------").</summary>
public static class ItemText
{
    public static ParsedItem? Parse(string clipboard)
    {
        var sections = (clipboard ?? "").Replace("\r", "").Split("--------")
            .Select(s => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        var head = sections[0];
        var cls = head.FirstOrDefault(l => l.StartsWith("Item Class:"))?["Item Class:".Length..].Trim();
        var rarity = head.FirstOrDefault(l => l.StartsWith("Rarity:"))?["Rarity:".Length..].Trim();
        if (cls is null || rarity is null) return null;

        var names = head.Where(l => !l.StartsWith("Item Class:") && !l.StartsWith("Rarity:")).ToList();
        var name = names.FirstOrDefault() ?? "";
        // Properties, requirements and headers contain "Label: value" or end with ':'; mods don't.
        var mods = sections.Skip(1).SelectMany(s => s).Where(l => !l.Contains(": ") && !l.EndsWith(':')).ToList();
        return new ParsedItem(cls, rarity, name, names.Count > 1 ? names[1] : name, mods);
    }

    public static IReadOnlyList<string> PobSlotsFor(string itemClass) => itemClass switch
    {
        "Body Armours" => ["Body Armour"],
        "Helmets" => ["Helmet"],
        "Gloves" => ["Gloves"],
        "Boots" => ["Boots"],
        "Belts" => ["Belt"],
        "Amulets" => ["Amulet"],
        "Rings" => ["Ring 1", "Ring 2"],
        "Shields" or "Bucklers" or "Foci" or "Quivers" => ["Weapon 2"],
        "Charms" => ["Charm 1", "Charm 2", "Charm 3"],
        "Life Flasks" => ["Flask 1"],
        "Mana Flasks" => ["Flask 2"],
        "Jewels" or "Stackable Currency" or "Uncut Skill Gems" or "Uncut Support Gems" => [],
        _ => ["Weapon 1"], // every weapon class
    };
}
