namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>
/// The buff/debuff bar: square icon slots side by side along the top of the region, each with a 3-px duration strip
/// under it. Icons are matched to wiki icon templates by normalised cross-correlation on 16×16 grey.
/// </summary>
// ponytail: fixed slot pitch (= slot side) and left-aligned slots; tune on the owner's screenshots.
public static class BuffBar
{
    /// <summary>Height of the duration strip under each icon, in pixels.</summary>
    public const int Strip = 3;
    const int Side = 16;

    /// <summary>
    /// Mechanic id → remaining fraction 0..1 (bright share of its strip), or null when its strip shows no bar.
    /// Slot side = region height − <see cref="Strip"/>; a slot counts when its best template scores ≥ <paramref name="minScore"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, double?> Match(Frame region, IReadOnlyDictionary<string, float[]> templates, double minScore = 0.8)
    {
        var found = new Dictionary<string, double?>();
        var s = region.Height - Strip;
        if (s < 4 || templates.Count == 0) return found;
        for (var x0 = 0; x0 + s <= region.Width; x0 += s)
        {
            var grey = Grey16(region, x0, 0, s, s);
            var (best, score) = (default(string), minScore);
            foreach (var (id, t) in templates)
                if (Ncc(grey, t) is var c && c >= score) (best, score) = (id, c);
            if (best is null || found.ContainsKey(best)) continue;
            var lit = 0;
            for (var y = s; y < region.Height; y++)
                for (var x = x0; x < x0 + s; x++)
                {
                    var (b, g, r) = region.At(x, y);
                    if ((299 * r + 587 * g + 114 * b) / 1000 >= 140) lit++;
                }
            found[best] = lit == 0 ? null : lit / (double)(s * Strip);
        }
        return found;
    }

    /// <summary>A whole icon as a 16×16 grey template (box average), for <see cref="Match"/>.</summary>
    public static float[] Grey16(Frame icon) => Grey16(icon, 0, 0, icon.Width, icon.Height);

    static float[] Grey16(Frame f, int x0, int y0, int w, int h)
    {
        var sum = new float[Side * Side];
        var n = new int[Side * Side];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (b, g, r) = f.At(x0 + x, y0 + y);
                var i = y * Side / h * Side + x * Side / w;
                sum[i] += 0.299f * r + 0.587f * g + 0.114f * b;
                n[i]++;
            }
        for (var i = 0; i < sum.Length; i++) sum[i] = n[i] > 0 ? sum[i] / n[i] : 0;
        return sum;
    }

    /// <summary>Normalised cross-correlation, −1..1; 0 when either side is flat.</summary>
    static double Ncc(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double ma = a.Average(), mb = b.Average(), ab = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            double da = a[i] - ma, db = b[i] - mb;
            ab += da * db;
            aa += da * da;
            bb += db * db;
        }
        return aa < 1e-6 || bb < 1e-6 ? 0 : ab / Math.Sqrt(aa * bb);
    }
}
