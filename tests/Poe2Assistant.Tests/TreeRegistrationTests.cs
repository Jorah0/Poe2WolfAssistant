using System.Diagnostics;
using System.Text.Json.Nodes;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Auras.Screen;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public sealed class TreeRegistrationTests
{
    /// <summary>
    /// A tree-like layout in tree units: <paramref name="groups"/> groups of 4 nodes on an 82-unit orbit (PoB's
    /// orbit maths), scattered over ±<paramref name="span"/>. The repo's tree fixtures hold 10 nodes, too few for a fit.
    /// </summary>
    static List<(double X, double Y)> Layout(int groups, int seed, double span = 2500)
    {
        var rnd = new Random(seed);
        var pts = new List<(double X, double Y)>();
        for (var g = 0; g < groups; g++)
        {
            double cx = rnd.NextDouble() * 2 * span - span, cy = rnd.NextDouble() * 2 * span - span;
            for (var k = 0; k < 4; k++)
            {
                var a = k * Math.PI / 2 + rnd.NextDouble() * 0.3;
                pts.Add((cx + Math.Sin(a) * 82, cy - Math.Cos(a) * 82));
            }
        }
        return pts;
    }

    static List<(double X, double Y)> Project(IEnumerable<(double X, double Y)> tree, double scale, double dx, double dy, int seed = 3)
    {
        var rnd = new Random(seed);
        return tree.Select(p => (scale * p.X + dx + rnd.Next(-1, 2), scale * p.Y + dy + rnd.Next(-1, 2))).ToList();
    }

    static List<(double X, double Y)> Strays(int n, int seed, double w = 3000, double h = 1800)
    {
        var rnd = new Random(seed);
        return Enumerable.Range(0, n).Select(_ => (rnd.NextDouble() * w, rnd.NextDouble() * h)).ToList();
    }

    static void AssertRecovers(TreeFit? fit, IEnumerable<(double X, double Y)> tree, double scale, double dx, double dy)
    {
        Assert.NotNull(fit);
        foreach (var p in tree)
        {
            var (x, y) = fit!.ToScreen(p);
            Assert.InRange(x - (scale * p.X + dx), -2, 2);
            Assert.InRange(y - (scale * p.Y + dy), -2, 2);
        }
    }

    [Fact]
    public void Fit_RecoversKnownTransform_Within2px()
    {
        var a = Layout(20, 1);
        AssertRecovers(TreeRegistration.Fit(Project(a, 0.57, 1500, 900), a), a, 0.57, 1500, 900);
    }

    [Fact]
    public void Fit_Tolerates30PercentStraySpots()
    {
        var a = Layout(20, 1);
        var spots = Project(a, 0.57, 1500, 900).Concat(Strays(24, 7))
            .OrderBy(p => (p.X * 7919 + p.Y) % 101).ToList(); // strays mixed in among the largest
        AssertRecovers(TreeRegistration.Fit(spots, a), a, 0.57, 1500, 900);
    }

    [Fact]
    public void Fit_ReturnsNull_WithTooFewSpots()
    {
        var a = Layout(20, 1);
        Assert.Null(TreeRegistration.Fit(Project(a, 0.57, 1500, 900).Take(5).ToList(), a));
    }

    [Fact]
    public void Fit_ReturnsNull_WhenAllocatedSetDoesNotMatchScreen() =>
        Assert.Null(TreeRegistration.Fit(Project(Layout(20, 1), 0.57, 1500, 900), Layout(20, 2)));

    [Fact]
    public void Fit_UsesPrevious_ForSmallPan()
    {
        // 1.4 px/unit is outside the cold sweep, so only the previous fit can find it
        var a = Layout(20, 1, span: 1000);
        var spots = Project(a, 1.4, 1900, 1100);
        Assert.Null(TreeRegistration.Fit(spots, a));
        AssertRecovers(TreeRegistration.Fit(spots, a, new TreeFit(1.39, 1870, 1120, 80, 0)), a, 1.4, 1900, 1100);
    }

    [Fact]
    public void Fit_Refuses_OneSpotStandingForManyNodes()
    {
        // 40 allocated nodes crowded together, 6 spots: at a tiny zoom they would all "match" the same few spots
        var crowd = Layout(10, 1, span: 60);
        var spots = Strays(6, 9);
        Assert.Null(TreeRegistration.Fit(spots, crowd));
    }

    [Fact]
    public void FromHovers_TakesTheZoomFromXOnly_BecauseTheCursorIsNotOnTheMiddle()
    {
        var f = TreeRegistration.FromHovers(((0, 0), (100, 130)), ((2000, 0), (1100, 90)));
        Assert.NotNull(f);
        Assert.Equal(0.5, f!.Scale, 6);
        Assert.Equal((100, 110), (f.Dx, f.Dy));
    }

    [Theory]
    [InlineData(1000, 250, 100)] // too close together
    [InlineData(2000, 1100, 600)] // the heights don't belong to these two nodes
    [InlineData(2000, 5100, 100)] // no such zoom
    public void FromHovers_ReturnsNull_WhenTheTwoCantBeRight(double treeX, double x, double y) =>
        Assert.Null(TreeRegistration.FromHovers(((0, 0), (100, 100)), ((treeX, 0), (x, y))));

    [Fact]
    public void ToWindow_ScalesTheFitToTheGamesHeight() =>
        Assert.Equal((400, 100), new TreeFit(0.6, 200, 0, 9, 1).ToWindow(1080).ToScreen((1000, 1000 / 3.0)));

    [Fact]
    public void Reanchor_MovesTranslationOnly()
    {
        var f = TreeRegistration.Reanchor(new TreeFit(0.17, 0, 0, 10, 1), (100, 100), (50, 60));
        Assert.Equal(0.17, f.Scale, 9);
        Assert.Equal(33, f.Dx, 9);
        Assert.Equal(43, f.Dy, 9);
        Assert.True(TreeRegistration.Confirms(f, (100, 100), (55, 60)));
        Assert.False(TreeRegistration.Confirms(f, (100, 100), (120, 60)));
    }

    static readonly TreeFit Fit17 = new(0.17, 0, 0, 2, 0);

    [Fact]
    public void Hover_KeepsHoverMadeFit_WhenB1FailsAndNothingHovered() =>
        Assert.Equal((Fit17, true), TreeRegistration.Hover(null, Fit17, [], null));

    [Fact]
    public void Hover_KeepsHoverMadeFit_WhenHoveredNodeAgrees() =>
        Assert.Equal((Fit17, true), TreeRegistration.Hover(null, Fit17, [(1000, 0), (100, 100)], (17, 17)));

    [Fact]
    public void Hover_DropsHoverMadeFit_WhenHoveredNodeDisagrees() =>
        Assert.Equal((null, false), TreeRegistration.Hover(null, Fit17, [(100, 100)], (190, 17)));

    [Fact]
    public void Hover_ReanchorsB1Fit_OnlyWithinPlausibleShift()
    {
        var b1 = new TreeFit(0.17, 0, 0, 20, 1);
        var (near, _) = TreeRegistration.Hover(b1, null, [(100, 100)], (117, 17)); // 100 px off: re-anchored
        Assert.Equal(100, near!.Dx, 9);
        Assert.Same(b1, TreeRegistration.Hover(b1, null, [(100, 100)], (57, 17)).Fit); // the cursor is still on the node: the picture's fit is the better one
        var (far, fromHovers) = TreeRegistration.Hover(b1, null, [(100, 100)], (617, 17)); // 600 px off: an OCR misread
        Assert.Same(b1, far);
        Assert.False(fromHovers);
    }

    [Fact]
    public void NodeSpots_FindsColourfulDiscs_NotGreyOnes_LinesOrTheHud()
    {
        // a quarter of 4K: taken nodes are 5 to 14 px in radius
        const int w = 960, h = 540;
        (int X, int Y)[] taken = [(300, 200), (420, 210), (600, 300)], grey = [(500, 120)], hud = [(60, 480), (900, 60)];
        bool In((int X, int Y)[] at, int x, int y, int r) => at.Any(d => (x - d.X) * (x - d.X) + (y - d.Y) * (y - d.Y) <= r * r);
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                (byte B, byte G, byte R) c = In(taken, x, y, 3) ? ((byte)200, (byte)200, (byte)205) // the pale middle of an icon
                    : In(taken, x, y, 9) || In(hud, x, y, 9) ? ((byte)60, (byte)90, (byte)170)
                    : In(grey, x, y, 9) ? ((byte)90, (byte)95, (byte)100)
                    : y is 200 or 201 && x is > 300 and < 420 ? ((byte)150, (byte)200, (byte)210) // connection
                    : x > 700 && y is > 250 and < 330 ? ((byte)40, (byte)40, (byte)160) : ((byte)17, (byte)12, (byte)9); // artwork: too big
                var i = (y * w + x) * 4;
                (px[i], px[i + 1], px[i + 2], px[i + 3]) = (c.B, c.G, c.R, 255);
            }
        var spots = NodeSpots.Find(new Frame(px, w, h, w * 4));
        Assert.Equal(3, spots.Count);
        foreach (var (dx, dy) in taken)
            Assert.Contains(spots, s => Math.Abs(s.X - dx) <= 1.5 && Math.Abs(s.Y - dy) <= 1.5 && s.R is > 7 and < 11);
    }

    [Fact]
    public void Fit_IsFastEnough()
    {
        var a = Layout(30, 11);
        var spots = Project(a, 0.57, 1500, 900).Concat(Strays(180, 12)).OrderBy(p => (p.X * 7919 + p.Y) % 101).ToList();
        TreeRegistration.Fit(spots.Take(10).ToList(), a.Take(10).ToList()); // JIT warm-up
        var sw = Stopwatch.StartNew();
        TreeRegistration.Fit(spots, a);
        Assert.InRange(sw.ElapsedMilliseconds, 0, 150);
    }

    // ---- glows ----

    /// <summary>The PassiveTreeTests fixture, each node given its own group at (100·id, 0), so every node has a place.</summary>
    static PassiveTree MiniWithPositions()
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine("Fixtures", "tree-mini.json")))!.AsObject();
        root["constants"] = new JsonObject { ["orbitRadii"] = new JsonArray { 0 }, ["orbitAnglesByOrbit"] = new JsonArray { new JsonArray { 0 } } };
        var groups = new JsonArray();
        foreach (var (key, node) in root["nodes"]!.AsObject())
        {
            groups.Add(new JsonObject { ["x"] = 100 * int.Parse(key), ["y"] = 0 });
            node!["group"] = groups.Count;
            node["orbit"] = 0;
            node["orbitIndex"] = 0;
        }
        root["groups"] = groups;
        using var s = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
        return PassiveTree.Load(s);
    }

    static TrackerNode N(PassiveTree t, int id) => new(t.Nodes[id].Name, t.Nodes[id].Kind, Id: id);
    static readonly TreeFit Fit017 = new(0.17, 10, 20, 10, 0);

    [Fact]
    public void Glows_SkipAscendancyAndUnknownIds()
    {
        var t = MiniWithPositions();
        var tracker = new TalentTracker("Act 1", 0, 4,
            [N(t, 3), N(t, 9), new TrackerNode("No id", NodeKind.Small), new TrackerNode("Gone", NodeKind.Small, Id: 999)], N(t, 5), "local");
        var glows = TreeGlows.For(tracker, t, Fit017);
        Assert.Equal(2, glows.Count);
        var guide = glows.Single(g => g.Guide);
        Assert.Equal(61, guide.X, 6);
        Assert.Equal(20, guide.Y, 6);
        Assert.Equal(1, guide.Order);
        var ai = glows.Single(g => !g.Guide);
        Assert.Null(ai.Order);
        Assert.Equal(79 * 0.17, ai.Radius, 6); // notable
    }

    [Fact]
    public void Glows_NextIsFirstGuidePick()
    {
        var t = MiniWithPositions();
        var glows = TreeGlows.For(new TalentTracker("Act 1", 0, 4, [N(t, 3), N(t, 6)], N(t, 5), "local"), t, Fit017);
        Assert.Equal([true, false, false], glows.Select(g => g.Next));
        Assert.Equal([1, 2, (int?)null], glows.Select(g => g.Order));
        Assert.Equal(106 * 0.17, glows[1].Radius, 6); // keystone

        // no guide picks: the AI's pick is the next one
        Assert.True(TreeGlows.For(new TalentTracker(null, 0, 0, [], N(t, 5), "local"), t, Fit017).Single().Next);
        // zoomed in twice as far: rings twice as big
        Assert.Equal(58 * 0.34, TreeGlows.For(new TalentTracker("Act 1", 0, 1, [N(t, 3)], null, null), t, Fit017 with { Scale = 0.34 }).Single().Radius, 6);
    }
}
