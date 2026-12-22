using Poe2Assistant.Core.Auras.Screen;
using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Tests;

public sealed class ScreenAnalyserTests
{
    /// <summary>A synthetic BGRA frame; <paramref name="paint"/> gives each pixel's (b, g, r).</summary>
    static Frame Draw(int w, int h, Func<int, int, (byte B, byte G, byte R)> paint)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (b, g, r) = paint(x, y);
                var i = y * w * 4 + x * 4;
                (px[i], px[i + 1], px[i + 2], px[i + 3]) = (b, g, r, 255);
            }
        return new Frame(px, w, h, w * 4);
    }

    static readonly (byte, byte, byte) Dark = (10, 10, 12), White = (240, 240, 240), Red = (20, 20, 200);

    /// <summary>A 32×32 icon with structure (diagonal bands), so cross-correlation has something to match.</summary>
    static (byte, byte, byte) Icon(int x, int y) => ((x + y) / 4 % 2 == 0 ? White : Dark);

    [Fact]
    public void Globe_HalfFilledRed_Returns50()
    {
        var f = Draw(100, 100, (_, y) => y >= 50 ? Red : Dark);
        Assert.InRange(Globe.FillPct(f, Globe.Red)!.Value, 47, 53);
    }

    [Fact]
    public void Globe_DarkFrame_ReturnsNull() =>
        Assert.Null(Globe.FillPct(Draw(100, 100, (_, _) => Dark), Globe.Red));

    [Fact]
    public void FlaskBar_ThreeOfFiveFull()
    {
        var f = Draw(250, 100, (x, _) => x / 50 < 3 ? White : Dark);
        var fills = FlaskBar.Fills(f);
        Assert.Equal(5, fills.Count);
        for (var i = 0; i < 3; i++) Assert.InRange(fills[i]!.Value, 0.97, 1.0);
        for (var i = 3; i < 5; i++) Assert.Equal(0, fills[i]!.Value, 3);
    }

    [Fact]
    public void BuffBar_FindsTemplateAtSlot2_WithDuration60()
    {
        const int s = 32; // slot side; the region is the slots plus the 3-px duration strip
        var template = BuffBar.Grey16(Draw(s, s, Icon));
        var f = Draw(s * 5, s + BuffBar.Strip, (x, y) =>
        {
            var slot = x / s;
            if (y >= s) return slot == 2 && x % s < s * 6 / 10 ? White : Dark; // 60% of slot 2's strip lit
            return slot == 2 ? Icon(x % s, y) : Dark;
        });
        var found = BuffBar.Match(f, new Dictionary<string, float[]> { ["ignited"] = template });
        Assert.InRange(found["ignited"]!.Value, 0.55, 0.65);
        Assert.Single(found);
    }

    [Fact]
    public void BuffBar_NoMatchBelowScore()
    {
        const int s = 32;
        var template = BuffBar.Grey16(Draw(s, s, Icon));
        var rng = new Random(7);
        var f = Draw(s * 5, s + BuffBar.Strip, (_, _) => { var v = (byte)rng.Next(256); return (v, v, v); });
        Assert.Empty(BuffBar.Match(f, new Dictionary<string, float[]> { ["ignited"] = template }));
    }

    [Fact]
    public void Region_ToPixels_HandlesNegativeOrigin() =>
        Assert.Equal((-1920, 1080, 384, 216), new OcrRegion(0.5, 0.5, 0.1, 0.1).ToPixels(-3840, 0, 3840, 2160));

    [Fact]
    public void Crop_TakesTheRegionsPixels()
    {
        var f = Draw(100, 100, (x, y) => x >= 50 && y >= 50 ? Red : Dark);
        var c = f.Crop(new OcrRegion(0.5, 0.5, 0.5, 0.5));
        Assert.Equal((50, 50, 200), (c.Width, c.Height, c.Stride));
        Assert.Equal(200, c.Bgra[2]); // top-left of the crop is red
    }
}
