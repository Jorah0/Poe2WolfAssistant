using System.Runtime.InteropServices;

namespace Poe2Assistant.Core.Tree;

/// <summary>Where the passive tree sits on screen: screen = <see cref="Scale"/>·tree + (<see cref="Dx"/>, <see cref="Dy"/>) (it never rotates).</summary>
/// <param name="Inliers">Allocated nodes that had a bright spot where the fit puts them.</param>
/// <param name="Rms">Their mean distance from those spots, in pixels.</param>
public sealed record TreeFit(double Scale, double Dx, double Dy, int Inliers, double Rms)
{
    public (double X, double Y) ToScreen((double X, double Y) tree) => (Scale * tree.X + Dx, Scale * tree.Y + Dy);
}

/// <summary>One ring to draw on the in-game tree, in game-window pixels: a guide pick (green, numbered) or the AI's (blue).</summary>
public sealed record TreeGlow(double X, double Y, double Radius, bool Guide, int? Order, bool Next);

/// <summary>
/// Pure: fits the passive tree layout to the screen. B1 from the bright allocated-node spots, B2 from the nodes the
/// player hovers. No confident fit returns null: a glow on the wrong node is worse than none.
/// </summary>
public static class TreeRegistration
{
    const int TopSpots = 40, CellPx = 16;
    const double PanPx = 400, MinHoverApartPx = 200;

    /// <summary>
    /// The fit that puts the most <paramref name="allocated"/> tree positions within <paramref name="tolPx"/> of a spot
    /// (spots largest first, as <see cref="NodeSpots.Find"/> returns them). Accepted when at least
    /// max(<paramref name="minInliers"/>, 30% of the allocated nodes it puts on screen) agree. Tries scales near
    /// <paramref name="previous"/> first (a small pan or zoom), then a sweep over every zoom level.
    /// </summary>
    public static TreeFit? Fit(IReadOnlyList<(double X, double Y)> spots, IReadOnlyList<(double X, double Y)> allocated,
        TreeFit? previous = null, double tolPx = 6, int minInliers = 6)
    {
        if (spots.Count < minInliers || allocated.Count < minInliers) return null;
        var grid = new SpotGrid(spots, tolPx);
        if (previous is not null)
        {
            var near = Enumerable.Range(0, 7).Select(i => previous.Scale * (0.97 + 0.01 * i));
            if (Search(near, spots, allocated, grid, tolPx, minInliers, (s, n) => Dist(previous.ToScreen(n), s) <= PanPx) is { } f) return f;
        }
        // ponytail: 160 geometric steps over 0.02–0.6 px/unit (the plan's 40 are ~9% apart: a node 2000 units from the
        // anchor lands 30 px off at 4K); a coarse-to-fine search would cut the work if the tree fit ever shows in a profile.
        const int steps = 160;
        var sweep = Enumerable.Range(0, steps).Select(i => 0.02 * Math.Pow(0.6 / 0.02, i / (double)(steps - 1)));
        return Search(sweep, spots, allocated, grid, tolPx, minInliers, null);
    }

    /// <summary>Two hovered nodes at least 200 px apart on screen give the fit directly; closer ones are too imprecise.</summary>
    public static TreeFit? FromHovers(((double X, double Y) Tree, (double X, double Y) Screen) a, ((double X, double Y) Tree, (double X, double Y) Screen) b)
    {
        var screen = Dist(a.Screen, b.Screen);
        var tree = Dist(a.Tree, b.Tree);
        if (screen < MinHoverApartPx || tree <= 0) return null;
        var s = screen / tree;
        return new TreeFit(s, (a.Screen.X + b.Screen.X - s * (a.Tree.X + b.Tree.X)) / 2,
            (a.Screen.Y + b.Screen.Y - s * (a.Tree.Y + b.Tree.Y)) / 2, 2, 0);
    }

    /// <summary>Keeps the scale, moves the translation so <paramref name="tree"/> lands on <paramref name="screen"/> (a hovered node).</summary>
    public static TreeFit Reanchor(TreeFit fit, (double X, double Y) tree, (double X, double Y) screen) =>
        fit with { Dx = screen.X - fit.Scale * tree.X, Dy = screen.Y - fit.Scale * tree.Y };

    /// <summary>The fit puts the hovered node's tree position within <paramref name="tolPx"/> of where the player hovers.</summary>
    public static bool Confirms(TreeFit fit, (double X, double Y) tree, (double X, double Y) screen, double tolPx = 12) =>
        Dist(fit.ToScreen(tree), screen) <= tolPx;

    /// <summary>
    /// B2 for one key press. <paramref name="b1"/> is this press's B1 fit, <paramref name="kept"/> the hover-made fit
    /// from earlier presses (null if none), <paramref name="named"/> the tree positions of every node with the hovered
    /// tooltip's name, <paramref name="at"/> the cursor. A name shared by many nodes is the one nearest the cursor.
    /// A B1 fit is re-anchored on the hovered node only when it is off by at most <paramref name="maxShiftPx"/> (a larger
    /// gap is an OCR misread, not a pan). Without B1 the hover-made fit stays until a hovered node disagrees with it.
    /// Returns the fit to draw with and whether it is hover-made; (null, false) asks for new hovers.
    /// </summary>
    public static (TreeFit? Fit, bool FromHovers) Hover(TreeFit? b1, TreeFit? kept, IReadOnlyList<(double X, double Y)> named,
        (double X, double Y)? at, double maxShiftPx = 150)
    {
        if (b1 is not null)
        {
            if (at is not { } a || named.Count == 0) return (b1, false);
            var hovered = named.MinBy(p => Dist(b1.ToScreen(p), a));
            var off = Dist(b1.ToScreen(hovered), a);
            return (Confirms(b1, hovered, a) || off > maxShiftPx ? b1 : Reanchor(b1, hovered, a), false);
        }
        if (kept is null) return (null, false);
        // ponytail: with nothing hovered the screen can't check a hover-made fit: the glow's 20 s clear is the only limit
        if (at is not { } c || named.Count == 0) return (kept, true);
        return Confirms(kept, named.MinBy(p => Dist(kept.ToScreen(p), c)), c) ? (kept, true) : (null, false);
    }

    static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>
    /// For each scale, every pairing of a top spot with an allocated node votes for a translation (bins of 2·tol);
    /// the best bin of each scale is scored against all spots, the best of those refined by least squares.
    /// </summary>
    static TreeFit? Search(IEnumerable<double> scales, IReadOnlyList<(double X, double Y)> spots, IReadOnlyList<(double X, double Y)> allocated,
        SpotGrid grid, double tolPx, int minInliers, Func<(double X, double Y), (double X, double Y), bool>? pair)
    {
        var top = spots.Take(TopSpots).ToList();
        var bin = 2 * tolPx;
        var votes = new Dictionary<long, (int N, double Sx, double Sy)>();
        TreeFit? best = null;
        foreach (var scale in scales)
        {
            votes.Clear();
            (int N, double Sx, double Sy) win = default;
            foreach (var s in top)
                foreach (var n in allocated)
                {
                    if (pair is not null && !pair(s, n)) continue;
                    double tx = s.X - scale * n.X, ty = s.Y - scale * n.Y;
                    var key = ((long)Math.Floor(tx / bin) << 32) ^ (uint)(int)Math.Floor(ty / bin);
                    ref var v = ref CollectionsMarshal.GetValueRefOrAddDefault(votes, key, out _);
                    v = (v.N + 1, v.Sx + tx, v.Sy + ty);
                    if (v.N > win.N) win = v;
                }
            if (win.N < 2) continue;
            var (inliers, _, _) = Score(new TreeFit(scale, win.Sx / win.N, win.Sy / win.N, 0, 0), allocated, grid, tolPx);
            if (best is null || inliers > best.Inliers) best = new TreeFit(scale, win.Sx / win.N, win.Sy / win.N, inliers, 0);
        }
        return best is null ? null : Refine(best, allocated, grid, tolPx, minInliers);
    }

    static TreeFit? Refine(TreeFit fit, IReadOnlyList<(double X, double Y)> allocated, SpotGrid grid, double tolPx, int minInliers)
    {
        var (inliers, onScreen, pairs) = Score(fit, allocated, grid, tolPx);
        for (var round = 0; round < 3 && pairs.Count >= 2; round++)
        {
            // least squares for screen = s·tree + t over the matched pairs
            double tx = pairs.Average(p => p.Tree.X), ty = pairs.Average(p => p.Tree.Y);
            double sx = pairs.Average(p => p.Spot.X), sy = pairs.Average(p => p.Spot.Y);
            double num = 0, den = 0;
            foreach (var (t, s) in pairs) { num += (t.X - tx) * (s.X - sx) + (t.Y - ty) * (s.Y - sy); den += (t.X - tx) * (t.X - tx) + (t.Y - ty) * (t.Y - ty); }
            if (den <= 0) break;
            var scale = num / den;
            var next = new TreeFit(scale, sx - scale * tx, sy - scale * ty, 0, 0);
            var scored = Score(next, allocated, grid, tolPx);
            if (scored.Inliers < inliers) break;
            (fit, inliers, onScreen, pairs) = (next, scored.Inliers, scored.OnScreen, scored.Pairs);
        }
        if (inliers < Math.Max(minInliers, Math.Ceiling(0.3 * onScreen))) return null;
        var rms = Math.Sqrt(pairs.Average(p => Math.Pow(Dist(fit.ToScreen(p.Tree), p.Spot), 2)));
        return fit with { Inliers = inliers, Rms = rms };
    }

    /// <summary>Allocated nodes with a spot within tolerance of their prediction, how many land on screen, and the matches.</summary>
    static (int Inliers, int OnScreen, List<((double X, double Y) Tree, (double X, double Y) Spot)> Pairs) Score(
        TreeFit fit, IReadOnlyList<(double X, double Y)> allocated, SpotGrid grid, double tolPx)
    {
        var pairs = new List<((double X, double Y), (double X, double Y))>();
        var onScreen = 0;
        foreach (var n in allocated)
        {
            var p = fit.ToScreen(n);
            if (!grid.Covers(p)) continue;
            onScreen++;
            if (grid.Nearest(p, tolPx) is { } s) pairs.Add((n, s));
        }
        return (pairs.Count, onScreen, pairs);
    }

    /// <summary>Spots hashed into 16-px cells; "on screen" = inside the spots' bounding box (plus tolerance).</summary>
    sealed class SpotGrid
    {
        readonly Dictionary<long, List<(double X, double Y)>> _cells = [];
        readonly double _x0, _y0, _x1, _y1;

        public SpotGrid(IReadOnlyList<(double X, double Y)> spots, double tol)
        {
            (_x0, _y0, _x1, _y1) = (spots.Min(s => s.X) - tol, spots.Min(s => s.Y) - tol, spots.Max(s => s.X) + tol, spots.Max(s => s.Y) + tol);
            foreach (var s in spots)
            {
                var key = Key((int)Math.Floor(s.X / CellPx), (int)Math.Floor(s.Y / CellPx));
                if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = [];
                list.Add(s);
            }
        }

        static long Key(int cx, int cy) => ((long)cx << 32) ^ (uint)cy;

        public bool Covers((double X, double Y) p) => p.X >= _x0 && p.X <= _x1 && p.Y >= _y0 && p.Y <= _y1;

        public (double X, double Y)? Nearest((double X, double Y) p, double tol)
        {
            (double X, double Y)? best = null;
            var bestD = tol * tol;
            for (var cx = (int)Math.Floor((p.X - tol) / CellPx); cx <= (int)Math.Floor((p.X + tol) / CellPx); cx++)
                for (var cy = (int)Math.Floor((p.Y - tol) / CellPx); cy <= (int)Math.Floor((p.Y + tol) / CellPx); cy++)
                    if (_cells.TryGetValue(Key(cx, cy), out var list))
                        foreach (var s in list)
                            if ((s.X - p.X) * (s.X - p.X) + (s.Y - p.Y) * (s.Y - p.Y) is var d && d <= bestD) (best, bestD) = (s, d);
            return best;
        }
    }
}

/// <summary>The tracker's picks as rings on the in-game tree (same colours and rules as the talent tracker).</summary>
public static class TreeGlows
{
    /// <summary>
    /// The guide's next nodes (numbered in tracker order, the first is next) and the AI's pick (next only when the guide
    /// has none). Nodes without an id, unknown to the tree, without a place, or on an ascendancy are left out: the first
    /// version glows the main tree only. Radius by kind (small 1, notable 1.4, keystone 1.8) and zoom (scale / 0.17).
    /// </summary>
    public static IReadOnlyList<TreeGlow> For(TalentTracker tracker, PassiveTree tree, TreeFit fit, double baseRadiusPx = 26)
    {
        TreeGlow? Place(TrackerNode t, bool guide, int? order, bool next)
        {
            if (t.Id is not { } id || !tree.Nodes.TryGetValue(id, out var n) || n.Ascendancy is not null || n.Pos is not { } pos) return null;
            var kind = n.Kind switch { NodeKind.Keystone => 1.8, NodeKind.Notable => 1.4, _ => 1.0 };
            var (x, y) = fit.ToScreen(pos);
            return new TreeGlow(x, y, baseRadiusPx * kind * fit.Scale / 0.17, guide, order, next);
        }

        var glows = new List<TreeGlow>();
        for (var i = 0; i < tracker.Next.Count; i++)
            if (Place(tracker.Next[i], true, i + 1, i == 0) is { } g) glows.Add(g);
        if (tracker.AiPick is { } ai && Place(ai, false, null, tracker.Next.Count == 0) is { } a) glows.Add(a);
        return glows;
    }
}
