namespace Poe2Assistant.Core.Dps;

/// <summary>What counts as boss-health red: red at least MinRed and RatioG/RatioB times the green and blue.</summary>
// ponytail: thresholds guessed from PoE2's red life bars; tune in settings once checked on a real 4K capture.
public sealed record BarColour(byte MinRed, double RatioG, double RatioB)
{
    public static readonly BarColour Default = new(110, 2.2, 2.2);

    public bool Matches(byte b, byte g, byte r) => r >= MinRed && r >= RatioG * g && r >= RatioB * b;
}

/// <summary>Finds the boss health bar in a screenshot strip of the game. Pixels only.</summary>
public static class BossBar
{
    const double MinShare = 0.15; // to start a fight: shorter red runs are spell effects, not the bar
    const int Gap = 2;            // texture specks inside the bar
    /// <summary>How far (share of the strip) a run may start from the bar's left end and still be the bar.</summary>
    public const double AnchorTolerance = 0.02;

    /// <summary>
    /// The boss bar as (start x, length), or null. With no fight (<paramref name="anchor"/> null): the longest
    /// health-red run, at least 15% of the strip. In a fight: the longest run starting at the bar's left end, however
    /// short, so the last sliver of life is measured and a wider red effect elsewhere doesn't hide it.
    /// </summary>
    public static (int Start, int Length)? Measure(byte[] bgra, int width, int height, int stride, BarColour colour, int? anchor = null)
    {
        (int Start, int Length) best = (0, 0);
        var tolerance = AnchorTolerance * width;
        for (var y = 0; y < height; y++)
        {
            int start = -1, last = -Gap - 2;
            for (var x = 0; x <= width; x++)
            {
                var red = x < width && colour.Matches(bgra[y * stride + x * 4], bgra[y * stride + x * 4 + 1], bgra[y * stride + x * 4 + 2]);
                if (red)
                {
                    if (x - last > Gap + 1) start = x;
                    last = x;
                    continue;
                }
                if (start < 0 || x - last <= Gap && x < width) continue; // still inside a run (a speck)
                var run = (Start: start, Length: last - start + 1);
                if (run.Length > best.Length && (anchor is not { } a || Math.Abs(run.Start - a) <= tolerance)) best = run;
                start = -1;
            }
        }
        if (best.Length == 0) return null;
        return anchor is null && best.Length < MinShare * width ? null : best;
    }
}

public sealed record FightReading(double Percent, double PctPerSec, double? SecondsLeft, TimeSpan Elapsed, bool Active)
{
    public static readonly FightReading None = new(0, 0, null, TimeSpan.Zero, false);
}

public sealed record FightRecord(DateTimeOffset Start, double PercentDealt, double Seconds)
{
    public double PctPerSec => Seconds > 0 ? PercentDealt / Seconds : 0;
}

/// <summary>
/// Turns boss-bar readings into a live meter. 100% is the widest bar seen this fight. Damage is what the bar lost in
/// each phase: a refill (a new phase, a heal) starts a new phase and keeps what was dealt before, so a two-phase boss
/// reads 200%. Small pixel jitter is not damage (the phase low counts, not each wobble). A run starting far from the
/// bar's left end is noise; 3 s without the bar, or a resized game window, ends the fight. In a group this is the
/// party's combined damage: the screen doesn't split it.
/// </summary>
public sealed class FightMeter(int stripWidth)
{
    static readonly TimeSpan EndAfter = TimeSpan.FromSeconds(3);
    const double RefillShare = 0.05; // a rise of 5% of the bar is a refill, not jitter
    readonly List<FightRecord> _fights = [];
    DateTimeOffset _start, _lastSeen;
    int _width = stripWidth, _anchor, _widest, _current, _phaseTop, _phaseLow;
    double _banked;
    bool _active;

    /// <summary>The last 10 fights, newest first.</summary>
    public IReadOnlyList<FightRecord> Fights => _fights;
    /// <summary>Changes whenever a fight is logged, also once the list is full.</summary>
    public int Version { get; private set; }
    /// <summary>Where the bar's left end is during a fight, for <see cref="BossBar.Measure"/>.</summary>
    public int? Anchor => _active ? _anchor : null;

    public FightReading Feed(DateTimeOffset at, (int Start, int Length)? bar)
    {
        if (bar is { } b && (!_active || Math.Abs(b.Start - _anchor) <= BossBar.AnchorTolerance * _width))
        {
            if (!_active)
            {
                (_active, _start, _anchor, _banked) = (true, at, b.Start, 0);
                _widest = _phaseTop = _phaseLow = b.Length;
            }
            _widest = Math.Max(_widest, b.Length);
            if (b.Length > _phaseLow + RefillShare * _widest)
            {
                _banked += Pct(_phaseTop - _phaseLow);
                _phaseTop = _phaseLow = b.Length;
            }
            else _phaseLow = Math.Min(_phaseLow, b.Length);
            _current = b.Length;
            _lastSeen = at;
        }
        else if (_active && at - _lastSeen > EndAfter)
        {
            Close();
            return FightReading.None;
        }
        if (!_active) return FightReading.None;

        var elapsed = _lastSeen - _start;
        var dealt = Dealt;
        var rate = elapsed.TotalSeconds > 0 ? dealt / elapsed.TotalSeconds : 0;
        var left = Pct(_current);
        return new FightReading(left, rate, rate > 0 ? left / rate : null, elapsed, true);
    }

    /// <summary>The game window changed size: the strip's pixels mean something else now, so the fight ends.</summary>
    public void Resize(DateTimeOffset at, int width)
    {
        if (width == _width) return;
        if (_active) Close();
        _width = width;
    }

    void Close()
    {
        _active = false;
        _fights.Insert(0, new FightRecord(_start, Dealt, (_lastSeen - _start).TotalSeconds));
        if (_fights.Count > 10) _fights.RemoveAt(10);
        Version++;
    }

    double Dealt => _banked + Pct(_phaseTop - _phaseLow);
    double Pct(int px) => _widest > 0 ? 100.0 * px / _widest : 0;
}

/// <summary>The meter window's lines.</summary>
public static class DpsText
{
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    public static string Live(FightReading r) => !r.Active ? "No boss bar on screen"
        : string.Format(Inv, "Boss {0:0}% · ", r.Percent)
          + (r.SecondsLeft is { } left ? string.Format(Inv, "{0:0.0}%/s · ~{1:0} s left", r.PctPerSec, left) : "measuring…")
          + $" · {(int)r.Elapsed.TotalMinutes}:{r.Elapsed.Seconds:00}";

    public static string Fight(FightRecord f, TimeZoneInfo zone) =>
        string.Format(Inv, "{0:HH:mm}  {1:0}% in {2:0} s  ({3:0.0}%/s)", TimeZoneInfo.ConvertTime(f.Start, zone), f.PercentDealt, f.Seconds, f.PctPerSec);

    public static string Ability(AbilityRow a) => string.Format(Inv, "{0}  {1:N0}  {2:0}%", a.Name, Up(a.Dps), a.Share * 100);

    public static string Party(PartyRow p)
    {
        if (p.Error is { } e) return $"{p.Name}  {e}";
        var s = string.Format(Inv, "{0}  {1} {2}  ", p.Name, p.Class, p.Level)
                + (p.Dps is { } d ? string.Format(Inv, "DPS {0:N0}", Up(d)) : "DPS not in this code");
        if (p.Life is { } l) s += string.Format(Inv, "  Life {0:N0}", Up(l));
        if (p.Es is { } es) s += string.Format(Inv, "  ES {0:N0}", Up(es));
        return s;
    }

    static double Up(double v) => Math.Round(v, MidpointRounding.AwayFromZero); // 3000.5 shows as 3,001
}
