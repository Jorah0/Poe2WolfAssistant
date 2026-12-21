using Poe2Assistant.Core.Dps;
using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Tests;

public class DpsMeterTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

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

    // --- measured: the boss health bar ---

    static readonly BarColour Red = BarColour.Default;

    /// <summary>A BGRA strip w×h, dark, with a health-red run from x0 of length len on rows y0..y1.</summary>
    static byte[] Strip(int w, int h, int x0, int len, int y0 = 2, int y1 = 6, (byte B, byte G, byte R)? colour = null)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4) { px[i] = 20; px[i + 1] = 20; px[i + 2] = 25; px[i + 3] = 255; }
        var (b, g, r) = colour ?? ((byte)30, (byte)25, (byte)170);
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x < x0 + len; x++)
            {
                var i = (y * w + x) * 4;
                px[i] = b; px[i + 1] = g; px[i + 2] = r;
            }
        return px;
    }

    [Fact]
    public void A_full_and_a_half_bar_are_measured_from_the_pixels()
    {
        Assert.Equal((10, 300), BossBar.Measure(Strip(400, 10, 10, 300), 400, 10, 400 * 4, Red));
        Assert.Equal((10, 150), BossBar.Measure(Strip(400, 10, 10, 150), 400, 10, 400 * 4, Red));
    }

    [Fact]
    public void No_bar_or_a_short_red_spell_effect_is_not_a_boss_bar()
    {
        Assert.Null(BossBar.Measure(Strip(400, 10, 0, 0), 400, 10, 400 * 4, Red));
        Assert.Null(BossBar.Measure(Strip(400, 10, 100, 40), 400, 10, 400 * 4, Red)); // 10% of the strip: an effect
        Assert.Null(BossBar.Measure(Strip(400, 10, 10, 300, colour: (30, 160, 170)), 400, 10, 400 * 4, Red)); // yellow, not health red
    }

    [Fact]
    public void A_draining_bar_gives_percent_per_second_and_time_left()
    {
        var m = new FightMeter(400);
        m.Feed(T0, (10, 300));
        m.Feed(T0.AddSeconds(5), (10, 240)); // 20% in 5 s
        var r = m.Feed(T0.AddSeconds(10), (10, 180)); // 40% in 10 s
        Assert.True(r.Active);
        Assert.Equal(60, r.Percent, 6);
        Assert.Equal(4, r.PctPerSec, 6);
        Assert.Equal(15, r.SecondsLeft!.Value, 6);
        Assert.Equal(10, r.Elapsed.TotalSeconds, 6);
    }

    [Fact]
    public void A_refilled_bar_never_reads_above_100_or_as_negative_damage()
    {
        var m = new FightMeter(400);
        m.Feed(T0, (10, 200)); // joined mid-fight: widest so far is 100%
        var r = m.Feed(T0.AddSeconds(2), (10, 300)); // new phase refills: widest grows
        Assert.Equal(100, r.Percent, 6);
        Assert.True(r.PctPerSec >= 0);
        Assert.Null(r.SecondsLeft);
    }

    [Fact]
    public void A_run_that_starts_elsewhere_is_noise_and_a_gap_ends_the_fight()
    {
        var m = new FightMeter(400);
        m.Feed(T0, (10, 300));
        var noise = m.Feed(T0.AddSeconds(1), (200, 150)); // not anchored where the bar started
        Assert.Equal(100, noise.Percent, 6);
        m.Feed(T0.AddSeconds(2), (10, 150));
        var gone = m.Feed(T0.AddSeconds(2.5), null);
        Assert.True(gone.Active); // a blink is not the end
        var ended = m.Feed(T0.AddSeconds(5.6), null);
        Assert.False(ended.Active);
        var f = Assert.Single(m.Fights);
        Assert.Equal(50, f.PercentDealt, 6);
        Assert.Equal(2, f.Seconds, 6);
        Assert.Equal(T0, f.Start);
    }

    [Fact]
    public void Only_the_last_ten_fights_are_kept()
    {
        var m = new FightMeter(400);
        for (var i = 0; i < 12; i++)
        {
            var t = T0.AddMinutes(i);
            m.Feed(t, (10, 300));
            m.Feed(t.AddSeconds(1), (10, 100));
            m.Feed(t.AddSeconds(10), null);
        }
        Assert.Equal(10, m.Fights.Count);
        Assert.Equal(T0.AddMinutes(11), m.Fights[0].Start); // newest first
    }

    // --- what the meter window shows ---

    [Fact]
    public void Meter_lines_read_plainly()
    {
        Assert.Equal("No boss bar on screen", DpsText.Live(FightReading.None));
        Assert.Equal("Boss 60% · 4.0%/s · ~15 s left · 0:10",
            DpsText.Live(new FightReading(60, 4, 15, TimeSpan.FromSeconds(10), true)));
        Assert.Equal("Boss 100% · measuring… · 0:01", DpsText.Live(new FightReading(100, 0, null, TimeSpan.FromSeconds(1), true)));
        Assert.Equal("12:00  50% in 2 s  (25.0%/s)", DpsText.Fight(new FightRecord(T0, 50, 2), TimeZoneInfo.Utc));
        Assert.Equal("Essence Drain (Hit)  3,001  75%", DpsText.Ability(new AbilityRow("Essence Drain (Hit)", 3000.5, 0.75, false)));
        Assert.Equal("Ann  Witch 47  DPS 18,401  Life 1,480  ES 620",
            DpsText.Party(new PartyRow("Ann", "Witch", 47, 18400.5, 1480, 620, null)));
        Assert.Equal("Bob  can't read this PoB code: bad", DpsText.Party(new PartyRow("Bob", "", 0, null, null, null, "can't read this PoB code: bad")));
        Assert.Equal("Cy  Monk 80  DPS not in this code  Life 3,000", DpsText.Party(new PartyRow("Cy", "Monk", 80, null, 3000, null, null)));
    }

    // --- review fixes ---

    [Fact]
    public void Once_a_fight_runs_the_last_sliver_of_the_bar_is_still_measured()
    {
        Assert.Null(BossBar.Measure(Strip(400, 10, 10, 8), 400, 10, 400 * 4, Red)); // no fight: too short to start one
        Assert.Equal((10, 8), BossBar.Measure(Strip(400, 10, 10, 8), 400, 10, 400 * 4, Red, anchor: 10));
        var m = new FightMeter(400);
        m.Feed(T0, (10, 300));
        var r = m.Feed(T0.AddSeconds(10), (10, 3)); // 1% left
        Assert.True(r.Active);
        Assert.Equal(1, r.Percent, 6);
    }

    [Fact]
    public void A_wider_red_effect_elsewhere_does_not_hide_the_bar_at_its_anchor()
    {
        var px = Strip(400, 10, 10, 60);               // the bar: 60 px at x=10, rows 2..6
        var effect = Strip(400, 10, 150, 200, 8, 9);   // a wider red effect on other rows
        for (var i = 8 * 400 * 4; i < px.Length; i++) px[i] = effect[i];
        Assert.Equal((150, 200), BossBar.Measure(px, 400, 10, 400 * 4, Red));          // no fight yet: the longest
        Assert.Equal((10, 60), BossBar.Measure(px, 400, 10, 400 * 4, Red, anchor: 10)); // in a fight: the run at the bar
    }

    [Fact]
    public void A_refilled_phase_adds_to_the_damage_instead_of_wiping_it()
    {
        var m = new FightMeter(400);
        m.Feed(T0, (10, 300));
        m.Feed(T0.AddSeconds(30), (10, 3));   // phase 1 down to 1%
        m.Feed(T0.AddSeconds(31), (10, 300)); // phase 2: full again
        var r = m.Feed(T0.AddSeconds(60), (10, 3));
        Assert.Equal(198, r.PctPerSec * 60, 0); // 99% + 99% over 60 s, not 99% in 60 s
        m.Feed(T0.AddSeconds(70), null);
        Assert.Equal(198, m.Fights[0].PercentDealt, 0);
    }

    [Fact]
    public void Pixel_jitter_is_not_counted_as_damage()
    {
        var m = new FightMeter(400);
        m.Feed(T0, (10, 300));
        for (var i = 1; i <= 20; i++) m.Feed(T0.AddSeconds(i), (10, i % 2 == 0 ? 300 : 299));
        var r = m.Feed(T0.AddSeconds(21), (10, 300));
        Assert.True(r.PctPerSec * 21 < 1); // at most one pixel's worth, never 20 of them
    }

    [Fact]
    public void A_resized_game_window_ends_the_fight_but_keeps_the_log()
    {
        var m = new FightMeter(400);
        m.Feed(T0, (10, 300));
        m.Feed(T0.AddSeconds(5), (10, 150));
        m.Resize(T0.AddSeconds(6), 600);
        Assert.Single(m.Fights);
        Assert.False(m.Feed(T0.AddSeconds(7), null).Active);
        m.Resize(T0.AddSeconds(8), 600); // same width: nothing happens
        Assert.Single(m.Fights);
    }

    [Fact]
    public void The_fight_log_version_moves_even_when_the_list_is_full()
    {
        var m = new FightMeter(400);
        var seen = new HashSet<int>();
        for (var i = 0; i < 12; i++)
        {
            var t = T0.AddMinutes(i);
            m.Feed(t, (10, 300));
            m.Feed(t.AddSeconds(1), (10, 100));
            m.Feed(t.AddSeconds(10), null);
            Assert.True(seen.Add(m.Version));
        }
    }

    [Fact]
    public void The_bar_colour_is_a_setting()
    {
        var s = new Core.Settings.AppSettings();
        Assert.Equal(BarColour.Default, s.BossBarColour);
        var path = Path.Combine(Path.GetTempPath(), $"p2a-settings-{Guid.NewGuid():N}.json");
        try
        {
            s.BossBarColour = new BarColour(90, 1.8, 2.0);
            s.Party.Add(new PartyMember("Ann", "code"));
            s.Save(path);
            var back = Core.Settings.AppSettings.Load(path);
            Assert.Equal(new BarColour(90, 1.8, 2.0), back.BossBarColour); // tunable in settings.json, and it survives a restart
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
