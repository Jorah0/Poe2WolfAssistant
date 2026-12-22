using Poe2Assistant.Core.Dps;

namespace Poe2Assistant.Core.Auras;

/// <summary>What the game log says about this session (from <see cref="Session.SessionTracker"/>).</summary>
public sealed record SessionFacts(string? Zone, DateTimeOffset? ZoneSince, int Deaths, DateTimeOffset? LastDeath, int? Level,
    DateTimeOffset? LastLevelUp, string? WhisperFrom, DateTimeOffset? LastWhisper);

/// <summary>
/// What the build data says. <paramref name="ResistGaps"/>: only resistances below cap, as negative numbers, keyed
/// "Fire", "Cold", "Lightning", "Chaos".
/// </summary>
public sealed record BuildFacts(IReadOnlyDictionary<string, double> ResistGaps, int UnspentPoints, string? NextStep, string? NextTalent);

/// <summary>
/// One screen reading, taken <paramref name="At"/>. Percentages 0..100, flasks 0..1 per slot (null: unread).
/// <paramref name="Buffs"/>: key = mechanic id, value = remaining fraction 0..1, null when shown without a duration bar.
/// </summary>
public sealed record ScreenFacts(DateTimeOffset At, double? LifePct, double? ManaPct, double? EsPct, IReadOnlyList<double?> Flasks,
    IReadOnlyDictionary<string, double?> Buffs, FightReading? Boss);

/// <summary>Everything one <see cref="AuraEngine.Evaluate"/> call looks at. <paramref name="Screen"/> null: no screen read.</summary>
public sealed record AuraInputs(DateTimeOffset Now, SessionFacts Session, BuildFacts Build, ScreenFacts? Screen, double LowPct);

/// <summary>
/// An aura to draw. <paramref name="Progress"/> 0..1 drives the countdown sweep, <paramref name="Value"/> is the number
/// shown ("12s", "3", "-7%"); <paramref name="JustStarted"/> is true the first time it shows (the pulse).
/// </summary>
public sealed record ActiveAura(string Id, string Label, string? Icon, AuraSeverity Severity, double? Progress, string? Value, bool JustStarted);

/// <summary>The auras to draw, most urgent first, and how many more did not fit.</summary>
public sealed record AuraFrame(IReadOnlyList<ActiveAura> Shown, int Overflow)
{
    public static readonly AuraFrame Empty = new([], 0);
}
