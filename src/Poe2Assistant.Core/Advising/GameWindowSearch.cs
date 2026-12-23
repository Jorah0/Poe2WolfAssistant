namespace Poe2Assistant.Core.Advising;

/// <summary>
/// Finds PoE2's window from the visible top-level windows (well under a millisecond) instead of listing every process
/// (30-45 ms on a PC with ~1100 processes, measured 2026-12-22). Each window's process name is looked up once and
/// cached; the full process list is asked only after the game was seen and its window is gone, to tell a loading
/// screen from a close. Single caller at a time (the caller locks).
/// </summary>
public sealed class GameWindowSearch(
    Func<IEnumerable<(nint Hwnd, uint Pid)>> windows, Func<uint, string?> processName, Func<bool> anyGameProcess, Func<nint, bool> usable)
{
    /// <summary>The name cache is dropped every this many calls (~1 min at one call per 2 s), in case an id was reused or a name lookup failed.</summary>
    public const int ForgetEvery = 30;

    readonly Dictionary<uint, bool> _isGame = [];
    int _calls;
    bool _seen;

    /// <summary>The game's usable (not minimised) window, or null; <paramref name="processSeen"/>: the game is running at all.</summary>
    public nint? Find(out bool processSeen)
    {
        if (++_calls % ForgetEvery == 0) _isGame.Clear();
        processSeen = false;
        var open = windows().ToList();
        foreach (var gone in _isGame.Keys.Except(open.Select(w => w.Pid)).ToList()) _isGame.Remove(gone); // its id can be reused
        foreach (var (h, pid) in open)
        {
            if (!_isGame.TryGetValue(pid, out var game))
                _isGame[pid] = game = processName(pid)?.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase) == true;
            if (!game) continue;
            processSeen = true;
            if (usable(h)) { _seen = true; return h; }
        }
        if (!processSeen && _seen) processSeen = anyGameProcess(); // window gone: still running, or closed?
        _seen = processSeen;
        return null;
    }
}
