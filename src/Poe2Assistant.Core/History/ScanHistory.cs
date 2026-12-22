using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Poe2Assistant.Core.History;

/// <summary>What the assistant knew at one interval scan. Missing numbers stay null, never 0.</summary>
public sealed record HistoryEntry(DateTimeOffset At, int? Level, string? Zone, double? Life, double? EnergyShield,
    double? FireRes, double? ColdRes, double? LightningRes, double? ChaosRes, double? Dps, double? Ehp, int Deaths, string Source);

public static class ScanSchedule
{
    /// <summary>True once <paramref name="every"/> has passed since <paramref name="last"/>; never when it is zero (off).</summary>
    public static bool Due(DateTimeOffset last, DateTimeOffset now, TimeSpan every) => every > TimeSpan.Zero && now - last >= every;
}

/// <summary>
/// Interval-scan history for one character: one JSON line per scan in %LOCALAPPDATA%\Poe2Assistant\history, newest
/// <c>cap</c> kept. A line cut short by a crash is skipped on load.
/// </summary>
public sealed class ScanHistory
{
    static readonly TimeSpan PlayGap = TimeSpan.FromMinutes(15); // a longer gap between scans is time away, not play
    readonly string _path;
    readonly int _cap;
    readonly List<HistoryEntry> _entries;

    ScanHistory(string path, int cap, List<HistoryEntry> entries) => (_path, _cap, _entries) = (path, cap, entries);

    public IReadOnlyList<HistoryEntry> Entries => _entries;

    public static string PathFor(string dir, string? character) =>
        Path.ChangeExtension(Planner.Checklist.PathFor(dir, character), ".jsonl");

    public static ScanHistory Load(string path, int cap = 2000)
    {
        var list = new List<HistoryEntry>();
        try
        {
            foreach (var line in File.ReadLines(path))
                try { if (JsonSerializer.Deserialize<HistoryEntry>(line) is { } e) list.Add(e); }
                catch (JsonException) { } // half-written by a crash
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // none yet, or unreadable: start empty
        if (list.Count > cap) list.RemoveRange(0, list.Count - cap);
        return new(path, cap, list);
    }

    /// <summary>
    /// Adds a scan and saves it. Returns why saving failed, or null. A scan that found exactly what the last one did
    /// (only its time and source differ: idle in town) isn't saved again, so the trends aren't weighted by idling.
    /// </summary>
    public string? Append(HistoryEntry entry)
    {
        if (_entries.Count > 0 && _entries[^1] is var last && entry with { At = last.At, Source = last.Source } == last) return null;
        _entries.Add(entry);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (_entries.Count > _cap)
            {
                _entries.RemoveRange(0, _entries.Count - _cap);
                // ponytail: once full, every scan rewrites the file (2000 short lines); trim in batches if that ever shows up
                var tmp = _path + ".tmp";
                File.WriteAllLines(tmp, _entries.Select(e => JsonSerializer.Serialize(e)));
                File.Move(tmp, _path, overwrite: true);
                return null;
            }
            using var f = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite);
            var start = f.Length > 0 && (f.Seek(-1, SeekOrigin.End) >= 0 && f.ReadByte() != '\n') ? "\n" : ""; // after a cut-short line
            f.Seek(0, SeekOrigin.End);
            f.Write(Encoding.UTF8.GetBytes(start + JsonSerializer.Serialize(entry) + "\n"));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    /// <summary>Short trend text for the AI and the Build math tab: growth per level, deaths per hour of play, resistance dips.</summary>
    public string Trends()
    {
        if (_entries.Count < 2) return "";
        var lines = new List<string>();
        Growth("DPS", e => e.Dps);
        Growth("EHP", e => e.Ehp);

        var (play, deaths) = (TimeSpan.Zero, 0);
        for (var i = 1; i < _entries.Count; i++)
        {
            var (prev, cur) = (_entries[i - 1], _entries[i]);
            if (cur.At - prev.At > PlayGap || cur.At < prev.At) continue;
            play += cur.At - prev.At;
            deaths += cur.Deaths >= prev.Deaths ? cur.Deaths - prev.Deaths : cur.Deaths; // a new session restarts the count
        }
        if (play >= TimeSpan.FromMinutes(10))
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"Deaths: {deaths} in {play.TotalHours:0.0} h of play ({deaths / play.TotalHours:0.0} per hour)"));

        Dip("Fire", e => e.FireRes);
        Dip("Cold", e => e.ColdRes);
        Dip("Lightning", e => e.LightningRes);

        return lines.Count == 0 ? "" : "Trends from the interval scans:\n" + string.Join("\n", lines);

        void Growth(string name, Func<HistoryEntry, double?> f)
        {
            var have = _entries.Where(e => f(e) > 0).ToList();
            if (have.Count < 2) return;
            var (a, b) = (have[0], have[^1]);
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"{name} {f(a):#,0} (level {Lvl(a)}) → {f(b):#,0} (level {Lvl(b)}), {(f(b)!.Value / f(a)!.Value - 1) * 100:+0;-0;0}%"));
        }

        void Dip(string name, Func<HistoryEntry, double?> f)
        {
            var have = _entries.Where(e => f(e) is not null).ToList();
            if (have.Count < 2) return;
            var now = f(have[^1])!.Value;
            var best = have.Take(have.Count - 1).MaxBy(e => (f(e), e.At))!; // the last time it was at its highest
            if (f(best)!.Value - now >= 5)
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{name} resistance dipped: {now:0}% now, {f(best):0}% at level {Lvl(best)}"));
        }

        static string Lvl(HistoryEntry e) => e.Level?.ToString(CultureInfo.InvariantCulture) ?? "?";
    }
}
