using System.Net;
using System.Text.Json.Nodes;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class FallbackTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    static AdviceRequest Req(AdviceKind kind) => new(kind, null, [], new Dictionary<Core.Stats.Stat, Core.Stats.Reading>(), [], []);

    sealed class Down(string why = "local AI offline") : IAdvisor
    {
        public int Calls;
        public string Tier => "local";
        public Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct) { Calls++; throw new AdvisorUnavailableException(why); }
    }

    sealed class Ledger : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"p2a-spend-{Guid.NewGuid():N}.json");
        public DateTimeOffset Now = T0;
        public SpendLedger Open() => new(Path, () => Now);
        public void Dispose() => File.Delete(Path);
    }

    [Fact]
    public async Task Working_local_ai_never_calls_the_paid_one()
    {
        using var l = new Ledger();
        var paid = new FakeAdvisor("cloud", 0.01m);
        var a = await new FallbackAdvisor(new FakeAdvisor(), paid, l.Open(), 1m).AdviseAsync(Req(AdviceKind.NextSteps), default);
        Assert.Empty(paid.Requests);
        Assert.Null(a.RanOn);
    }

    [Fact]
    public async Task Local_ai_down_uses_the_paid_one_and_records_its_cost()
    {
        using var l = new Ledger();
        var paid = new FakeAdvisor("cloud", 0.02m);
        var a = await new FallbackAdvisor(new Down(), paid, l.Open(), 1m, "claude-opus-5-5").AdviseAsync(Req(AdviceKind.NextSteps), default);
        Assert.Single(paid.Requests);
        Assert.Equal("local", a.Tier); // it stands in for the local tier, so the checklist treats it the same
        Assert.Equal("claude-opus-5-5", a.RanOn);
        Assert.Equal(0.02m, l.Open().SpentToday); // saved: a restart still counts it
    }

    [Fact]
    public async Task At_the_daily_cap_it_falls_to_the_fixed_rules_and_says_why()
    {
        using var l = new Ledger();
        l.Open().Add(1.00m);
        var paid = new FakeAdvisor("cloud", 0.02m);
        var e = await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new FallbackAdvisor(new Down(), paid, l.Open(), 1m).AdviseAsync(Req(AdviceKind.NextSteps), default));
        Assert.Empty(paid.Requests);
        Assert.Contains("$1.00 daily cap", e.Message);

        l.Now = T0.AddDays(1); // a new day starts from zero
        await new FallbackAdvisor(new Down(), paid, l.Open(), 1m).AdviseAsync(Req(AdviceKind.NextSteps), default);
        Assert.Single(paid.Requests);
    }

    [Fact]
    public async Task Only_routine_tips_go_to_the_paid_ai_and_a_zero_cap_means_never()
    {
        using var l = new Ledger();
        var paid = new FakeAdvisor("cloud", 0.02m);
        await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new FallbackAdvisor(new Down(), paid, l.Open(), 1m).AdviseAsync(Req(AdviceKind.FullAnalysis), default));
        await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new FallbackAdvisor(new Down(), paid, l.Open(), 0m).AdviseAsync(Req(AdviceKind.NextSteps), default));
        Assert.Empty(paid.Requests);
    }

    [Fact]
    public void An_unpriced_cloud_provider_is_skipped_so_the_cap_is_real()
    {
        var s = new AppSettings { AgentProvider = AgentProvider.OpenAiCompatible, AgentBaseUrl = "https://openrouter.ai/api/v1", AgentModel = "m" };
        Assert.Equal(PaidSource.Claude, FallbackAdvisor.ChoosePaid(s, claudeAvailable: true));
        Assert.Equal(PaidSource.None, FallbackAdvisor.ChoosePaid(s, claudeAvailable: false));
        s.AgentInputUsdPerM = 0.5m;
        s.AgentOutputUsdPerM = 1.5m;
        Assert.Equal(PaidSource.Agent, FallbackAdvisor.ChoosePaid(s, claudeAvailable: true));
        s.PaidFallbackDailyUsd = 0;
        Assert.Equal(PaidSource.None, FallbackAdvisor.ChoosePaid(s, claudeAvailable: true));
        Assert.Equal(1.00m, new AppSettings().PaidFallbackDailyUsd);
    }

    [Fact]
    public async Task A_priced_provider_reports_what_the_call_cost()
    {
        var reply = new JsonObject
        {
            ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = "ok" } } },
            ["usage"] = new JsonObject { ["prompt_tokens"] = 1000, ["completion_tokens"] = 500, ["total_tokens"] = 1500 },
        }.ToJsonString();
        var m = new OpenAiChatModel(new FakeHttp().Reply(HttpStatusCode.OK, reply).Client(), "https://openrouter.ai/api/v1", "m", "k", (2m, 10m));
        var r = await m.RunAsync("s", "u", [], default);
        Assert.Equal(0.007m, r.CostUsd); // 1000 × $2/1M + 500 × $10/1M
    }

    [Fact]
    public async Task Agent_model_answers_as_an_advisor()
    {
        var reply = new JsonObject
        {
            ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant",
                ["content"] = """{"summary":"Cap cold res","nodePicks":[],"nextSteps":["Swap the ring"],"gearPriorities":[]}""" } } },
            ["usage"] = new JsonObject { ["prompt_tokens"] = 1000, ["completion_tokens"] = 0, ["total_tokens"] = 1000 },
        }.ToJsonString();
        var m = new OpenAiChatModel(new FakeHttp().Reply(HttpStatusCode.OK, reply).Client(), "https://openrouter.ai/api/v1", "m", "k", (1m, 1m));
        var a = await new AgentAdvisor(m).AdviseAsync(Req(AdviceKind.NextSteps), default);
        Assert.Equal(["Swap the ring"], a.NextSteps);
        Assert.Equal(0.001m, a.CostUsd);
    }

    [Theory]
    [InlineData("1.50", true, "1.50")]
    [InlineData(" 2 ", true, "2")]
    [InlineData("", true, null)]
    [InlineData("1,50", false, null)] // a decimal comma must not become $150
    [InlineData("1,000", false, null)]
    [InlineData("-1", false, null)]
    [InlineData("abc", false, null)]
    public void Dollar_amounts_in_settings_reject_commas(string text, bool ok, string? value)
    {
        Assert.Equal(ok, AppSettings.TryParseUsd(text, out var v));
        Assert.Equal(value is null ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), v);
    }

    static OpenAiChatModel Priced(JsonNode usage, string content = "Sorry, here are some tips in prose.") =>
        new(new FakeHttp().Reply(HttpStatusCode.OK, new JsonObject
        {
            ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content } } },
            ["usage"] = usage,
        }.ToJsonString()).Client(), "https://openrouter.ai/api/v1", "m", "k", (1m, 1m));

    [Fact]
    public async Task A_paid_answer_that_is_not_valid_advice_still_counts_against_the_cap()
    {
        using var l = new Ledger();
        var paid = new AgentAdvisor(Priced(new JsonObject { ["prompt_tokens"] = 1000, ["completion_tokens"] = 0, ["total_tokens"] = 1000 }));
        var e = await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new FallbackAdvisor(new Down(), paid, l.Open(), 1m, "m").AdviseAsync(Req(AdviceKind.NextSteps), default));
        Assert.Equal(0.001m, l.Open().SpentToday); // billed, so counted even though the answer was unusable
        Assert.Contains("paid fallback (m)", e.Message);
    }

    [Fact]
    public async Task Odd_usage_numbers_never_make_a_paid_call_look_free()
    {
        var r = await Priced(new JsonObject { ["prompt_tokens"] = 1000.0, ["completion_tokens"] = "x" }, "ok").RunAsync("s", "u", [], default);
        Assert.True(r.CostUsd > 0); // unreadable split: priced from the size of the exchange instead of throwing
    }

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct)
    {
        using var f = File.OpenRead(Path.Combine("Fixtures", "tree-mini.json"));
        return Task.FromResult((PassiveTree.Load(f), (string?)null));
    }

    sealed class ClaudeDown : IAdvisor
    {
        public string Tier => "claude";
        public Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct) => throw new AdvisorUnavailableException("Claude declined the request");
    }

    [Fact]
    public async Task A_failed_claude_report_falls_back_to_the_local_full_review()
    {
        var local = new FakeAdvisor();
        var e = new AssistantEngine(local, new ClaudeDown(), MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        await e.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default);
        await e.WhenIdle();
        var before = local.Requests.Count;
        await e.RequestClaudeAsync(null, default);
        await e.WhenIdle();
        Assert.Equal(before + 1, local.Requests.Count);
        Assert.Equal(AdviceKind.FullAnalysis, local.Requests[^1].Kind);
        Assert.Contains("Claude declined the request", e.Snapshot(T0).AiStatus);
        Assert.Contains("local AI full review", e.Snapshot(T0).AiStatus);

        var noClaude = new AssistantEngine(local, null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        await noClaude.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default);
        await noClaude.WhenIdle();
        before = local.Requests.Count;
        await noClaude.RequestClaudeAsync(null, default);
        await noClaude.WhenIdle();
        Assert.Equal(before + 1, local.Requests.Count);
    }

    [Fact]
    public async Task The_overlay_says_which_ai_stood_in()
    {
        using var l = new Ledger();
        var fallback = new FallbackAdvisor(new Down(), new FakeAdvisor("cloud", 0.01m), l.Open(), 1m, "gpt-x");
        var e = new AssistantEngine(fallback, null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        await e.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default); // full review: local only, so it fails
        await e.WhenIdle();
        Assert.Contains("local AI offline", e.Snapshot(T0).AiStatus);
        e.OnLogEvent(Core.Logs.ClientLogParser.Parse("2026/12/20 14:03:11 123456789 cff94598 [INFO Client 1234] : Kaelis (Witch) is now level 48")!,
            T0.AddMinutes(30)); // a level-up asks for routine tips
        await e.WhenIdle();
        Assert.Contains("gpt-x", e.Snapshot(T0.AddMinutes(30)).AiStatus);
    }
}
