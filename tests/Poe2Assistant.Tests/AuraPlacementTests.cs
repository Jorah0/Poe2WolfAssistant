using Poe2Assistant.Core.Auras;

namespace Poe2Assistant.Tests;

public sealed class AuraPlacementTests
{
    [Fact]
    public void GroupOrigin_CentresAt38Percent()
    {
        var (left, top) = AuraPlacement.GroupOrigin((0, 0, 3840, 2160), 0.5, 0.38, 400, 1);
        Assert.Equal(1720, left, 6);
        Assert.Equal(820.8, top, 6);
    }

    [Fact]
    public void AuraLayout_FollowsRect()
    {
        var a = AuraPlacement.GroupOrigin((0, 0, 3840, 2160), 0.5, 0.38, 400, 1);
        var b = AuraPlacement.GroupOrigin((100, 50, 3940, 2210), 0.5, 0.38, 400, 1);
        Assert.Equal(a.Left + 100, b.Left, 6);
        Assert.Equal(a.Top + 50, b.Top, 6);
    }

    [Fact]
    public void GroupOrigin_HandlesDpiScale()
    {
        var (left, top) = AuraPlacement.GroupOrigin((0, 0, 3840, 2160), 0.5, 0.38, 400, 1.5);
        Assert.Equal(1720 / 1.5, left, 6);
        Assert.Equal(820.8 / 1.5, top, 6);
    }

    [Fact]
    public void Fractions_AreTheInverseOfGroupOrigin_AndClamp()
    {
        var game = (-3840, 0, 0, 2160); // second monitor left of the primary
        var (left, top) = AuraPlacement.GroupOrigin(game, 0.3, 0.6, 300, 1.25);
        var (x, y) = AuraPlacement.Fractions(game, left, top, 300, 1.25);
        Assert.Equal(0.3, x, 6);
        Assert.Equal(0.6, y, 6);
        Assert.Equal((1.0, 0.0), AuraPlacement.Fractions(game, 99999, -99999, 300, 1.25));
    }
}
