using System.Globalization;
using System.Text.RegularExpressions;
using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Core.Ocr;

/// <summary>Reads stats from OCR text of the in-game Character panel (English client).</summary>
// ponytail: labels guessed from the PoE2 character panel; confirm against a real 4K capture (plan Task 11 step 5).
public static class OcrStatParser
{
    // Longest label first so "Maximum Life" beats "Life" and "Evasion Rating" beats "Evasion".
    static readonly (string Label, Stat Stat)[] Labels =
    [
        ("Maximum Energy Shield", Stat.EnergyShield), ("Maximum Life", Stat.Life), ("Maximum Mana", Stat.Mana),
        ("Lightning Resistance", Stat.LightningRes), ("Fire Resistance", Stat.FireRes), ("Cold Resistance", Stat.ColdRes),
        ("Chaos Resistance", Stat.ChaosRes), ("Evasion Rating", Stat.Evasion), ("Energy Shield", Stat.EnergyShield),
        ("Block Chance", Stat.Block), ("Evasion", Stat.Evasion), ("Armour", Stat.Armour), ("Spirit", Stat.Spirit),
        ("Block", Stat.Block), ("Life", Stat.Life), ("Mana", Stat.Mana),
    ];

    static readonly Regex[] Patterns = Labels
        .Select(l => new Regex(@"^\s*" + Regex.Escape(l.Label) + @"\s*:?\s*([+-]?\d[\d,]*(?:\.\d+)?)\s*(k)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)).ToArray();

    public static IReadOnlyList<(Stat Stat, double Value)> Parse(string ocrText)
    {
        var found = new Dictionary<Stat, double>();
        foreach (var line in ocrText.Split('\n'))
            for (var i = 0; i < Labels.Length; i++)
            {
                var m = Patterns[i].Match(line);
                if (!m.Success) continue;
                if (double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    found.TryAdd(Labels[i].Stat, m.Groups[2].Success ? v * 1000 : v);
                break;
            }
        // Fewer than two stats: this is not the Character panel.
        return found.Count < 2 ? [] : found.Select(kv => (kv.Key, kv.Value)).ToList();
    }
}
