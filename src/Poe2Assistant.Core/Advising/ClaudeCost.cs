namespace Poe2Assistant.Core.Advising;

/// <summary>USD cost of one claude-opus-5-5 call (prices per million tokens; checked 2026-12-20).</summary>
public static class ClaudeCost
{
    const decimal Input = 4.00m, Output = 20.00m, CacheRead = 0.20m, CacheWrite5m = 5.00m, PerSearch = 10.00m / 1000;

    public static decimal Usd(long input, long output, long cacheRead, long cacheWrite, int webSearches) =>
        (input * Input + output * Output + cacheRead * CacheRead + cacheWrite * CacheWrite5m) / 1_000_000m
        + webSearches * PerSearch;
}
