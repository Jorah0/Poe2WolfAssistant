using System.Net;
using Poe2Assistant.Core.Ggg;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Tests;

public class GggTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    const string TokenJson = """{"access_token":"at1","expires_in":36000,"token_type":"bearer","scope":"account:profile account:characters","refresh_token":"rt1"}""";

    [Fact]
    public void Pkce_matches_rfc_7636_example() =>
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void Pkce_verifier_is_long_and_unreserved()
    {
        var v = Pkce.NewVerifier();
        Assert.InRange(v.Length, 43, 128);
        Assert.Matches("^[A-Za-z0-9._~-]+$", v);
        Assert.NotEqual(v, Pkce.NewVerifier());
    }

    [Fact]
    public void Authorize_url_has_all_parameters()
    {
        var url = new GggOAuth(new HttpClient(), "cid").AuthorizeUrl("http://127.0.0.1:5555/callback", "st8", "chal");
        Assert.StartsWith("https://www.pathofexile.com/oauth/authorize?", url);
        foreach (var part in new[] { "client_id=cid", "response_type=code", "scope=account%3Aprofile%20account%3Acharacters",
                     "state=st8", "redirect_uri=http%3A%2F%2F127.0.0.1%3A5555%2Fcallback", "code_challenge=chal", "code_challenge_method=S256" })
            Assert.Contains(part, url);
    }

    [Fact]
    public async Task Exchange_posts_public_client_form_and_maps_expiry()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, TokenJson);
        var t = await new GggOAuth(http.Client(), "cid").ExchangeAsync("code1", "http://127.0.0.1:5555/callback", "ver1", T0, default);
        var (req, body) = http.Requests.Single();
        Assert.Equal("https://www.pathofexile.com/oauth/token", req.RequestUri!.ToString());
        foreach (var part in new[] { "client_id=cid", "grant_type=authorization_code", "code=code1", "code_verifier=ver1",
                     "redirect_uri=http%3A%2F%2F127.0.0.1%3A5555%2Fcallback", "scope=account%3Aprofile+account%3Acharacters" })
            Assert.Contains(part, body);
        Assert.DoesNotContain("client_secret", body);
        Assert.Equal(new TokenSet("at1", "rt1", T0.AddHours(10)), t);
    }

    [Fact]
    public async Task Refresh_uses_refresh_token_grant()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, TokenJson);
        await new GggOAuth(http.Client(), "cid", "OAuth cid/1.0.0 (contact: me@example.invalid)").RefreshAsync("rt0", T0, default);
        Assert.Equal("OAuth cid/1.0.0 (contact: me@example.invalid)", string.Join(" ", http.Requests[0].Request.Headers.GetValues("User-Agent")));
        Assert.Contains("grant_type=refresh_token", http.Requests[0].Body);
        Assert.Contains("refresh_token=rt0", http.Requests[0].Body);
    }

    [Fact]
    public async Task Get_character_escapes_name_sends_auth_and_user_agent_and_maps_json()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, TestCodes.Fixture("api-character.json"));
        var c = await new GggApiClient(http.Client(), "cid", "1.0.0", "me@example.invalid").GetCharacterAsync("Kaelis Ünder", "at1", default);
        var req = http.Requests[0].Request;
        Assert.Equal("https://api.pathofexile.com/character/poe2/Kaelis%20%C3%9Cnder", req.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer at1", req.Headers.Authorization!.ToString());
        Assert.Equal("OAuth cid/1.0.0 (contact: me@example.invalid)", string.Join(" ", req.Headers.GetValues("User-Agent")));
        Assert.Equal(47, c.Level);
        Assert.Equal("Blood Mage", c.ClassName);
        Assert.Equal(new HashSet<int> { 54447, 4, 16, 30, 11578 }, c.Passives);
        Assert.Contains(c.Items, i => i.Slot == "Body Armour" && i.Text == "Doom Shell Advanced Silk Robe");
        Assert.Contains(c.Items, i => i.Slot == "Ring 1" && i.Text == "Sapphire Ring of Heat");
    }

    [Fact]
    public async Task Rate_limit_reports_retry_after()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.TooManyRequests, "", r => r.Headers.RetryAfter = new(TimeSpan.FromSeconds(60)));
        var e = await Assert.ThrowsAsync<RateLimitedException>(() =>
            new GggApiClient(http.Client(), "cid", "1.0.0", "x").GetCharacterAsync("a", "t", default));
        Assert.Equal(TimeSpan.FromSeconds(60), e.RetryAfter);

        var dated = new FakeHttp().Reply(HttpStatusCode.TooManyRequests, "", r => r.Headers.RetryAfter = new(DateTimeOffset.UtcNow.AddMinutes(10)));
        var d = await Assert.ThrowsAsync<RateLimitedException>(() =>
            new GggApiClient(dated.Client(), "cid", "1.0.0", "x").GetCharacterAsync("a", "t", default));
        Assert.InRange(d.RetryAfter, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10)); // the date form, not the 60 s guess
    }

    [Fact]
    public async Task Rate_limit_headers_say_how_long_to_wait()
    {
        static void Headers(HttpResponseMessage r, string limit, string state)
        {
            r.Headers.Add("X-Rate-Limit-Rules", "Client,Account");
            r.Headers.Add("X-Rate-Limit-Client", limit);
            r.Headers.Add("X-Rate-Limit-Client-State", state);
            r.Headers.Add("X-Rate-Limit-Account", "30:300:600");
            r.Headers.Add("X-Rate-Limit-Account-State", "1:300:0");
        }
        var room = new FakeHttp().Reply(HttpStatusCode.OK, TestCodes.Fixture("api-character.json"), r => Headers(r, "10:5:10,30:60:300", "3:5:0,8:60:0"));
        var api = new GggApiClient(room.Client(), "cid", "1.0.0", "x");
        await api.GetCharacterAsync("a", "t", default);
        Assert.Equal(TimeSpan.Zero, api.NextWait);

        var full = new FakeHttp().Reply(HttpStatusCode.OK, TestCodes.Fixture("api-character.json"), r => Headers(r, "10:5:10,30:60:300", "10:5:0,8:60:0"));
        api = new GggApiClient(full.Client(), "cid", "1.0.0", "x");
        await api.GetCharacterAsync("a", "t", default);
        Assert.Equal(TimeSpan.FromSeconds(5), api.NextWait); // the 5 s window is full: wait it out

        var restricted = new FakeHttp().Reply(HttpStatusCode.TooManyRequests, "", r => Headers(r, "10:5:10,30:60:300", "11:5:10,31:60:300"));
        var e = await Assert.ThrowsAsync<RateLimitedException>(() =>
            new GggApiClient(restricted.Client(), "cid", "1.0.0", "x").GetCharacterAsync("a", "t", default));
        Assert.Equal(TimeSpan.FromSeconds(300), e.RetryAfter); // the longest restriction, even without Retry-After
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Other_client_errors_raise_api_request_exception(HttpStatusCode code) =>
        await Assert.ThrowsAsync<ApiRequestException>(() =>
            new GggApiClient(new FakeHttp().Reply(code).Client(), "cid", "1.0.0", "x").GetCharacterAsync("a", "t", default));

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Auth_failures_raise_api_auth_exception(HttpStatusCode code) =>
        await Assert.ThrowsAsync<ApiAuthException>(() =>
            new GggApiClient(new FakeHttp().Reply(code).Client(), "cid", "1.0.0", "x").GetCharacterAsync("a", "t", default));
}

public sealed class SettingsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("p2a-settings").FullName;
    string PathOf => System.IO.Path.Combine(_dir, "settings.json");
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var s = AppSettings.Load(PathOf);
        Assert.Equal("gemma3:12b", s.OllamaModel);
        Assert.Equal("Alt+Shift+O", s.Hotkeys["ToggleInteractive"]);
        Assert.Equal(10, s.Hotkeys.Count); // + "Done" (tick the shown to-do), "Auras" (master switch), "Tree" (tree glow), "Reference"
        Assert.Equal("Alt+Shift+P", s.Hotkeys["Reference"]);
        Assert.True(s.ReferenceShots);
        Assert.Equal(0.82, s.OverlayOpacity);
    }

    [Fact]
    public void Save_load_round_trip()
    {
        var s = AppSettings.Load(PathOf);
        s.CharacterName = "Kaelis";
        s.Ocr = new(0.1, 0.2, 0.3, 0.4);
        s.Hotkeys["Hide"] = "Ctrl+Alt+H";
        s.Save(PathOf);
        var l = AppSettings.Load(PathOf);
        Assert.Equal("Kaelis", l.CharacterName);
        Assert.Equal(new(0.1, 0.2, 0.3, 0.4), l.Ocr);
        Assert.Equal("Ctrl+Alt+H", l.Hotkeys["Hide"]);
    }

    [Fact]
    public void Corrupt_file_is_set_aside_and_defaults_used()
    {
        File.WriteAllText(PathOf, "{ nope");
        Assert.Equal("gemma3:12b", AppSettings.Load(PathOf).OllamaModel);
        Assert.True(File.Exists(PathOf + ".bad"));
    }

    [Fact]
    public void Game_path_candidates_come_from_steam_libraries_then_standalone()
    {
        const string vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}";
        Assert.Equal(new[]
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2",
            @"D:\SteamLibrary\steamapps\common\Path of Exile 2",
            @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2",
        }, GamePaths.Candidates(@"C:\Program Files (x86)\Steam", vdf));
    }
}
