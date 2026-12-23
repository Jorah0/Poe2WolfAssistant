using System.Text;
using System.Text.Json;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Guides;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public sealed class TreePlanTests
{
    /// <summary>Node 1 is the class start, 90 and up are free quest rewards; every node sits at (100·id, 0).</summary>
    static PassiveTree TreeOf(params (int A, int B)[] edges)
    {
        var ids = edges.SelectMany(e => new[] { e.A, e.B }).Distinct().Order().ToList();
        var json = JsonSerializer.Serialize(new
        {
            constants = new { orbitRadii = new[] { 0 }, orbitAnglesByOrbit = new[] { new[] { 0 } } },
            groups = ids.Select(i => new { x = 100 * i, y = 0 }),
            nodes = ids.ToDictionary(i => i.ToString(), i => (object)(i == 1
                ? new { name = "WITCH", classesStart = new[] { "Witch" }, group = ids.IndexOf(i) + 1, connections = To(i) }
                : new { name = "N" + i, group = ids.IndexOf(i) + 1, connections = To(i), isFreeAllocate = i >= 90 })),
        });
        using var s = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return PassiveTree.Load(s);
        object To(int i) => edges.Where(e => e.A == i).Select(e => new { id = e.B }).ToArray();
    }

    static readonly Dictionary<int, int> NoSets = [];
    static HashSet<int> Set(params int[] ids) => [.. ids];
    static BuildSnapshot Build(HashSet<int> nodes, Dictionary<int, int>? sets = null) =>
        new(50, "Witch", "", "", nodes, new Dictionary<string, double>(), [], [], "fp") { WeaponSets = sets ?? [] };
    static GuideStage Stage(string name, int[] nodes, Dictionary<int, int>? sets = null) => new(name, nodes, [], []) { WeaponSets = sets ?? [] };

    // ---- what to take out ----

    /// <summary>Two class starts (1 Witch, 20 Ranger) on one line, ascendancy "Lich" at 30-31, a jewel socket at 6.</summary>
    static PassiveTree WideTree()
    {
        const string json = """
            {"nodes":{
              "1":{"name":"WITCH","classesStart":["Witch","Sorceress"],"connections":[{"id":2}]},
              "2":{"name":"N2","connections":[{"id":3}]}, "3":{"name":"N3","connections":[{"id":4}]}, "4":{"name":"N4","connections":[{"id":20}]},
              "6":{"name":"Socket","isJewelSocket":true,"connections":[{"id":2}]}, "9":{"name":"N9","connections":[]},
              "20":{"name":"RANGER","classesStart":["Ranger"],"connections":[]},
              "30":{"name":"Lich","isAscendancyStart":true,"ascendancyName":"Lich","connections":[{"id":31}]},
              "31":{"name":"L31","ascendancyName":"Lich","connections":[]}}}
            """;
        using var s = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return PassiveTree.Load(s);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the list leaves the class start out: the class name says which start is the player's
    public void AnotherClassesStart_DoesNotHoldTheTree(bool startListed)
    {
        var mine = startListed ? Set(1, 2, 3, 4) : Set(2, 3, 4);
        Assert.Empty(GuideCompare.Compare(Build(mine), new Guide("g", null, [Stage("s", [1, 4])], ""), WideTree(), null).Remove);
    }

    [Fact]
    public void AJewelSocket_IsKept_WhileTalentsTakenThroughItRemain()
    {
        Assert.Empty(TreePlan.Removable(WideTree(), Set(1, 2, 6, 9), keep: Set(1, 2, 9), NoSets));
        Assert.Equal([9, 6], TreePlan.Removable(WideTree(), Set(1, 2, 6, 9), keep: Set(1, 2), NoSets));
    }

    [Fact]
    public void AGuideWithoutAscendancyTalents_SaysNothingAboutYours()
    {
        var mine = Build(Set(1, 2, 3, 30, 31));
        Assert.Equal([3], GuideCompare.Compare(mine, new Guide("g", null, [Stage("s", [1, 2])], ""), WideTree(), null).Remove);
    }

    [Fact]
    public void AMove_ThatWouldCutATalentOff_WaitsForTheOtherRoute()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (1, 5), (5, 4));
        var g = new Guide("g", null, [Stage("s", [1, 2, 3, 5, 4], new() { [3] = 1 })], "");
        Assert.Empty(GuideCompare.Compare(Build(Set(1, 2, 3, 4)), g, t, null).SetChanges);
        Assert.Equal([3], GuideCompare.Compare(Build(Set(1, 2, 3, 4, 5)), g, t, null).SetChanges.Keys);
    }

    [Fact]
    public void AWholeBranch_CanMoveToTheOtherSet()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4));
        var g = new Guide("g", null, [Stage("s", [1, 2, 3, 4], new() { [3] = 2, [4] = 2 })], "");
        var p = GuideCompare.Compare(Build(Set(1, 2, 3, 4), new() { [3] = 1, [4] = 1 }), g, t, null);
        Assert.Equal([3, 4], p.SetChanges.Keys.Order());
    }

    [Fact]
    public void AMove_AndARefund_TogetherDoNotCutATalentOff()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (1, 5), (5, 4)); // 4 hangs on 3 (to move) and on 5 (to refund)
        var g = new Guide("g", null, [Stage("s", [1, 2, 3, 4], new() { [3] = 1 })], "");
        var p = GuideCompare.Compare(Build(Set(1, 2, 3, 4, 5)), g, t, null);
        Assert.Equal([5], p.Remove);
        Assert.Empty(p.SetChanges);
    }

    [Fact]
    public void AnUnrelatedGuide_IsCalledThat()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (4, 5));
        Assert.False(GuideCompare.Compare(Build(Set(1, 2, 3)), new Guide("g", null, [Stage("s", [5])], ""), t, null).Related);
        Assert.True(GuideCompare.Compare(Build(Set(1, 2, 3)), new Guide("g", null, [Stage("s", [2])], ""), t, null).Related);
    }

    [Fact]
    public void AFreeQuestTalent_IsNeverOffGuide()
    {
        var t = TreeOf((1, 2), (2, 3), (90, 91));
        var p = GuideCompare.Compare(Build(Set(1, 2, 3, 90)), new Guide("g", null, [Stage("s", [1, 2])], ""), t, null);
        Assert.Equal([3], p.OffGuide);
        Assert.Equal([3], p.Remove);
    }

    [Fact]
    public void TheNextTalent_MustBeReachableInItsOwnWeaponSet()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (2, 5), (5, 4)); // 3 is set 1's; 4 and 5 are to be set 2's
        var sets = new Dictionary<int, int> { [3] = 1, [4] = 2, [5] = 2 };
        var p = GuideCompare.Compare(Build(Set(1, 2, 3), new() { [3] = 1 }), new Guide("g", null, [Stage("s", [1, 2, 3, 4, 5], sets)], ""), t, null);
        Assert.Equal([5, 4], p.Path);
    }

    [Fact]
    public void Removal_GoesOutermostFirst()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (2, 5));
        Assert.Equal([4, 3], TreePlan.Removable(t, Set(1, 2, 3, 4, 5), keep: Set(1, 2, 5), NoSets));
    }

    [Fact]
    public void ANodeAKeptOneHangsOn_IsNotToBeRemovedYet()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4)); // 4 is wanted, and only 3 leads there
        Assert.Empty(TreePlan.Removable(t, Set(1, 2, 3, 4), keep: Set(1, 2, 4), NoSets));
        var loop = TreeOf((1, 2), (2, 3), (3, 4), (2, 5), (5, 4)); // now 5 leads there too
        Assert.Equal([3], TreePlan.Removable(loop, Set(1, 2, 3, 4, 5), keep: Set(1, 2, 4, 5), NoSets));
    }

    [Fact]
    public void NodesTakenThroughAJewel_AreNotConnected_AndBlockNothing()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (4, 9)); // 9 is taken without 4
        Assert.Equal([3], TreePlan.Removable(t, Set(1, 2, 3, 9), keep: Set(1, 2, 9), NoSets));
        Assert.Equal([9], TreePlan.Removable(t, Set(1, 2, 3, 9), keep: Set(1, 2, 3), NoSets));
    }

    [Fact]
    public void AWeaponSetNode_CannotHoldUpTheOtherSet()
    {
        // 4 (set 2) is joined to 2 through 3 (set 1) and 5 (shared): only the shared way counts
        var t = TreeOf((1, 2), (2, 3), (3, 4), (2, 5), (5, 4));
        var sets = new Dictionary<int, int> { [3] = 1, [4] = 2 };
        Assert.Equal([3], TreePlan.Removable(t, Set(1, 2, 3, 4, 5), keep: Set(1, 2, 4), sets));
    }

    [Fact]
    public void WithoutTheClassStartInTheList_TheNodesNextToItHoldTheTree() =>
        Assert.Equal([3], TreePlan.Removable(TreeOf((1, 2), (2, 3)), Set(2, 3), keep: Set(2), NoSets));

    [Fact]
    public void TheGuide_AsksToRemoveOnlyWhatNoLaterStageUses()
    {
        var t = TreeOf((1, 2), (2, 3), (2, 4), (2, 5), (5, 6));
        var g = new Guide("G", null, [Stage("Now", [1, 2, 5, 6]), Stage("Later", [1, 2, 3, 5, 6])], "");
        var p = GuideCompare.Compare(Build(Set(1, 2, 3, 4)), g, t, "Now");
        Assert.Equal([3, 4], p.OffGuide.Order());
        Assert.Equal([4], p.Remove); // 3 comes back in the next stage: refunding it is wasted
    }

    [Fact]
    public void AGuideThatSharesNothingWithTheBuild_RemovesNothing()
    {
        var t = TreeOf((1, 2), (1, 3));
        var p = GuideCompare.Compare(Build(Set(1, 2)), new Guide("G", null, [Stage("S", [3])], ""), t, null);
        Assert.Empty(p.Remove); // the wrong guide, not a whole tree to refund
    }

    [Fact]
    public void ANodeInTheWrongWeaponSet_IsAChange_OnlyWhenTheGuideSaysWhich()
    {
        var t = TreeOf((1, 2), (2, 3), (2, 4));
        var mine = Build(Set(1, 2, 3, 4), new() { [3] = 1, [4] = 1 });
        var g = new Guide("G", null, [Stage("S", [1, 2, 3, 4], new() { [3] = 1, [4] = 2 })], "");
        Assert.Equal(new Dictionary<int, int> { [4] = 2 }, GuideCompare.Compare(mine, g, t, null).SetChanges);
        var silent = new Guide("G", null, [Stage("S", [1, 2, 3, 4])], ""); // saved before weapon sets were read
        Assert.Empty(GuideCompare.Compare(mine, silent, t, null).SetChanges);
    }

    // ---- the weapon sets' lines ----

    [Fact]
    public void EachWeaponSet_IsItsOwnLine_FromWhereItLeavesTheSharedTree()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (2, 5), (4, 5));
        var sets = new Dictionary<int, int> { [3] = 1, [4] = 1, [5] = 2 };
        var lines = TreePlan.Lines(t, Set(1, 2, 3, 4, 5), sets, [], NoSets);
        Assert.Equal([new(2, 3, 1, false), new(3, 4, 1, false), new(2, 5, 2, false)], lines.OrderBy(l => l.Set).ThenBy(l => l.A)); // no line between the sets
    }

    [Fact]
    public void TheWayAhead_ContinuesEachLine()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (2, 5));
        var lines = TreePlan.Lines(t, Set(1, 2, 3), new Dictionary<int, int> { [3] = 1 }, [4, 5], new Dictionary<int, int> { [4] = 1 });
        Assert.Contains(new TrackLine(3, 4, 1, true), lines);
        Assert.Contains(new TrackLine(2, 5, 0, true), lines);
        Assert.Equal(3, lines.Count);
    }

    // ---- rings ----

    [Fact]
    public void Rings_SayRemove_Change_AndWhichWeaponSet()
    {
        var t = TreeOf((1, 2), (2, 3), (3, 4), (2, 5), (2, 6));
        TrackerNode N(int id, int set = 0) => new("N" + id, NodeKind.Small, Id: id, Set: set);
        var tracker = new TalentTracker("S", 1, 3, [N(6, set: 2)], null, null)
        {
            Remove = [N(4), N(3)], Changes = [N(5, set: 2)],
            TakenSets = new Dictionary<int, int> { [3] = 1, [4] = 1, [5] = 1 },
            Lines = [new(2, 3, 1, false), new(2, 6, 2, true)],
        };
        var fit = new TreeFit(0.17, 10, 20, 10, 0);
        var rings = TreeGlows.For(tracker, t, fit);
        Assert.Equal([1, 2], rings.Where(r => r.Kind == GlowKind.Remove).Select(r => r.Order!.Value));
        Assert.Equal(2, rings.Single(r => r.Kind == GlowKind.ChangeSet).Set);
        Assert.Equal(2, rings.Single(r => r.Kind == GlowKind.Guide).Set);
        Assert.Empty(rings.Where(r => r.Kind == GlowKind.WeaponSet)); // 3, 4 and 5 already carry a louder ring
        var line = TreeGlows.LinesFor(tracker, t, fit)[0];
        Assert.Equal((44, 20, 61, 20, 1, false), (Math.Round(line.X1), Math.Round(line.Y1), Math.Round(line.X2), Math.Round(line.Y2), line.Set, line.Planned));
    }

    [Fact]
    public void ATakenWeaponSetNode_GetsAQuietRingInItsSetsColour()
    {
        var t = TreeOf((1, 2), (2, 3));
        var tracker = new TalentTracker(null, 0, 0, [], null, null) { TakenSets = new Dictionary<int, int> { [3] = 2 } };
        var ring = Assert.Single(TreeGlows.For(tracker, t, new TreeFit(0.17, 0, 0, 10, 0)));
        Assert.Equal((GlowKind.WeaponSet, 2, false), (ring.Kind, ring.Set, ring.Next));
    }

    // ---- where the sets come from ----

    static string Code(string spec, string rest = "") => PobCode.FromXml(
        $"<PathOfBuilding2><Build level=\"60\" className=\"Witch\" mainSocketGroup=\"1\"/><Tree activeSpec=\"1\">{spec}</Tree>{rest}</PathOfBuilding2>");

    [Fact]
    public void Pob_SaysWhichWeaponSetANodeBelongsTo()
    {
        var code = Code("<Spec title=\"A\" nodes=\"1,2,3,4\"><WeaponSet1 nodes=\"3\"/><WeaponSet2 nodes=\"4,99\"/></Spec>");
        var expected = new Dictionary<int, int> { [3] = 1, [4] = 2 }; // 99 isn't taken
        Assert.Equal(expected, PobCode.Decode(code).WeaponSets);
        Assert.Equal(expected, PobCode.DecodeStages(code).Single().WeaponSets);
        var moved = Code("<Spec title=\"A\" nodes=\"1,2,3,4\"><WeaponSet1 nodes=\"4\"/><WeaponSet2 nodes=\"3\"/></Spec>");
        Assert.NotEqual(PobCode.Decode(code).Fingerprint, PobCode.Decode(moved).Fingerprint);
    }

    [Fact]
    public void AWeaponLine_IsNamedByItsWeaponAndItsOwnSkills()
    {
        const string rest = """
            <Items activeItemSet="1"><Item id="1">Rarity: RARE
            Dire Song
            Rattling Sceptre</Item><Item id="4">Rarity: RARE
            Sol Roar
            Rending Staff</Item><ItemSet id="1"><Slot name="Weapon 1" itemId="1"/><Slot name="Weapon 1 Swap" itemId="4"/></ItemSet></Items>
            <Skills><Skill enabled="true" set1="true" set2="false"><Gem nameSpec="Skeletal Warrior"/><Gem nameSpec="Meat Shield I"/></Skill>
            <Skill enabled="true" set1="false" set2="true"><Gem nameSpec="Soulrend"/></Skill>
            <Skill enabled="true" set1="true" set2="true"><Gem nameSpec="Contagion"/></Skill></Skills>
            """;
        var b = PobCode.Decode(Code("<Spec nodes=\"1,3,4\"><WeaponSet1 nodes=\"3\"/><WeaponSet2 nodes=\"4\"/></Spec>", rest));
        Assert.Equal(["Rattling Sceptre · Skeletal Warrior", "Rending Staff · Soulrend"], [b.WeaponLineName(1), b.WeaponLineName(2)]);
        Assert.Equal("Weapon set 1", Build(Set(1), new() { [3] = 1 }).WeaponLineName(1)); // nothing known about it
    }

    [Fact]
    public void AMaxrollGuide_KeepsItsWeaponSets()
    {
        var data = JsonSerializer.Serialize(new { items = new { }, profiles = new[] { new { name = "End", passives = new { active = 0, variants = new[] {
            new { history = new object[] { 1, 2, new { id = 3, set = 1 }, new { id = 4, set = 2 }, new { id = 5, set = 1 }, new { remove = new[] { 5 } } } } } } } } });
        var stage = MaxrollPlanner.Parse(JsonSerializer.Serialize(new { name = "G", data }), null).Stages.Single();
        Assert.Equal(new Dictionary<int, int> { [3] = 1, [4] = 2 }, stage.WeaponSets);
    }
}
