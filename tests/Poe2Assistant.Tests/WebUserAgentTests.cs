using System.Net;
using Poe2Assistant.Core;

namespace Poe2Assistant.Tests;

public sealed class WebUserAgentTests
{
    static async Task<string> UaFor(string url)
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "{}");
        await Web.GetTextAsync(http.Client(), url, 1000, CancellationToken.None);
        return string.Join(" ", http.Requests[0].Request.Headers.UserAgent.Select(p => p.ToString()));
    }

    [Fact]
    public async Task Poe2Wiki_GetsAPlainAppUserAgent_NotABrowserOne()
    {
        // poe2wiki's bot check (Anubis) answers a browser-like agent with a challenge page instead of the API's JSON
        var ua = await UaFor("https://www.poe2wiki.net/w/api.php?action=query&format=json");
        Assert.DoesNotContain("Mozilla", ua);
        Assert.Contains("Poe2Assistant", ua);
    }

    [Fact]
    public async Task GuideSites_KeepTheBrowserLikeUserAgent()
    {
        Assert.Contains("Mozilla", await UaFor("https://maxroll.gg/poe2/build-guides/x"));
    }
}
