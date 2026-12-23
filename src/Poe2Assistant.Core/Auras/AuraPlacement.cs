namespace Poe2Assistant.Core.Auras;

/// <summary>
/// Where the overhead aura group sits: its top centre at fractions (<c>x</c>, <c>y</c>) of the game's client rect.
/// The rect and <c>groupWidth</c> are device pixels; the result is WPF units (device pixels / <c>dpiScale</c>).
/// </summary>
public static class AuraPlacement
{
    /// <summary>Top-left of the group in screen WPF units.</summary>
    public static (double Left, double Top) GroupOrigin((int L, int T, int R, int B) game, double x, double y, double groupWidth, double dpiScale) =>
        ((game.L + (game.R - game.L) * x - groupWidth / 2) / dpiScale, (game.T + (game.B - game.T) * y) / dpiScale);

    /// <summary>The inverse of <see cref="GroupOrigin"/>, clamped to the window: where the player dragged the group.</summary>
    public static (double X, double Y) Fractions((int L, int T, int R, int B) game, double left, double top, double groupWidth, double dpiScale)
    {
        var w = Math.Max(1, game.R - game.L);
        var h = Math.Max(1, game.B - game.T);
        return (Math.Clamp((left * dpiScale + groupWidth / 2 - game.L) / w, 0, 1), Math.Clamp((top * dpiScale - game.T) / h, 0, 1));
    }

    /// <summary>The nearest place (WPF units) where something <paramref name="width"/> by <paramref name="height"/> device pixels is whole inside the game window.</summary>
    public static (double Left, double Top) Inside((int L, int T, int R, int B) game, double left, double top, double width, double height, double dpiScale) =>
        (Math.Max(game.L, Math.Min(left * dpiScale, game.R - width)) / dpiScale, Math.Max(game.T, Math.Min(top * dpiScale, game.B - height)) / dpiScale);

    /// <summary>
    /// Whether an aura (<paramref name="id"/>) or the group (null) may be dragged now: only in move mode, never while
    /// every aura is locked, and never an aura the player locked on its own.
    /// </summary>
    public static bool CanDrag(bool moveMode, bool allLocked, IReadOnlyCollection<string> locked, string? id) =>
        moveMode && !allLocked && (id is null || !locked.Contains(id));
}

/// <summary>An aura the player dragged out of the group: its own top centre, as fractions of the game window, and its size next to the group's.</summary>
public sealed record AuraSpot(double X, double Y, double Scale = 1);
