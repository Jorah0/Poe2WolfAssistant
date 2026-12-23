namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>What a key press lets the app look at: the play HUD, the Character panel or the passive tree.</summary>
public enum ReadKind { Hud, Panel, Tree }

/// <summary>One screen read to make, <paramref name="Delay"/> after the press (a panel needs a moment to open).</summary>
public sealed record ReadRequest(ReadKind Kind, TimeSpan Delay);

/// <summary>
/// Turns the player's own key presses into screen reads, at most one per press: GGG's developer policy allows a screen
/// read "only once per manual key press". A held key repeats but is one press; presses in other programs never count.
/// Only the keys in the map are looked at. Single-threaded.
/// </summary>
public sealed class ReadGate(IReadOnlyDictionary<uint, ReadKind> keys)
{
    /// <summary>Play HUD reads are at least this far apart, however fast keys are pressed.</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromMilliseconds(250);
    // ponytail: one guessed opening time for both panels; make it a setting if slow PCs read too early
    static readonly TimeSpan PanelOpens = TimeSpan.FromMilliseconds(400);

    readonly HashSet<uint> _down = [];
    DateTimeOffset _lastHud = DateTimeOffset.MinValue;

    /// <summary>The read this press allows, or null. Every key-down must be passed in, wherever it was pressed.</summary>
    public ReadRequest? KeyDown(uint key, DateTimeOffset now, bool gameInFront)
    {
        if (!keys.TryGetValue(key, out var kind) || !_down.Add(key) || !gameInFront) return null;
        if (kind != ReadKind.Hud) return new(kind, PanelOpens);
        if (now - _lastHud < MinGap) return null;
        _lastHud = now;
        return new(kind, TimeSpan.Zero);
    }

    public void KeyUp(uint key) => _down.Remove(key);

    /// <summary>Forgets held keys: their release was not seen (the PC was locked or asleep, or the game closed).</summary>
    public void Reset() => _down.Clear();
}
