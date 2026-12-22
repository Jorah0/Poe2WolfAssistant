using Poe2Assistant.Core;
using Poe2Assistant.Core.Ocr;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.History;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Stats;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class ScanHistoryTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    static string TempFile() => Path.Combine(Path.GetTempPath(), $"p2a-history-{Guid.NewGuid():N}.jsonl");

    static HistoryEntry E(int minutes, int level, double? dps = null, double? cold = 75, int deaths = 0, double? ehp = null) =>
        new(T0.AddMinutes(minutes), level, "Zone", 1000, 0, 75, cold, 75, 0, dps, ehp, deaths, "interval");

    [Fact]
    public void Schedule_is_due_after_its_interval_and_never_when_off()
    {
        Assert.False(ScanSchedule.Due(T0, T0.AddMinutes(4), TimeSpan.FromMinutes(5)));
        Assert.True(ScanSchedule.Due(T0, T0.AddMinutes(5), TimeSpan.FromMinutes(5)));
        Assert.False(ScanSchedule.Due(T0, T0.AddDays(1), TimeSpan.Zero));
        Assert.True(ScanSchedule.Due(DateTimeOffset.MinValue, T0, TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void History_survives_a_reload_and_skips_a_half_written_line()
    {
        var path = TempFile();
        try
        {
            var h = ScanHistory.Load(path);
            Assert.Null(h.Append(E(0, 40, dps: 8000)));
            File.AppendAllText(path, "{\"At\":\"2026-12-20T12:0"); // a crash mid-write
            var again = ScanHistory.Load(path);
            Assert.Null(again.Append(E(5, 41, dps: 9000)));
            var loaded = ScanHistory.Load(path).Entries;
            Assert.Equal([40, 41], loaded.Select(x => x.Level ?? 0));
            Assert.Equal(9000, loaded[^1].Dps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_scan_that_found_nothing_new_is_not_saved_twice()
    {
        var path = TempFile();
        try
        {
            var h = ScanHistory.Load(path);
            h.Append(E(0, 40, dps: 8000));
            Assert.Null(h.Append(E(5, 40, dps: 8000) with { Source = "hotkey" })); // same numbers, later: idle in town
            h.Append(E(10, 41, dps: 8000));
            Assert.Equal([40, 41], h.Entries.Select(x => x.Level ?? 0));
            Assert.Equal(2, File.ReadAllLines(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void History_keeps_only_the_newest_entries_up_to_its_cap()
    {
        var path = TempFile();
        try
        {
            var h = ScanHistory.Load(path, cap: 5);
            for (var i = 0; i < 8; i++) Assert.Null(h.Append(E(i * 5, 40 + i)));
            Assert.Equal([43, 44, 45, 46, 47], h.Entries.Select(x => x.Level ?? 0));
            Assert.Equal(5, File.ReadAllLines(path).Length);
            Assert.Equal(5, ScanHistory.Load(path, cap: 5).Entries.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Trends_show_growth_per_level_deaths_per_hour_and_resistance_dips()
    {
        var path = TempFile();
        try
        {
            var h = ScanHistory.Load(path);
            Assert.Equal("", h.Trends()); // nothing to compare yet
            h.Append(E(0, 40, dps: 8000, ehp: 3000));
            h.Append(E(5, 44, dps: 12000, deaths: 1));
            h.Append(E(10, 48, cold: 75, deaths: 2));
            h.Append(E(300, 50, deaths: 2));            // came back hours later: the gap is not play time
            h.Append(E(305, 52, dps: 18400, cold: 61, deaths: 0, ehp: 4500)); // a new session restarts the death count
            var t = h.Trends();
            Assert.Contains("DPS 8,000 (level 40) → 18,400 (level 52), +130%", t);
            Assert.Contains("EHP 3,000 (level 40) → 4,500 (level 52), +50%", t);
            Assert.Contains("Deaths: 2 in 0.3 h of play", t);
            Assert.Contains("Cold resistance dipped: 61% now, 75% at level 50", t);
        }
        finally { File.Delete(path); }
    }

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct)
    {
        using var f = File.OpenRead(Path.Combine("Fixtures", "tree-mini.json"));
        return Task.FromResult((PassiveTree.Load(f), (string?)null));
    }

    [Fact]
    public void Interval_panel_read_needs_three_stats_and_only_speaks_on_a_change()
    {
        var e = new AssistantEngine(new FakeAdvisor(), null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        Assert.False(e.OnOcr([(Stat.Life, 900), (Stat.ColdRes, 40)], T0, fromInterval: true)); // panel closed: noise
        Assert.Empty(e.Snapshot(T0).Notices);

        Assert.True(e.OnOcr([(Stat.Life, 900), (Stat.ColdRes, 40), (Stat.FireRes, 75)], T0, fromInterval: true));
        Assert.Single(e.Snapshot(T0).Notices);
        Assert.True(e.OnOcr([(Stat.Life, 900), (Stat.ColdRes, 40), (Stat.FireRes, 75)], T0.AddSeconds(15), fromInterval: true));
        Assert.Single(e.Snapshot(T0).Notices); // same numbers: no new notice
        e.OnOcr([(Stat.Life, 950), (Stat.ColdRes, 40), (Stat.FireRes, 75)], T0.AddSeconds(30), fromInterval: true);
        Assert.Equal(2, e.Snapshot(T0).Notices.Count);
    }

    [Fact]
    public void Interval_read_of_an_item_tooltip_is_not_taken_as_the_characters_stats()
    {
        var e = new AssistantEngine(new FakeAdvisor(), null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        // A hovered shield's tooltip: "Armour: 312", "Evasion Rating: 280", "Block chance: 26%", "Energy Shield: 60".
        var tooltip = OcrStatParser.Parse("Armour: 312\nEvasion Rating: 280\nBlock chance: 26%\nEnergy Shield: 60");
        Assert.Equal(4, tooltip.Count);
        Assert.False(e.OnOcr(tooltip, T0, fromInterval: true)); // the panel always shows Life and a resistance
        Assert.False(e.OnOcr([(Stat.Life, 900), (Stat.Armour, 312), (Stat.Evasion, 280)], T0, fromInterval: true));
        Assert.Empty(e.Snapshot(T0).Notices);
        Assert.True(e.OnOcr(tooltip, T0)); // a read the player asked for is still taken as is
    }

    [Fact]
    public async Task Engine_samples_its_numbers_and_gives_the_ai_the_trends()
    {
        var claude = new FakeAdvisor("claude");
        var e = new AssistantEngine(new FakeAdvisor(), claude, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        var path = TempFile();
        try
        {
            e.History = ScanHistory.Load(path);
            await e.OnPobCodeAsync(TestCodes.Encode(TestCodes.Fixture("pob-witch.xml")), T0, default);
            await e.WhenIdle();
            var s = e.Sample(T0, "interval");
            Assert.Equal(1480, s.Life);
            Assert.Equal(18400.5, s.Dps!.Value, 1);
            Assert.Equal("interval", s.Source);
            e.History.Append(s with { Dps = 9000, Level = 40 });
            e.History.Append(s with { At = T0.AddMinutes(5), Level = 44 });

            await e.RequestClaudeAsync(null, default);
            Assert.Contains("DPS 9,000 (level 40)", claude.Requests[^1].MathContext);
        }
        finally { File.Delete(path); }
    }
}
