using Poe2Assistant.Core.Dps;
using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>
/// The play HUD in one picture: life, mana, energy shield, the life flask and a boss's life bar. Rules measured on
/// public PoE2 screenshots (2026-12). First it checks that the HUD is there at all, so a loading screen, a cutscene or
/// the login never raises a "life low". Keeps what a full flask looks like and this fight's earlier readings.
/// </summary>
/// <remarks>Levels are heights of the liquid; whether the game draws life exactly in proportion is not known.</remarks>
public sealed class HudReader
{
    /// <summary>Correlation with <see cref="Menu"/> from which the HUD counts as showing: 59 screenshots with it scored 0.79 and up, 311 without it 0.36 at most.</summary>
    const double HudMatch = 0.6;
    /// <summary>In the November 2026 screenshots the boss bar is this much higher than in all older ones (share of the height).</summary>
    const double OlderBossBar = 0.0222;
    static readonly TimeSpan FightEnds = TimeSpan.FromSeconds(30);

    double _fullFlask = 0.7; // the emptiest-looking full bottle seen; grows to the player's own
    bool _hasShield;
    readonly List<(DateTimeOffset At, double Pct)> _fight = [];

    /// <summary>The reading, or null when the HUD isn't on screen. What can't be read is null in it, never 0.</summary>
    public ScreenFacts? Read(Frame f, IReadOnlyDictionary<string, OcrRegion> moved, DateTimeOffset now)
    {
        (int, int, int, int) window = (0, 0, f.Width, f.Height);
        Frame Area(string id) => f.Crop(TrackAreas.Pixels(id, moved, window));

        if (Correlation(Grey16(Area(TrackAreas.Hud)), Menu) < HudMatch) return null;
        var shield = Shield(Area(TrackAreas.Shield));
        _hasShield |= shield >= 5;
        var flask = Level(Area(TrackAreas.Flask), 0, 1, (b, g, r) => r >= 60 && r >= 2.5 * g && r >= 2.5 * b);
        _fullFlask = Math.Max(_fullFlask, flask);

        var boss = Bar(Area(TrackAreas.Boss));
        if (boss is null && !moved.ContainsKey(TrackAreas.Boss))
        {
            var (x, y, w, h) = TrackAreas.Pixels(TrackAreas.Boss, moved, window);
            boss = Bar(f.Crop((x, y + (int)Math.Round(OlderBossBar * f.Height), w, h)));
        }
        return new(now, Globe(Area(TrackAreas.Life), LifeLiquid, 85), Globe(Area(TrackAreas.Mana), ManaLiquid, 90),
            _hasShield ? shield : null, Math.Min(1, flask / _fullFlask), Fight(boss, now));
    }

    static bool LifeLiquid(byte b, byte g, byte r) =>
        r >= 30 && r >= 2.5 * g && r >= 2.5 * b || g >= 30 && g >= 1.25 * r && g >= 2.5 * b; // green while poisoned

    static bool ManaLiquid(byte b, byte g, byte r) => b >= 30 && b >= 1.8 * r && b >= 1.2 * g;

    /// <summary>Percent full. The top of a full globe is a dark cap, so from <paramref name="full"/> up it is 100.</summary>
    static double Globe(Frame f, Func<byte, byte, byte, bool> liquid, double full)
    {
        var pct = 100 * Level(f, 1 / 3.0, 2 / 3.0, liquid); // the middle third: statues cover the outer edges
        return pct >= full ? 100 : pct;
    }

    /// <summary>0..1: how high the liquid stands, from the bottom up; the first real gap ends it (sparks above don't count).</summary>
    static double Level(Frame f, double from, double to, Func<byte, byte, byte, bool> liquid)
    {
        int x0 = (int)(f.Width * from), x1 = Math.Max(x0 + 1, (int)(f.Width * to)), top = f.Height, gap = 0;
        if (f.Width == 0) return 0;
        for (var y = f.Height - 1; y >= 0 && gap <= 0.04 * f.Height + (top == f.Height ? 0.04 * f.Height : 0); y--)
        {
            var hits = 0;
            for (var x = x0; x < x1; x++) { var (b, g, r) = f.At(x, y); if (liquid(b, g, r)) hits++; }
            if (hits >= 0.5 * (x1 - x0)) (top, gap) = (y, 0);
            else gap++;
        }
        return f.Height == 0 ? 0 : (f.Height - top) / (double)f.Height;
    }

    /// <summary>Percent of the half ring right of the life globe that is lit. The area's left edge is the ring's centre.</summary>
    static double Shield(Frame f)
    {
        double outer = f.Height / 2.0, cy = outer;
        var lit = 0;
        for (var a = -88; a <= 88; a++)
        {
            var hits = 0;
            foreach (var share in (ReadOnlySpan<double>)[0.94, 0.96, 0.98])
            {
                var x = Math.Clamp((int)(outer * share * Math.Cos(a * Math.PI / 180)), 0, f.Width - 1);
                var y = Math.Clamp((int)(cy + outer * share * Math.Sin(a * Math.PI / 180)), 0, f.Height - 1);
                if (f.Width == 0 || f.Height == 0) return 0;
                var (b, g, r) = f.At(x, y);
                if (b >= 90 && b >= 1.35 * r && b >= 0.95 * g) hits++;
            }
            if (hits >= 2) lit++;
        }
        return 100 * lit / 177.0;
    }

    /// <summary>
    /// A boss bar's life in percent, or null when no bar is there. It starts at the area's left end and stops sharply;
    /// red without an edge, or red all over the area's rows, is the scene behind it.
    /// </summary>
    static double? Bar(Frame f)
    {
        if (f.Width < 50 || f.Height < 4) return null;
        var red = new bool[f.Width];
        for (var x = 0; x < f.Width; x++)
        {
            var hits = 0;
            for (var y = 0; y < f.Height; y++) { var (b, g, r) = f.At(x, y); if (r >= 70 && r >= 2.5 * g && r >= 2.5 * b) hits++; }
            red[x] = hits >= 0.4 * f.Height; // the name's white letters cross the middle rows
        }
        int end = -1, gap = 0, filled = 0;
        for (var x = 0; x < f.Width && gap <= 0.03 * f.Width; x++)
            if (red[x]) { end = x; gap = 0; filled++; }
            else gap++;
        if (end < 0.02 * f.Width || filled < 0.7 * end) return null;
        return red.Skip(end + 1).Count(r => r) > 0.05 * f.Width ? null : 100.0 * (end + 1) / f.Width;
    }

    /// <summary>The boss with its loss rate over this fight's readings. A rise (a new phase, another boss) starts over.</summary>
    FightReading? Fight(double? pct, DateTimeOffset now)
    {
        if (_fight.Count > 0 && now - _fight[^1].At > FightEnds) _fight.Clear();
        if (pct is not { } p) return null;
        if (_fight.Count > 0 && p > _fight[^1].Pct + 5) _fight.Clear();
        _fight.Add((now, p));
        var (since, first) = _fight[0];
        var time = now - since;
        var rate = time.TotalSeconds >= 3 && first - p >= 2 ? (first - p) / time.TotalSeconds : 0;
        return new(p, rate, rate > 0 ? p / rate : null, time, true);
    }

    static double[] Grey16(Frame f)
    {
        var grey = new double[256];
        if (f.Width < 16 || f.Height < 16) return grey;
        for (var i = 0; i < 256; i++)
        {
            int cx = i % 16, cy = i / 16, x0 = cx * f.Width / 16, x1 = (cx + 1) * f.Width / 16, y0 = cy * f.Height / 16, y1 = (cy + 1) * f.Height / 16;
            double sum = 0;
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++) { var (b, g, r) = f.At(x, y); sum += 0.299 * r + 0.587 * g + 0.114 * b; }
            grey[i] = sum / ((x1 - x0) * (y1 - y0));
        }
        return grey;
    }

    static double Correlation(double[] a, IReadOnlyList<double> b)
    {
        double ma = a.Average(), mb = b.Average(), ab = 0, aa = 0, bb = 0;
        for (var i = 0; i < a.Length; i++) { double p = a[i] - ma, q = b[i] - mb; ab += p * q; aa += p * p; bb += q * q; }
        return aa <= 0 || bb <= 0 ? 0 : ab / Math.Sqrt(aa * bb);
    }

    /// <summary>The menu and currency buttons beside the flasks as 16 x 16 grey values, averaged from three screenshots.</summary>
    static readonly double[] Menu =
    [
        63, 63, 62, 62, 63, 62, 64, 64, 65, 66, 66, 66, 67, 66, 56, 48, 44, 44, 44, 43, 44, 43, 43, 42, 42, 44, 44, 42, 41, 43, 44, 44,
        38, 37, 33, 37, 37, 44, 43, 36, 33, 36, 38, 45, 43, 38, 32, 38, 37, 35, 40, 34, 37, 37, 34, 34, 33, 34, 35, 37, 31, 33, 39, 33,
        46, 38, 40, 42, 40, 42, 48, 43, 36, 39, 39, 38, 36, 38, 46, 41, 45, 40, 51, 50, 46, 45, 54, 49, 43, 38, 41, 36, 34, 36, 51, 44,
        33, 36, 81, 68, 66, 67, 66, 64, 86, 66, 67, 65, 63, 67, 85, 41, 32, 36, 67, 33, 45, 70, 56, 33, 42, 32, 35, 37, 57, 38, 44, 46,
        45, 28, 62, 26, 52, 107, 76, 25, 41, 26, 26, 36, 94, 59, 47, 57, 43, 34, 63, 32, 60, 124, 87, 27, 54, 33, 56, 91, 122, 72, 54, 41,
        32, 28, 52, 32, 59, 111, 81, 32, 38, 33, 99, 94, 101, 62, 55, 56, 43, 35, 67, 42, 53, 59, 56, 46, 57, 44, 63, 84, 60, 49, 58, 39,
        48, 32, 35, 43, 47, 52, 54, 50, 41, 38, 48, 50, 49, 46, 39, 32, 42, 38, 43, 37, 36, 35, 41, 40, 41, 40, 47, 46, 44, 35, 34, 44,
        48, 45, 51, 42, 38, 41, 38, 37, 48, 48, 43, 46, 45, 38, 47, 44, 41, 43, 48, 46, 44, 41, 38, 39, 47, 44, 41, 42, 43, 41, 50, 40,
    ];
}
