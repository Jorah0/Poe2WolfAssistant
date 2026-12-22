using Poe2Assistant.Core.Auras.Screen;

namespace Poe2Assistant.Core.Tree;

/// <summary>Round bright marks in a frame: where the allocated nodes of the in-game passive tree are drawn.</summary>
public static class NodeSpots
{
    /// <summary>
    /// 4-connected groups of <paramref name="bright"/> (b, g, r) pixels whose radius is within
    /// [<paramref name="minR"/>, <paramref name="maxR"/>] and that look like discs (fill at least 60% of their box,
    /// box aspect at most 1.3), so connection lines and text are dropped. Centre = the group's centroid. Largest first.
    /// </summary>
    // ponytail: brightness + shape only; a template of the game's node frame would also catch dim (unallocated) nodes,
    // add it when the owner's tree screenshots show the bright marks are not enough.
    public static IReadOnlyList<(double X, double Y, double R)> Find(Frame f, Func<byte, byte, byte, bool> bright, int minR, int maxR)
    {
        int w = f.Width, h = f.Height;
        var lit = new bool[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (b, g, r) = f.At(x, y);
                lit[y * w + x] = bright(b, g, r);
            }

        var found = new List<(double X, double Y, double R)>();
        var stack = new Stack<int>();
        for (var start = 0; start < lit.Length; start++)
        {
            if (!lit[start]) continue;
            lit[start] = false;
            stack.Push(start);
            int n = 0, x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
            long sx = 0, sy = 0;
            while (stack.TryPop(out var i))
            {
                int x = i % w, y = i / w;
                n++; sx += x; sy += y;
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                if (x > 0 && lit[i - 1]) { lit[i - 1] = false; stack.Push(i - 1); }
                if (x < w - 1 && lit[i + 1]) { lit[i + 1] = false; stack.Push(i + 1); }
                if (y > 0 && lit[i - w]) { lit[i - w] = false; stack.Push(i - w); }
                if (y < h - 1 && lit[i + w]) { lit[i + w] = false; stack.Push(i + w); }
            }
            double bw = x1 - x0 + 1, bh = y1 - y0 + 1, radius = (bw + bh) / 4;
            if (radius < minR || radius > maxR || Math.Max(bw, bh) / Math.Min(bw, bh) > 1.3 || n / (bw * bh) < 0.6) continue;
            found.Add(((double)sx / n, (double)sy / n, radius));
        }
        return found.OrderByDescending(s => s.R).ToList();
    }
}
