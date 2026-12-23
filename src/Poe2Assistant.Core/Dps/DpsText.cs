namespace Poe2Assistant.Core.Dps;

/// <summary>The meter window's lines.</summary>
public static class DpsText
{
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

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
