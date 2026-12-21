using System.Net;
using System.Text.Json.Nodes;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Guides;
using Poe2Assistant.Core.Session;

namespace Poe2Assistant.Tests;

public class PatchFeedTests
{
    static readonly string Feed = File.ReadAllText(Path.Combine("Fixtures", "poe2-patch-notes.json"));

    [Fact]
    public void Patch_notes_are_read_newest_first_with_their_text()
    {
        var t = PatchFeed.Parse(Feed);
        Assert.Equal([15409, 15301, 12865, 683], t.Select(x => x.Id));
        Assert.Equal("1.0.0c Hotfix 4", t[1].Title);
        Assert.Equal("https://pathofexile2.com/community/post/15301", t[1].Url);
        Assert.Contains("Fixed a bug where Cyclone would ignore chilled ground.\n", t[1].Text);
        Assert.StartsWith("Content Update 1.0.0", t[3].Title);
    }

    [Theory]
    [InlineData("1.0.0c Patch Notes", true)]
    [InlineData("1.0.0c Hotfix 5", true)]
    [InlineData("Content Update 1.0.0 – Path of Exile 2: Full Release", true)]
    [InlineData("1.0.0c Restart", false)]
    [InlineData("Server Maintenance", false)]
    public void Only_posts_that_change_the_game_count(string title, bool changes) => Assert.Equal(changes, PatchFeed.ChangesGame(title));

    [Fact]
    public void Forum_thread_text_stops_at_the_first_post()
    {
        var html = "<html><head><title>x</title></head><body><div class=\"content\">0.5.5h Patch Notes Fixed Cinder Spider</div>"
                 + "<div>Posted by Kieren_GGG on Nov 17, 2026</div><div>first reply text</div></body></html>";
        var text = PatchFeed.FirstPost(html);
        Assert.Contains("Fixed Cinder Spider", text);
        Assert.DoesNotContain("first reply", text);
    }
}

public class OpenAiChatModelTests
{
    static readonly JsonObject NoArgs = new() { ["type"] = "object", ["properties"] = new JsonObject() };

    static string ToolCall(string id, string name, string args) =>
        new JsonObject
        {
            ["choices"] = new JsonArray
        {
            new JsonObject
            {
                ["message"] = new JsonObject
                {
                    ["role"] = "assistant", ["content"] = "",
                    ["tool_calls"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["id"] = id, ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args },
                        },
                    },
                },
            },
        },
            ["usage"] = new JsonObject { ["total_tokens"] = 100 },
        }.ToJsonString();

    static string Answer(string text) =>
        new JsonObject
        {
            ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = text } } },
            ["usage"] = new JsonObject { ["total_tokens"] = 50 },
        }.ToJsonString();

    [Fact]
    public async Task Runs_a_tool_and_returns_the_final_answer()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, ToolCall("c1", "get_build_state", "{}")).Reply(HttpStatusCode.OK, Answer("Fireball got nerfed."));
        var called = 0;
        var tool = new AgentTool("get_build_state", "d", NoArgs, (_, _) => { called++; return Task.FromResult("Lv 47 Witch"); });
        var m = new OpenAiChatModel(fake.Client(), "http://127.0.0.1:11434/v1", "mistral-small3.2:24b", null);

        var r = await m.RunAsync("sys", "user", [tool], default);

        Assert.Equal("Fireball got nerfed.", r.Text);
        Assert.Equal(150, r.Tokens);
        Assert.Equal(1, called);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", fake.Requests[0].Request.RequestUri!.ToString());
        Assert.Null(fake.Requests[0].Request.Headers.Authorization);
        var first = JsonNode.Parse(fake.Requests[0].Body!)!;
        Assert.Equal("mistral-small3.2:24b", first["model"]!.GetValue<string>());
        Assert.Equal("get_build_state", first["tools"]![0]!["function"]!["name"]!.GetValue<string>());
        var last = JsonNode.Parse(fake.Requests[1].Body!)!["messages"]!.AsArray()[^1]!;
        Assert.Equal("tool", last["role"]!.GetValue<string>());
        Assert.Equal("c1", last["tool_call_id"]!.GetValue<string>());
        Assert.Equal("Lv 47 Witch", last["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cloud_endpoint_gets_the_key_and_counts_as_cloud()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Answer("ok"));
        var m = new OpenAiChatModel(fake.Client(), "https://openrouter.ai/api/v1/", "some/model", "sk-test");
        await m.RunAsync("sys", "user", [], default);
        Assert.Equal("Bearer sk-test", fake.Requests[0].Request.Headers.Authorization!.ToString());
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", fake.Requests[0].Request.RequestUri!.ToString());
        Assert.True(m.IsCloud);
    }

    [Fact]
    public async Task A_model_without_tool_support_says_so()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.BadRequest, """{"error":{"message":"registry.ollama.ai/library/gemma3:12b does not support tools"}}""");
        var m = new OpenAiChatModel(fake.Client(), "http://127.0.0.1:11434/v1", "gemma3:12b", null);
        var e = await Assert.ThrowsAsync<AgentException>(() => m.RunAsync("sys", "user", [new AgentTool("t", "d", NoArgs, (_, _) => Task.FromResult(""))], default));
        Assert.Contains("gemma3:12b", e.Message);
        Assert.Contains("tool", e.Message);
    }

    [Fact]
    public async Task An_offline_endpoint_says_so()
    {
        var fake = new FakeHttp().Throw(new HttpRequestException("refused"));
        var m = new OpenAiChatModel(fake.Client(), "http://127.0.0.1:11434/v1", "m", null);
        var e = await Assert.ThrowsAsync<AgentException>(() => m.RunAsync("sys", "user", [], default));
        Assert.Contains("offline", e.Message);
    }

    [Fact]
    public async Task Unknown_tools_and_bad_arguments_come_back_as_errors_to_the_model()
    {
        var fake = new FakeHttp()
            .Reply(HttpStatusCode.OK, ToolCall("c1", "format_disk", "{}"))
            .Reply(HttpStatusCode.OK, ToolCall("c2", "t", "{not json"))
            .Reply(HttpStatusCode.OK, Answer("done"));
        var m = new OpenAiChatModel(fake.Client(), "http://localhost:1234/v1", "m", null);
        await m.RunAsync("sys", "user", [new AgentTool("t", "d", NoArgs, (_, _) => Task.FromResult("ran"))], default);
        var msgs = JsonNode.Parse(fake.Requests[2].Body!)!["messages"]!.AsArray();
        var results = msgs.Where(x => x!["role"]!.GetValue<string>() == "tool").Select(x => x!["content"]!.GetValue<string>()).ToList();
        Assert.StartsWith("error", results[0]);
        Assert.StartsWith("error", results[1]);
    }

    [Fact]
    public async Task Stops_after_eight_rounds_and_asks_for_an_answer_without_tools()
    {
        var fake = new FakeHttp();
        for (var i = 0; i < OpenAiChatModel.MaxRounds; i++) fake.Reply(HttpStatusCode.OK, ToolCall("c" + i, "t", "{}"));
        var m = new OpenAiChatModel(fake.Client(), "http://localhost:1234/v1", "m", null);
        await m.RunAsync("sys", "user", [new AgentTool("t", "d", NoArgs, (_, _) => Task.FromResult("x"))], default);
        Assert.Equal(OpenAiChatModel.MaxRounds, fake.Requests.Count);
        Assert.Null(JsonNode.Parse(fake.Requests[^1].Body!)!["tools"]);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1", false)]
    [InlineData("http://localhost:1234/v1", false)]
    [InlineData("https://api.openai.com/v1", true)]
    [InlineData("not a url", true)]
    public void Loopback_endpoints_are_local(string url, bool cloud) => Assert.Equal(cloud, !AgentModels.IsLocal(url));
}

public class AgentToolsTests
{
    static AgentTool Tool(HttpClient http, string name) => AgentTools.Create(http, () => "Lv 47 Witch").Single(t => t.Name == name);

    [Theory]
    [InlineData("https://evil.example/x")]
    [InlineData("http://www.pathofexile.com/forum")]
    [InlineData("file:///c:/windows/win.ini")]
    [InlineData("https://pathofexile.com.evil.example/x")]
    public async Task Read_page_only_opens_https_pages_on_poe_sites(string url)
    {
        var fake = new FakeHttp();
        var result = await Tool(fake.Client(), "read_page").Run(new JsonObject { ["url"] = url }, default);
        Assert.Contains("not allowed", result);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Read_page_cuts_a_forum_thread_to_its_first_post()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, "<body><div>3.30.0f Patch Notes Fireball deals 10% less damage</div><div>Posted by Kieren_GGG</div><div>reply</div></body>");
        var result = await Tool(fake.Client(), "read_page").Run(new JsonObject { ["url"] = "https://www.pathofexile.com/forum/view-thread/4030000" }, default);
        Assert.Contains("10% less damage", result);
        Assert.DoesNotContain("reply", result);
    }

    [Fact]
    public async Task Read_page_reads_a_poe2_community_post_through_its_json_and_can_filter_lines()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, File.ReadAllText(Path.Combine("Fixtures", "poe2-post.json")))
                                 .Reply(HttpStatusCode.OK, File.ReadAllText(Path.Combine("Fixtures", "poe2-post.json")));
        var tool = Tool(fake.Client(), "read_page");
        var all = await tool.Run(new JsonObject { ["url"] = "https://pathofexile2.com/community/post/15301" }, default);
        Assert.Equal("https://pathofexile2.com/internal-api/community/posts/15301", fake.Requests[0].Request.RequestUri!.ToString());
        Assert.Contains("Vermin Lord", all);
        var some = await tool.Run(new JsonObject { ["url"] = "https://pathofexile2.com/community/post/15301", ["find"] = "cyclone, flask" }, default);
        Assert.Contains("chilled ground", some);
        Assert.Contains("Flask Charges", some);
        Assert.DoesNotContain("Vermin Lord", some);
    }

    [Fact]
    public async Task Patch_notes_tool_lists_the_newest_game_changes()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, File.ReadAllText(Path.Combine("Fixtures", "poe2-patch-notes.json")));
        var result = await Tool(fake.Client(), "get_patch_notes").Run([], default);
        Assert.Contains("1.0.0c Hotfix 5", result);
        Assert.Contains("community/post/15409", result);
        Assert.Equal(PatchFeed.ListUrl, fake.Requests[0].Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task Build_state_tool_returns_the_report() =>
        Assert.Equal("Lv 47 Witch", await Tool(new FakeHttp().Client(), "get_build_state").Run([], default));
}

public class UpdateMonitorTests
{
    static readonly string Forum = File.ReadAllText(Path.Combine("Fixtures", "poe2-patch-notes.json"));
    const string Trees = """[{"name":"0_5","type":"dir"},{"name":"1_0","type":"dir"},{"name":"legion","type":"dir"},{"name":"spec.lua","type":"file"}]""";

    static string ForumWith(params (int Id, string Title)[] rows)
    {
        var root = JsonNode.Parse(Forum)!;
        foreach (var r in rows)
            root["data"]!.AsArray().Add(new JsonObject
            {
                ["id"] = r.Id, ["title"] = r.Title, ["locale"] = "en_US",
                ["content"] = JsonNode.Parse($$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"{{r.Title}}: Fireball deals 10% less damage."}]}]}"""),
            });
        return root.ToJsonString();
    }

    [Fact]
    public async Task First_check_only_records_a_baseline()
    {
        var state = new AgentState();
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Forum).Reply(HttpStatusCode.OK, Trees);
        var f = await new UpdateMonitor(fake.Client(), state, "0.2.0").CheckAsync(null, null, null, default);
        Assert.Empty(f.Triggers);
        Assert.Equal(15409, state.LastPatchThread);
        Assert.Equal("1_0", state.TreeVersion);
        Assert.Equal(UpdateMonitor.TreeVersionsUrl, fake.Requests[1].Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task New_patch_notes_and_tree_data_become_triggers_but_restarts_do_not()
    {
        var state = new AgentState { LastPatchThread = 15409, TreeVersion = "1_0" };
        var fake = new FakeHttp()
            .Reply(HttpStatusCode.OK, ForumWith((16002, "1.0.1 Patch Notes"), (16001, "1.0.1 Restart")))
            .Reply(HttpStatusCode.OK, Trees.Replace("1_0", "1_1"));
        var f = await new UpdateMonitor(fake.Client(), state, "0.2.0").CheckAsync(null, null, null, default);
        var patch = Assert.Single(f.Triggers, t => t.Facts.Contains("community/post/16002"));
        Assert.Equal(TriggerKind.Patch, patch.Kind);
        Assert.Contains("1.0.1 Patch Notes", patch.Headline);
        Assert.Contains("Fireball deals 10% less damage", patch.Facts);
        Assert.Contains(f.Triggers, t => t.Kind == TriggerKind.Patch && t.Headline.Contains("1_1"));
        Assert.Equal(2, f.Triggers.Count);
        Assert.Equal(16002, state.LastPatchThread);
        Assert.Equal("1_1", state.TreeVersion);
    }

    [Fact]
    public async Task A_changed_guide_is_returned_with_what_changed()
    {
        var state = new AgentState { LastPatchThread = 15409, TreeVersion = "1_0" };
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Forum).Reply(HttpStatusCode.OK, Trees);
        var old = new Guide("Fireball", "https://pobb.in/A", [new GuideStage("Main", [1, 2], ["Fireball"], [])], "");
        var neu = old with { Stages = [new GuideStage("Main", [1, 2, 3], ["Fireball", "Firestorm"], [])] };

        var f = await new UpdateMonitor(fake.Client(), state, "0.2.0").CheckAsync(old, (src, _) => Task.FromResult(neu), null, default);

        Assert.Same(neu, f.NewGuide);
        var g = Assert.Single(f.Triggers);
        Assert.Equal(TriggerKind.Guide, g.Kind);
        Assert.Contains("Firestorm", g.Facts);
    }

    [Fact]
    public async Task An_unchanged_guide_or_a_failed_check_is_quiet()
    {
        var state = new AgentState { LastPatchThread = 15409, TreeVersion = "1_0" };
        var fake = new FakeHttp().Throw(new HttpRequestException("down")).Reply(HttpStatusCode.OK, Trees);
        var g = new Guide("Fireball", "https://pobb.in/A", [new GuideStage("Main", [1, 2], ["Fireball"], [])], "");
        var f = await new UpdateMonitor(fake.Client(), state, "0.2.0").CheckAsync(g, (_, _) => Task.FromResult(g), null, default);
        Assert.Empty(f.Triggers);
        Assert.Null(f.NewGuide);
        Assert.Contains(f.Errors, e => e.Contains("down"));
        Assert.Equal(15409, state.LastPatchThread);
    }

    [Fact]
    public async Task A_newer_release_is_offered_once()
    {
        var state = new AgentState { LastPatchThread = 15409, TreeVersion = "1_0" };
        const string release = """{"tag_name":"v0.3.0","html_url":"https://github.com/x/y/releases/tag/v0.3.0","assets":[{"name":"notes.txt","browser_download_url":"https://github.com/x/y/releases/download/v0.3.0/notes.txt"},{"name":"Poe2Assistant-Setup-0.3.0.exe","browser_download_url":"https://github.com/x/y/releases/download/v0.3.0/Poe2Assistant-Setup-0.3.0.exe"}]}""";
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Forum).Reply(HttpStatusCode.OK, Trees).Reply(HttpStatusCode.OK, release)
                                 .Reply(HttpStatusCode.OK, Forum).Reply(HttpStatusCode.OK, Trees).Reply(HttpStatusCode.OK, release);
        var mon = new UpdateMonitor(fake.Client(), state, "0.2.0");
        const string feed = "https://api.github.com/repos/x/y/releases/latest";

        var f = await mon.CheckAsync(null, null, feed, default);
        Assert.Equal("0.3.0", f.NewRelease!.Version);
        Assert.EndsWith("Setup-0.3.0.exe", f.NewRelease.InstallerUrl);
        Assert.Single(f.Triggers, t => t.Kind == TriggerKind.App);

        f = await mon.CheckAsync(null, null, feed, default);
        Assert.NotNull(f.NewRelease); // the tray item stays until installed
        Assert.DoesNotContain(f.Triggers, t => t.Kind == TriggerKind.App); // but the notice is shown once
    }

    [Theory]
    [InlineData("v0.3.0", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.1.9", "0.2.0", false)]
    [InlineData("nightly", "0.2.0", false)]
    public void Release_tags_compare_as_versions(string tag, string current, bool newer) => Assert.Equal(newer, UpdateMonitor.IsNewer(tag, current));
}

public class GuideDiffTests
{
    [Fact]
    public void Lists_passive_and_gem_changes_per_stage()
    {
        var a = new Guide("G", null, [new GuideStage("Main", [1, 2, 3], ["Fireball", "Blink"], []), new GuideStage("Old", [1], [], [])], "");
        var b = a with { Stages = [new GuideStage("Main", [1, 2, 4, 5], ["Fireball", "Firestorm"], []), new GuideStage("New", [1], [], [])] };
        var d = GuideDiff.Describe(a, b)!;
        Assert.Contains("Main: +2 / -1 passives", d);
        Assert.Contains("gems added: Firestorm", d);
        Assert.Contains("gems removed: Blink", d);
        Assert.Contains("new stage: New", d);
        Assert.Contains("stage removed: Old", d);
        Assert.Null(GuideDiff.Describe(a, a with { Notes = "different notes only" }));
    }
}

public class CharacterWatchTests
{
    [Fact]
    public void Reports_milestones_new_builds_and_stage_changes_after_a_baseline()
    {
        var w = new CharacterWatch();
        Assert.Null(w.Check(47, "codeA", "Campaign"));
        Assert.Null(w.Check(48, "codeA", "Campaign"));
        Assert.Equal("reached level 50", w.Check(50, "codeA", "Campaign"));
        Assert.Equal("loaded a new PoB code", w.Check(50, "codeB", "Campaign"));
        Assert.Equal("moved to guide stage \"Mapping\"", w.Check(50, "codeB", "Mapping"));
        Assert.Null(w.Check(50, "codeB", "Mapping"));
        Assert.Null(w.Check(null, "codeB", "Mapping"));
    }

    [Fact]
    public void Values_that_appear_while_the_app_loads_are_not_changes()
    {
        var w = new CharacterWatch();
        Assert.Null(w.Check(null, null, null));
        Assert.Null(w.Check(47, "codeA", "Campaign")); // saved PoB and guide finish loading after start
        Assert.Equal("loaded a new PoB code", w.Check(47, "codeB", "Campaign"));
    }
}

public class UpdateAgentTests
{
    sealed class FakeModel(string reply, bool cloud = false) : IAgentModel
    {
        public int Calls;
        public string? LastUser;
        public string Name => "fake";
        public bool IsCloud => cloud;
        public Task<AgentResult> RunAsync(string system, string user, IReadOnlyList<AgentTool> tools, CancellationToken ct)
        {
            Calls++;
            LastUser = user;
            return reply == "throw" ? throw new AgentException("model x can't use tools") : Task.FromResult(new AgentResult(reply, 1000, 0m));
        }
    }

    static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static readonly AgentTrigger Patch = new(TriggerKind.Patch, "New PoE2 patch: 1.0.1 Patch Notes", "https://www.pathofexile.com/forum/view-thread/4030002");
    static readonly AgentTrigger Levelled = new(TriggerKind.Character, "Character: reached level 50", "reached level 50");

    [Fact]
    public async Task A_model_note_about_a_patch_ends_with_the_patch_link_so_the_player_can_check_it()
    {
        var linked = Patch with { Link = "https://pathofexile2.com/community/post/15301" };
        var n = await new UpdateAgent(new FakeModel("Cyclone changed\nCyclone now ignores chilled ground"), [], new AgentState(), 300_000).RunAsync(linked, Now, default);
        Assert.EndsWith("\nPatch notes: https://pathofexile2.com/community/post/15301", n!.Body);
    }

    [Fact]
    public async Task Without_a_model_updates_are_plain_notices_and_character_runs_are_skipped()
    {
        var agent = new UpdateAgent(null, [], new AgentState(), 300_000);
        var n = await agent.RunAsync(Patch, Now, default);
        Assert.Equal(Patch.Headline, n!.Headline);
        Assert.Null(await agent.RunAsync(Levelled, Now, default));
    }

    [Fact]
    public async Task The_first_line_is_the_headline_and_notes_are_kept()
    {
        var state = new AgentState();
        var model = new FakeModel("Fireball lost 10% damage\nRe-check your DPS in PoB.");
        var n = await new UpdateAgent(model, [], state, 300_000).RunAsync(Patch, Now, default);
        Assert.Equal("Fireball lost 10% damage", n!.Headline);
        Assert.Equal("Re-check your DPS in PoB.", n.Body);
        Assert.Contains("4030002", model.LastUser);
        Assert.Same(n, Assert.Single(state.Notes));
    }

    [Fact]
    public async Task The_prompt_carries_the_build_so_the_model_cannot_skip_it()
    {
        var model = new FakeModel("x");
        await new UpdateAgent(model, [], new AgentState(), 300_000, () => "Lv 47 Witch, Fireball").RunAsync(Patch, Now, default);
        Assert.Contains("Lv 47 Witch, Fireball", model.LastUser);
    }

    [Fact]
    public async Task No_impact_is_kept_quiet()
    {
        var state = new AgentState();
        Assert.Null(await new UpdateAgent(new FakeModel("NO_IMPACT"), [], state, 300_000).RunAsync(Patch, Now, default));
        Assert.Empty(state.Notes);
    }

    [Fact]
    public async Task Cloud_models_stop_when_the_daily_token_budget_is_spent()
    {
        var state = new AgentState();
        state.AddTokens(Now, 300_000);
        var model = new FakeModel("x", cloud: true);
        var agent = new UpdateAgent(model, [], state, 300_000);
        var n = await agent.RunAsync(Patch, Now, default);
        Assert.Equal(0, model.Calls);
        Assert.Equal(Patch.Headline, n!.Headline); // still told, just not explained
        Assert.Contains("budget", agent.Status);
        Assert.Equal(0, state.TokensUsed(Now.AddDays(1)));
    }

    [Fact]
    public async Task Cloud_tokens_are_counted_and_local_ones_are_not()
    {
        var state = new AgentState();
        await new UpdateAgent(new FakeModel("a", cloud: false), [], state, 300_000).RunAsync(Patch, Now, default);
        Assert.Equal(0, state.TokensUsed(Now));
        await new UpdateAgent(new FakeModel("a", cloud: true), [], state, 300_000).RunAsync(Patch, Now, default);
        Assert.Equal(1000, state.TokensUsed(Now));
    }

    [Fact]
    public async Task A_failing_model_sets_the_status_and_falls_back_to_the_notice()
    {
        var agent = new UpdateAgent(new FakeModel("throw"), [], new AgentState(), 300_000);
        var n = await agent.RunAsync(Patch, Now, default);
        Assert.Equal(Patch.Headline, n!.Headline);
        Assert.Contains("can't use tools", agent.Status);
    }

    [Fact]
    public async Task Only_the_last_ten_notes_are_kept()
    {
        var state = new AgentState();
        var agent = new UpdateAgent(null, [], state, 300_000);
        for (var i = 0; i < 12; i++) await agent.RunAsync(Patch with { Headline = "n" + i }, Now, default);
        Assert.Equal(10, state.Notes.Count);
        Assert.Equal("n11", state.Notes[^1].Headline);
    }

    [Fact]
    public void State_survives_a_save_and_a_corrupt_file_starts_clean()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(dir, "agent-state.json");
        var s = new AgentState { LastPatchThread = 5, TreeVersion = "1_0" };
        s.Notes.Add(new AgentNote(TriggerKind.Guide, "h", "b", Now));
        s.Save(path);
        var back = AgentState.Load(path);
        Assert.Equal(5, back.LastPatchThread);
        Assert.Equal("h", back.Notes.Single().Headline);

        File.WriteAllText(path, "{not json");
        Assert.Null(AgentState.Load(path).LastPatchThread);
        Assert.True(File.Exists(path + ".bad"));
    }
}

public class OllamaModelsTests
{
    [Fact]
    public async Task Lists_only_installed_models_that_can_use_tools()
    {
        var fake = new FakeHttp()
            .Reply(HttpStatusCode.OK, """{"models":[{"name":"gemma3:12b"},{"name":"mistral-small3.2:24b"}]}""")
            .Reply(HttpStatusCode.OK, """{"capabilities":["completion","vision"]}""")
            .Reply(HttpStatusCode.OK, """{"capabilities":["completion","tools"]}""");
        var models = await OllamaModels.ToolCapableAsync(fake.Client(), "http://127.0.0.1:11434/v1", default);
        Assert.Equal(["mistral-small3.2:24b"], models);
        Assert.Equal("http://127.0.0.1:11434/api/tags", fake.Requests[0].Request.RequestUri!.ToString());
        Assert.Equal("http://127.0.0.1:11434/api/show", fake.Requests[1].Request.RequestUri!.ToString());
    }
}

public class AgentReportTests
{
    [Fact]
    public void Report_lists_agent_updates_newest_first()
    {
        var at = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var notes = new[] { new AgentNote(TriggerKind.Patch, "old one", "", at), new AgentNote(TriggerKind.Guide, "Guide changed", "Firestorm added", at.AddHours(1)) };
        var state = new OverlayState("Lv 47 Witch", [], [], [], null, "", [], null, null, 0m);
        var text = ReportText.Build(state, new SessionTracker(at, null), notes);
        var i = text.IndexOf("AGENT UPDATES", StringComparison.Ordinal);
        Assert.True(i >= 0);
        Assert.True(text.IndexOf("Guide changed", i, StringComparison.Ordinal) < text.IndexOf("old one", i, StringComparison.Ordinal));
        Assert.Contains("Firestorm added", text);
    }
}

public class AgentSettingsTests
{
    [Fact]
    public void The_agent_is_off_until_the_player_picks_a_model_and_old_settings_still_load()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, """{"CharacterName":"Zed"}""");
        var s = Poe2Assistant.Core.Settings.AppSettings.Load(path);
        Assert.Equal(Poe2Assistant.Core.Settings.AgentProvider.Off, s.AgentProvider);
        Assert.Equal(300_000, s.AgentDailyTokens);
        Assert.Null(s.UpdateFeedUrl);
        Assert.Equal("http://127.0.0.1:11434/v1", s.AgentBaseUrl);
    }

    [Fact]
    public void Report_shows_the_agent_status_even_without_notes()
    {
        var at = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var state = new OverlayState("Lv 47 Witch", [], [], [], null, "", [], null, null, 0m);
        var text = ReportText.Build(state, new SessionTracker(at, null), [], "Agent: gemma3:12b can't use tools");
        Assert.Contains("AGENT UPDATES", text);
        Assert.Contains("gemma3:12b can't use tools", text);
    }
}
