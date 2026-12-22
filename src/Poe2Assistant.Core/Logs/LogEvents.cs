namespace Poe2Assistant.Core.Logs;

public abstract record LogEvent(DateTimeOffset At);
public sealed record LevelUp(DateTimeOffset At, string Character, string ClassName, int Level) : LogEvent(At);
public sealed record AreaGenerated(DateTimeOffset At, int AreaLevel, string AreaCode) : LogEvent(At);
public sealed record ZoneEntered(DateTimeOffset At, string Zone) : LogEvent(At);
public sealed record Slain(DateTimeOffset At, string Character) : LogEvent(At);
public sealed record WhisperReceived(DateTimeOffset At, string From, string Text) : LogEvent(At);
