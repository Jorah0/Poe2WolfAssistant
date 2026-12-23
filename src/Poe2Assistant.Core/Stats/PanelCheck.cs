namespace Poe2Assistant.Core.Stats;

/// <summary>
/// Keeps OCR misreads out of the stats: values the game can't show are dropped, and on automatic reads a sudden jump
/// (a lost comma, a missing digit) waits until a second read agrees. One per character.
/// </summary>
public sealed class PanelCheck
{
    readonly Dictionary<Stat, double> _good = [], _waiting = [];

    /// <summary>The values to use. <paramref name="pressed"/>: the player asked for this read, so jumps are taken at once.</summary>
    public IReadOnlyList<(Stat Stat, double Value)> Accept(IReadOnlyList<(Stat Stat, double Value)> read, bool pressed)
    {
        var use = new List<(Stat, double)>();
        foreach (var (stat, v) in read)
        {
            if (!Possible(stat, v)) continue;
            if (!pressed && _good.TryGetValue(stat, out var old) && Jump(stat, old, v)
                && !(_waiting.TryGetValue(stat, out var w) && !Jump(stat, w, v)))
            {
                _waiting[stat] = v;
                continue;
            }
            _waiting.Remove(stat);
            _good[stat] = v;
            use.Add((stat, v));
        }
        return use;
    }

    static bool Resistance(Stat s) => s is Stat.FireRes or Stat.ColdRes or Stat.LightningRes or Stat.ChaosRes;

    static bool Percent(Stat s) => s is Stat.Block or Stat.PhysReduction or Stat.EvadeChance;

    static bool Possible(Stat s, double v) => s switch
    {
        _ when Resistance(s) => v is >= -200 and <= 100,
        _ when Percent(s) => v is >= 0 and <= 100,
        Stat.Level => v is >= 1 and <= 100,
        Stat.Life => v is >= 1 and < 1_000_000,
        _ => v is >= 0 and < 100_000_000,
    };

    static bool Jump(Stat s, double a, double b) => Resistance(s) || Percent(s)
        ? Math.Abs(a - b) > 40
        : Math.Max(a, b) > 100 && Math.Max(a, b) > 2 * Math.Min(a, b);
}
