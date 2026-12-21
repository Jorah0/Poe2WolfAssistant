using System.Text.Json;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Rules;
using Poe2Assistant.Core.Stats;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class AdviceTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    internal static IReadOnlyList<FrontierNode> Frontier() =>
    [
        new(new PassiveNode(5, "Heart of Flame", ["25% increased Fire Damage"], NodeKind.Notable, null, []), 3, [3, 4, 5]),
        new(new PassiveNode(6, "Chaos Inoculation", ["Maximum Life becomes 1"], NodeKind.Keystone, null, []), 1, [6]),
    ];

    internal static AdviceRequest Request(AdviceKind kind = AdviceKind.NextSteps, string? copied = null, string? equipped = null) => new(
        kind, PobCode.Decode(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"))), Frontier(),
        new Dictionary<Stat, Reading> { [Stat.FireRes] = new(Stat.FireRes, 42, Source.Ocr, T0) },
        ["Died in The Grelwood (level 47)"], [new Tip("Cap fire resistance: 42/75 (+33)", 80)],
        CopiedItem: copied, EquippedItem: equipped);

    [Fact]
    public void User_prompt_contains_build_frontier_tips_and_events()
    {
        var p = AdvicePrompt.User(Request());
        Assert.Contains("Level 47 Witch (Blood Mage)", p);
        Assert.Contains("5: Heart of Flame (3 pts) — 25% increased Fire Damage", p);
        Assert.Contains("Cap fire resistance: 42/75 (+33)", p);
        Assert.Contains("Died in The Grelwood", p);
        Assert.Contains("FireRes: 42 (OCR)", p);
        Assert.Contains("Fireball", p);
    }

    [Fact]
    public void Upgrade_prompt_contains_both_items()
    {
        var p = AdvicePrompt.User(Request(AdviceKind.Upgrade, "Rarity: Rare\nNew Robe", "Rarity: Rare\nOld Robe"));
        Assert.Contains("New Robe", p);
        Assert.Contains("Old Robe", p);
    }

    [Fact]
    public void Schema_requires_all_four_fields()
    {
        using var s = JsonDocument.Parse(AdvicePrompt.SchemaJson);
        Assert.Equal(new[] { "summary", "nodePicks", "nextSteps", "gearPriorities" },
            s.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    const string Json = """
        {"summary":"Fire build, cap res.","nodePicks":[{"nodeId":5,"why":"damage","pointCost":1},{"nodeId":999,"why":"made up","pointCost":1}],
         "nextSteps":["Cap fire res"],"gearPriorities":["Fire res ring"]}
        """;

    [Fact]
    public void Validator_drops_unknown_nodes_and_takes_cost_and_name_from_frontier()
    {
        var a = AdviceValidator.Parse(Json, "local", T0, 0m, Frontier());
        var pick = Assert.Single(a.NodePicks);
        Assert.Equal(5, pick.NodeId);
        Assert.Equal("Heart of Flame", pick.Name);
        Assert.Equal(3, pick.PointCost);
        Assert.Equal("Fire build, cap res.", a.Summary);
        Assert.Equal(new[] { "Cap fire res" }, a.NextSteps);
        Assert.Equal("local", a.Tier);
    }

    [Fact]
    public void Validator_accepts_fenced_json() =>
        Assert.Equal("Fire build, cap res.", AdviceValidator.Parse("Here you go:\n```json\n" + Json + "\n```", "claude", T0, 0m, Frontier()).Summary);

    [Theory]
    [InlineData("nope")]
    [InlineData("{\"nextSteps\":[]}")]
    public void Validator_rejects_bad_output(string text) =>
        Assert.Equal("local AI returned bad output",
            Assert.Throws<AdvisorUnavailableException>(() => AdviceValidator.Parse(text, "local", T0, 0m, Frontier())).Message);

    [Fact]
    public void Gate_allows_one_call_per_interval_and_never_stacks()
    {
        var g = new AdvisorGate(TimeSpan.FromMinutes(2));
        Assert.True(g.TryStart(T0));
        Assert.False(g.TryStart(T0.AddSeconds(10)));
        g.Finish();
        Assert.False(g.TryStart(T0.AddMinutes(1)));
        Assert.True(g.TryStart(T0.AddMinutes(2)));
    }

    [Fact]
    public void Gate_can_skip_interval_for_player_requests_but_still_never_stacks()
    {
        var g = new AdvisorGate(TimeSpan.FromMinutes(2));
        Assert.True(g.TryStart(T0));
        Assert.False(g.TryStart(T0.AddSeconds(5), ignoreInterval: true));
        g.Finish();
        Assert.True(g.TryStart(T0.AddSeconds(6), ignoreInterval: true));
    }
}
