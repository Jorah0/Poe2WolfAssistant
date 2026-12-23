using System.Text;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Tests;

public sealed class AuraCatalogTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("p2a-auras").FullName;
    string PathOf => Path.Combine(_dir, "settings.json");
    public void Dispose() => Directory.Delete(_dir, true);

    static Stream Json(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));

    [Fact]
    public void Load_ParsesMechanic()
    {
        var list = MechanicCatalog.Load(Json("""
            [{"id":"ignited","name":"Ignite","category":"Ailments on you","source":"Screen",
              "summary":"Burning: fire damage over time.","defaultOn":false,"untrackable":null,"icon":"Ignited status icon.png"}]
            """));
        var m = Assert.Single(list);
        Assert.Equal(new Mechanic("ignited", "Ignite", "Ailments on you", AuraSource.Screen,
            "Burning: fire damage over time.", false, null, "Ignited status icon.png"), m);
    }

    [Fact]
    public void Default_HasUniqueIds_AndUntrackableHaveReason()
    {
        var all = MechanicCatalog.Default;
        Assert.NotEmpty(all);
        Assert.Equal(all.Count, all.Select(m => m.Id).Distinct().Count());
        Assert.All(all.Where(m => m.Source == AuraSource.None), m => Assert.False(string.IsNullOrWhiteSpace(m.Untrackable)));
        Assert.All(all.Where(m => m.Source == AuraSource.Screen), m => Assert.False(m.DefaultOn));
        Assert.All(all, m => Assert.False(string.IsNullOrWhiteSpace(m.Summary)));
    }

    // ponytail: poe2wiki has no status icon for curse or the three charges (checked 2026-12-21, Category:Status icons),
    // so those four stay icon-less and BuffBar needs a template cut from a real screenshot for them.
    [Theory]
    [InlineData("ignited", "Ignite status icon.png")]
    [InlineData("chilled", "Chill status icon.png")]
    [InlineData("frozen", "Frozen status icon.png")]
    [InlineData("shocked", "Shock status icon.png")]
    [InlineData("electrocuted", "Electrocuted status icon.png")]
    [InlineData("bleeding", "Bleed status icon.png")]
    [InlineData("poisoned", "Poison status icon.png")]
    public void Default_AilmentTriggers_HaveWikiIcon(string id, string icon) =>
        Assert.Equal(icon, MechanicCatalog.Default.Single(m => m.Id == id).Icon);

    [Fact]
    public void IsAuraOn_OverrideWins()
    {
        var on = new Mechanic("zone-timer", "Zone timer", "Zone & timers", AuraSource.Log, "x", true);
        var off = new Mechanic("ignited", "Ignite", "Ailments on you", AuraSource.Screen, "x", false);
        var s = new AppSettings();
        Assert.True(s.IsAuraOn(on));
        Assert.False(s.IsAuraOn(off));
        s.AuraOverrides["zone-timer"] = false;
        s.AuraOverrides["ignited"] = true;
        Assert.False(s.IsAuraOn(on));
        Assert.True(s.IsAuraOn(off));
    }

    [Fact]
    public void Load_OldSettings_AddsAuraDefaults_AndIgnoresTheRemovedReadRate()
    {
        File.WriteAllText(PathOf, """{"OllamaModel":"x","AuraReadsPerSecond":4,"AuraSpots":null,"Hotkeys":{"Hide":"Ctrl+H"}}""");
        var s = AppSettings.Load(PathOf);
        Assert.True(s.AurasOn);
        Assert.Equal("Alt+Shift+W", s.Hotkeys["Auras"]);
        Assert.Equal("Ctrl+H", s.Hotkeys["Hide"]);
        Assert.Empty(s.AuraSpots);
        Assert.False(s.AurasLocked);
        Assert.Empty(s.LockedAuras);
        Assert.Equal(ScreenLayout.Default4K, s.AuraLayout);
        Assert.Empty(s.AuraOverrides);
    }

    static readonly Mechanic[] Sample =
    [
        new("ignited", "Ignite", "Ailments on you", AuraSource.Screen, "Burning: fire damage over time.", false),
        new("chilled-ground", "Chilled ground", "Ailments", AuraSource.None, "Ground that chills.", false, "on enemies, not on screen"),
        new("zone-timer", "Zone timer", "Zone & timers", AuraSource.Log, "Time in this zone.", true),
        new("deaths", "Deaths", "Zone & timers", AuraSource.Log, "You died; IGNITE the pyre.", true),
    ];

    [Fact]
    public void Filter_MatchesNameAndSummary_CaseInsensitive()
    {
        var groups = MechanicCatalog.Filter(Sample, "  ignite ").ToList();
        Assert.Equal(["Ailments on you", "Zone & timers"], groups.Select(g => g.Key));
        Assert.Equal(["ignited"], groups[0].Select(m => m.Id));
        Assert.Equal(["deaths"], groups[1].Select(m => m.Id)); // matched by its summary
        Assert.Empty(MechanicCatalog.Filter(Sample, "nothing like this"));
    }

    [Fact]
    public void Filter_PutsUntrackableLast()
    {
        var groups = MechanicCatalog.Filter(Sample, "").ToList();
        Assert.Equal(["Ailments on you", "Zone & timers", MechanicCatalog.CantTrack], groups.Select(g => g.Key));
        Assert.Equal(["zone-timer", "deaths"], groups[1].Select(m => m.Id)); // catalogue order kept
        Assert.Equal(["chilled-ground"], groups[2].Select(m => m.Id));
        Assert.Equal("Can't be tracked", MechanicCatalog.CantTrack);
    }

    [Fact]
    public void Settings_RoundTrip_KeepsAuraKeys()
    {
        var s = new AppSettings { AurasOn = false, AuraX = 0.4 };
        s.AuraOverrides["boss"] = true;
        s.Save(PathOf);
        var l = AppSettings.Load(PathOf);
        Assert.False(l.AurasOn);
        Assert.Equal(0.4, l.AuraX);
        Assert.True(l.AuraOverrides["boss"]);
        Assert.Equal(ScreenLayout.Default4K, l.AuraLayout);
    }
}
