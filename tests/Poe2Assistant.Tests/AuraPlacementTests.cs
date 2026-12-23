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

    [Fact]
    public void CanDrag_OnlyInMoveMode_AndNeverWhenLocked()
    {
        var locked = new HashSet<string> { "zone-timer" };
        Assert.False(AuraPlacement.CanDrag(moveMode: false, allLocked: false, locked, "deaths"));
        Assert.True(AuraPlacement.CanDrag(true, false, locked, "deaths"));
        Assert.False(AuraPlacement.CanDrag(true, false, locked, "zone-timer")); // this one is locked
        Assert.True(AuraPlacement.CanDrag(true, false, locked, null));          // the group
        Assert.False(AuraPlacement.CanDrag(true, true, locked, "deaths"));        // lock all
        Assert.False(AuraPlacement.CanDrag(true, true, locked, null));
    }

    [Fact]
    public void Preview_ShowsEverySwitchedOnTrackableAura_SoEachCanBePlaced()
    {
        var f = new AuraEngine(MechanicCatalog.Default).Preview(m => m.Id != "zone-timer");
        Assert.DoesNotContain(f.Shown, a => a.Id == "zone-timer");
        Assert.Contains(f.Shown, a => a.Id == "deaths");
        Assert.All(f.Shown, a => Assert.Contains(a.Id, AuraEngine.TriggerIds));
        // screen auras never get a reading (GGG: one screen read per key press), so there is nothing to place
        var screen = MechanicCatalog.Default.Where(m => m.Source == AuraSource.Screen).Select(m => m.Id).ToHashSet();
        Assert.DoesNotContain(f.Shown, a => screen.Contains(a.Id));
        Assert.Equal(MechanicCatalog.Default.Count(m => m.Source is AuraSource.Log or AuraSource.Build) - 1, f.Shown.Count); // no cap
    }

    [Fact]
    public void SpotsAndLocks_SurviveSaveAndLoad()
    {
        var path = Path.Combine(Path.GetTempPath(), $"auraspots-{Guid.NewGuid():N}.json");
        try
        {
            var s = new Poe2Assistant.Core.Settings.AppSettings { AurasLocked = true };
            s.AuraSpots["deaths"] = new AuraSpot(0.2, 0.7);
            s.LockedAuras.Add("zone-timer");
            s.Save(path);
            var back = Poe2Assistant.Core.Settings.AppSettings.Load(path);
            Assert.True(back.AurasLocked);
            Assert.Equal(new AuraSpot(0.2, 0.7), back.AuraSpots["deaths"]);
            Assert.Contains("zone-timer", back.LockedAuras);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(3800, 2100, 3640, 2060)] // over the right and bottom edge: pulled back in
    [InlineData(-50, -10, 0, 0)]
    [InlineData(100, 200, 100, 200)]     // fits: stays
    public void AnAura_StaysInsideTheGameWindow(double left, double top, double x, double y) =>
        Assert.Equal((x, y), AuraPlacement.Inside((0, 0, 3840, 2160), left, top, 200, 100, 1));

    [Fact]
    public void ASpotSavedBeforeItHadASize_IsNormalSize() =>
        Assert.Equal(new AuraSpot(0.2, 0.7, 1), System.Text.Json.JsonSerializer.Deserialize<AuraSpot>("""{"X":0.2,"Y":0.7}"""));
}
