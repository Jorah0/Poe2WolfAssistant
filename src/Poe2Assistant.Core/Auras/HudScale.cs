using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Core.Auras;

/// <summary>The side of the game window a HUD element keeps its distance to when the window gets wider or narrower.</summary>
public enum HudAnchor { Left, Centre, Right }

/// <summary>
/// Sizes and read areas that follow the game window. The game scales its HUD by the window's height and pins it to an
/// edge, so an area is kept as fractions of a 16:9 window and stretched by height only: the same area fits any
/// resolution, and an ultrawide window moves it instead of widening it.
/// </summary>
public static class HudScale
{
    const double Aspect = 16.0 / 9;

    /// <summary>How big to draw: 1 at 2160 px high (4K) times the player's own size, kept readable (0.4 to 3).</summary>
    public static double Factor(int gameHeight, double userScale) =>
        Math.Clamp(gameHeight / 2160.0 * (double.IsFinite(userScale) && userScale > 0 ? userScale : 1), 0.4, 3);

    /// <summary>
    /// <see cref="Factor"/> for sizes in WPF units, which Windows enlarges by <paramref name="dpiScale"/> itself: 1 on a
    /// 4K screen at 150% and on 1440p at 100%, the same share of the game window everywhere else.
    /// </summary>
    public static double Draw(int gameHeight, double userScale, double dpiScale) => Factor(gameHeight, userScale) * 1.5 / Math.Max(dpiScale, 0.5);

    /// <summary>The player's own size after one notch of the mouse wheel.</summary>
    public static double Step(double scale, int wheelDelta) => Math.Clamp(Math.Round(scale + Math.Sign(wheelDelta) * 0.1, 1), 0.4, 3);

    /// <summary>The area in screen pixels for this game window (its client rect).</summary>
    public static (int X, int Y, int W, int H) ToPixels(OcrRegion r, HudAnchor anchor, (int L, int T, int R, int B) game)
    {
        var (w, h) = Reference(game);
        return (R(game.L + Offset(anchor, game, w) + r.X * w), R(game.T + r.Y * h), R(r.W * w), R(r.H * h));
    }

    /// <summary>The inverse: where the player put an area on screen, as fractions that fit any window.</summary>
    public static OcrRegion FromPixels((int X, int Y, int W, int H) px, HudAnchor anchor, (int L, int T, int R, int B) game)
    {
        var (w, h) = Reference(game);
        if (w <= 0) return new(0, 0, 0, 0);
        return new((px.X - game.L - Offset(anchor, game, w)) / w, (px.Y - game.T) / h, px.W / w, px.H / h);
    }

    /// <summary>The 16:9 window of the same height.</summary>
    static (double W, double H) Reference((int L, int T, int R, int B) game)
    {
        double h = Math.Max(0, game.B - game.T);
        return (h * Aspect, h);
    }

    static double Offset(HudAnchor anchor, (int L, int T, int R, int B) game, double w) => anchor switch
    {
        HudAnchor.Centre => (game.R - game.L - w) / 2,
        HudAnchor.Right => game.R - game.L - w,
        _ => 0,
    };

    static int R(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
}
