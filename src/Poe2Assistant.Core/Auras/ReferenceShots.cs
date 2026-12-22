using System.Globalization;
using System.Text.Json;

namespace Poe2Assistant.Core.Auras;

/// <summary>The reference screenshots asked for, in checklist order; <see cref="Extra"/> once all are taken.</summary>
public enum ShotKind { Play, Buffs, Boss, TreeNear, TreeMid, TreeFar, Tooltip, Extra }

/// <summary>
/// The checklist of reference screenshots for tuning the screen auras and the tree fit (owner request 2026-12-21).
/// Pure: says what to ask for and where a shot goes. Taking one is the app's job, and only on a key press: GGG's
/// developer policy allows a screen read "only once per manual key press", so nothing here ever triggers a capture.
/// Done kinds persist in <c>&lt;root&gt;\checklist.json</c> across runs.
/// </summary>
public sealed class ReferenceShots(string root, string key = "Alt+Shift+P")
{
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Poe2Assistant", "reference");

    static readonly ShotKind[] Checklist = [.. Enum.GetValues<ShotKind>().Where(k => k != ShotKind.Extra)];

    static readonly Dictionary<ShotKind, string> Needs = new()
    {
        [ShotKind.Play] = "normal play",
        [ShotKind.Buffs] = "play with buffs and flasks showing",
        [ShotKind.Boss] = "a boss with its health bar visible",
        [ShotKind.TreeNear] = "the passive tree zoomed in",
        [ShotKind.TreeMid] = "the passive tree at middle zoom",
        [ShotKind.TreeFar] = "the passive tree zoomed out",
        [ShotKind.Tooltip] = "the passive tree with a node tooltip open",
    };

    public string Root => root;
    string ChecklistPath => Path.Combine(root, "checklist.json");
    readonly HashSet<ShotKind> _done = Read(Path.Combine(root, "checklist.json"));

    public ShotKind? NextWanted => Checklist.Cast<ShotKind?>().FirstOrDefault(k => !_done.Contains(k!.Value));

    /// <summary>What to press for and how far along the checklist is; null when every shot is taken.</summary>
    public string? Prompt() => NextWanted is { } k
        ? $"Reference shots: press {key} for {Needs[k]} ({Array.IndexOf(Checklist, k) + 1} of {Checklist.Length})"
        : null;

    /// <summary>Ticks and returns the next wanted kind (<see cref="ShotKind.Extra"/> when all are done). Call after the shot was saved.</summary>
    public ShotKind Take(DateTimeOffset now)
    {
        if (NextWanted is not { } k) return ShotKind.Extra;
        _done.Add(k);
        Directory.CreateDirectory(root);
        File.WriteAllText(ChecklistPath, JsonSerializer.Serialize(_done.Select(d => d.ToString())));
        return k;
    }

    public string PathFor(ShotKind kind, DateTimeOffset now, int width, int height) => Path.Combine(root,
        now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        $"{kind.ToString().ToLowerInvariant()}-{now.ToString("HHmmss", CultureInfo.InvariantCulture)}-{width}x{height}.png");

    /// <summary>The shots to delete so only the newest <paramref name="keep"/> stay (by date folder and time in the name).</summary>
    public IReadOnlyList<string> Prune(IEnumerable<string> existing, int keep = 40) =>
        [.. existing.OrderByDescending(p => Path.GetFileName(Path.GetDirectoryName(p)) + Path.GetFileName(p).Split('-').ElementAtOrDefault(1), StringComparer.Ordinal)
            .Skip(keep)];

    static HashSet<ShotKind> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            return [.. (JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? [])
                .Select(s => Enum.TryParse<ShotKind>(s, out var k) ? k : ShotKind.Extra).Where(k => k != ShotKind.Extra)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; } // start the checklist over
    }
}
