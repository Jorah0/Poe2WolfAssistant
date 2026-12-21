using System.Net;
using System.Text.RegularExpressions;

namespace Poe2Assistant.Core.Guides;

/// <summary>Which links hold a build, and where its raw data is. The table is PoB-PoE2's src/Modules/BuildSiteTools.lua.</summary>
public static partial class GuideSources
{
    static readonly (Regex Link, string Raw)[] Sites =
    [
        (new(@"^https?://(?:www\.)?maxroll\.gg/poe2/planner/(\w+)", RegexOptions.IgnoreCase), "https://planners.maxroll.gg/profiles/poe2/$1"),
        (new(@"^https?://(?:www\.)?maxroll\.gg/poe2/pob/([^\s/?#]+)", RegexOptions.IgnoreCase), "https://maxroll.gg/poe2/api/pob/$1"),
        (new(@"^https?://pob\.codes/b/([\w-]+)", RegexOptions.IgnoreCase), "https://api.pob.codes/$1/raw"),
        (new(@"^https?://pobb\.in/([\w-]+)/?(?:[?#].*)?$", RegexOptions.IgnoreCase), "https://pobb.in/pob/$1"),
        (new(@"^https?://poe2?\.ninja/(?:poe2/)?pob/([^\s/?#]+)", RegexOptions.IgnoreCase), "https://poe.ninja/poe2/pob/raw/$1"),
        (new(@"^https?://poe2db\.tw/pob/([^\s/?#]+)/?(?:[?#].*)?$", RegexOptions.IgnoreCase), "https://poe2db.tw/pob/$1/raw"),
        (new(@"^https?://pastebin\.com/(\w+)/?(?:[?#].*)?$", RegexOptions.IgnoreCase), "https://pastebin.com/raw/$1"),
        (new(@"^https?://rentry\.co/(\w+)/?(?:[?#].*)?$", RegexOptions.IgnoreCase), "https://rentry.co/paste/$1/raw"),
    ];

    /// <summary>The URL of the raw build data behind a guide link, or null for any other page.</summary>
    public static string? RawUrl(string link)
    {
        var l = link.Trim();
        foreach (var (re, raw) in Sites)
            if (re.Match(l) is { Success: true } m) return m.Result(raw);
        return null;
    }

    public static bool IsPlanner(string link) => RawUrl(link)?.StartsWith("https://planners.maxroll.gg/", StringComparison.Ordinal) == true;

    /// <summary>Supported build links in a page or text, first five, once each, in order. Maxroll embeds count too.</summary>
    public static IReadOnlyList<string> FindLinks(string text) =>
        UrlRe().Matches(text).Select(m => m.Value.TrimEnd('.', ',', ';', ')', '\\'))
            .Concat(EmbedRe().Matches(text).Select(m => "https://maxroll.gg/poe2/planner/" + m.Groups[1].Value))
            .Where(u => RawUrl(u) is not null)
            .DistinctBy(u => RawUrl(u))
            .Take(5).ToList();

    /// <summary>The visible text of a page: no scripts, styles or tags; entities decoded; whitespace collapsed.</summary>
    public static string HtmlToText(string html)
    {
        var t = HiddenRe().Replace(html, " ");
        t = TagRe().Replace(t, " ");
        return SpaceRe().Replace(WebUtility.HtmlDecode(t), " ").Trim();
    }

    public static string? HtmlTitle(string html) =>
        TitleRe().Match(html) is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;

    [GeneratedRegex(@"https?://[^\s""'<>()]+")] private static partial Regex UrlRe();
    [GeneratedRegex(@"data-poe2-profile=""(\w+)""")] private static partial Regex EmbedRe();
    [GeneratedRegex(@"(?is)<(script|style|noscript|svg|head)\b.*?</\1>")] private static partial Regex HiddenRe();
    [GeneratedRegex(@"(?s)<[^>]+>")] private static partial Regex TagRe();
    [GeneratedRegex(@"\s+")] private static partial Regex SpaceRe();
    [GeneratedRegex(@"(?is)<title[^>]*>(.*?)</title>")] private static partial Regex TitleRe();
}
