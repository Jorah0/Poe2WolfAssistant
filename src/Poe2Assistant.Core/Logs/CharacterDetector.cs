namespace Poe2Assistant.Core.Logs;

/// <summary>
/// Which character is being played, from Client.txt level-ups (the only log lines that name the player, but party
/// members' level-ups are logged too). The name with the most level-ups since the game started wins; a name other
/// than the current one needs its second level-up to take over, so one party member's level-up never does.
/// GGG's "current" character, when the player is signed in, wins at once.
/// </summary>
public sealed class CharacterDetector(string? remembered)
{
    readonly Dictionary<string, int> _levelUps = new(StringComparer.OrdinalIgnoreCase);

    public string? Current { get; private set; } = remembered;

    /// <summary>Counts a level-up; true when it made <see cref="Current"/> change.</summary>
    public bool OnLevelUp(string name)
    {
        var n = _levelUps[name] = _levelUps.GetValueOrDefault(name) + 1;
        if (Current is null) return Set(name);
        if (Same(name)) return false;
        return n >= 2 && n > _levelUps.GetValueOrDefault(Current) && Set(name);
    }

    public bool OnApiCurrent(string name) => !Same(name) && Set(name);

    /// <summary>A new game session: earlier level-ups no longer count (the remembered character stays).</summary>
    public void GameStarted() => _levelUps.Clear();

    bool Same(string name) => string.Equals(name, Current, StringComparison.OrdinalIgnoreCase);

    bool Set(string name)
    {
        Current = name;
        return true;
    }
}
