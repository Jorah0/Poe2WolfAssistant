using Poe2Assistant.Core.Auras.Screen;

namespace Poe2Assistant.Core.Tree;

/// <summary>
/// The allocated nodes of the in-game passive tree as drawn in one frame. They are not bright but colourful: ring and
/// icon are saturated, while unallocated nodes, their rings and the background are grey. Measured on public screenshots
/// (2026-12); distances are in 4K pixels and follow the window's height.
/// </summary>
// ponytail: works from about scale 0.45 (normal zoom and closer); zoomed far out the discs are too small and the fit
// says so by returning null. Smaller limits found more there but also false ones.
public static class NodeSpots
{
    const double MinR = 20, MaxR = 56, HoleR = 20, PeakWindow = 12, IsolationAt = 1.45, IsolationMax = 0.38;

    /// <summary>
    /// Discs of colourful pixels: small holes are filled, the points furthest from the edge are kept when that distance
    /// is a node's radius (connectors are thinner, artwork is bigger) and the ring around them is mostly unlit. The bands
    /// where the play HUD and the points panel stay visible are skipped. Largest first.
    /// </summary>
    public static IReadOnlyList<(double X, double Y, double R)> Find(Frame f)
    {
        int w = f.Width, h = f.Height;
        if (w < 3 || h < 3) return [];
        var k = h / 2160.0;
        var lit = new bool[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (b, g, r) = f.At(x, y);
                int max = Math.Max(b, Math.Max(g, r)), min = Math.Min(b, Math.Min(g, r));
                lit[y * w + x] = max >= 60 && max - min >= 25;
            }
        FillHoles(lit, w, h, Math.PI * HoleR * k * HoleR * k);
        var edge = EdgeDistance(lit, w, h);

        var found = new List<(double X, double Y, double R)>();
        var win = Math.Max(3, (int)(PeakWindow * k));
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double d = edge[y * w + x];
                if (d < MinR * k || d > MaxR * k || Hud((double)x / w, (double)y / h) || !Peak(edge, w, h, x, y, win)) continue;
                if (found.Any(s => Math.Abs(s.X - x) <= win && Math.Abs(s.Y - y) <= win)) continue; // the same flat top
                if (RingLit(lit, w, h, x, y, IsolationAt * d) <= IsolationMax) found.Add((x, y, d));
            }
        return found.OrderByDescending(s => s.R).ToList();
    }

    /// <summary>Title bar, globes with flasks and skills, and the points panel (fractions of the window).</summary>
    static bool Hud(double x, double y) => y < 0.05 || (y > 0.79 && x is < 0.27 or > 0.73) || (x > 0.86 && y < 0.25);

    static bool Peak(float[] edge, int w, int h, int x, int y, int win)
    {
        var d = edge[y * w + x];
        for (var v = Math.Max(0, y - win); v <= Math.Min(h - 1, y + win); v++)
            for (var u = Math.Max(0, x - win); u <= Math.Min(w - 1, x + win); u++)
                if (edge[v * w + u] > d) return false;
        return true;
    }

    static double RingLit(bool[] lit, int w, int h, int cx, int cy, double r)
    {
        var n = 0;
        for (var i = 0; i < 48; i++)
        {
            var a = i * Math.PI / 24;
            var x = Math.Clamp((int)Math.Round(cx + r * Math.Cos(a)), 0, w - 1);
            var y = Math.Clamp((int)Math.Round(cy + r * Math.Sin(a)), 0, h - 1);
            if (lit[y * w + x]) n++;
        }
        return n / 48.0;
    }

    /// <summary>Lights every unlit 4-connected area of at most <paramref name="maxArea"/> pixels (the pale parts of an icon).</summary>
    static void FillHoles(bool[] lit, int w, int h, double maxArea)
    {
        var seen = new bool[lit.Length];
        var area = new List<int>();
        for (var start = 0; start < lit.Length; start++)
        {
            if (lit[start] || seen[start]) continue;
            area.Clear();
            area.Add(start);
            seen[start] = true;
            for (var at = 0; at < area.Count; at++)
            {
                int i = area[at], x = i % w;
                if (x > 0) Visit(i - 1);
                if (x < w - 1) Visit(i + 1);
                if (i >= w) Visit(i - w);
                if (i < lit.Length - w) Visit(i + w);
            }
            if (area.Count <= maxArea) foreach (var i in area) lit[i] = true;
        }

        void Visit(int i)
        {
            if (lit[i] || seen[i]) return;
            seen[i] = true;
            area.Add(i);
        }
    }

    /// <summary>Distance of every lit pixel to the nearest unlit one (3-4 chamfer, within a few percent of the true one).</summary>
    static float[] EdgeDistance(bool[] lit, int w, int h)
    {
        const float straight = 0.9619f, diagonal = 1.3604f; // the pair with the smallest worst-case error
        var d = new float[lit.Length];
        for (var i = 0; i < d.Length; i++) d[i] = lit[i] ? float.MaxValue / 2 : 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (d[i] == 0) continue;
                var v = d[i];
                if (x > 0) v = Math.Min(v, d[i - 1] + straight);
                if (y > 0)
                {
                    v = Math.Min(v, d[i - w] + straight);
                    if (x > 0) v = Math.Min(v, d[i - w - 1] + diagonal);
                    if (x < w - 1) v = Math.Min(v, d[i - w + 1] + diagonal);
                }
                d[i] = v;
            }
        for (var y = h - 1; y >= 0; y--)
            for (var x = w - 1; x >= 0; x--)
            {
                var i = y * w + x;
                if (d[i] == 0) continue;
                var v = d[i];
                if (x < w - 1) v = Math.Min(v, d[i + 1] + straight);
                if (y < h - 1)
                {
                    v = Math.Min(v, d[i + w] + straight);
                    if (x < w - 1) v = Math.Min(v, d[i + w + 1] + diagonal);
                    if (x > 0) v = Math.Min(v, d[i + w - 1] + diagonal);
                }
                d[i] = v;
            }
        return d;
    }
}
