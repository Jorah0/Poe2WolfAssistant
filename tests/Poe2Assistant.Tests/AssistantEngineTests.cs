using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Ggg;
using Poe2Assistant.Core.Guides;
using Poe2Assistant.Core.Logs;
using Poe2Assistant.Core.Planner;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Stats;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

sealed class FakeAdvisor(string tier = "local", decimal cost = 0m) : IAdvisor
{
    public readonly List<AdviceRequest> Requests = [];
    public Exception? ThrowNext;
    public string Tier => tier;

    public Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct)
    {
        Requests.Add(r);
        if (ThrowNext is { } e) { ThrowNext = null; return Task.FromException<Advice>(e); }
        return Task.FromResult(new Advice("Summary " + Requests.Count, [], ["Step " + Requests.Count], [], tier, DateTimeOffset.Now, cost));
    }
}

public class AssistantEngineTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static readonly string Code = TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"));
    const string H = "2026/12/20 14:03:11 123456789 cff94598 [INFO Client 1234] ";

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct)
    {
        using var f = File.OpenRead(Path.Combine("Fixtures", "tree-mini.json"));
        return Task.FromResult((PassiveTree.Load(f), (string?)null));
    }

    static (AssistantEngine Engine, FakeAdvisor Local) Make(IAdvisor? claude = null)
    {
        var local = new FakeAdvisor();
        return (new AssistantEngine(local, claude, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis"), local);
    }

    static StatLine Line(OverlayState s, string label) => s.Stats.Single(l => l.Label == label);

    [Fact]
    public async Task Reloading_the_saved_build_and_guide_at_app_start_does_not_wake_the_local_ai()
    {
        var (e, local) = Make();
        await e.OnPobCodeAsync(Code, T0, default, review: false);
        e.SetGuide(new Poe2Assistant.Core.Guides.Guide("g", null, [], ""), null, T0, review: false);
        e.Tick(T0.AddMinutes(30));
        await e.WhenIdle();
        Assert.Empty(local.Requests);
        Assert.Equal("1,480", Line(e.Snapshot(T0), "Life").Value);
    }

    [Fact]
    public async Task Pob_code_fills_stats_and_triggers_local_analysis()
    {
        var (e, local) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        var s = e.Snapshot(T0.AddMinutes(12));
        Assert.Equal("1,480", Line(s, "Life").Value);
        Assert.Equal("PoB 12m", Line(s, "Life").SourceTag);
        Assert.Equal("68!", Line(s, "Cold").Value);
        Assert.Equal("18.4k", Line(s, "DPS").Value);
        Assert.Equal(AdviceKind.FullAnalysis, Assert.Single(local.Requests).Kind);
        Assert.Equal("Step 1", s.AiLine);
    }

    [Fact]
    public async Task Invalid_code_throws_and_changes_nothing()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await Assert.ThrowsAsync<PobCodeException>(() => e.OnPobCodeAsync("https://pobb.in/x", T0, default));
        Assert.Equal("1,480", Line(e.Snapshot(T0), "Life").Value);
    }

    [Fact]
    public void Missing_values_show_dash_and_a_hint()
    {
        var (e, _) = Make();
        var s = e.Snapshot(T0);
        Assert.Equal("—", Line(s, "Life").Value);
        Assert.Contains(s.Warnings, w => w.Contains("Paste a PoB code"));
    }

    [Fact]
    public async Task Level_up_starts_new_epoch_and_advice_is_gated_then_deferred()
    {
        var (e, local) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        e.OnOcr([(Stat.ColdRes, 60)], T0.AddMinutes(1));
        Assert.Equal("60!", Line(e.Snapshot(T0.AddMinutes(1)), "Cold").Value);

        e.OnLogEvent(ClientLogParser.Parse(H + ": Kaelis (Witch) is now level 48")!, T0.AddMinutes(3));
        await e.WhenIdle();
        e.OnLogEvent(ClientLogParser.Parse(H + ": Kaelis (Witch) is now level 49")!, T0.AddMinutes(3).AddSeconds(10));
        await e.WhenIdle();
        Assert.Equal(2, local.Requests.Count);

        e.Tick(T0.AddMinutes(5).AddSeconds(1));
        await e.WhenIdle();
        Assert.Equal(3, local.Requests.Count);

        await e.OnPobCodeAsync(Code, T0.AddMinutes(6), default); // same build, new epoch from the level-up: PoB now wins
        Assert.Equal("68!", Line(e.Snapshot(T0.AddMinutes(6)), "Cold").Value);
    }

    [Fact]
    public void Other_characters_level_ups_are_ignored()
    {
        var (e, _) = Make();
        e.OnLogEvent(ClientLogParser.Parse(H + ": Partymate (Monk) is now level 80")!, T0);
        Assert.DoesNotContain("80", e.Snapshot(T0).Header);
    }

    [Fact]
    public async Task Header_shows_level_class_zone_session_time_and_deaths()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        e.OnLogEvent(ClientLogParser.Parse(H + ": You have entered The Grelwood.")!, T0);
        e.OnLogEvent(ClientLogParser.Parse(H + ": Kaelis has been slain.")!, T0);
        Assert.Equal("Lv 47 Witch · The Grelwood · 0:05 · deaths 1", e.Snapshot(T0.AddMinutes(5)).Header);
    }

    [Fact]
    public async Task Local_ai_offline_keeps_last_advice_marked_stale()
    {
        var (e, local) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        local.ThrowNext = new AdvisorUnavailableException("local AI offline");
        e.OnLogEvent(ClientLogParser.Parse(H + ": Kaelis (Witch) is now level 48")!, T0.AddMinutes(3));
        await e.WhenIdle();
        var s = e.Snapshot(T0.AddMinutes(3));
        Assert.Contains("local AI offline", s.AiStatus);
        Assert.Equal("Step 1 (stale)", s.AiLine);
        Assert.NotNull(s.LastLocal);
    }

    [Fact]
    public async Task Api_tree_different_from_pob_warns()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        e.OnApiCharacter(new ApiCharacter("Kaelis", "Blood Mage", 47, new HashSet<int> { 1, 2 }, []), T0.AddMinutes(1));
        Assert.Contains(e.Snapshot(T0.AddMinutes(4)).Warnings, w => w == "PoB out of date (API tree changed 3m ago)");
    }

    [Fact]
    public void Whispers_become_notices_keeping_last_five()
    {
        var (e, _) = Make();
        for (var i = 0; i < 7; i++) e.OnLogEvent(ClientLogParser.Parse(H + $"@From J{i}: hi")!, T0);
        var n = e.Snapshot(T0).Notices;
        Assert.Equal(5, n.Count);
        Assert.Equal("Whisper from J6: hi", n[^1]);
    }

    [Fact]
    public async Task Upgrade_check_needs_pob_then_sends_both_items()
    {
        var (e, local) = Make();
        var item = TestCodes.Fixture("item-rare-body.txt");
        await e.CheckUpgradeAsync(item, default);
        Assert.Contains("Load a PoB code first", e.Snapshot(T0).Notices);

        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        await e.CheckUpgradeAsync(item, default); // user-initiated: not held back by the 2-minute interval
        var r = local.Requests[^1];
        Assert.Equal(AdviceKind.Upgrade, r.Kind);
        Assert.Contains("Doom Shell", r.EquippedItem);
        Assert.Contains("Advanced Silk Robe", r.CopiedItem);
        Assert.Contains(e.Snapshot(T0).Notices, x => x.StartsWith("Upgrade check: Summary"));
    }

    [Fact]
    public async Task Upgrade_check_with_non_item_clipboard_explains()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.CheckUpgradeAsync("hello", default);
        Assert.Contains(e.Snapshot(T0).Notices, x => x.Contains("Ctrl+C"));
    }

    [Fact]
    public async Task Claude_not_configured_says_how_to_sign_in()
    {
        var (e, _) = Make();
        await e.RequestClaudeAsync(null, default);
        Assert.Equal("Claude not configured (run `ant auth login`)", e.Snapshot(T0).AiStatus);
    }

    [Fact]
    public async Task Claude_report_is_kept_and_cost_accumulates()
    {
        var claude = new FakeAdvisor("claude", 0.12m);
        var (e, _) = Make(claude);
        await e.OnPobCodeAsync(Code, T0, default);
        await e.RequestClaudeAsync(null, default);
        await e.RequestClaudeAsync("Is CI worth it?", default);
        var s = e.Snapshot(T0);
        Assert.Equal(0.24m, s.ClaudeSessionCostUsd);
        Assert.Equal(AdviceKind.FullAnalysis, claude.Requests[0].Kind);
        Assert.Equal("Is CI worth it?", claude.Requests[1].Question);
        Assert.NotNull(s.LastClaude);
    }

    static readonly Guide FireGuide = new("Fireball Witch", "https://pobb.in/A",
        [new GuideStage("Main", [54447, 4, 16, 30, 11578, 5, 3], ["Fireball", "Firestorm"], [new GuideItem("Gloves", "Rare", null)])],
        "Take Heart of Flame before Act 3.");

    [Fact]
    public async Task Guide_line_shows_stage_nodes_to_go_and_next_node()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        e.SetGuide(FireGuide, null, T0);
        var s = e.Snapshot(T0);
        Assert.Equal("Guide · Main: 2 nodes to go → next [Heart of Flame] [Small B]", s.GuideLine);
        Assert.Contains(s.Tips, t => t.Text == "Guide: add Firestorm");
        Assert.Contains(s.Tips, t => t.Text == "Guide gear: Gloves: empty");
    }

    [Fact]
    public async Task Tracker_shows_stage_progress_the_guides_next_talents_and_the_ais_own_pick()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        e.SetGuide(FireGuide, null, T0);
        e.Checklist = new Checklist();
        e.Checklist.Merge(new Advice("s", [new NodePick(5, "Heart of Flame", "guide's too", 1), new NodePick(9, "Sanguimancy", "life", 2)],
            [], [], "local", T0, 0m));
        var t = e.Snapshot(T0).Tracker!;
        Assert.Equal(("Main", 5, 7), (t.Stage, t.Taken, t.Total));
        Assert.Equal(["Heart of Flame", "Small B"], t.Next.Select(n => n.Name));
        Assert.Equal(NodeKind.Notable, t.Next[0].Kind);
        Assert.Equal(("Sanguimancy", "local"), (t.AiPick?.Name, t.AiTier)); // Heart of Flame is the guide's already
    }

    [Fact]
    public async Task An_ai_pick_the_guide_takes_later_is_not_shown_as_a_rival_pick()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        e.SetGuide(new Guide("Long", null, [new GuideStage("Main", [5, 3, 8, 9], [], [])], ""), null, T0);
        e.Checklist = new Checklist();
        e.Checklist.Merge(new Advice("s", [new NodePick(9, "Sanguimancy", "life", 2)], [], [], "local", T0, 0m));
        var t = e.Snapshot(T0).Tracker!;
        Assert.Equal(["Heart of Flame", "Small B", "Blood Mage"], t.Next.Select(n => n.Name)); // Sanguimancy is 4th
        Assert.Null(t.AiPick);
        // a small talent's name ("Dexterity") says little: it names the bigger talent it leads to on the guide's path
        Assert.Equal([null, "Sanguimancy", "Sanguimancy"], t.Next.Select(n => n.Toward)); // the fixture's Blood Mage is small
    }

    [Fact]
    public async Task Without_a_guide_the_tracker_is_the_ais_pick_and_without_either_there_is_none()
    {
        var (e, _) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        Assert.Null(e.Snapshot(T0).Tracker);
        e.Checklist = new Checklist();
        e.Checklist.Merge(new Advice("s", [new NodePick(9, "Sanguimancy", "life", 2)], [], [], "local", T0, 0m));
        var t = e.Snapshot(T0).Tracker!;
        Assert.Null(t.Stage);
        Assert.Empty(t.Next);
        Assert.Equal("Sanguimancy", t.AiPick?.Name);
    }

    [Fact]
    public async Task Asking_the_local_ai_runs_it_now_even_inside_its_usual_wait()
    {
        var (e, local) = Make();
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        var before = local.Requests.Count;
        await e.AskLocalAsync(T0);
        Assert.Equal(before + 1, local.Requests.Count);
        Assert.Equal(AdviceKind.FullAnalysis, local.Requests[^1].Kind);
    }

    [Fact]
    public void Guide_without_build_asks_for_a_pob_code()
    {
        var (e, _) = Make();
        e.SetGuide(FireGuide, null, T0);
        Assert.Equal("Guide: Fireball Witch loaded (paste your PoB code to compare)", e.Snapshot(T0).GuideLine);
    }

    [Fact]
    public async Task Ai_requests_carry_the_guide_comparison_and_notes()
    {
        var claude = new FakeAdvisor("claude");
        var (e, _) = Make(claude);
        await e.OnPobCodeAsync(Code, T0, default);
        e.SetGuide(FireGuide, null, T0);
        await e.RequestClaudeAsync(null, default);
        var ctx = Assert.Single(claude.Requests).GuideContext!;
        Assert.Contains("Stage \"Main\"", ctx);
        Assert.Contains("5: Heart of Flame", ctx);
        Assert.Contains("Take Heart of Flame before Act 3.", ctx);
        Assert.Contains("Guide the player follows", AdvicePrompt.User(claude.Requests[0]));
    }

    [Fact]
    public void Clearing_the_guide_removes_its_line()
    {
        var (e, _) = Make();
        e.SetGuide(FireGuide, null, T0);
        e.SetGuide(null, null, T0);
        Assert.Null(e.Snapshot(T0).GuideLine);
    }
}
