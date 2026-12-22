using System.Net;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Ggg;
using Poe2Assistant.Core.Logs;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

/// <summary>Knowing the played character without typing it, and tips during play (spec 2026-12-21).</summary>
public class CharacterDetectionTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    const string H = "2026/12/16 22:37:38 781754156 775ae813 [INFO Client 42364] ";

    // ---- zones: PoE2 logs "[SCENE] Set Source [X]", never "You have entered X." ----

    [Fact]
    public void Scene_line_is_a_zone() =>
        Assert.Equal("The Riverbank", Assert.IsType<ZoneEntered>(ClientLogParser.Parse(H + "[SCENE] Set Source [The Riverbank]")).Zone);

    [Theory]
    [InlineData("[SCENE] Set Source [(null)]")]
    [InlineData("[SCENE] Set Source [(unknown)]")]
    public void Placeholder_scenes_are_not_zones(string msg) => Assert.Null(ClientLogParser.Parse(H + msg));

    [Fact]
    public void The_same_zone_logged_twice_is_one_event()
    {
        var local = new FakeAdvisor();
        var e = new AssistantEngine(local, null, NoTree, new SessionTracker(T0, null), null);
        var z = ClientLogParser.Parse(H + "[SCENE] Set Source [The Riverbank]")!;
        e.OnLogEvent(z, T0);
        e.OnLogEvent(z, T0.AddSeconds(1));
        Assert.Contains("The Riverbank", e.Snapshot(T0).Header);
        Assert.Single(local.Requests); // no build yet, still one tip for the one zone
    }

    // ---- the detector ----

    [Fact]
    public void With_nothing_remembered_the_first_level_up_claims()
    {
        var d = new CharacterDetector(null);
        Assert.True(d.OnLevelUp("WolfieVT"));
        Assert.Equal("WolfieVT", d.Current);
    }

    [Fact]
    public void A_new_name_takes_over_at_its_second_level_up()
    {
        var d = new CharacterDetector("WolfieVT");
        Assert.False(d.OnLevelUp("NewAlt"));
        Assert.Equal("WolfieVT", d.Current);
        Assert.True(d.OnLevelUp("NewAlt"));
        Assert.Equal("NewAlt", d.Current);
    }

    [Fact]
    public void In_a_party_the_one_levelling_most_stays()
    {
        var d = new CharacterDetector(null);
        foreach (var n in new[] { "Me", "Mate", "Me", "Mate", "Me" }) d.OnLevelUp(n);
        Assert.Equal("Me", d.Current);
        d.OnLevelUp("Mate"); // 3 each: a tie keeps the current one
        Assert.Equal("Me", d.Current);
    }

    [Fact]
    public void Names_compare_without_case_and_a_new_game_resets_counts()
    {
        var d = new CharacterDetector("Me");
        Assert.False(d.OnLevelUp("ME"));
        d.OnLevelUp("Mate");
        d.GameStarted();
        Assert.False(d.OnLevelUp("Mate")); // its earlier level-up no longer counts
        Assert.Equal("Me", d.Current);
    }

    [Fact]
    public void Ggg_current_character_wins_at_once()
    {
        var d = new CharacterDetector("Me");
        Assert.True(d.OnApiCurrent("Other"));
        Assert.Equal("Other", d.Current);
        Assert.False(d.OnApiCurrent("other"));
    }

    // ---- settings ----

    [Fact]
    public void Typed_name_wins_over_the_detected_one()
    {
        var s = new AppSettings { DetectedCharacter = "WolfieVT" };
        Assert.Equal("WolfieVT", s.ActiveCharacter);
        s.CharacterName = "Typed";
        Assert.Equal("Typed", s.ActiveCharacter);
    }

    [Fact]
    public void Pob_codes_are_kept_per_character_with_the_old_single_code_as_a_one_time_fallback()
    {
        var s = new AppSettings { LastPobCode = "old" };
        Assert.Equal("old", s.PobFor("Anyone")); // nothing stored per character yet: the code from before this version
        s.SetPob("WolfieVT", "wolf");
        Assert.Equal("wolf", s.PobFor("wolfievt"));
        Assert.Equal("wolf", s.LastPobCode);
        Assert.Null(s.PobFor("NewAlt")); // never another character's build
    }

    [Fact]
    public void Detected_name_and_pob_codes_survive_a_restart_and_active_is_not_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings { DetectedCharacter = "WolfieVT" };
            s.SetPob("WolfieVT", "wolf");
            s.Save(path);
            Assert.DoesNotContain("ActiveCharacter", File.ReadAllText(path));
            var back = AppSettings.Load(path);
            Assert.Equal("WolfieVT", back.ActiveCharacter);
            Assert.Equal("wolf", back.PobFor("WolfieVT"));
        }
        finally { File.Delete(path); }
    }

    // ---- GGG: List Characters marks one "current" ----

    [Fact]
    public async Task Ggg_current_character_comes_from_list_characters()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK,
            """{"characters":[{"name":"Old","class":"Monk","level":12},{"name":"WolfieVT","class":"Infernalist","level":51,"current":true}]}""");
        var name = await new GggApiClient(http.Client(), "cid", "1.0.0", "me@example.invalid").CurrentCharacterAsync("at1", default);
        Assert.Equal("WolfieVT", name);
        var req = http.Requests[0].Request;
        Assert.Equal("https://api.pathofexile.com/character/poe2", req.RequestUri!.AbsoluteUri);
        Assert.Equal("OAuth cid/1.0.0 (contact: me@example.invalid)", string.Join(" ", req.Headers.GetValues("User-Agent")));
    }

    [Fact]
    public async Task No_current_character_is_null_and_a_401_asks_to_sign_in()
    {
        var api = new GggApiClient(new FakeHttp().Reply(HttpStatusCode.OK, """{"characters":[{"name":"Old"}]}""").Client(), "c", "1", "x");
        Assert.Null(await api.CurrentCharacterAsync("at", default));
        var denied = new GggApiClient(new FakeHttp().Reply(HttpStatusCode.Unauthorized, "").Client(), "c", "1", "x");
        await Assert.ThrowsAsync<ApiAuthException>(() => denied.CurrentCharacterAsync("at", default));
    }

    // ---- the engine: tips without a PoB code, header names a detected character ----

    [Fact]
    public async Task A_level_up_without_a_pob_code_still_gets_a_rough_tip()
    {
        var local = new FakeAdvisor();
        var e = new AssistantEngine(local, null, NoTree, new SessionTracker(T0, "WolfieVT"), "WolfieVT");
        e.OnLogEvent(ClientLogParser.Parse(H + ": WolfieVT (Infernalist) is now level 52")!, T0);
        await e.WhenIdle();
        Assert.Null(Assert.Single(local.Requests).Build);
        Assert.Equal("Step 1 (rough: no PoB)", e.Snapshot(T0).AiLine);
    }

    [Fact]
    public void Header_names_a_detected_character()
    {
        var e = new AssistantEngine(new FakeAdvisor(), null, NoTree, new SessionTracker(T0, "WolfieVT"), "WolfieVT") { CharacterDetected = true };
        Assert.StartsWith("WolfieVT (detected) · Lv", e.Snapshot(T0).Header);
    }

    [Fact]
    public async Task Switching_character_forgets_everything_of_the_previous_one()
    {
        var local = new FakeAdvisor();
        var e = new AssistantEngine(local, null, NoTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        await e.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default);
        e.OnLogEvent(ClientLogParser.Parse(H + ": Kaelis (Witch) is now level 52")!, T0);
        await e.WhenIdle();
        e.SwitchCharacter(local, new SessionTracker(T0, "WolfieVT"), "WolfieVT");
        Assert.Null(e.Build);
        Assert.Null(e.Tree);
        Assert.Null(e.Api);
        var s = e.Sample(T0, "interval");
        Assert.Null(s.Level);
        Assert.Null(s.Life);
        Assert.Null(e.Snapshot(T0).AiLine); // the old character's tip is gone
        Assert.Contains(e.Snapshot(T0).Warnings, w => w.StartsWith("Paste a PoB code"));
    }

    [Fact]
    public async Task A_pob_load_that_finishes_after_a_switch_is_dropped()
    {
        var gate = new TaskCompletionSource();
        var e = new AssistantEngine(new FakeAdvisor(), null, async (_, _) => { await gate.Task; throw new IOException("no tree"); },
            new SessionTracker(T0, "Kaelis"), "Kaelis");
        var load = e.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default);
        e.SwitchCharacter(new FakeAdvisor(), new SessionTracker(T0, "WolfieVT"), "WolfieVT");
        gate.SetResult();
        Assert.False(await load);
        Assert.Null(e.Build);
    }

    // ---- Path of Building's saved builds become fresh codes ----

    [Fact]
    public void A_saved_pob_build_becomes_an_export_code()
    {
        var b = PobCode.Decode(PobCode.FromXml(TestCodes.Fixture("pob-witch.xml")));
        Assert.Equal(47, b.Level);
        Assert.Equal("Blood Mage", b.AscendancyName);
        Assert.Throws<PobCodeException>(() => PobCode.FromXml("<Settings/>"));
        Assert.Throws<PobCodeException>(() => PobCode.FromXml("not xml"));
    }

    [Fact]
    public void The_newest_build_of_the_played_class_is_picked_and_never_another_class()
    {
        var dir = Directory.CreateTempSubdirectory("p2a-pob").FullName;
        try
        {
            string Save(string name, string cls, string asc, int minutesAgo)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllText(p, $"<PathOfBuilding2><Build level=\"10\" className=\"{cls}\" ascendClassName=\"{asc}\"/></PathOfBuilding2>");
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-minutesAgo));
                return p;
            }
            var witch = Save("witch.xml", "Witch", "Infernalist", 1);
            var monk = Save("monk.xml", "Monk", "Invoker", 5);
            File.WriteAllText(Path.Combine(dir, "half.xml"), "<PathOf"); // being written by PoB right now
            Assert.Equal(monk, PobBuildFolder.Pick(dir, "Monk"));
            Assert.Equal(witch, PobBuildFolder.Pick(dir, "infernalist"));
            Assert.Null(PobBuildFolder.Pick(dir, "Ranger"));
            Assert.Null(PobBuildFolder.Pick(Path.Combine(dir, "missing"), "Witch"));
            Assert.Null(PobBuildFolder.Pick(dir, null)); // class unknown: could be anyone's build
            var settings = Save("Settings.xml", "Witch", "Infernalist", 0); // PoB's own settings (its sign-in tokens): never read
            var dtd = Path.Combine(dir, "dtd.xml");
            File.WriteAllText(dtd, "<!DOCTYPE x [<!ENTITY a \"aaaa\">]><PathOfBuilding2><Build className=\"Witch\"/></PathOfBuilding2>");
            Assert.Equal(witch, PobBuildFolder.Pick(dir, "Witch"));
            Assert.True(File.Exists(settings));
        }
        finally { Directory.Delete(dir, true); }
    }

    static Task<(PassiveTree, string?)> NoTree(string version, CancellationToken ct) => throw new IOException("no tree in this test");
}
