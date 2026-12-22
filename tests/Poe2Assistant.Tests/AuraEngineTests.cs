using Poe2Assistant.Core;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Dps;
using Poe2Assistant.Core.Logs;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class AuraEngineTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);

    static readonly SessionFacts NoSession = new(null, null, 0, null, null, null, null, null);
    static readonly BuildFacts NoBuild = new(new Dictionary<string, double>(), 0, null, null);

    static ScreenFacts Screen(double? life = 100, DateTimeOffset? at = null, Dictionary<string, double?>? buffs = null) =>
        new(at ?? Now, life, 100, null, [], buffs ?? [], null);

    static AuraInputs In(SessionFacts? s = null, BuildFacts? b = null, ScreenFacts? screen = null) =>
        new(Now, s ?? NoSession, b ?? NoBuild, screen, 35);

    static AuraEngine Engine() => new(MechanicCatalog.Default);
    static bool AllOn(Mechanic _) => true;

    [Fact]
    public void MasterOff_ShowsNothing()
    {
        var f = Engine().Evaluate(In(new SessionFacts("Clearfell", Now.AddSeconds(-5), 0, null, null, null, null, null)), AllOn, masterOn: false);
        Assert.Empty(f.Shown);
        Assert.Equal(0, f.Overflow);
    }

    [Fact]
    public void ToggledOff_NotShown()
    {
        var input = In(new SessionFacts("Clearfell", Now.AddSeconds(-5), 0, null, null, null, null, null));
        Assert.Contains(Engine().Evaluate(input, AllOn, true).Shown, a => a.Id == "zone-timer");
        Assert.DoesNotContain(Engine().Evaluate(input, m => m.Id != "zone-timer", true).Shown, a => a.Id == "zone-timer");
    }

    [Fact]
    public void LifeBelowLowPct_ShowsDangerLifeLow()
    {
        var f = Engine().Evaluate(In(screen: Screen(life: 20)), AllOn, true);
        var a = Assert.Single(f.Shown, a => a.Id == "life-low");
        Assert.Equal(AuraSeverity.Danger, a.Severity);
        Assert.DoesNotContain(Engine().Evaluate(In(screen: Screen(life: 80)), AllOn, true).Shown, x => x.Id == "life-low");
    }

    [Fact]
    public void StaleScreen_ScreenAurasOff()
    {
        var input = In(new SessionFacts("Clearfell", Now.AddSeconds(-5), 0, null, null, null, null, null),
            new BuildFacts(new Dictionary<string, double>(), 3, null, null), Screen(life: 10, at: Now.AddSeconds(-2.5)));
        var f = Engine().Evaluate(input, AllOn, true);
        Assert.DoesNotContain(f.Shown, a => a.Id == "life-low");
        Assert.Contains(f.Shown, a => a.Id == "zone-timer");
        Assert.Contains(f.Shown, a => a.Id == "unspent-points");
    }

    [Fact]
    public void MoreThanEight_CapsAndCountsOverflow_DangerFirst()
    {
        // 3 Danger (life, frozen, electrocuted) + 7 others = 10 active
        var buffs = new Dictionary<string, double?> { ["frozen"] = 0.5, ["electrocuted"] = null, ["ignited"] = 0.2, ["chilled"] = null, ["power-charges"] = null };
        var input = In(new SessionFacts("Clearfell", Now.AddSeconds(-5), 1, Now.AddSeconds(-3), 10, null, null, null),
            new BuildFacts(new Dictionary<string, double> { ["Fire"] = -7 }, 2, null, null), Screen(life: 10, buffs: buffs));
        var f = Engine().Evaluate(input, AllOn, true);
        Assert.Equal(8, f.Shown.Count);
        Assert.Equal(2, f.Overflow);
        Assert.All(f.Shown.Take(3), a => Assert.Equal(AuraSeverity.Danger, a.Severity));
        Assert.All(f.Shown.Skip(3), a => Assert.NotEqual(AuraSeverity.Danger, a.Severity));
        Assert.True(f.Shown.Select(a => (int)a.Severity).SequenceEqual(f.Shown.Select(a => (int)a.Severity).OrderDescending()));
    }

    [Fact]
    public void JustStarted_TrueOnlyOnFirstEvaluation()
    {
        var e = Engine();
        var input = In(new SessionFacts("Clearfell", Now.AddSeconds(-5), 0, null, null, null, null, null));
        Assert.True(e.Evaluate(input, AllOn, true).Shown.Single(a => a.Id == "zone-timer").JustStarted);
        Assert.False(e.Evaluate(input, AllOn, true).Shown.Single(a => a.Id == "zone-timer").JustStarted);
    }

    [Fact]
    public void ZoneTimer_FormatsMinutesSeconds()
    {
        var f = Engine().Evaluate(In(new SessionFacts("Clearfell", Now.AddSeconds(-125), 0, null, null, null, null, null)), AllOn, true);
        Assert.Equal("2:05", f.Shown.Single(a => a.Id == "zone-timer").Value);
    }

    [Fact]
    public void TimedLogAuras_ExpireAndCarryTheirValues()
    {
        var s = new SessionFacts(null, null, 3, Now.AddSeconds(-10), 12, Now.AddSeconds(-11), "Trader", Now.AddSeconds(-2));
        var f = Engine().Evaluate(In(s), AllOn, true);
        Assert.Equal("3", f.Shown.Single(a => a.Id == "deaths").Value);
        Assert.Equal("Trader", f.Shown.Single(a => a.Id == "whisper").Label);
        Assert.DoesNotContain(f.Shown, a => a.Id == "level-up"); // 11 s > 10 s
    }

    [Fact]
    public void Boss_ProgressFromPercent()
    {
        var screen = Screen() with { Boss = new FightReading(40, 2, 20, TimeSpan.FromSeconds(30), true) };
        var a = Engine().Evaluate(In(screen: screen), AllOn, true).Shown.Single(x => x.Id == "boss");
        Assert.Equal(0.4, a.Progress);
        Assert.Equal("20s", a.Value);
    }

    [Fact]
    public void EveryTrackableMechanic_HasATrigger()
    {
        var missing = MechanicCatalog.Default.Where(m => m.Source != AuraSource.None && !AuraEngine.TriggerIds.Contains(m.Id)).Select(m => m.Id);
        Assert.Empty(missing);
        Assert.All(AuraEngine.TriggerIds, id => Assert.Contains(MechanicCatalog.Default, m => m.Id == id));
    }

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct)
    {
        using var f = File.OpenRead(Path.Combine("Fixtures", "tree-mini.json"));
        return Task.FromResult((PassiveTree.Load(f), (string?)null));
    }

    [Fact]
    public async Task AuraFacts_ReportsUnspentPoints()
    {
        var engine = new AssistantEngine(new FakeAdvisor(), null, MiniTree, new SessionTracker(Now, "Kaelis"), "Kaelis");
        Assert.Equal(0, engine.AuraFacts(Now).Build.UnspentPoints); // no build: nothing to spend
        await engine.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), Now, default);
        // PoB: level 47 → 46 points; active spec allocates 5 nodes (none ascendancy)
        Assert.Equal(41, engine.AuraFacts(Now).Build.UnspentPoints);
        engine.OnLogEvent(new LevelUp(Now, "Kaelis", "Witch", 50), Now); // the log's level is newer
        var (session, build) = engine.AuraFacts(Now);
        Assert.Equal(44, build.UnspentPoints);
        Assert.Equal(50, session.Level);
        Assert.Equal(Now, session.LastLevelUp);
        engine.OnLogEvent(new LevelUp(Now, "Kaelis", "Witch", 2), Now);
        Assert.Equal(0, engine.AuraFacts(Now).Build.UnspentPoints); // never below 0
    }
}
