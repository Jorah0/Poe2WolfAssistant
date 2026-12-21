using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class PassiveTreeTests
{
    static PassiveTree Mini() { using var f = File.OpenRead(Path.Combine("Fixtures", "tree-mini.json")); return PassiveTree.Load(f); }

    [Fact]
    public void Load_builds_symmetric_neighbours_and_kinds()
    {
        var t = Mini();
        Assert.Contains(2, t.Nodes[3].Neighbours);
        Assert.Contains(3, t.Nodes[2].Neighbours);
        Assert.Contains(4, t.Nodes[5].Neighbours);
        Assert.Contains(5, t.Nodes[4].Neighbours);
        Assert.Equal(NodeKind.ClassStart, t.Nodes[1].Kind);
        Assert.Equal(NodeKind.Notable, t.Nodes[5].Kind);
        Assert.Equal(NodeKind.Keystone, t.Nodes[6].Kind);
        Assert.Equal(NodeKind.AscendancyStart, t.Nodes[8].Kind);
        Assert.Equal("Blood Mage", t.Nodes[9].Ascendancy);
    }

    [Fact]
    public void Frontier_has_cost_one_neighbours_and_notables_with_path()
    {
        var f = Mini().Frontier(new HashSet<int> { 1, 2 }, "Blood Mage");
        Assert.Equal(new[] { 3, 5, 6 }, f.Select(x => x.Node.Id).Order());
        var notable = f.Single(x => x.Node.Id == 5);
        Assert.Equal(3, notable.PointCost);
        Assert.Equal(new[] { 3, 4, 5 }, notable.Path);
        Assert.Equal(1, f.Single(x => x.Node.Id == 6).PointCost);
    }

    [Fact]
    public void Frontier_excludes_images_other_ascendancies_and_never_enters_ascendancy_from_main_tree()
    {
        var ids = Mini().Frontier(new HashSet<int> { 1, 2, 3, 4 }, "Blood Mage").Select(x => x.Node.Id).ToList();
        Assert.DoesNotContain(7, ids);
        Assert.DoesNotContain(10, ids);
        Assert.DoesNotContain(8, ids);
        Assert.DoesNotContain(9, ids);
        Assert.DoesNotContain(1, ids);
    }

    [Fact]
    public void Ascendancy_notable_appears_once_its_start_is_allocated()
    {
        var f = Mini().Frontier(new HashSet<int> { 1, 2, 8 }, "Blood Mage");
        Assert.Equal(1, f.Single(x => x.Node.Id == 9).PointCost);
    }

    [Fact]
    public void Max_depth_limits_notable_reach() =>
        Assert.DoesNotContain(Mini().Frontier(new HashSet<int> { 1, 2 }, "Blood Mage", maxDepth: 1), x => x.Node.Id == 5);
}
