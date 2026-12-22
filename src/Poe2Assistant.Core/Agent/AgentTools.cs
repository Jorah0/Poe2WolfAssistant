using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Poe2Assistant.Core.Guides;

namespace Poe2Assistant.Core.Agent;

public sealed record PatchThread(int Id, string Title, string Url, string Text);

/// <summary>A patch cut for a prompt: its first change lines, at most <see cref="MaxLines"/> and <see cref="MaxChars"/> characters.</summary>
public sealed record PatchSummary(int Id, string Title, string Url, string Changes)
{
    public const int MaxLines = 40, MaxChars = 4000;

    public static PatchSummary From(PatchThread t)
    {
        var changes = string.Join("\n", t.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(MaxLines));
        if (changes.Length > MaxChars) changes = changes[..(char.IsHighSurrogate(changes[MaxChars - 1]) ? MaxChars - 1 : MaxChars)];
        return new(t.Id, t.Title, t.Url, changes);
    }
}

/// <summary>
/// PoE2 patch notes from the community wiki's MediaWiki API (poe2wiki.net): one "Version x.y.z" page per patch, holding
/// GGG's notes and that patch's hotfixes. GGG's own pathofexile2.com feed is an internal website API, which GGG's
/// developer policy doesn't allow third-party tools to use (only the documented API and data exports).
/// ponytail: a new page per version is noticed; a hotfix added to an existing page later is not. Track lastrevid if it matters.
/// </summary>
public static partial class PatchFeed
{
    const string Api = "https://www.poe2wiki.net/api.php";
    public const string ListUrl = Api + "?action=query&list=search&srsearch=intitle%3AVersion&srnamespace=0&srsort=create_timestamp_desc&srlimit=20&srprop=&format=json&formatversion=2";
    const long MaxPage = 8 * 1024 * 1024;

    public static string TextUrl(int pageId) => Api + "?action=parse&prop=text&disablelimitreport=1&format=json&formatversion=2&pageid=" + pageId;

    /// <summary>The wiki's search answer: its "Version x.y.z" pages, newest (highest page id) first, without text yet.</summary>
    public static IReadOnlyList<PatchThread> Parse(string json) =>
        (JsonNode.Parse(json)?["query"]?["search"] as JsonArray ?? [])
            .Select(Page).OfType<PatchThread>()
            .DistinctBy(t => t.Id).OrderByDescending(t => t.Id).ToList();

    static PatchThread? Page(JsonNode? p)
    {
        if (p?["pageid"]?.GetValue<int>() is not { } id) return null;
        var title = (p["title"]?.GetValue<string>() ?? "").Trim();
        return VersionRe().IsMatch(title) ? new PatchThread(id, title, "https://www.poe2wiki.net/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_')), "") : null;
    }

    /// <summary>The plain text of a wiki page from its action=parse answer.</summary>
    public static string ParseText(string json) =>
        GuideSources.HtmlToText(JsonNode.Parse(json)?["parse"]?["text"]?.GetValue<string>() ?? "");

    /// <summary>Patch notes, hotfixes and content updates change the game; restarts and maintenance don't.</summary>
    public static bool ChangesGame(string title) => ChangeRe().IsMatch(title);

    public static async Task<IReadOnlyList<PatchThread>> FetchAsync(HttpClient http, CancellationToken ct) =>
        Parse(await Web.GetTextAsync(http, ListUrl, MaxPage, ct));

    public static async Task<PatchThread> WithTextAsync(HttpClient http, PatchThread t, CancellationToken ct) =>
        t with { Text = ParseText(await Web.GetTextAsync(http, TextUrl(t.Id), MaxPage, ct)) };

    [GeneratedRegex(@"patch notes|hotfix|content update|^version \d", RegexOptions.IgnoreCase)] private static partial Regex ChangeRe();
    [GeneratedRegex(@"^Version \d+\.\d+")] private static partial Regex VersionRe();
}

/// <summary>
/// The agent's tools. All read only: they look at the build and at community PoE2 sites, never at or into the game, and
/// never at GGG's own websites (its policy allows only its documented API).
/// </summary>
public static class AgentTools
{
    static readonly string[] Hosts = ["poe2db.tw", "poe2wiki.net", "maxroll.gg", "mobalytics.gg", "poe.ninja"];
    const long MaxPage = 4 * 1024 * 1024;
    static JsonObject Schema(JsonObject? properties = null, params string[] required) =>
        new() { ["type"] = "object", ["properties"] = properties ?? [], ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()) };

    public static IReadOnlyList<AgentTool> Create(HttpClient http, Func<string> buildState) =>
    [
        new("get_build_state",
            "The player's current character: class, level, stats with where each came from, guide progress, AI advice and this session's deaths and zones.",
            Schema(), (_, _) => Task.FromResult(buildState())),
        new("get_patch_notes",
            "The newest PoE2 patch notes (GGG's notes, as kept on the PoE2 wiki): id, title and link. Read one with read_page.",
            Schema(), async (_, ct) => string.Join("\n",
                (await PatchFeed.FetchAsync(http, ct)).Where(t => PatchFeed.ChangesGame(t.Title)).Take(8).Select(t => $"{t.Id} | {t.Title} | {t.Url}"))),
        new("read_page",
            "Reads a page as text: https pages on poe2db.tw, poe2wiki.net, maxroll.gg, mobalytics.gg, poe.ninja. "
            + "Big patch notes are long: pass find (comma-separated words such as the build's skills) to get only the lines that mention them.",
            Schema(new JsonObject
            {
                ["url"] = new JsonObject { ["type"] = "string", ["description"] = "https URL" },
                ["find"] = new JsonObject { ["type"] = "string", ["description"] = "optional: comma-separated words; only lines containing one are returned" },
            }, "url"),
            async (args, ct) =>
            {
                var url = args["url"]?.GetValue<string>() ?? "";
                if (!Allowed(url, out _)) return $"error: {url} is not allowed (https on {string.Join(", ", Hosts)} only)";
                var text = GuideSources.HtmlToText(await Web.GetTextAsync(http, url, MaxPage, ct, Allowed));
                return args["find"]?.GetValue<string>() is { Length: > 0 } find ? Find(text, find) : text;
            }),
    ];

    /// <summary>Lines (or sentences, for text without line breaks) that mention any of the words.</summary>
    static string Find(string text, string words)
    {
        var terms = words.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parts = text.Contains('\n') ? text.Split('\n') : text.Split(". ");
        var hits = parts.Where(p => terms.Any(t => p.Contains(t, StringComparison.OrdinalIgnoreCase))).Select(p => p.Trim()).ToList();
        return hits.Count > 0 ? string.Join("\n", hits) : $"no lines mention {words}";
    }

    static bool Allowed(string url, out Uri u) => Uri.TryCreate(url, UriKind.Absolute, out u!) && Allowed(u);

    /// <summary>Checked on the first address and on every redirect hop.</summary>
    static bool Allowed(Uri u) =>
        u.Scheme == Uri.UriSchemeHttps
        && Hosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
}
