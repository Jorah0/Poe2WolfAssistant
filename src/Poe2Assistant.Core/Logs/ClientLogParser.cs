using System.Globalization;
using System.Text.RegularExpressions;

namespace Poe2Assistant.Core.Logs;

/// <summary>Turns one Client.txt line into a typed event, or null for lines we don't use.</summary>
// ponytail: English-client strings, unverified against a live 1.0 log; extend with real samples (plan Task 11).
public static partial class ClientLogParser
{
    [GeneratedRegex(@"^(\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}) \d+ \S+ \[\w+ Client \d+\] (.*)$")]
    private static partial Regex Header();
    [GeneratedRegex(@"^: (.+) \((\w+)\) is now level (\d+)$")]
    private static partial Regex LevelUpRx();
    [GeneratedRegex(@"^Generating level (\d+) area ""([^""]+)""")]
    private static partial Regex AreaRx();
    [GeneratedRegex(@"^: You have entered (.+)\.$")]
    private static partial Regex ZoneRx();
    // PoE2 1.0 logs zones only this way (checked on a real 3.6 MB Client.txt); "(null)"/"(unknown)" are loading screens.
    [GeneratedRegex(@"^\[SCENE\] Set Source \[([^(\]][^\]]*)\]$")]
    private static partial Regex SceneRx();
    [GeneratedRegex(@"^: (.+) has been slain\.$")]
    private static partial Regex SlainRx();
    [GeneratedRegex(@"^@From (?:<[^>]*> )?([^:]+): (.*)$")]
    private static partial Regex WhisperRx();

    public static LogEvent? Parse(string line)
    {
        var h = Header().Match(line);
        if (!h.Success) return null;
        var at = new DateTimeOffset(DateTime.ParseExact(h.Groups[1].Value, "yyyy/MM/dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal));
        var msg = h.Groups[2].Value;

        Match m;
        if ((m = LevelUpRx().Match(msg)).Success)
            return new LevelUp(at, m.Groups[1].Value, m.Groups[2].Value, int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        if ((m = AreaRx().Match(msg)).Success)
            return new AreaGenerated(at, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value);
        if ((m = ZoneRx().Match(msg)).Success || (m = SceneRx().Match(msg)).Success) return new ZoneEntered(at, m.Groups[1].Value);
        if ((m = SlainRx().Match(msg)).Success) return new Slain(at, m.Groups[1].Value);
        if ((m = WhisperRx().Match(msg)).Success) return new WhisperReceived(at, m.Groups[1].Value.Trim(), m.Groups[2].Value);
        return null;
    }
}
