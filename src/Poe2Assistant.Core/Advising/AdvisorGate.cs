namespace Poe2Assistant.Core.Advising;

/// <summary>
/// At most one call per interval (measured from each start), and never two at once. Player-initiated calls may skip
/// the interval but still never stack.
/// </summary>
public sealed class AdvisorGate(TimeSpan minInterval)
{
    DateTimeOffset? _lastStart;

    /// <summary>Longer while playing (<see cref="PlayMode.PlayingInterval"/>).</summary>
    public TimeSpan MinInterval { get; set; } = minInterval;
    bool _running;

    public bool TryStart(DateTimeOffset now, bool ignoreInterval = false)
    {
        if (_running || (!ignoreInterval && _lastStart is { } last && now - last < MinInterval)) return false;
        _running = true;
        _lastStart = now;
        return true;
    }

    public void Finish() => _running = false;
}
