using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Poe2Assistant.Core.Guides;

namespace Poe2Assistant.Core.Agent;

public sealed record PatchThread(int Id, string Title, string Url, string Text);

/// <summary>
/// PoE2 patch notes. Since 1.0 (Dec 2026) GGG posts them on pathofexile2.com's community pages, which load from a public
/// JSON API with the "patch-notes" tag (checked 2026-12-20). The pre-1.0 "Early Access Patch Notes" forum is frozen.
/// </summary>
public static partial class PatchFeed
{
    public const string ListUrl = "https://pathofexile2.com/internal-api/community/posts?tags%5B%5D=patch-notes&sort=new";
    const string PostApi = "https://pathofexile2.com/internal-api/community/posts/";
    const long MaxPage = 8 * 1024 * 1024;

    public static IReadOnlyList<PatchThread> Parse(string json) =>
        (JsonNode.Parse(json)?["data"] as JsonArray ?? [])
            .Select(Post).OfType<PatchThread>()
            .DistinctBy(t => t.Id).OrderByDescending(t => t.Id).ToList();

    static PatchThread? Post(JsonNode? p) =>
        p?["id"]?.GetValue<int>() is not { } id ? null
            : new PatchThread(id, (p["title"]?.GetValue<string>() ?? "").Trim(), "https://pathofexile2.com/community/post/" + id, DocText(p["content"]));

    /// <summary>The plain text of a community post's document: one line per paragraph, heading or list item.</summary>
    public static string DocText(JsonNode? doc)
    {
        var sb = new StringBuilder();
        void Walk(JsonNode? n)
        {
            if (n is not JsonObject o) return;
            if (o["text"] is JsonValue t && t.TryGetValue<string>(out var text)) sb.Append(text);
            if (o["content"] is JsonArray children) foreach (var c in children) Walk(c);
            if (o["type"]?.GetValue<string>() is "paragraph" or "heading" or "hardBreak") sb.Append('\n');
        }
        Walk(doc);
        return BlankLines().Replace(sb.ToString(), "\n").Trim();
    }

    /// <summary>Patch notes, hotfixes and content updates change the game; restarts and maintenance don't.</summary>
    public static bool ChangesGame(string title) => ChangeRe().IsMatch(title);

    /// <summary>A pathofexile.com forum thread's text up to its first "Posted by": the post without the replies.</summary>
    public static string FirstPost(string html)
    {
        var text = GuideSources.HtmlToText(html);
        var cut = text.IndexOf("Posted by", StringComparison.Ordinal);
        return cut > 0 ? text[..cut].Trim() : text;
    }

    public static async Task<IReadOnlyList<PatchThread>> FetchAsync(HttpClient http, CancellationToken ct) =>
        Parse(await Web.GetTextAsync(http, ListUrl, MaxPage, ct));

    /// <summary>A pathofexile2.com/community/post/{id} page is drawn by script: read the post from its JSON instead.</summary>
    public static async Task<string?> CommunityPostTextAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        if (!url.Host.EndsWith("pathofexile2.com", StringComparison.OrdinalIgnoreCase) || PostRe().Match(url.AbsolutePath) is not { Success: true } m) return null;
        var post = JsonNode.Parse(await Web.GetTextAsync(http, PostApi + m.Groups[1].Value, MaxPage, ct))?["data"];
        return (post?["title"]?.GetValue<string>() ?? "") + "\n" + DocText(post?["content"]);
    }

    [GeneratedRegex(@"patch notes|hotfix|content update", RegexOptions.IgnoreCase)] private static partial Regex ChangeRe();
    [GeneratedRegex(@"^/community/post/(\d+)")] private static partial Regex PostRe();
    [GeneratedRegex(@"\n\s*\n+")] private static partial Regex BlankLines();
}

/// <summary>The agent's tools. All read only: they look at the build and at PoE2 web pages, never at or into the game.</summary>
public static class AgentTools
{
    static readonly string[] Hosts = ["pathofexile2.com", "pathofexile.com", "poe2db.tw", "poe2wiki.net", "maxroll.gg", "mobalytics.gg", "poe.ninja"];
    const long MaxPage = 4 * 1024 * 1024;
    static JsonObject Schema(JsonObject? properties = null, params string[] required) =>
        new() { ["type"] = "object", ["properties"] = properties ?? [], ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()) };

    public static IReadOnlyList<AgentTool> Create(HttpClient http, Func<string> buildState) =>
    [
        new("get_build_state",
            "The player's current character: class, level, stats with where each came from, guide progress, AI advice and this session's deaths and zones.",
            Schema(), (_, _) => Task.FromResult(buildState())),
        new("get_patch_notes",
            "The newest PoE2 patch notes, hotfixes and content updates from GGG: id, title and link. Read one with read_page.",
            Schema(), async (_, ct) => string.Join("\n",
                (await PatchFeed.FetchAsync(http, ct)).Where(t => PatchFeed.ChangesGame(t.Title)).Take(8).Select(t => $"{t.Id} | {t.Title} | {t.Url}"))),
        new("read_page",
            "Reads a page as text: https pages on pathofexile2.com, pathofexile.com, poe2db.tw, poe2wiki.net, maxroll.gg, mobalytics.gg, poe.ninja. "
            + "Big patch notes are long: pass find (comma-separated words such as the build's skills) to get only the lines that mention them.",
            Schema(new JsonObject
            {
                ["url"] = new JsonObject { ["type"] = "string", ["description"] = "https URL" },
                ["find"] = new JsonObject { ["type"] = "string", ["description"] = "optional: comma-separated words; only lines containing one are returned" },
            }, "url"),
            async (args, ct) =>
            {
                var url = args["url"]?.GetValue<string>() ?? "";
                if (!Allowed(url, out var u)) return $"error: {url} is not allowed (https on {string.Join(", ", Hosts)} only)";
                var text = await PatchFeed.CommunityPostTextAsync(http, u, ct) ?? await PageText(http, url, ct);
                return args["find"]?.GetValue<string>() is { Length: > 0 } find ? Find(text, find) : text;
            }),
    ];

    static async Task<string> PageText(HttpClient http, string url, CancellationToken ct)
    {
        var html = await Web.GetTextAsync(http, url, MaxPage, ct, Allowed);
        return url.Contains("/forum/view-thread/", StringComparison.Ordinal) ? PatchFeed.FirstPost(html) : GuideSources.HtmlToText(html);
    }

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
