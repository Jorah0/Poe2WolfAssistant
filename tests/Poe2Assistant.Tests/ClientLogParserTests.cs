using Poe2Assistant.Core.Logs;

namespace Poe2Assistant.Tests;

public class ClientLogParserTests
{
    const string H = "2026/12/20 14:03:11 123456789 cff94598 [INFO Client 1234] ";

    [Fact]
    public void Parses_level_up_with_local_timestamp()
    {
        var e = Assert.IsType<LevelUp>(ClientLogParser.Parse(H + ": Kaelis (Witch) is now level 12"));
        Assert.Equal("Kaelis", e.Character);
        Assert.Equal("Witch", e.ClassName);
        Assert.Equal(12, e.Level);
        Assert.Equal(new DateTime(2026, 12, 20, 14, 3, 11, DateTimeKind.Local), e.At.LocalDateTime);
    }

    [Fact]
    public void Parses_area_generated()
    {
        var e = Assert.IsType<AreaGenerated>(ClientLogParser.Parse(
            "2026/12/20 14:03:11 123456789 cff94598 [DEBUG Client 1234] Generating level 15 area \"G1_4\" with seed 1"));
        Assert.Equal(15, e.AreaLevel);
        Assert.Equal("G1_4", e.AreaCode);
    }

    [Fact]
    public void Parses_zone_entered() =>
        Assert.Equal("The Grelwood",
            Assert.IsType<ZoneEntered>(ClientLogParser.Parse(H + ": You have entered The Grelwood.")).Zone);

    [Fact]
    public void Parses_slain() =>
        Assert.Equal("Kaelis", Assert.IsType<Slain>(ClientLogParser.Parse(H + ": Kaelis has been slain.")).Character);

    [Theory]
    [InlineData("@From <GUILD> Trader Joe: Hi, I would like to buy your Ring")]
    [InlineData("@From Trader Joe: Hi, I would like to buy your Ring")]
    public void Parses_whisper_with_or_without_guild(string message)
    {
        var e = Assert.IsType<WhisperReceived>(ClientLogParser.Parse(H + message));
        Assert.Equal("Trader Joe", e.From);
        Assert.Equal("Hi, I would like to buy your Ring", e.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData(H + "[SHADER] Delay: ON")]
    [InlineData(H + "@To Trader Joe: sure")]
    public void Unrelated_lines_return_null(string line) => Assert.Null(ClientLogParser.Parse(line));

    [Fact]
    public void Sample_log_yields_expected_event_counts()
    {
        var events = File.ReadAllLines(Path.Combine("Fixtures", "client-sample.txt"))
            .Select(ClientLogParser.Parse).Where(e => e is not null).ToList();
        Assert.Equal(3, events.OfType<LevelUp>().Count());
        Assert.Equal(2, events.OfType<AreaGenerated>().Count());
        Assert.Equal(2, events.OfType<ZoneEntered>().Count());
        Assert.Single(events.OfType<Slain>());
        Assert.Equal(2, events.OfType<WhisperReceived>().Count());
        Assert.Equal(10, events.Count);
    }
}
