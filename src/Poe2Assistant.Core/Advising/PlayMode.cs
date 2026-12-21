using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Core.Advising;

/// <summary>How the local model runs for one call: which model, its context size, and how long Ollama keeps it loaded.</summary>
public sealed record LocalProfile(string Model, int NumCtx, string KeepAlive);

/// <summary>
/// Lighter local AI while PoE2 is being played: a small model, a smaller context (less video memory), unloaded right
/// after each answer, and fewer automatic tips. Out of the game the full settings apply again.
/// </summary>
public static class PlayMode
{
    public static readonly TimeSpan NormalInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan PlayingInterval = TimeSpan.FromMinutes(5);

    public static LocalProfile Local(AppSettings s, bool playing) =>
        playing && s.LightAiWhilePlaying
            ? new(string.IsNullOrWhiteSpace(s.InGameOllamaModel) ? s.OllamaModel : s.InGameOllamaModel.Trim(), 8192, "0")
            : new(s.OllamaModel, 16384, "5m");

    public static TimeSpan LocalInterval(AppSettings s, bool playing) => playing && s.LightAiWhilePlaying ? PlayingInterval : NormalInterval;
}

/// <summary>
/// "Playing" = the PoE2 window is in front. It starts at once, but a short look at another window (a wiki, a trade
/// site) doesn't end it: only a minute away, or closing the game, does. That keeps big models from loading mid-map.
/// </summary>
public sealed class PlayState
{
    static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);
    DateTimeOffset? _lastFocused;

    public bool Playing { get; private set; }

    public bool Update(bool gameRunning, bool gameFocused, DateTimeOffset now)
    {
        if (!gameRunning) _lastFocused = null;
        else if (gameFocused) _lastFocused = now;
        Playing = _lastFocused is { } t && now - t <= Grace;
        return Playing;
    }
}

public enum GameChange { None, Started, Closed }

/// <summary>
/// Whether the PoE2 process is open. Unlike its window (gone while minimised or between loading screens), the
/// process only ends when the game closes; it counts as closed after two polls in a row without it.
/// </summary>
public sealed class GameProcess
{
    int _misses;

    public bool Open { get; private set; }

    public GameChange Update(bool processSeen)
    {
        if (processSeen)
        {
            _misses = 0;
            if (Open) return GameChange.None;
            Open = true;
            return GameChange.Started;
        }
        if (!Open || ++_misses < 2) return GameChange.None;
        Open = false;
        return GameChange.Closed;
    }
}
