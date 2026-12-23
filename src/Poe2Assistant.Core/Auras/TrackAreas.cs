using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Core.Auras;

/// <summary>One thing the app reads on the game's screen, where it sits (fractions of a 16:9 window) and which side it is pinned to.</summary>
public sealed record TrackArea(string Id, string Name, HudAnchor Anchor, OcrRegion Default);

/// <summary>
/// Every read area, measured on public PoE2 screenshots up to 4K (2026-12). The player may move one ("Adjust tracking
/// areas"); only moved ones are saved, so better measurements reach everyone else.
/// </summary>
public static class TrackAreas
{
    public const string Hud = "hud", Life = "life", Mana = "mana", Shield = "shield", Flask = "flask", Boss = "boss", Panel = "panel", Tree = "tree";

    public static readonly IReadOnlyList<TrackArea> All =
    [
        new(Life, "Life globe", HudAnchor.Left, new(0.0222, 0.8253, 0.0872, 0.155)),
        new(Shield, "Energy shield ring", HudAnchor.Left, new(0.0651, 0.8075, 0.0533, 0.1896)),
        new(Flask, "Life flask", HudAnchor.Left, new(0.13, 0.92, 0.011, 0.056)),
        new(Hud, "Menu buttons (is the HUD showing?)", HudAnchor.Left, new(0.178, 0.862, 0.07, 0.075)),
        new(Mana, "Mana globe", HudAnchor.Right, new(0.8919, 0.8245, 0.0857, 0.1524)),
        new(Boss, "Boss life bar", HudAnchor.Centre, new(0.3104, 0.0204, 0.3797, 0.024)),
        new(Tree, "Passive tree title", HudAnchor.Centre, new(0.35, 0, 0.30, 0.06)),
        new(Panel, "Character panel", HudAnchor.Left, new(0, 0, 0.346, 0.799)),
    ];

    public static TrackArea Get(string id) => All.First(a => a.Id == id);

    /// <summary>The area in pixels of a game window at <paramref name="game"/>: the player's own place for it, else the measured one.</summary>
    public static (int X, int Y, int W, int H) Pixels(string id, IReadOnlyDictionary<string, OcrRegion> moved, (int L, int T, int R, int B) game)
    {
        var a = Get(id);
        return HudScale.ToPixels(moved.TryGetValue(id, out var own) && Usable(own) ? own : a.Default, a.Anchor, game);
    }

    /// <summary>A saved area that can be read at all (a hand-edited settings file may hold anything).</summary>
    public static bool Usable(OcrRegion r) =>
        new[] { r.X, r.Y, r.W, r.H }.All(double.IsFinite) && r.W is > 0.001 and <= 1 && r.H is > 0.001 and <= 1 && Math.Abs(r.X) <= 1 && Math.Abs(r.Y) <= 1;
}
