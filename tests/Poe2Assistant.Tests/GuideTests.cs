using System.Net;
using Poe2Assistant.Core.Guides;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class GuideSourcesTests
{
    [Theory]
    [InlineData("https://maxroll.gg/poe2/pob/xyz", "https://maxroll.gg/poe2/api/pob/xyz")]
    [InlineData("https://pob.codes/b/AbC_1", "https://api.pob.codes/AbC_1/raw")]
    [InlineData("https://pobb.in/Ab-9", "https://pobb.in/pob/Ab-9")]
    [InlineData("https://poe.ninja/poe2/pob/1a2b", "https://poe.ninja/poe2/pob/raw/1a2b")]
    [InlineData("https://poe2db.tw/pob/77", "https://poe2db.tw/pob/77/raw")]
    [InlineData("https://pastebin.com/Qw3r", "https://pastebin.com/raw/Qw3r")]
    [InlineData("https://rentry.co/build1", "https://rentry.co/paste/build1/raw")]
    [InlineData("https://maxroll.gg/poe2/planner/2c1df0yv", "https://planners.maxroll.gg/profiles/poe2/2c1df0yv")]
    [InlineData("https://maxroll.gg/poe2/planner/2c1df0yv#3", "https://planners.maxroll.gg/profiles/poe2/2c1df0yv")]
    public void Raw_url_follows_pob_build_site_table(string link, string raw) =>
        Assert.Equal(raw, GuideSources.RawUrl(link));

    [Fact]
    public void Other_pages_have_no_raw_url() => Assert.Null(GuideSources.RawUrl("https://maxroll.gg/poe2/build-guides/fireball"));

    [Fact]
    public void Find_links_returns_supported_links_once_each_in_page_order()
    {
        var html = """<a href="https://pobb.in/A1">x</a> "https://maxroll.gg/poe2/planner/p9" https://pobb.in/A1 https://example.com/x""";
        Assert.Equal(["https://pobb.in/A1", "https://maxroll.gg/poe2/planner/p9"], GuideSources.FindLinks(html));
    }

    [Fact]
    public void Html_to_text_drops_scripts_tags_and_decodes_entities()
    {
        var html = "<html><head><style>p{}</style><script>var x=1;</script></head><body><h1>Fire &amp; Ice</h1>\n<p>Cap   resists</p></body></html>";
        Assert.Equal("Fire & Ice Cap resists", GuideSources.HtmlToText(html));
    }
}

public class MaxrollPlannerTests
{
    static Guide Parse() => MaxrollPlanner.Parse(TestCodes.Fixture("guide-maxroll.json"), "https://maxroll.gg/poe2/planner/abc123");

    [Fact]
    public void Profiles_become_stages_with_nodes_in_guide_order()
    {
        var g = Parse();
        Assert.Equal("Fireball Witch", g.Title);
        Assert.Equal(["Campaign", "Endgame"], g.Stages.Select(s => s.Name));
        Assert.Equal([2, 3], g.Stages[0].Nodes);                // the removed node 6 is gone
        Assert.Equal([2, 3, 4, 5, 8, 9], g.Stages[1].Nodes);    // active variant; weapon-set point kept in order
    }

    [Fact]
    public void Gems_come_from_the_active_step_with_readable_names()
    {
        var g = Parse();
        Assert.Equal(["Fireball", "Controlled Destruction II"], g.Stages[1].Gems); // PlayerDefault attacks are dropped
    }

    [Fact]
    public void Gear_and_notes_are_read()
    {
        var g = Parse();
        Assert.Contains(new GuideItem("Body Armour", "Unique", null), g.Stages[1].Items);
        Assert.Contains(new GuideItem("Ring 2", "Rare", null), g.Stages[1].Items);
        Assert.Contains("Stack life and cap resistances before maps.", g.Notes);
        Assert.Contains("Use Fireball on packs.", g.Notes);
    }

    [Fact]
    public void Not_a_planner_throws_guide_exception() =>
        Assert.Throws<GuideException>(() => MaxrollPlanner.Parse("{\"message\":\"Not Found\"}", null));

    [Fact]
    public void A_planner_with_a_broken_number_is_reported_not_thrown()
    {
        var broken = System.Text.Json.JsonSerializer.Serialize(new { data = """{"profiles":[{"passives":{"variants":[{"history":[{"id":5,"set":1.5}]}]}}]}""" });
        Assert.Throws<GuideException>(() => MaxrollPlanner.Parse(broken, null));
    }
}

public class PobStagesTests
{
    [Fact]
    public void Every_tree_spec_is_a_stage_named_by_its_title()
    {
        var stages = PobCode.DecodeStages(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")));
        Assert.Equal(["Old", "Main"], stages.Select(s => s.Name));
        Assert.Equal([54447, 4, 16, 30, 11578], stages[1].Nodes);
        Assert.Equal(["Blink", "Fireball", "Fire Infusion"], stages[1].Gems);
        Assert.Contains(new GuideItem("Body Armour", "Rare", "Doom Shell"), stages[1].Items);
    }
}

public class GuideCompareTests
{
    static readonly PassiveTree Tree = PassiveTree.Load(File.OpenRead(Path.Combine("Fixtures", "tree-mini.json")));

    static BuildSnapshot Build(int[] nodes, string[]? gems = null, EquippedItem[]? items = null) => new(
        10, "Witch", "Blood Mage", "0_4", nodes.ToHashSet(), new Dictionary<string, double>(), items ?? [],
        [new SkillGroup("Main", true, true, gems ?? [])], "fp");

    static GuideStage Stage(string name, int[] nodes, string[]? gems = null, GuideItem[]? items = null) =>
        new(name, nodes, gems ?? [], items ?? []);

    static Guide G(params GuideStage[] stages) => new("Guide", null, stages, "");

    [Fact]
    public void Next_nodes_follow_guide_order_but_only_when_reachable()
    {
        var p = GuideCompare.Compare(Build([1, 2]), G(Stage("End", [5, 4, 3, 8, 9])), Tree, null);
        Assert.Equal([3, 4, 5], p.NextNodes.Select(n => n.Id)); // 5 and 4 aren't connected until 3 is taken
        Assert.Equal(5, p.NodesToGo);
        Assert.Equal("End", p.Stage);
    }

    [Fact]
    public void Stage_is_first_with_more_nodes_than_allocated_else_last_unless_pinned()
    {
        var g = G(Stage("Early", [1, 2]), Stage("Late", [1, 2, 3, 4, 5, 8]));
        Assert.Equal("Late", GuideCompare.Compare(Build([1, 2, 3]), g, Tree, null).Stage);
        Assert.Equal("Early", GuideCompare.Compare(Build([1]), g, Tree, null).Stage);
        Assert.Equal("Late", GuideCompare.Compare(Build([1, 2, 3, 4, 5, 8, 9]), g, Tree, null).Stage);
        Assert.Equal("Early", GuideCompare.Compare(Build([1, 2, 3]), g, Tree, "early").Stage);
    }

    [Fact]
    public void Off_guide_nodes_missing_gems_and_gear_gaps_are_reported()
    {
        var b = Build([1, 2, 6], ["fireball"], [new EquippedItem("Body Armour", "Rarity: RARE\nDoom Shell\nSilk Robe")]);
        var stage = Stage("End", [2, 3], ["Fireball", "Controlled Destruction II"],
            [new GuideItem("Body Armour", "Unique", "Ghostwrithe"), new GuideItem("Gloves", "Rare", null), new GuideItem("Amulet", "Unique", null)]);
        var p = GuideCompare.Compare(b, G(stage), Tree, null);
        Assert.Equal(1, p.OffGuideNodes); // node 6; the class start (1) doesn't count
        Assert.Equal(["Controlled Destruction II"], p.MissingGems);
        Assert.Equal(["Body Armour: guide uses Ghostwrithe", "Gloves: empty", "Amulet: empty (guide uses a unique)"], p.GearNotes);
    }

    [Fact]
    public void Path_is_every_guide_node_in_take_order_and_off_guide_nodes_are_named()
    {
        var p = GuideCompare.Compare(Build([1, 2, 10]), G(Stage("End", [5, 4, 3, 2, 1, 9, 9])), Tree, null);
        Assert.Equal([3, 4, 5], p.Path); // each in guide order once it touches what is taken
        Assert.Equal([9], p.Unreached); // Sanguimancy hangs off Blood Mage, which the guide never takes
        Assert.Equal([10], p.OffGuide); // the class start (1) doesn't count
        Assert.Equal((2, 6), (p.Taken, p.Total)); // repeated nodes count once
        Assert.Equal(4, p.NodesToGo); // here too: 5, 4, 3 and 9, as the bar counts them
    }

    [Fact]
    public void Guide_without_stages_has_no_progress() =>
        Assert.Null(GuideCompare.Compare(Build([1]), G(), Tree, null).Stage);
}

public class GuideLoaderTests
{
    static readonly string Code = TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"));

    [Fact]
    public async Task Pob_site_link_downloads_the_raw_code()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, Code);
        var g = await new GuideLoader(http.Client()).LoadAsync("  https://pobb.in/Ab-9 ", default);
        Assert.Equal("https://pobb.in/pob/Ab-9", http.Requests[0].Request.RequestUri!.ToString());
        Assert.Equal(["Old", "Main"], g.Stages.Select(s => s.Name));
        Assert.Equal("https://pobb.in/Ab-9", g.Source);
    }

    [Fact]
    public async Task Planner_link_reads_maxroll_json()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, TestCodes.Fixture("guide-maxroll.json"));
        var g = await new GuideLoader(http.Client()).LoadAsync("https://maxroll.gg/poe2/planner/abc123", default);
        Assert.Equal("Fireball Witch", g.Title);
        Assert.Equal(2, g.Stages.Count);
    }

    [Fact]
    public async Task Guide_page_follows_its_links_and_keeps_its_text()
    {
        var page = "<html><title>Fireball Guide</title><body><p>Take Heart of Flame early.</p><a href=\"https://pobb.in/X1\">PoB</a></body></html>";
        var http = new FakeHttp().Reply(HttpStatusCode.OK, page).Reply(HttpStatusCode.OK, Code);
        var g = await new GuideLoader(http.Client()).LoadAsync("https://site.example/fireball", default);
        Assert.Equal("https://pobb.in/pob/X1", http.Requests[1].Request.RequestUri!.ToString());
        Assert.Equal(2, g.Stages.Count);
        Assert.Contains("Take Heart of Flame early.", g.Notes);
        Assert.Equal("Fireball Guide", g.Title);
    }

    [Fact]
    public async Task Plain_text_is_kept_as_notes_without_requests()
    {
        var http = new FakeHttp();
        var g = await new GuideLoader(http.Client()).LoadAsync("Level with Fireball, swap to Firestorm at 30.", default);
        Assert.Empty(http.Requests);
        Assert.Empty(g.Stages);
        Assert.Equal("Level with Fireball, swap to Firestorm at 30.", g.Notes);
    }

    [Fact]
    public async Task Pasted_pob_code_needs_no_request()
    {
        var http = new FakeHttp();
        var g = await new GuideLoader(http.Client()).LoadAsync(Code, default);
        Assert.Empty(http.Requests);
        Assert.Equal(2, g.Stages.Count);
    }

    [Fact]
    public async Task Failed_download_says_what_failed()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.NotFound, "nope");
        var e = await Assert.ThrowsAsync<GuideException>(() => new GuideLoader(http.Client()).LoadAsync("https://pobb.in/gone", default));
        Assert.Contains("404", e.Message);
    }

    [Fact]
    public async Task Empty_page_is_an_error()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "<html><script>app()</script></html>");
        await Assert.ThrowsAsync<GuideException>(() => new GuideLoader(http.Client()).LoadAsync("https://site.example/empty", default));
    }
}

public class GuideStoreTests
{
    [Fact]
    public async Task Saved_guide_loads_back_with_dropped_text_files_added()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p2a-guide-" + Guid.NewGuid().ToString("N"));
        try
        {
            var g = new Guide("Fireball", "https://pobb.in/A", [new GuideStage("Main", [1, 2], ["Fireball"], [new GuideItem("Gloves", "Rare", null)])], "Cap res.");
            GuideStore.Save(g, dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "my notes.md"), "Swap to Firestorm at 30.");
            var back = await GuideStore.LoadAsync(dir, new GuideLoader(new FakeHttp().Client()), default);
            Assert.Equal("Fireball", back!.Title);
            Assert.Equal([1, 2], back.Stages[0].Nodes);
            Assert.Contains("Cap res.", back.Notes);
            Assert.Contains("Swap to Firestorm at 30.", back.Notes);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Empty_folder_has_no_guide()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p2a-none-" + Guid.NewGuid().ToString("N"));
        Assert.Null(await GuideStore.LoadAsync(dir, new GuideLoader(new FakeHttp().Client()), default));
    }
}
