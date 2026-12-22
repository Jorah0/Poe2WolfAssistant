namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>Flask charges: the region split into equal slots, each read like a globe on bright pixels.</summary>
// ponytail: equal slots and a brightness rule, unverified until the owner's screenshots; per-slot rects if they differ.
public static class FlaskBar
{
    static bool Bright(byte b, byte g, byte r) => (299 * r + 587 * g + 114 * b) / 1000 >= 140;

    /// <summary>Each slot's charge fill 0..1, left to right; null for every slot when the region is too small to split.</summary>
    public static IReadOnlyList<double?> Fills(Frame region, int slots = 5)
    {
        var w = region.Width / slots;
        if (w < 3 || region.Height == 0) return Enumerable.Repeat<double?>(null, slots).ToList();
        return Enumerable.Range(0, slots)
            .Select(i => (double?)Globe.Fill(region, i * w + w / 3, i * w + w * 2 / 3, Bright)).ToList();
    }
}
