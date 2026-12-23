using System.Text;

namespace Poe2Assistant.Core;

public sealed class FetchException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Downloads with a browser-like User-Agent (some guide sites refuse bare clients). The size cap holds even
/// when a server sends no length, and the client's Timeout covers the whole download, body included.
/// GGG's own websites are refused: its developer policy allows only the documented API (api.pathofexile.com, called
/// by <see cref="Ggg.GggApiClient"/> with the required User-Agent), never its pages or internal website APIs.
/// </summary>
public static class Web
{
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Poe2Assistant";
    /// <summary>
    /// poe2wiki.net (MediaWiki behind an Anubis bot check) answers a browser-like agent with a "not a bot" HTML page,
    /// even on its JSON API, and asks scripts to name themselves; a plain app agent gets the real answer.
    /// </summary>
    public const string WikiUserAgent = "Poe2Assistant/1.0 (personal, non-commercial)";

    static string AgentFor(Uri u) =>
        u.Host.Equals("poe2wiki.net", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".poe2wiki.net", StringComparison.OrdinalIgnoreCase)
            ? WikiUserAgent : UserAgent;
    const int MaxRedirects = 3;
    static readonly string[] GggSites = ["pathofexile.com", "pathofexile2.com"];

    public static bool IsGggWebsite(Uri u) =>
        GggSites.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    static void RefuseGgg(Uri u, string url)
    {
        if (IsGggWebsite(u))
            throw new FetchException($"{url}: the assistant doesn't read Grinding Gear Games' web pages (GGG allows only its official API). Paste the text instead.");
    }

    /// <summary>
    /// <paramref name="allow"/> is checked on every redirect hop (and on the final address, for clients that follow
    /// redirects themselves); use it with a client whose handler has AllowAutoRedirect off.
    /// </summary>
    public static async Task<string> GetTextAsync(HttpClient http, string url, long maxBytes, CancellationToken ct, Func<Uri, bool>? allow = null)
    {
        using var deadline = Deadline(http, ct);
        try
        {
            using var resp = await SendAsync(http, url, allow, deadline.Token);
            using var body = new MemoryStream();
            await CopyCappedAsync(resp, body, url, maxBytes, deadline.Token);
            body.Position = 0;
            using var reader = new StreamReader(body, Charset(resp), detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(deadline.Token);
        }
        catch (HttpRequestException e) { throw new FetchException($"Couldn't download {url}: {e.Message}", e); }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new FetchException($"{url} timed out", e); }
    }

    /// <summary>Saves a download to <paramref name="path"/>; on any failure no partial file is left.</summary>
    public static async Task DownloadAsync(HttpClient http, string url, string path, long maxBytes, CancellationToken ct)
    {
        using var deadline = Deadline(http, ct);
        try
        {
            using var resp = await SendAsync(http, url, null, deadline.Token);
            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await CopyCappedAsync(resp, file, url, maxBytes, deadline.Token);
        }
        catch (Exception e)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw e switch
            {
                FetchException f => f,
                HttpRequestException or IOException or UnauthorizedAccessException => new FetchException($"Couldn't download {url}: {e.Message}", e),
                OperationCanceledException when !ct.IsCancellationRequested => new FetchException($"{url} timed out", e),
                _ => e,
            };
        }
    }

    static CancellationTokenSource Deadline(HttpClient http, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (http.Timeout != Timeout.InfiniteTimeSpan) cts.CancelAfter(http.Timeout);
        return cts;
    }

    static async Task<HttpResponseMessage> SendAsync(HttpClient http, string url, Func<Uri, bool>? allow, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new FetchException($"{url} is not a web address");
        for (var hop = 0; ; hop++)
        {
            RefuseGgg(uri, url);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            // ponytail: a client that follows redirects itself keeps the first hop's agent; no caller today redirects onto the wiki from elsewhere
            req.Headers.TryAddWithoutValidation("User-Agent", AgentFor(uri));
            var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            try
            {
                if (resp.RequestMessage?.RequestUri is { } final) RefuseGgg(final, url); // a client that followed redirects itself
                if (allow is not null && resp.RequestMessage?.RequestUri is { } last && !allow(last))
                    throw new FetchException($"{url} led to {last.Host}, which is not allowed");
                if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } location)
                {
                    var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
                    if (allow is not null && !allow(next)) throw new FetchException($"{url} redirects to {next.Host}, which is not allowed");
                    if (hop >= MaxRedirects) throw new FetchException($"{url} redirects too many times");
                    uri = next;
                    resp.Dispose();
                    continue;
                }
                if (!resp.IsSuccessStatusCode) throw new FetchException($"{url} answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
                return resp;
            }
            catch { resp.Dispose(); throw; }
        }
    }

    static async Task CopyCappedAsync(HttpResponseMessage resp, Stream to, string url, long maxBytes, CancellationToken ct)
    {
        if (resp.Content.Headers.ContentLength > maxBytes) throw new FetchException($"{url} is too large to read");
        await using var from = await resp.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            if ((total += n) > maxBytes) throw new FetchException($"{url} is too large to read");
            await to.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }

    static Encoding Charset(HttpResponseMessage resp)
    {
        try { return resp.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs ? Encoding.GetEncoding(cs.Trim('"')) : Encoding.UTF8; }
        catch (ArgumentException) { return Encoding.UTF8; }
    }
}
