using System.Net;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

/// <summary>Regression tests for the final review's Important findings.</summary>
public class ReviewFixTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static readonly string Code = TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"));

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct) =>
        Task.FromResult((PassiveTree.Load(File.OpenRead(Path.Combine("Fixtures", "tree-mini.json"))), (string?)null));

    static (AssistantEngine E, FakeAdvisor Local, SessionTracker Session) Make(IAdvisor? claude = null)
    {
        var local = new FakeAdvisor();
        var session = new SessionTracker(T0, "Kaelis");
        return (new AssistantEngine(local, claude, MiniTree, session, "Kaelis"), local, session);
    }

    // Important 1: the report window replaced its text every second because the text held a ticking clock.
    [Fact]
    public async Task Report_text_does_not_change_between_ticks()
    {
        var (e, _, session) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        Assert.Equal(ReportText.Build(e.Snapshot(T0.AddSeconds(5)), session), ReportText.Build(e.Snapshot(T0.AddSeconds(6)), session));
        Assert.Contains("LOCAL AI", ReportText.Build(e.Snapshot(T0), session));
    }

    // Important 2: a quoted node id or a numeric "why" threw InvalidOperationException past every catch.
    [Fact]
    public void Quoted_node_id_and_numeric_why_are_accepted()
    {
        const string json = """{"summary":"s","nodePicks":[{"nodeId":"5","why":3,"pointCost":1}],"nextSteps":[],"gearPriorities":[]}""";
        var a = AdviceValidator.Parse(json, "claude", T0, 0m, AdviceTests.Frontier());
        Assert.Equal(5, Assert.Single(a.NodePicks).NodeId);
    }

    [Fact]
    public async Task Unexpected_claude_error_sets_status_and_allows_retry()
    {
        var claude = new FakeAdvisor("claude") { ThrowNext = new InvalidOperationException("boom") };
        var (e, _, _) = Make(claude);
        await e.RequestClaudeAsync(null, default);
        Assert.Equal("Claude error: boom", e.Snapshot(T0).AiStatus);
        await e.RequestClaudeAsync(null, default);
        Assert.Equal(2, claude.Requests.Count);
    }

    // Important 3: changing the character or model rebuilt the engine and lost the paid Claude report and its cost.
    [Fact]
    public async Task Reconfigure_keeps_claude_report_cost_and_build()
    {
        var claude = new FakeAdvisor("claude", 0.25m);
        var (e, _, _) = Make(claude);
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        await e.RequestClaudeAsync(null, default);

        var newLocal = new FakeAdvisor();
        e.Reconfigure(newLocal, new SessionTracker(T0, "Other"), "Other");
        var s = e.Snapshot(T0);
        Assert.NotNull(s.LastClaude);
        Assert.Equal(0.25m, s.ClaudeSessionCostUsd);
        Assert.StartsWith("Lv 47 Witch", s.Header);

        await e.CheckUpgradeAsync(TestCodes.Fixture("item-rare-body.txt"), default);
        Assert.Single(newLocal.Requests); // the new model answers from now on
    }

    // Important 4: a shared PoB code's treeVersion went unchecked into a file path and a URL.
    [Theory]
    [InlineData("../../../../owner/repo/main/x")]
    [InlineData(@"C:\Windows\x")]
    [InlineData("")]
    public async Task Tree_version_must_look_like_digits_underscore_digits(string version)
    {
        var http = new FakeHttp();
        var dir = Directory.CreateTempSubdirectory("p2a-tv").FullName;
        try
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => new TreeDataStore(http.Client(), dir).GetAsync(version, default));
            Assert.Contains("unknown tree version", e.Message);
            Assert.Empty(http.Requests);
        }
        finally { Directory.Delete(dir, true); }
    }

    // Important 5: an unexpected advisor error during the upgrade check vanished without a message.
    [Fact]
    public async Task Upgrade_check_reports_unexpected_errors()
    {
        var (e, local, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        local.ThrowNext = new InvalidOperationException("boom");
        await e.CheckUpgradeAsync(TestCodes.Fixture("item-rare-body.txt"), default);
        Assert.Contains("Upgrade check failed: boom", e.Snapshot(T0).Notices);
    }
}
