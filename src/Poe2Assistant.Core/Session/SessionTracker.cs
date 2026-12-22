using System.Text.Json;
using Poe2Assistant.Core.Logs;

namespace Poe2Assistant.Core.Session;

public sealed record Death(DateTimeOffset At, string? Zone, int? Level);

/// <summary>Session history from the game log: zone, level, deaths, time per level and zone, whispers.</summary>
public sealed class SessionTracker(DateTimeOffset start, string? characterName)
{
    readonly List<Death> _deaths = [];
    readonly List<WhisperReceived> _whispers = [];
    readonly Dictionary<int, DateTimeOffset> _levelReachedAt = [];
    readonly Dictionary<int, TimeSpan> _timePerLevel = [];
    readonly Dictionary<string, TimeSpan> _timePerZone = [];
    DateTimeOffset? _zoneSince;

    public DateTimeOffset Start { get; private set; } = start;
    public string? Zone { get; private set; }
    public int? Level { get; private set; }
    public IReadOnlyList<Death> Deaths => _deaths;
    public IReadOnlyList<WhisperReceived> Whispers => _whispers;
    public IReadOnlyDictionary<int, TimeSpan> TimePerLevel => _timePerLevel;
    public IReadOnlyDictionary<string, TimeSpan> TimePerZone => _timePerZone;
    /// <summary>When the current zone was entered (null before the first zone).</summary>
    public DateTimeOffset? ZoneSince => _zoneSince;
    /// <summary>When the current level was reached, if the log showed it.</summary>
    public DateTimeOffset? LastLevelUp => Level is { } l && _levelReachedAt.TryGetValue(l, out var at) ? at : null;
    public WhisperReceived? LastWhisper => _whispers.Count > 0 ? _whispers[^1] : null;

    bool IsMe(string name) => string.IsNullOrWhiteSpace(characterName) || string.Equals(name, characterName, StringComparison.OrdinalIgnoreCase);

    public void Apply(LogEvent e)
    {
        switch (e)
        {
            case LevelUp l when IsMe(l.Character):
                if (_levelReachedAt.TryGetValue(l.Level - 1, out var prev)) _timePerLevel[l.Level - 1] = l.At - prev;
                _levelReachedAt[l.Level] = l.At;
                Level = l.Level;
                break;
            case ZoneEntered z:
                if (Zone is not null && _zoneSince is { } since)
                    _timePerZone[Zone] = _timePerZone.GetValueOrDefault(Zone) + (z.At - since);
                Zone = z.Zone;
                _zoneSince = z.At;
                break;
            case Slain s when IsMe(s.Character):
                _deaths.Add(new Death(s.At, Zone, Level));
                break;
            case WhisperReceived w:
                _whispers.Add(w);
                break;
        }
    }

    public int DeathsInZoneSince(DateTimeOffset since) => _deaths.Count(d => d.At >= since && d.Zone == Zone);

    sealed record Dto(DateTimeOffset Start, string? Zone, int? Level, DateTimeOffset? ZoneSince, List<Death> Deaths,
        List<WhisperReceived> Whispers, Dictionary<int, DateTimeOffset> LevelReachedAt,
        Dictionary<int, TimeSpan> TimePerLevel, Dictionary<string, TimeSpan> TimePerZone);

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Dto(Start, Zone, Level, _zoneSince, _deaths, _whispers,
            _levelReachedAt, _timePerLevel, _timePerZone)));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Loads today's session, or starts a fresh one if the file is missing or unreadable.</summary>
    public static SessionTracker Load(string path, DateTimeOffset now, string? characterName)
    {
        try
        {
            var d = JsonSerializer.Deserialize<Dto>(File.ReadAllText(path));
            if (d is null) return new SessionTracker(now, characterName);
            var s = new SessionTracker(d.Start, characterName) { Zone = d.Zone, Level = d.Level, _zoneSince = d.ZoneSince };
            s._deaths.AddRange(d.Deaths ?? []);
            s._whispers.AddRange(d.Whispers ?? []);
            foreach (var kv in d.LevelReachedAt ?? []) s._levelReachedAt[kv.Key] = kv.Value;
            foreach (var kv in d.TimePerLevel ?? []) s._timePerLevel[kv.Key] = kv.Value;
            foreach (var kv in d.TimePerZone ?? []) s._timePerZone[kv.Key] = kv.Value;
            return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new SessionTracker(now, characterName);
        }
    }
}
