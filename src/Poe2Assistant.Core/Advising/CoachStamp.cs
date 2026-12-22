using System.Globalization;
using System.Text.Json;

namespace Poe2Assistant.Core.Advising;

/// <summary>
/// %LOCALAPPDATA%\Poe2Assistant\coach.json, written by training/refresh.py when it ships a new PoE2 Coach model:
/// which game patch the live model was built for and how it scored.
/// patch_thread_id is the poe2wiki "Version x.y.z" page id, the same id space as <see cref="Agent.PatchFeed"/>.
/// ponytail: page ids order patches only if pages are created in release order; a backfilled page hides the stale line.
/// </summary>
public sealed record CoachStamp(string? Version, string? GamePatch, int? PatchThreadId, DateTimeOffset? BuiltUtc, double? MathRight, double? FactRecall)
{
    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Poe2Assistant", "coach.json");

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The stamp, or null when the file is missing, unreadable or not a stamp. Never throws.</summary>
    public static CoachStamp? Read(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<CoachStamp>(File.ReadAllText(path), Json) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public static string Describe(CoachStamp? s) => s is null ? "PoE2 Coach: not built yet" : string.Create(CultureInfo.InvariantCulture,
        $"PoE2 Coach: built {s.BuiltUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? s.Version ?? "?"} for patch {s.GamePatch ?? "?"} (math {Pct(s.MathRight)}, facts {Pct(s.FactRecall)})");

    static string Pct(double? v) => v is { } x ? Math.Round(x * 100).ToString(CultureInfo.InvariantCulture) + "%" : "?";
}
