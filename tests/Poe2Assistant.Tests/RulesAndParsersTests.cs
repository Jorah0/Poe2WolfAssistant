using Poe2Assistant.Core.Items;
using Poe2Assistant.Core.Logs;
using Poe2Assistant.Core.Ocr;
using Poe2Assistant.Core.Rules;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Tests;

public class RulesEngineTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    static RulesInput Input(Dictionary<Stat, double> stats, int? log = 47, int? pob = 47, int deaths = 0, bool apiDiffers = false) =>
        new(s => stats.TryGetValue(s, out var v) ? new Reading(s, v, Source.Pob, T0) : null, log, pob, deaths, "The Grelwood", apiDiffers);

    static Dictionary<Stat, double> Capped() => new()
    { [Stat.FireRes] = 75, [Stat.ColdRes] = 75, [Stat.LightningRes] = 75, [Stat.ChaosRes] = 0 };

    [Fact]
    public void Uncapped_fire_resistance_gives_cap_tip()
    {
        var s = Capped(); s[Stat.FireRes] = 42;
        Assert.Contains(RulesEngine.Evaluate(Input(s)), t => t.Text == "Cap fire resistance: 42/75 (+33)");
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(59, false)]
    public void Negative_chaos_tip_only_from_level_60(int level, bool expected)
    {
        var s = Capped(); s[Stat.ChaosRes] = -12;
        var tips = RulesEngine.Evaluate(Input(s, level, level));
        Assert.Equal(expected, tips.Any(t => t.Text.Contains("Chaos resistance")));
    }

    [Fact]
    public void Chaos_tip_ranks_below_elemental_tip()
    {
        var s = Capped(); s[Stat.ChaosRes] = -12; s[Stat.ColdRes] = 60;
        var tips = RulesEngine.Evaluate(Input(s, 70, 70));
        Assert.StartsWith("Cap cold", tips[0].Text);
    }

    [Fact]
    public void Log_three_levels_ahead_of_pob_flags_stale_pob_and_points()
    {
        var tips = RulesEngine.Evaluate(Input(Capped(), log: 50, pob: 47));
        Assert.Contains(tips, t => t.Text == "PoB out of date (3 levels behind), re-export");
        Assert.Contains(tips, t => t.Text == "~3 new passive points since last export");
    }

    [Fact]
    public void Api_tree_difference_flags_stale_pob() =>
        Assert.Contains(RulesEngine.Evaluate(Input(Capped(), apiDiffers: true)), t => t.Text == "PoB out of date: tree changed in game");

    [Fact]
    public void Repeated_deaths_in_zone_suggest_defence() =>
        Assert.Contains(RulesEngine.Evaluate(Input(Capped(), deaths: 2)), t => t.Text == "Died 2× in The Grelwood: favour defence");

    [Fact]
    public void Healthy_build_gives_no_tips() => Assert.Empty(RulesEngine.Evaluate(Input(Capped())));
}

public class SessionTrackerTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Tracks_time_per_level_zone_and_deaths()
    {
        var s = new SessionTracker(T0, "Kaelis");
        s.Apply(new ZoneEntered(T0, "The Grelwood"));
        s.Apply(new LevelUp(T0, "Kaelis", "Witch", 11));
        s.Apply(new LevelUp(T0.AddMinutes(5), "Kaelis", "Witch", 12));
        s.Apply(new Slain(T0.AddMinutes(6), "Kaelis"));
        s.Apply(new ZoneEntered(T0.AddMinutes(10), "Ogham Farmlands"));
        Assert.Equal(TimeSpan.FromMinutes(5), s.TimePerLevel[11]);
        Assert.Equal(TimeSpan.FromMinutes(10), s.TimePerZone["The Grelwood"]);
        var d = Assert.Single(s.Deaths);
        Assert.Equal("The Grelwood", d.Zone);
        Assert.Equal(12, d.Level);
        Assert.Equal("Ogham Farmlands", s.Zone);
    }

    [Fact]
    public void Ignores_other_characters()
    {
        var s = new SessionTracker(T0, "Kaelis");
        s.Apply(new LevelUp(T0, "Partymate", "Monk", 30));
        s.Apply(new Slain(T0, "Partymate"));
        Assert.Null(s.Level);
        Assert.Empty(s.Deaths);
    }

    [Fact]
    public void Counts_recent_deaths_in_current_zone()
    {
        var s = new SessionTracker(T0, null);
        s.Apply(new ZoneEntered(T0, "A"));
        s.Apply(new Slain(T0.AddMinutes(1), "X"));
        s.Apply(new Slain(T0.AddMinutes(40), "X"));
        Assert.Equal(1, s.DeathsInZoneSince(T0.AddMinutes(30)));
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-session-{Guid.NewGuid():N}.json");
        try
        {
            var s = new SessionTracker(T0, "Kaelis");
            s.Apply(new ZoneEntered(T0, "A"));
            s.Apply(new LevelUp(T0, "Kaelis", "Witch", 11));
            s.Apply(new LevelUp(T0.AddMinutes(3), "Kaelis", "Witch", 12));
            s.Apply(new Slain(T0.AddMinutes(4), "Kaelis"));
            s.Apply(new WhisperReceived(T0, "Joe", "hi"));
            s.Save(path);
            var l = SessionTracker.Load(path, T0.AddHours(1), "Kaelis");
            Assert.Equal(12, l.Level);
            Assert.Equal("A", l.Zone);
            Assert.Equal(TimeSpan.FromMinutes(3), l.TimePerLevel[11]);
            Assert.Single(l.Deaths);
            Assert.Equal("Joe", Assert.Single(l.Whispers).From);
            Assert.Equal(T0, l.Start);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_of_missing_or_corrupt_file_starts_fresh()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-session-{Guid.NewGuid():N}.json");
        Assert.Empty(SessionTracker.Load(path, T0, null).Deaths);
        File.WriteAllText(path, "{not json");
        try { Assert.Equal(T0, SessionTracker.Load(path, T0, null).Start); }
        finally { File.Delete(path); }
    }
}

public class OcrStatParserTests
{
    [Fact]
    public void Parses_character_panel_fixture()
    {
        var stats = OcrStatParser.Parse(TestCodes.Fixture("ocr-character-panel.txt")).ToDictionary(x => x.Stat, x => x.Value);
        Assert.Equal(1480, stats[Stat.Life]);
        Assert.Equal(620, stats[Stat.EnergyShield]);
        Assert.Equal(410, stats[Stat.Mana]);
        Assert.Equal(100, stats[Stat.Spirit]);
        Assert.Equal(1200, stats[Stat.Armour]);
        Assert.Equal(4100, stats[Stat.Evasion]);
        Assert.Equal(75, stats[Stat.FireRes]);
        Assert.Equal(68, stats[Stat.ColdRes]);
        Assert.Equal(-12, stats[Stat.ChaosRes]);
    }

    [Fact]
    public void Too_few_stats_means_no_panel() => Assert.Empty(OcrStatParser.Parse("Inventory\nLife 1,480\nStash"));

    [Fact]
    public void Region_converts_fractions_to_window_pixels()
    {
        Assert.Equal((0, 151, 1267, 1858), OcrRegion.Default4K.ToPixels(0, 0, 3840, 2160));
        Assert.Equal((100, 251, 845, 1238), OcrRegion.Default4K.ToPixels(100, 150, 2560, 1440));
    }
}

public class ItemTextTests
{
    [Fact]
    public void Parses_rare_item()
    {
        var i = ItemText.Parse(TestCodes.Fixture("item-rare-body.txt"))!;
        Assert.Equal("Body Armours", i.ItemClass);
        Assert.Equal("Rare", i.Rarity);
        Assert.Equal("Doom Shell", i.Name);
        Assert.Equal("Advanced Silk Robe", i.BaseType);
        Assert.Equal(new[] { "+30% to Fire Resistance", "+40 to maximum Life", "12% increased Energy Shield" }, i.Mods);
    }

    [Fact]
    public void Magic_item_name_doubles_as_base() =>
        Assert.Equal("Sapphire Ring of Heat", ItemText.Parse("Item Class: Rings\nRarity: Magic\nSapphire Ring of Heat\n--------\n+10% to Cold Resistance")!.BaseType);

    [Fact]
    public void Maps_item_class_to_pob_slots()
    {
        Assert.Equal(new[] { "Ring 1", "Ring 2" }, ItemText.PobSlotsFor("Rings"));
        Assert.Equal(new[] { "Body Armour" }, ItemText.PobSlotsFor("Body Armours"));
        Assert.Equal(new[] { "Weapon 1" }, ItemText.PobSlotsFor("Wands"));
        Assert.Equal(new[] { "Weapon 2" }, ItemText.PobSlotsFor("Foci"));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("")]
    public void Non_item_text_returns_null(string s) => Assert.Null(ItemText.Parse(s));
}
