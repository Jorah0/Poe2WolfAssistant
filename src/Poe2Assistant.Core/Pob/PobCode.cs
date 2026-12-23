using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Poe2Assistant.Core.Guides;

namespace Poe2Assistant.Core.Pob;

/// <summary>Decodes a PoB(-PoE2) export code: base64url of zlib-deflated build XML (PoB ImportTab.lua).</summary>
public static class PobCode
{
    public static BuildSnapshot Decode(string code)
    {
        var (doc, build) = Load(code);
        var specs = doc.Root!.Element("Tree")?.Elements("Spec").ToList() ?? [];
        var spec = specs.ElementAtOrDefault(Int(doc.Root.Element("Tree")?.Attribute("activeSpec")?.Value, 1) - 1) ?? specs.FirstOrDefault();
        var nodes = Nodes(spec).ToHashSet();

        var stats = new Dictionary<string, double>();
        foreach (var p in build.Elements("PlayerStat"))
            if (p.Attribute("stat")?.Value is { } name &&
                double.TryParse(p.Attribute("value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                stats[name] = v;

        var skillDps = build.Elements("FullDPSSkill")
            .Select(e => double.TryParse(e.Attribute("value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
                ? new SkillDps(e.Attribute("stat")?.Value ?? "", d, e.Attribute("skillPart")?.Value ?? "", e.Attribute("source")?.Value ?? "")
                : null)
            .OfType<SkillDps>().ToList();

        var items = ReadItems(doc.Root.Element("Items"));
        var skills = ReadSkills(doc.Root.Element("Skills"), Int(build.Attribute("mainSocketGroup")?.Value, 1));

        var weaponSets = WeaponSets(spec, nodes);
        var fp = string.Join(',', nodes.Order()) + "|" + string.Join('\n', items.Select(i => i.Slot + ":" + i.Text))
                 + string.Concat(weaponSets.OrderBy(w => w.Key).Select(w => $"|{w.Key}:{w.Value}"));
        return new BuildSnapshot(
            Int(build.Attribute("level")?.Value, 1),
            build.Attribute("className")?.Value ?? "",
            build.Attribute("ascendClassName")?.Value ?? "",
            spec?.Attribute("treeVersion")?.Value ?? "",
            nodes, stats, items, skills,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fp))), skillDps) { WeaponSets = weaponSets };
    }

    /// <summary>A guide's PoB code: every tree spec is a stage, named by its title; gems and gear from the active sets.</summary>
    public static IReadOnlyList<GuideStage> DecodeStages(string code)
    {
        var (doc, build) = Load(code);
        var gems = ReadSkills(doc.Root!.Element("Skills"), Int(build.Attribute("mainSocketGroup")?.Value, 1))
            .Where(g => g.Enabled).SelectMany(g => g.Gems).Distinct().ToList();
        var items = ReadItems(doc.Root.Element("Items")).Select(i =>
        {
            var lines = i.Text.Split('\n');
            var rarity = lines[0].StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase) ? lines[0][7..].Trim() : "";
            rarity = rarity.Length > 0 ? char.ToUpperInvariant(rarity[0]) + rarity[1..].ToLowerInvariant() : "Unknown";
            return new GuideItem(i.Slot, rarity, lines.Length > 1 ? lines[1] : null);
        }).ToList();
        var specs = doc.Root.Element("Tree")?.Elements("Spec").ToList() ?? [];
        return specs.Select((sp, i) => new GuideStage(sp.Attribute("title")?.Value is { Length: > 0 } t ? t : $"Tree {i + 1}",
            Nodes(sp), gems, items) { WeaponSets = WeaponSets(sp, Nodes(sp).ToHashSet()) }).ToList();
    }

    /// <summary>
    /// The same build with <paramref name="add"/> allocated in the active tree spec, as a new export code for PoB
    /// (PoB-PoE2 PassiveSpec:Load reads the Spec's "nodes" list before its URL, and recomputes every stat).
    /// </summary>
    public static string AddPassives(string code, IEnumerable<int> add)
    {
        var (doc, _) = Load(code);
        var tree = doc.Root!.Element("Tree");
        var specs = tree?.Elements("Spec").ToList() ?? [];
        var spec = specs.ElementAtOrDefault(Int(tree?.Attribute("activeSpec")?.Value, 1) - 1) ?? specs.FirstOrDefault()
                   ?? throw new PobCodeException("This PoB code has no passive tree to add to.");
        var nodes = Nodes(spec);
        nodes.AddRange(add.Where(n => !nodes.Contains(n)));
        spec.SetAttributeValue("nodes", string.Join(',', nodes.Select(n => n.ToString(CultureInfo.InvariantCulture))));
        return Encode(doc);
    }

    /// <summary>
    /// PoB's export code for a build PoB saved to its Builds folder (the file is the same XML the code packs), so a
    /// build saved after PoB's "Import from website" becomes a fresh code without Import/Export → Generate.
    /// </summary>
    public static string FromXml(string xml)
    {
        XDocument doc;
        try
        {
            // PoB writes no DTD: refusing one means a downloaded build can't expand entities
            using var r = System.Xml.XmlReader.Create(new StringReader(xml), new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
            doc = XDocument.Load(r);
        }
        catch (System.Xml.XmlException e) { throw new PobCodeException($"Not a PoB build file: {e.Message}"); }
        if (doc.Root is not { Name.LocalName: "PathOfBuilding2" } root || root.Element("Build") is null)
            throw new PobCodeException("Not a Path of Building (PoE2) build file.");
        return Encode(doc);
    }

    static string Encode(XDocument doc)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal))
            z.Write(Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting)));
        return Convert.ToBase64String(ms.ToArray()).Replace('+', '-').Replace('/', '_');
    }

    /// <summary>PoB-PoE2 lists every taken node on the Spec, and again under WeaponSet1, WeaponSet2… when one set owns it.</summary>
    static Dictionary<int, int> WeaponSets(XElement? spec, IReadOnlySet<int> taken)
    {
        var sets = new Dictionary<int, int>();
        foreach (var e in spec?.Elements() ?? [])
            if (e.Name.LocalName is var name && name.StartsWith("WeaponSet", StringComparison.Ordinal) && Int(name[9..], 0) is > 0 and var set)
                foreach (var n in Nodes(e).Where(taken.Contains)) sets.TryAdd(n, set);
        return sets;
    }

    static List<int> Nodes(XElement? spec) => (spec?.Attribute("nodes")?.Value ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(n => Int(n, -1)).Where(n => n >= 0).Distinct().ToList();

    const int MaxXmlBytes = 16 * 1024 * 1024;

    static (XDocument Doc, XElement Build) Load(string code)
    {
        var s = new string((code ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new PobCodeException("Paste the export code itself, not a link.");
        if (s.Length == 0) throw new PobCodeException("Not a valid PoB export code: it is empty.");

        XDocument doc;
        try
        {
            var b64 = s.Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var z = new ZLibStream(new MemoryStream(Convert.FromBase64String(b64)), CompressionMode.Decompress);
            // A real export unpacks to well under 1 MB; a crafted one could unpack to gigabytes and freeze the app.
            using var xml = new MemoryStream();
            var buf = new byte[81920];
            for (int n; (n = z.Read(buf)) > 0;)
            {
                if (xml.Length + n > MaxXmlBytes) throw new InvalidDataException("it unpacks to more than 16 MB, so it isn't a PoB export");
                xml.Write(buf, 0, n);
            }
            xml.Position = 0;
            doc = XDocument.Load(xml);
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or System.Xml.XmlException)
        {
            throw new PobCodeException($"Not a valid PoB export code: {e.Message}");
        }

        var build = doc.Root?.Element("Build");
        if (doc.Root?.Name.LocalName is not ("PathOfBuilding" or "PathOfBuilding2") || build is null)
            throw new PobCodeException("Not a valid PoB export code: no build inside.");

        return (doc, build);
    }

    static List<EquippedItem> ReadItems(XElement? items)
    {
        if (items is null) return [];
        var byId = items.Elements("Item").ToDictionary(i => i.Attribute("id")?.Value ?? "", ItemText);
        var activeId = items.Attribute("activeItemSet")?.Value;
        var set = items.Elements("ItemSet").FirstOrDefault(s => s.Attribute("id")?.Value == activeId)
                  ?? items.Elements("ItemSet").FirstOrDefault();
        return set?.Elements("Slot")
            .Select(sl => (Slot: sl.Attribute("name")?.Value ?? "", Id: sl.Attribute("itemId")?.Value ?? ""))
            .Where(x => byId.ContainsKey(x.Id))
            .Select(x => new EquippedItem(x.Slot, byId[x.Id])).ToList() ?? [];
    }

    // Item raw text is the element's own text nodes; child <ModRange/> elements are dropped.
    static string ItemText(XElement item) => string.Join('\n',
        string.Concat(item.Nodes().OfType<XText>().Select(t => t.Value))
            .Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));

    static List<SkillGroup> ReadSkills(XElement? skills, int mainGroup)
    {
        if (skills is null) return [];
        var activeId = skills.Attribute("activeSkillSet")?.Value;
        var set = skills.Elements("SkillSet").FirstOrDefault(s => s.Attribute("id")?.Value == activeId)
                  ?? skills.Elements("SkillSet").FirstOrDefault() ?? skills; // old builds: Skill directly under Skills
        return set.Elements("Skill").Select((sk, i) => new SkillGroup(
            sk.Attribute("label")?.Value,
            sk.Attribute("enabled")?.Value != "false",
            i + 1 == mainGroup,
            sk.Elements("Gem").Select(g => g.Attribute("nameSpec")?.Value ?? "").Where(n => n.Length > 0).ToList(),
            Enumerable.Range(1, 3).Where(n => sk.Attribute($"set{n}")?.Value == "true").ToList() is [var only] ? only : 0)).ToList();
    }

    static int Int(string? s, int fallback) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
}
