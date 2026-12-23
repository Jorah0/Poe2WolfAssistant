namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>The in-game keys whose presses let the app look at the screen once, as the player typed them in Settings.</summary>
public static class GameKeys
{
    /// <summary>PoE2's own default keys: flasks 1 and 2, skills Q E R T F, character panel C, passive tree P.</summary>
    public static Dictionary<ReadKind, string> Defaults => new() { [ReadKind.Hud] = "1 2 Q E R T F", [ReadKind.Panel] = "C", [ReadKind.Tree] = "P" };

    /// <summary>
    /// Windows key code to what it reads. Keys are letters, digits, F1 to F24 or Space, apart by spaces or commas.
    /// <paramref name="error"/> names the first key that can't be used, or one given two jobs; the others still count.
    /// </summary>
    public static IReadOnlyDictionary<uint, ReadKind> Map(IReadOnlyDictionary<ReadKind, string> typed, out string? error)
    {
        error = null;
        var map = new Dictionary<uint, ReadKind>();
        foreach (var kind in new[] { ReadKind.Panel, ReadKind.Tree, ReadKind.Hud })
            foreach (var name in (typed.GetValueOrDefault(kind) ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (Code(name) is not { } key) error ??= $"\"{name}\" isn't a key the app can listen for: use letters, digits, F1 to F24 or Space";
                else if (!map.TryAdd(key, kind) && map[key] != kind) error ??= $"The key {name.ToUpperInvariant()} is listed twice for different things";
            }
        return map;
    }

    static uint? Code(string name) => name.ToUpperInvariant() switch
    {
        "SPACE" => 0x20,
        [var c] when char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) => c,
        ['F', .. var n] when uint.TryParse(n, out var i) && i is >= 1 and <= 24 => 0x6F + i,
        _ => null,
    };
}
