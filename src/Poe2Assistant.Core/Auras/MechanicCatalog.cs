using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2Assistant.Core.Auras;

/// <summary>The mechanics list (mechanics.json, shipped in the app): camelCase keys, enums as strings.</summary>
public static class MechanicCatalog
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    static readonly Lazy<IReadOnlyList<Mechanic>> _default = new(() =>
    {
        using var s = typeof(MechanicCatalog).Assembly.GetManifestResourceStream("Poe2Assistant.Core.Auras.mechanics.json")
            ?? throw new InvalidOperationException("mechanics.json is not embedded");
        return Load(s);
    });

    public static IReadOnlyList<Mechanic> Load(Stream json) =>
        JsonSerializer.Deserialize<List<Mechanic>>(json, Options) ?? [];

    /// <summary>The catalogue shipped in the app, read once.</summary>
    public static IReadOnlyList<Mechanic> Default => _default.Value;

    /// <summary>The last group of <see cref="Filter"/>: mechanics no source can see, with their reason.</summary>
    public const string CantTrack = "Can't be tracked";

    /// <summary>
    /// The Auras window's list: mechanics whose name or summary contains <paramref name="query"/> (any case; blank = all),
    /// trackable ones grouped by category in catalogue order, then the untrackable ones under <see cref="CantTrack"/>.
    /// </summary>
    public static IEnumerable<IGrouping<string, Mechanic>> Filter(IEnumerable<Mechanic> all, string query)
    {
        var q = query.Trim();
        var hits = all.Where(m => q.Length == 0 || m.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || m.Summary.Contains(q, StringComparison.OrdinalIgnoreCase));
        // GroupBy keeps first-seen order of keys and of members; OrderBy is stable
        return hits.GroupBy(m => m.Source == AuraSource.None ? CantTrack : m.Category).OrderBy(g => g.Key == CantTrack);
    }
}
