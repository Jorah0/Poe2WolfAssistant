using Poe2Assistant.Core.Dps;
using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Tests;

public class DpsMeterTests
{
    static string WitchWith(string extra) => TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")
        .Replace("<PlayerStat stat=\"CombinedDPS\" value=\"18400.5\"/>", "<PlayerStat stat=\"CombinedDPS\" value=\"18400.5\"/>" + extra));

    // --- calculated: PoB per ability ---

    [Fact]
    public void Each_ability_in_pobs_full_dps_gets_its_dps_and_share()
    {
        var b = PobCode.Decode(WitchWith("""
            <FullDPSSkill stat="Contagion" value="1000" skillPart="" source=""/>
            <FullDPSSkill stat="Essence Drain" value="3000.5" skillPart="Hit" source=""/>
            <FullDPSSkill stat="Bad" value="x" skillPart="" source=""/>
            """));
        Assert.Equal(2, b.SkillDps!.Count);
        var rows = DpsBreakdown.Of(b);
        Assert.Equal(["Essence Drain (Hit)", "Contagion"], rows.Select(r => r.Name));
        Assert.Equal(3000.5, rows[0].Dps, 3);
        Assert.Equal(1.0, rows.Sum(r => r.Share), 6);
        Assert.False(rows[0].MainSkillOnly);
    }

    [Fact]
    public void Without_full_dps_lines_the_main_skill_stands_in_and_says_so()
    {
        var rows = DpsBreakdown.Of(PobCode.Decode(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"))));
        var row = Assert.Single(rows);
        Assert.True(row.MainSkillOnly);
        Assert.Equal(18400.5, row.Dps, 3);
    }

    [Fact]
    public void A_build_without_any_dps_gives_no_rows()
    {
        var b = new BuildSnapshot(1, "Witch", "", "", new HashSet<int>(), new Dictionary<string, double>(), [], [], "fp");
        Assert.Empty(DpsBreakdown.Of(b));
    }

    [Fact]
    public void Party_rows_show_each_members_numbers_and_a_bad_code_only_spoils_its_own_row()
    {
        var rows = DpsBreakdown.Party([new PartyMember("Ann", TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"))), new PartyMember("Bob", "not a code")]);
        Assert.Equal("Witch", rows[0].Class);
        Assert.Equal(47, rows[0].Level);
        Assert.Equal(18400.5, rows[0].Dps!.Value, 3);
        Assert.Equal(1480, rows[0].Life);
        Assert.Null(rows[0].Error);
        Assert.Equal("Bob", rows[1].Name);
        Assert.NotNull(rows[1].Error);
        Assert.Null(rows[1].Dps);
    }

    [Fact]
    public void Meter_lines_read_plainly()
    {
        Assert.Equal("Essence Drain (Hit)  3,001  75%", DpsText.Ability(new AbilityRow("Essence Drain (Hit)", 3000.5, 0.75, false)));
        Assert.Equal("Ann  Witch 47  DPS 18,401  Life 1,480  ES 620",
            DpsText.Party(new PartyRow("Ann", "Witch", 47, 18400.5, 1480, 620, null)));
        Assert.Equal("Bob  can't read this PoB code: bad", DpsText.Party(new PartyRow("Bob", "", 0, null, null, null, "can't read this PoB code: bad")));
        Assert.Equal("Cy  Monk 80  DPS not in this code  Life 3,000", DpsText.Party(new PartyRow("Cy", "Monk", 80, null, 3000, null, null)));
    }

    [Fact]
    public void Party_codes_survive_a_restart()
    {
        var s = new Core.Settings.AppSettings();
        var path = Path.Combine(Path.GetTempPath(), $"p2a-settings-{Guid.NewGuid():N}.json");
        try
        {
            s.Party.Add(new PartyMember("Ann", "code"));
            s.Save(path);
            var back = Core.Settings.AppSettings.Load(path);
            Assert.Equal("Ann", Assert.Single(back.Party).Name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_code_that_unpacks_to_something_huge_is_refused_quickly()
    {
        var huge = TestCodes.Encode("<PathOfBuilding2><Build level=\"1\" className=\"Witch\"><!--" + new string('a', 40_000_000) + "--></Build></PathOfBuilding2>");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var row = Assert.Single(DpsBreakdown.Party([new PartyMember("Eve", huge)]));
        Assert.NotNull(row.Error);
        Assert.True(sw.ElapsedMilliseconds < 2000);
    }
}
