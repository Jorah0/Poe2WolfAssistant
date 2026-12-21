using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.BuildMath;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

/// <summary>
/// Build math. Formulas and constants follow PathOfBuilding-PoE2 dev 4ca8cb203a (v0.27.0): armour DR = A/(A+10·hit)
/// capped 90%; evade = 0.95·E/(E+4·accuracy) capped 95%; resistances capped 75%.
/// </summary>
public class BuildMathTests
{
    static BuildSnapshot Build(string cls = "Witch", Dictionary<string, double>? stats = null, string[]? itemLines = null, int level = 70) =>
        new(level, cls, "", "0_4", new HashSet<int>(), stats ?? new Dictionary<string, double>(),
            itemLines is null ? [] : [new EquippedItem("Body Armour", string.Join("\n", itemLines))], [], "fp");

    static Dictionary<string, double> Stats(params (string, double)[] s) => s.ToDictionary(x => x.Item1, x => x.Item2);

    static readonly Dictionary<string, double> Typical = Stats(("Life", 2000), ("EnergyShield", 0), ("Armour", 3000),
        ("Evasion", 0), ("FireResist", 45), ("ColdResist", 75), ("LightningResist", 75), ("ChaosResist", 0),
        ("TotalDPS", 10000), ("AverageHit", 4000), ("Speed", 2.5), ("CritChance", 5), ("CritMultiplier", 2));

    [Fact]
    public void Auto_damage_type_says_when_it_had_to_guess()
    {
        var r = new BuildProfile().Resolve(Build(stats: Typical), ModSums.Of([]));
        Assert.Equal(DamageType.Physical, r.DamageType);
        Assert.Contains(r.Detected, d => d.Contains("no damage lines found") && d.Contains("pick yours"));
        var lit = new BuildProfile().Resolve(Build(stats: Typical), ModSums.Of(["30% increased Lightning Damage"]));
        Assert.Equal(DamageType.Lightning, lit.DamageType);
        Assert.DoesNotContain(lit.Detected, d => d.Contains("no damage lines found"));
    }

    // --- formulas ---

    [Fact]
    public void Armour_reduction_follows_pob_and_is_capped()
    {
        Assert.Equal(0.5, BuildAnalysis.ArmourReduction(1000, 100), 6);
        Assert.Equal(0.9, BuildAnalysis.ArmourReduction(1e9, 1), 6);
        Assert.Equal(0, BuildAnalysis.ArmourReduction(0, 500), 6);
        Assert.Equal(0, BuildAnalysis.ArmourReduction(0, 0), 6);
    }

    [Fact]
    public void Enemy_accuracy_is_recovered_from_the_evade_chance_pob_reports()
    {
        var acc = BuildAnalysis.EnemyAccuracy(1000, 0.5);
        Assert.Equal(225, acc, 6);
        Assert.Equal(0.5, BuildAnalysis.EvadeChance(1000, acc), 6);
        Assert.Equal(0.95, BuildAnalysis.EvadeChance(1e12, 1), 6); // capped
    }

    // --- mod lines (real PoE2 wording) ---

    [Theory]
    [InlineData("25% increased Fire Damage", ModKind.IncDamage, "Fire", 25)]
    [InlineData("Minions deal 15% increased Damage", ModKind.IncDamage, "Minion", 15)]
    [InlineData("30% increased Damage", ModKind.IncDamage, "", 30)]
    [InlineData("+15% to all Elemental Resistances", ModKind.Resist, "AllElemental", 15)]
    [InlineData("+11% to Cold Resistance", ModKind.Resist, "Cold", 11)]
    [InlineData("+40 to maximum Life", ModKind.FlatLife, "", 40)]
    [InlineData("8% increased maximum Life", ModKind.IncLife, "", 8)]
    [InlineData("20% increased Critical Damage Bonus", ModKind.IncCritBonus, "", 20)]
    [InlineData("8% increased Attack Speed", ModKind.IncAttackSpeed, "", 8)]
    [InlineData("4% increased Skill Speed", ModKind.IncSkillSpeed, "", 4)]
    [InlineData("12% increased maximum Energy Shield", ModKind.IncEs, "", 12)]
    [InlineData("+25 to Evasion Rating", ModKind.FlatEvasion, "", 25)]
    [InlineData("15% increased Block chance", ModKind.IncBlock, "", 15)]
    public void Parses_real_poe2_mod_lines(string line, ModKind kind, string tag, double value)
    {
        var m = Assert.Single(ModLines.Parse(line));
        Assert.Equal((kind, tag, value), (m.Kind, m.Tag, m.Value));
    }

    [Fact]
    public void Hybrid_defence_lines_give_each_part()
    {
        var m = ModLines.Parse("12% increased Armour and Evasion Rating").ToList();
        Assert.Contains(m, x => x is { Kind: ModKind.IncArmour, Value: 12 });
        Assert.Contains(m, x => x is { Kind: ModKind.IncEvasion, Value: 12 });
    }

    [Theory]
    [InlineData("10% increased Armour while stationary")]
    [InlineData("15% increased Damage with Bows")]
    [InlineData("10% more Damage against Rare and Unique enemies")]
    [InlineData("Minions have 20% increased maximum Life")]
    [InlineData("Damage Penetrates 10% Lightning Resistance")]
    public void Conditional_lines_are_not_counted(string line) => Assert.Empty(ModLines.Parse(line));

    // --- profile ---

    [Fact]
    public void Auto_profile_uses_the_class_then_the_build()
    {
        var witch = new BuildProfile().Resolve(Build("Witch", Stats(("Life", 1500), ("EnergyShield", 900))), ModSums.Of([]));
        Assert.Equal(Mitigation.EnergyShield, witch.Mitigation);
        var witchInArmour = new BuildProfile().Resolve(Build("Witch", Stats(("EnergyShield", 0), ("Armour", 4000))), ModSums.Of([]));
        Assert.Equal(Mitigation.Armour, witchInArmour.Mitigation); // the class default layer is empty
        Assert.Equal(Mitigation.Evasion, new BuildProfile().Resolve(Build("Ranger", Stats(("Evasion", 3000))), ModSums.Of([])).Mitigation);
        Assert.Equal(BuildType.Minion, new BuildProfile().Resolve(Build(stats: Stats(("ActiveMinionLimit", 4))), ModSums.Of([])).BuildType);
        Assert.True(new BuildProfile().Resolve(Build(stats: Stats(("CritChance", 35))), ModSums.Of([])).Crit);
        var cold = new BuildProfile().Resolve(Build(), ModSums.Of(["30% increased Cold Damage", "10% increased Fire Damage"]));
        Assert.Equal(DamageType.Cold, cold.DamageType);
        Assert.Equal(Focus.Mapping, cold.Focus); // level 70
    }

    [Fact]
    public void Chosen_profile_values_win_over_detection()
    {
        var p = new BuildProfile(Mitigation.Block, DamageType.Lightning, BuildType.Spell, CritChoice.No, Focus.Bossing, Priority.DefenceFirst)
            .Resolve(Build("Ranger", Stats(("Evasion", 3000), ("CritChance", 50))), ModSums.Of(["30% increased Cold Damage"]));
        Assert.Equal((Mitigation.Block, DamageType.Lightning, BuildType.Spell, false, Focus.Bossing, Priority.DefenceFirst),
            (p.Mitigation, p.DamageType, p.BuildType, p.Crit, p.Focus, p.Priority));
        Assert.Equal(0.6, p.ReferenceHitPct, 6); // bossing: slams
    }

    [Fact]
    public void Without_the_passive_tree_it_says_so_instead_of_showing_zero_increased_damage()
    {
        var b = Build(stats: Typical) with { AllocatedNodes = new HashSet<int> { 1, 2, 3 } };
        var r = BuildAnalysis.Analyse(b, null, [], new BuildProfile(DamageType: DamageType.Fire, BuildType: BuildType.Spell));
        Assert.Contains(r.Missing, m => m.Contains("passive tree"));
        Assert.DoesNotContain(r.Damage, l => l.Label.StartsWith("Increased") || l.Label == "Lever check");
        Assert.DoesNotContain(r.Gains, g => g.Change.Contains("increased Fire Damage")); // its size depends on the tree
        Assert.Contains(r.Damage, l => l.Label == "DPS (PoB)"); // PoB's own totals still show
    }

    // --- gains ---

    [Fact]
    public void Increased_damage_is_worth_less_the_more_you_already_have()
    {
        var r = BuildAnalysis.Analyse(Build(stats: Typical, itemLines: ["100% increased Fire Damage"]), null, [],
            new BuildProfile(DamageType: DamageType.Fire, BuildType: BuildType.Spell));
        var inc = r.Gains.Single(g => g.Change.Contains("increased Fire Damage"));
        Assert.Equal(5, inc.DamagePct, 6); // 10 / (100 + 100)
        Assert.Equal(0, inc.SurvivalPct, 6);
    }

    [Fact]
    public void Closing_a_resistance_gap_shows_its_damage_taken_cut()
    {
        var r = BuildAnalysis.Analyse(Build(stats: Typical), null, [], new BuildProfile());
        var fire = r.Gains.Single(g => g.Change.Contains("Fire Resistance"));
        Assert.Contains("18.2% less", fire.Note); // 55% taken → 45% taken
        Assert.True(fire.SurvivalPct > 0);
        Assert.DoesNotContain(r.Gains, g => g.Change.Contains("Cold Resistance")); // already capped
    }

    [Fact]
    public void Priority_decides_whether_damage_or_survival_leads()
    {
        var b = Build(stats: Typical, itemLines: ["100% increased Fire Damage"]);
        var dmg = BuildAnalysis.Analyse(b, null, [], new BuildProfile(DamageType: DamageType.Fire, Priority: Priority.DamageFirst));
        var def = BuildAnalysis.Analyse(b, null, [], new BuildProfile(DamageType: DamageType.Fire, Priority: Priority.DefenceFirst));
        Assert.True(dmg.Gains[0].DamagePct > 0);
        Assert.True(def.Gains[0].SurvivalPct > 0);
    }

    [Fact]
    public void Passive_picks_are_scored_for_this_build()
    {
        static FrontierNode Node(int id, string stat) => new(new PassiveNode(id, "N" + id, [stat], NodeKind.Small, null, []), 1, [id]);
        var r = BuildAnalysis.Analyse(Build(stats: Typical), null,
            [Node(1, "25% increased Cold Damage"), Node(2, "25% increased Fire Damage"), Node(3, "+15% to Fire Resistance")],
            new BuildProfile(DamageType: DamageType.Fire, BuildType: BuildType.Spell));
        Assert.Equal(0, r.Nodes.Single(n => n.Id == 1).DamagePct, 6);
        Assert.Equal(25, r.Nodes.Single(n => n.Id == 2).DamagePct, 6);
        Assert.True(r.Nodes.Single(n => n.Id == 3).SurvivalPct > 0);
        Assert.NotEqual(1, r.Nodes[0].Id);
    }

    // --- missing data and empty defences (Review Focus 1 and 2) ---

    [Fact]
    public void Missing_pob_stats_are_reported_not_invented()
    {
        var r = BuildAnalysis.Analyse(Build(stats: []), null, [], new BuildProfile());
        Assert.Contains(r.Missing, m => m.Contains("Life"));
        Assert.DoesNotContain(r.Gains, g => double.IsNaN(g.DamagePct) || double.IsNaN(g.SurvivalPct) || double.IsInfinity(g.Score));
        Assert.DoesNotContain(r.Damage.Concat(r.Survival), l => l.Value.Contains("NaN") || l.Value.Contains('∞'));
    }

    [Fact]
    public void A_build_with_no_defences_gets_numbers_not_errors()
    {
        var r = BuildAnalysis.Analyse(Build(stats: Stats(("Life", 800), ("Armour", 0), ("Evasion", 0), ("EnergyShield", 0),
            ("FireResist", 0), ("ColdResist", 0), ("LightningResist", 0))), null, [], new BuildProfile(Mitigation.Armour));
        Assert.All(r.Gains, g => Assert.True(double.IsFinite(g.DamagePct) && double.IsFinite(g.SurvivalPct)));
        Assert.Contains(r.Gains, g => g.Change.Contains("Armour"));
    }

    [Fact]
    public void Prompt_text_carries_the_profile_numbers_and_says_estimate()
    {
        var r = BuildAnalysis.Analyse(Build(stats: Typical), null, [], new BuildProfile());
        var text = r.PromptText();
        Assert.Contains("Mitigation", text);
        Assert.Contains("estimate", text);
        Assert.Contains("Fire Resistance", text);
        Assert.StartsWith("Best by the numbers: ", r.BestLine);
    }

    // --- wired into the engine, the AI prompt, the overlay and settings (task 11.2) ---

    static readonly DateTimeOffset T0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    sealed class CaptureAdvisor : IAdvisor
    {
        public AdviceRequest? Last;
        public string Tier => "local";
        public Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct)
        { Last = r; return Task.FromResult(new Advice("s", [], [], [], Tier, T0, 0m)); }
    }

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct)
    {
        using var f = File.OpenRead(Path.Combine("Fixtures", "tree-mini.json"));
        return Task.FromResult((PassiveTree.Load(f), (string?)null));
    }

    [Fact]
    public async Task Engine_shows_the_best_line_and_gives_the_ai_the_math()
    {
        var ai = new CaptureAdvisor();
        var e = new AssistantEngine(ai, null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        await e.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default);
        await e.WhenIdle();
        Assert.StartsWith("Best by the numbers: ", e.Snapshot(T0).MathLine);
        Assert.Contains("Build math", ai.Last!.MathContext);
        Assert.Contains("Build math", AdvicePrompt.User(ai.Last));

        e.Profile = new BuildProfile(Priority: Priority.DefenceFirst);
        Assert.Equal(Priority.DefenceFirst, e.BuildReport!.Profile.Priority);
    }

    [Fact]
    public void Math_line_is_part_of_the_overlay_redraw_key()
    {
        var s = new OverlayState("h", [], [], [], null, "idle", [], null, null, 0m);
        Assert.NotEqual(s.DrawnKey(), (s with { MathLine = "Best by the numbers: x" }).DrawnKey());
    }

    [Fact]
    public void Profiles_are_saved_per_character_with_readable_names()
    {
        var path = Path.Combine(Path.GetTempPath(), "poe2a-" + Guid.NewGuid().ToString("N"), "settings.json");
        var s = new AppSettings();
        s.Profiles["Kaelis"] = new BuildProfile(Mitigation.EvasionEnergyShield, DamageType.Cold, BuildType.Spell, CritChoice.Yes, Focus.Bossing, Priority.DamageFirst, 0.5);
        s.Save(path);
        Assert.Contains("EvasionEnergyShield", File.ReadAllText(path));
        Assert.Equal(s.Profiles["Kaelis"], AppSettings.Load(path).Profiles["Kaelis"]);
        Assert.Equal(new BuildProfile(), new AppSettings().ProfileFor("Nobody"));
    }
}
