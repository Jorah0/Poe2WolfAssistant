namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>How full a life or mana globe is, from its liquid colour. Pixels only.</summary>
// ponytail: colour rules guessed from PoE2's globes; tune on the owner's 4K screenshots (ES is not read yet).
public static class Globe
{
    /// <summary>Life liquid: clearly red.</summary>
    public static bool Red(byte b, byte g, byte r) => r >= 100 && r >= 2 * g && r >= 2 * b;
    /// <summary>Mana liquid: clearly blue.</summary>
    public static bool Blue(byte b, byte g, byte r) => b >= 100 && b >= 1.6 * r && b >= 1.2 * g;

    /// <summary>
    /// Fill in % of the region's height: the topmost row whose middle third of columns is at least 30% liquid.
    /// Null when under 2% of the region is liquid colour (globe hidden, a loading screen, the wrong region).
    /// </summary>
    public static double? FillPct(Frame region, Func<byte, byte, byte, bool> liquid)
    {
        if (region.Width == 0 || region.Height == 0) return null;
        var liquidPx = 0;
        for (var y = 0; y < region.Height; y++)
            for (var x = 0; x < region.Width; x++)
            {
                var (b, g, r) = region.At(x, y);
                if (liquid(b, g, r)) liquidPx++;
            }
        if (liquidPx < 0.02 * region.Width * region.Height) return null;
        return 100 * Fill(region, region.Width / 3, Math.Max(region.Width / 3 + 1, region.Width * 2 / 3), liquid);
    }

    /// <summary>0..1: share of the height from the bottom up to the topmost row with ≥ 30% matching pixels in [x0, x1).</summary>
    internal static double Fill(Frame f, int x0, int x1, Func<byte, byte, byte, bool> match)
    {
        for (var y = 0; y < f.Height; y++)
        {
            var hits = 0;
            for (var x = x0; x < x1; x++)
            {
                var (b, g, r) = f.At(x, y);
                if (match(b, g, r)) hits++;
            }
            if (hits >= 0.3 * (x1 - x0)) return (f.Height - y) / (double)f.Height;
        }
        return 0;
    }
}
