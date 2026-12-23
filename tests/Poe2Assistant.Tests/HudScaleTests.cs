using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Tests;

public sealed class HudScaleTests
{
    static readonly (int L, int T, int R, int B) Uhd = (0, 0, 3840, 2160);

    [Theory]
    [InlineData(2160, 1.5, 1.0)] // both usual desktops keep today's look: 4K at 150%…
    [InlineData(1440, 1.0, 1.0)] // …and 1440p at 100%
    [InlineData(2160, 1.0, 1.5)] // Windows doesn't enlarge it, so the app does
    [InlineData(720, 1.0, 0.6)]  // a small window: smaller, but readable
    public void DrawnSize_IsTheSameShareOfTheGameWindow_WhateverWindowsScaling(int height, double dpi, double expected) =>
        Assert.Equal(expected, HudScale.Draw(height, 1, dpi), 3);

    [Theory]
    [InlineData(1.0, 120, 1.1)]
    [InlineData(1.0, -120, 0.9)]
    [InlineData(3.0, 120, 3.0)]
    [InlineData(0.4, -120, 0.4)]
    public void OneWheelNotch_IsATenth_WithinLimits(double from, int delta, double expected) => Assert.Equal(expected, HudScale.Step(from, delta), 6);

    [Theory]
    [InlineData(2160, 1.0, 1.0)]  // the 4K look stays as it was
    [InlineData(1080, 1.0, 0.5)]  // a half-size game window: half-size auras
    [InlineData(2160, 1.5, 1.5)]  // the player's own size on top
    [InlineData(200, 1.0, 0.4)]   // never too small to read
    [InlineData(2160, 99, 3.0)]
    [InlineData(2160, double.NaN, 1.0)] // a broken settings file
    public void Size_FollowsTheGameWindowAndThePlayersChoice(int height, double user, double expected) =>
        Assert.Equal(expected, HudScale.Factor(height, user), 3);

    [Theory]
    [InlineData(HudAnchor.Left)]
    [InlineData(HudAnchor.Centre)]
    [InlineData(HudAnchor.Right)]
    public void At16By9_AnAreaIsPlainFractions(HudAnchor anchor)
    {
        var r = new OcrRegion(0.25, 0.1, 0.5, 0.2);
        Assert.Equal((960, 216, 1920, 432), HudScale.ToPixels(r, anchor, Uhd));
    }

    [Fact]
    public void OnUltrawide_AnAreaKeepsItsShapeAndItsCorner()
    {
        var wide = (0, 0, 5120, 2160); // the HUD is drawn by height: corners stay in the corners, nothing stretches
        var globe = new OcrRegion(0, 0.8, 0.1, 0.2);
        Assert.Equal((0, 1728, 384, 432), HudScale.ToPixels(globe, HudAnchor.Left, wide));
        Assert.Equal((5120 - 384, 1728, 384, 432), HudScale.ToPixels(globe with { X = 0.9 }, HudAnchor.Right, wide));
        Assert.Equal((2560 - 192, 0, 384, 432), HudScale.ToPixels(new(0.45, 0, 0.1, 0.2), HudAnchor.Centre, wide));
    }

    [Theory]
    [InlineData(0, 0, 3840, 2160)]
    [InlineData(-5120, 40, 0, 2200)] // ultrawide on a monitor to the left
    [InlineData(100, 100, 1380, 1124)] // 5:4 window
    public void AnAreaDraggedOnScreen_ComesBackToTheSamePixels(int l, int t, int r, int b)
    {
        var game = (l, t, r, b);
        foreach (var anchor in Enum.GetValues<HudAnchor>())
        {
            var px = (X: l + 200, Y: t + 300, W: 250, H: 120);
            Assert.Equal(px, HudScale.ToPixels(HudScale.FromPixels(px, anchor, game), anchor, game));
        }
    }

    [Fact]
    public void AnEmptyGameWindow_GivesAnEmptyArea_NotAnError() =>
        Assert.Equal((5, 5, 0, 0), HudScale.ToPixels(HudScale.FromPixels((1, 1, 1, 1), HudAnchor.Left, (5, 5, 5, 5)), HudAnchor.Left, (5, 5, 5, 5)));
}
