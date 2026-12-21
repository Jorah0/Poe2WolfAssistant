using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Tests;

public class StatBoardTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static DateTimeOffset T(int min) => T0.AddMinutes(min);

    [Fact]
    public void Level_is_the_highest_reading_even_when_an_older_pob_is_pasted_later()
    {
        var b = new StatBoard();
        b.Record(new(Stat.Level, 48, Source.Log, T(1)));
        b.Record(new(Stat.Level, 47, Source.Pob, T(5))); // exported earlier, pasted now
        Assert.Equal(48, b.Get(Stat.Level)!.Value);
    }

    [Fact]
    public void Ocr_wins_within_epoch_and_flags_resistance_conflict()
    {
        var b = new StatBoard();
        b.Record(new(Stat.FireRes, 75, Source.Pob, T(1)));
        b.Record(new(Stat.FireRes, 68, Source.Ocr, T(2)));
        Assert.Equal(Source.Ocr, b.Get(Stat.FireRes)!.Source);
        Assert.Equal(Stat.FireRes, Assert.Single(b.Conflicts()).Stat);
    }

    [Fact]
    public void Ocr_still_wins_over_newer_pob_in_same_epoch()
    {
        var b = new StatBoard();
        b.Record(new(Stat.ColdRes, 68, Source.Ocr, T(1)));
        b.Record(new(Stat.ColdRes, 75, Source.Pob, T(2)));
        Assert.Equal(68, b.Get(Stat.ColdRes)!.Value);
    }

    [Fact]
    public void After_build_change_newest_wins_and_old_epoch_does_not_conflict()
    {
        var b = new StatBoard();
        b.Record(new(Stat.FireRes, 68, Source.Ocr, T(1)));
        b.BuildChanged(T(2));
        b.Record(new(Stat.FireRes, 75, Source.Pob, T(3)));
        Assert.Equal(Source.Pob, b.Get(Stat.FireRes)!.Source);
        Assert.Empty(b.Conflicts());
    }

    [Fact]
    public void Resistance_within_two_points_is_not_a_conflict()
    {
        var b = new StatBoard();
        b.Record(new(Stat.LightningRes, 75, Source.Pob, T(1)));
        b.Record(new(Stat.LightningRes, 73, Source.Ocr, T(2)));
        Assert.Empty(b.Conflicts());
    }

    [Theory]
    [InlineData(1040, false)]
    [InlineData(1060, true)]
    public void Non_resistance_conflict_threshold_is_five_percent(double ocr, bool conflict)
    {
        var b = new StatBoard();
        b.Record(new(Stat.Life, 1000, Source.Pob, T(1)));
        b.Record(new(Stat.Life, ocr, Source.Ocr, T(2)));
        Assert.Equal(conflict, b.Conflicts().Count == 1);
    }

    [Fact]
    public void Dps_only_comes_from_pob()
    {
        var b = new StatBoard();
        b.Record(new(Stat.Dps, 18000, Source.Pob, T(1)));
        b.Record(new(Stat.Dps, 99, Source.Ocr, T(2)));
        Assert.Equal(18000, b.Get(Stat.Dps)!.Value);
        Assert.Empty(b.Conflicts());
    }

    [Fact]
    public void Falls_back_to_newest_overall_when_current_epoch_is_empty()
    {
        var b = new StatBoard();
        b.Record(new(Stat.Life, 900, Source.Pob, T(1)));
        b.Record(new(Stat.Life, 950, Source.Ocr, T(2)));
        b.BuildChanged(T(3));
        Assert.Equal(950, b.Get(Stat.Life)!.Value);
    }

    [Fact]
    public void Level_is_newest_from_any_source()
    {
        var b = new StatBoard();
        b.Record(new(Stat.Level, 47, Source.Pob, T(1)));
        b.Record(new(Stat.Level, 50, Source.Log, T(2)));
        Assert.Equal(50, b.Get(Stat.Level)!.Value);
    }

    [Fact]
    public void Empty_board_returns_null() => Assert.Null(new StatBoard().Get(Stat.Mana));

    [Fact]
    public void Pob_names_map_dps_in_preference_order()
    {
        Assert.Equal(Stat.Dps, StatBoard.PobNames["CombinedDPS"]);
        Assert.Equal(Stat.Block, StatBoard.PobNames["EffectiveBlockChance"]);
        Assert.Equal(new[] { "FullDPS", "CombinedDPS", "TotalDPS" }, StatBoard.PobDpsPreference);
    }
}
