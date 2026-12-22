using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Tests;

/// <summary>Lighter AI while PoE2 is being played (owner request 2026-12-20).</summary>
public class PerformanceTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void While_playing_the_local_model_is_the_light_one_with_a_small_context_that_unloads_at_once()
    {
        var s = new AppSettings();
        Assert.Equal(new LocalProfile("llama3.2", 8192, "0"), PlayMode.Local(s, playing: true));
        Assert.Equal(new LocalProfile("gemma3:12b", 16384, "5m"), PlayMode.Local(s, playing: false));
        Assert.Equal(PlayMode.PlayingInterval, PlayMode.LocalInterval(s, playing: true));
        Assert.Equal(PlayMode.NormalInterval, PlayMode.LocalInterval(s, playing: false));
    }

    [Fact]
    public void Turning_the_setting_off_keeps_the_normal_model_while_playing()
    {
        var s = new AppSettings { LightAiWhilePlaying = false };
        Assert.Equal(PlayMode.Local(s, playing: false), PlayMode.Local(s, playing: true));
        Assert.Equal(PlayMode.NormalInterval, PlayMode.LocalInterval(s, playing: true));
    }

    [Fact]
    public void A_blank_in_game_model_keeps_the_main_model_but_still_shrinks_and_unloads()
    {
        var s = new AppSettings { InGameOllamaModel = " " };
        Assert.Equal(new LocalProfile("gemma3:12b", 8192, "0"), PlayMode.Local(s, playing: true));
    }

    static string Reply() => JsonSerializer.Serialize(new { message = new { role = "assistant", content = """{"summary":"ok","nodePicks":[],"nextSteps":["a"],"gearPriorities":[]}""" } });

    [Fact]
    public async Task The_local_advisor_uses_the_current_profile_on_every_call()
    {
        var playing = false;
        var http = new FakeHttp().Reply(HttpStatusCode.OK, Reply()).Reply(HttpStatusCode.OK, Reply());
        var advisor = new OllamaAdvisor(http.Client(), () => PlayMode.Local(new AppSettings(), playing));

        await advisor.AdviseAsync(AdviceTests.Request(), default);
        playing = true;
        await advisor.AdviseAsync(AdviceTests.Request(), default);

        var normal = JsonNode.Parse(http.Requests[0].Body!)!;
        var light = JsonNode.Parse(http.Requests[1].Body!)!;
        Assert.Equal("gemma3:12b", normal["model"]!.GetValue<string>());
        Assert.Equal(16384, normal["options"]!["num_ctx"]!.GetValue<int>());
        Assert.Equal("llama3.2", light["model"]!.GetValue<string>());
        Assert.Equal(8192, light["options"]!["num_ctx"]!.GetValue<int>());
        Assert.Equal("0", light["keep_alive"]!.GetValue<string>());
    }

    [Fact]
    public void The_gap_between_automatic_tips_can_grow_while_playing()
    {
        var g = new AdvisorGate(TimeSpan.FromMinutes(2)) { MinInterval = TimeSpan.FromMinutes(5) };
        Assert.True(g.TryStart(T0));
        g.Finish();
        Assert.False(g.TryStart(T0.AddMinutes(3)));
        Assert.True(g.TryStart(T0.AddMinutes(5)));
    }

    [Fact]
    public void Playing_starts_at_once_and_ends_only_after_a_minute_away_or_when_the_game_closes()
    {
        var p = new PlayState();
        Assert.True(p.Update(gameRunning: true, gameFocused: true, T0));
        Assert.True(p.Update(true, false, T0.AddSeconds(30)));  // a quick look at a wiki
        Assert.True(p.Update(true, true, T0.AddSeconds(40)));
        Assert.True(p.Update(true, false, T0.AddSeconds(50)));
        Assert.False(p.Update(true, false, T0.AddSeconds(111))); // away for over a minute
        Assert.True(p.Update(true, true, T0.AddSeconds(120)));
        Assert.False(p.Update(gameRunning: false, gameFocused: false, T0.AddSeconds(121)));
    }

    static readonly AgentTrigger PatchT = new(TriggerKind.Patch, "New PoE2 patch: 1.0.1", "1.0.1", "https://www.poe2wiki.net/wiki/Version_1.0.1");
    static readonly AgentTrigger Char1 = new(TriggerKind.Character, "Character: reached level 50", "reached level 50");
    static readonly AgentTrigger Char2 = new(TriggerKind.Character, "Character: reached level 55", "reached level 55");
    static readonly AgentTrigger AppT = new(TriggerKind.App, "PoE2 Assistant 0.4.0 is available", "https://github.com/x");

    [Fact]
    public void Agent_work_is_held_while_playing_keeping_only_the_latest_character_change()
    {
        var state = new AgentState();
        Assert.Equal([AppT], state.Hold([PatchT, Char1, AppT])); // an app update needs no model: shown now
        Assert.Empty(state.Hold([Char2]));
        Assert.Equal([PatchT, Char2], state.TakeHeld());
        Assert.Empty(state.TakeHeld());
    }

    [Fact]
    public void Held_agent_work_survives_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-held-{Guid.NewGuid():N}.json");
        try
        {
            var state = new AgentState();
            state.Hold([PatchT]);
            state.Save(path);
            Assert.Equal([PatchT], AgentState.Load(path).TakeHeld());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Unloading_a_model_asks_ollama_to_drop_it_now()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "{}");
        await OllamaModels.UnloadAsync(http.Client(), "http://127.0.0.1:11434/v1", "gemma3:12b", default);
        var (req, body) = http.Requests.Single();
        Assert.Equal("http://127.0.0.1:11434/api/generate", req.RequestUri!.ToString());
        var json = JsonNode.Parse(body!)!;
        Assert.Equal("gemma3:12b", json["model"]!.GetValue<string>());
        Assert.Equal(0, json["keep_alive"]!.GetValue<int>());
    }

    [Fact]
    public async Task Unloading_when_ollama_is_not_running_is_quiet()
    {
        var http = new FakeHttp().Throw(new HttpRequestException("refused"));
        await OllamaModels.UnloadAsync(http.Client(), OllamaModels.DefaultBase, "gemma3:12b", default);
    }

    static OverlayState State(string notice) =>
        new("Witch 47", [new StatLine("Life", "1,200", "PoB")], [], [], null, "local AI ok", [notice], null, null, 0m);

    [Fact]
    public void The_overlay_redraws_only_when_what_it_shows_changes()
    {
        Assert.Equal(State("a").DrawnKey(), State("a").DrawnKey());
        Assert.NotEqual(State("a").DrawnKey(), State("b").DrawnKey());
    }

    [Fact]
    public void Game_counts_as_closed_only_when_its_process_is_gone_two_polls_running()
    {
        var g = new GameProcess();
        Assert.Equal(GameChange.Started, g.Update(processSeen: true));
        Assert.Equal(GameChange.None, g.Update(processSeen: true)); // minimised or loading: the process is still there
        Assert.Equal(GameChange.None, g.Update(processSeen: false)); // one missed poll (relog, crash reporter)
        Assert.Equal(GameChange.None, g.Update(processSeen: true));
        Assert.Equal(GameChange.None, g.Update(processSeen: false));
        Assert.Equal(GameChange.Closed, g.Update(processSeen: false));
        Assert.Equal(GameChange.None, g.Update(processSeen: false));
        Assert.Equal(GameChange.Started, g.Update(processSeen: true));
    }
}
