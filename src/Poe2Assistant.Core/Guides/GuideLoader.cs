using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Core.Guides;

/// <summary>Turns what the player pasted (a link, a guide page, a PoB code or plain text) into a <see cref="Guide"/>.</summary>
public sealed class GuideLoader(HttpClient http)
{
    const int MaxPage = 8 * 1024 * 1024;

    public async Task<Guide> LoadAsync(string input, CancellationToken ct)
    {
        var s = (input ?? "").Trim();
        if (s.Length == 0) throw new GuideException("Paste a guide link, a PoB code or the guide's text.");

        if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !s.Any(char.IsWhiteSpace))
        {
            if (GuideSources.RawUrl(s) is not null) return await FromLinkAsync(s, ct);
            var html = await GetAsync(s, ct);
            var guide = new Guide(GuideSources.HtmlTitle(html) ?? uri.Host, s, [], Cap(GuideSources.HtmlToText(html)));
            guide = await FollowLinksAsync(guide, html, ct);
            if (guide.Stages.Count == 0 && guide.Notes.Length < 200)
                throw new GuideException("No guide found on that page (it may be drawn by script). Paste its PoB or planner link instead.");
            return guide;
        }

        try { return FromCode(PobCode.DecodeStages(s), "Pasted PoB code", null); }
        catch (PobCodeException) { /* not a code: it's guide text */ }
        return await FollowLinksAsync(new Guide("Pasted guide", null, [], Cap(s)), s, ct);
    }

    async Task<Guide> FollowLinksAsync(Guide g, string text, CancellationToken ct)
    {
        foreach (var link in GuideSources.FindLinks(text)) g = g.Merge(await FromLinkAsync(link, ct) with { Notes = "" });
        return g;
    }

    async Task<Guide> FromLinkAsync(string link, CancellationToken ct)
    {
        var body = await GetAsync(GuideSources.RawUrl(link)!, ct);
        if (GuideSources.IsPlanner(link)) return MaxrollPlanner.Parse(body, link);
        try { return FromCode(PobCode.DecodeStages(body), "PoB from " + new Uri(link).Host, link); }
        catch (PobCodeException e) { throw new GuideException($"{link} didn't return a PoB code ({e.Message})", e); }
    }

    static Guide FromCode(IReadOnlyList<GuideStage> stages, string title, string? source) => new(title, source, stages, "");

    async Task<string> GetAsync(string url, CancellationToken ct)
    {
        try { return await Web.GetTextAsync(http, url, MaxPage, ct); }
        catch (FetchException e) { throw new GuideException(e.Message, e); }
    }

    static string Cap(string text) => text.Length <= Guide.MaxNotes * 4 ? text : text[..(Guide.MaxNotes * 4)];
}
