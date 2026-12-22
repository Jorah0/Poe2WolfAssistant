using Poe2Assistant.Core.Auras;

namespace Poe2Assistant.Tests;

public sealed class ReferenceShotsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("p2a-ref").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    static readonly DateTimeOffset Now = new(2026, 12, 21, 14, 3, 9, TimeSpan.Zero);

    [Fact]
    public void Take_FollowsChecklistOrder_ThenExtra()
    {
        var shots = new ReferenceShots(_dir);
        var taken = Enumerable.Range(0, 9).Select(_ => shots.Take(Now)).ToList();
        Assert.Equal([ShotKind.Play, ShotKind.Buffs, ShotKind.Boss, ShotKind.TreeNear, ShotKind.TreeMid, ShotKind.TreeFar,
            ShotKind.Tooltip, ShotKind.Extra, ShotKind.Extra], taken);
        Assert.Null(shots.NextWanted);
    }

    [Fact]
    public void Checklist_PersistsAcrossInstances()
    {
        var first = new ReferenceShots(_dir);
        first.Take(Now);
        first.Take(Now);
        Assert.Equal(ShotKind.Boss, new ReferenceShots(_dir).NextWanted);
    }

    [Theory]
    [InlineData("not json {")]
    [InlineData("")]
    [InlineData("null")]
    public void CorruptChecklist_StartsOver(string content)
    {
        File.WriteAllText(Path.Combine(_dir, "checklist.json"), content);
        Assert.Equal(ShotKind.Play, new ReferenceShots(_dir).NextWanted);
    }

    [Fact]
    public void Checklist_IgnoresUnknownNames()
    {
        File.WriteAllText(Path.Combine(_dir, "checklist.json"), """["Play","Bogus"]""");
        Assert.Equal(ShotKind.Buffs, new ReferenceShots(_dir).NextWanted);
    }

    [Fact]
    public void MissingChecklist_StartsAtPlay() =>
        Assert.Equal(ShotKind.Play, new ReferenceShots(Path.Combine(_dir, "nope")).NextWanted);

    [Fact]
    public void Prompt_NamesWhatIsNeeded_AndCount()
    {
        var shots = new ReferenceShots(_dir);
        Assert.Equal("Reference shots: press Alt+Shift+P for normal play (1 of 7)", shots.Prompt());
        shots.Take(Now);
        var p = shots.Prompt();
        Assert.NotNull(p);
        Assert.Contains("buffs", p, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("(2 of 7)", p);
    }

    [Fact]
    public void Prompt_NullWhenDone()
    {
        var shots = new ReferenceShots(_dir);
        for (var i = 0; i < 7; i++) shots.Take(Now);
        Assert.Null(shots.Prompt());
    }

    [Fact]
    public void PathFor_UsesDateFolderAndSize()
    {
        var path = new ReferenceShots(_dir).PathFor(ShotKind.Play, Now, 3840, 2160);
        Assert.Equal(Path.Combine(_dir, "2026-12-21", "play-140309-3840x2160.png"), path);
    }

    [Fact]
    public void Prune_KeepsNewest40()
    {
        var shots = new ReferenceShots(_dir);
        // 45 shots over two days, given out of order: the 5 oldest go
        var all = Enumerable.Range(0, 45)
            .Select(i => shots.PathFor(i % 2 == 0 ? ShotKind.Play : ShotKind.TreeFar, Now.AddMinutes(-i * 60), 3840, 2160))
            .Reverse().ToList();
        var gone = shots.Prune(all);
        Assert.Equal(5, gone.Count);
        Assert.Equal(all.Take(5).OrderBy(p => p), gone.OrderBy(p => p)); // Reverse put the 5 oldest first
        Assert.Empty(shots.Prune(all.Take(40)));
    }
}
