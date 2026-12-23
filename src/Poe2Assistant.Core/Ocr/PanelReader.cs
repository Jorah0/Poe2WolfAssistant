using System.Globalization;
using System.Text.RegularExpressions;
using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Core.Ocr;

/// <summary>One OCR word and its box.</summary>
public sealed record OcrWord(string Text, double X, double Y, double W, double H)
{
    public double Cx => X + W / 2;
    public double Cy => Y + H / 2;
}

/// <summary>A stat read off the panel; <paramref name="Sure"/> when the panel itself confirms the number.</summary>
public sealed record PanelStat(Stat Stat, double Value, bool Sure);

/// <summary>
/// Reads the in-game Character panel (English client) from OCR words. The panel shows tiles: a row of labels with the
/// values below, and resistances two to a row, so each value is taken by its place, not by the text before it. Places
/// are in 4K pixels of the panel's normal spot, measured on public screenshots (2026-12, none newer than patch 0.3).
/// What can't be read is left out, never reported as 0.
/// </summary>
public static class PanelReader
{
    static readonly (string Label, double X, double Y)[]
        Tiles = [("LIFE", 215, 554), ("ENERGY", 465, 554), ("SHIELD", 571, 554), ("MANA", 817, 554), ("SPIRIT", 1116, 554)],
        Defences = [("ARMOUR", 353, 770), ("EVASION", 666, 770), ("BLOCK", 980, 770)],
        Resists = [("FIRE", 256, 978), ("COLD", 828, 978), ("LIGHTNING", 305, 1094), ("CHAOS", 838, 1094)],
        Header = [("LEVEL", 190, 279), ("STRENGTH", 891, 278), ("DEXTERITY", 893, 325), ("INTELLIGENCE", 918, 373)];

    /// <summary>
    /// The stats, or none when this isn't the Character panel: its row of LIFE, ENERGY SHIELD, MANA and SPIRIT must be
    /// there. ARMOUR and EVASION are percentages here (damage reduction, chance to evade), not the ratings PoB calls so.
    /// </summary>
    public static IReadOnlyList<PanelStat> Read(IReadOnlyList<OcrWord> words)
    {
        if (Shift(words, Tiles, 3) is not { } t) return [];
        var stats = new List<PanelStat>();
        void Add(Stat s, double? v, bool sure = false) { if (v is { } x) stats.Add(new(s, x, sure)); }

        Add(Stat.Life, Number(words, 215 + t.Dx, 606 + t.Dy, 110));
        Add(Stat.EnergyShield, Number(words, 516 + t.Dx, 606 + t.Dy, 115));
        Add(Stat.Mana, Number(words, 816 + t.Dx, 606 + t.Dy, 110));
        Add(Stat.Spirit, Number(words, 1114 + t.Dx, 606 + t.Dy, 110));
        if (Shift(words, Defences, 2) is { } d)
        {
            Add(Stat.PhysReduction, Number(words, 353 + d.Dx, 818 + d.Dy, 97));
            Add(Stat.EvadeChance, Number(words, 666 + d.Dx, 818 + d.Dy, 97));
            Add(Stat.Block, Number(words, 980 + d.Dx, 818 + d.Dy, 97));
        }
        if (Shift(words, Resists, 2) is { } r)
        {
            AddResist(Stat.FireRes, 380, 978);
            AddResist(Stat.ColdRes, 940, 978);
            AddResist(Stat.LightningRes, 395, 1094);
            AddResist(Stat.ChaosRes, 940, 1094);
            void AddResist(Stat s, double x0, double y)
            {
                if (Resistance(words, x0 + r.Dx, y + r.Dy) is var (v, sure)) Add(s, v, sure);
            }
        }
        if (Shift(words, Header, 2) is { } h)
        {
            Add(Stat.Level, Number(words, 251 + h.Dx, 279 + h.Dy, 28));
            Add(Stat.Strength, Number(words, 1105 + h.Dx, 278 + h.Dy, 70));
            Add(Stat.Dexterity, Number(words, 1105 + h.Dx, 326 + h.Dy, 70));
            Add(Stat.Intelligence, Number(words, 1105 + h.Dx, 373 + h.Dy, 70));
        }
        return stats;
    }

    /// <summary>
    /// Two readings of the same picture (prepared differently). Where they differ only a confirmed number counts, and a
    /// resistance seen once must be a confirmed one: its small bracketed print is what OCR gets wrong.
    /// </summary>
    public static IReadOnlyList<(Stat Stat, double Value)> Merge(IReadOnlyList<PanelStat> a, IReadOnlyList<PanelStat> b)
    {
        var use = new List<(Stat, double)>();
        foreach (var g in a.Concat(b).GroupBy(s => s.Stat))
        {
            var values = g.Select(s => s.Value).Distinct().ToList();
            var sure = g.Where(s => s.Sure).Select(s => s.Value).Distinct().ToList();
            if (sure.Count == 1) use.Add((g.Key, sure[0]));
            else if (sure.Count == 0 && values.Count == 1 && (g.Count() > 1 || !IsResistance(g.Key))) use.Add((g.Key, values[0]));
        }
        return use;
    }

    static bool IsResistance(Stat s) => s is Stat.FireRes or Stat.ColdRes or Stat.LightningRes or Stat.ChaosRes;

    /// <summary>How far this row of labels sits from its measured place; null when fewer than <paramref name="need"/> are there.</summary>
    static (double Dx, double Dy)? Shift(IReadOnlyList<OcrWord> words, (string Label, double X, double Y)[] labels, int need)
    {
        var off = new List<(double Dx, double Dy)>();
        foreach (var (label, x, y) in labels)
            if (words.Where(w => Math.Abs(w.Cx - x) <= 60 && Math.Abs(w.Cy - y) <= 90 && Like(w.Text, label))
                    .MinBy(w => Math.Abs(w.Cy - y)) is { } w) off.Add((w.Cx - x, w.Cy - y));
        if (off.Count < need) return null;
        double dx = Median(off.Select(o => o.Dx)), dy = Median(off.Select(o => o.Dy));
        return off.Count(o => Math.Abs(o.Dx - dx) <= 25 && Math.Abs(o.Dy - dy) <= 12) >= need ? (dx, dy) : null;
    }

    static double Median(IEnumerable<double> v) { var s = v.Order().ToList(); return s[s.Count / 2]; }

    /// <summary>The label, allowing for one misread letter in three ("LtCHTNtNG", "DEXTERIIY").</summary>
    static bool Like(string text, string label)
    {
        var t = text.Trim('.', ',', ':', '—', '-', '*').ToUpperInvariant();
        if (Math.Abs(t.Length - label.Length) > 1) return false;
        var row = Enumerable.Range(0, label.Length + 1).ToArray(); // edit distance
        for (var i = 1; i <= t.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= label.Length; j++)
            {
                var next = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (t[i - 1] == label[j - 1] ? 0 : 1));
                (diagonal, row[j]) = (row[j], next);
            }
        }
        return row[label.Length] * 3 <= label.Length;
    }

    /// <summary>The one whole number in the box around (x, y); null when there is none, or more than one.</summary>
    static double? Number(IReadOnlyList<OcrWord> words, double x, double y, double halfW)
    {
        var found = words.Where(w => Math.Abs(w.Cx - x) <= halfW && Math.Abs(w.Cy - y) <= 24).Select(w => Parse(w.Text)).OfType<double>().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>
    /// "75% (83%)": the resistance and, in brackets, what it would be without the cap. A resistance below 75 isn't capped,
    /// so both must be equal; one at a cap must not be above its bracket. Anything else is a misread.
    /// </summary>
    static (double Value, bool Sure)? Resistance(IReadOnlyList<OcrWord> words, double x0, double y)
    {
        var text = string.Concat(words.Where(w => w.Cx >= x0 && w.Cx <= x0 + 300 && Math.Abs(w.Cy - y) <= 24).OrderBy(w => w.X).Select(w => w.Text));
        var cut = text.IndexOf('(');
        if (Parse(cut < 0 ? text : text[..cut]) is not { } v || v > 90) return null;
        if (cut < 0 || Parse(text[cut..]) is not { } uncapped) return (v, false);
        return v == uncapped || v >= 75 && uncapped > v ? (v, true) : null;
    }

    static readonly Regex Digits = new(@"^\(?([+-]?\d{1,7})%?\)?$", RegexOptions.Compiled);

    /// <summary>A whole number with the usual letter-for-digit misreads undone; null for anything else.</summary>
    static double? Parse(string text)
    {
        if (!text.Any(char.IsAsciiDigit)) return null;
        var t = text.Trim('.', '*', ' ').Replace(",", "").Replace('S', '8').Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1').Replace('−', '-').Replace('–', '-');
        return Digits.Match(t) is { Success: true } m ? double.Parse(m.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : null;
    }
}
