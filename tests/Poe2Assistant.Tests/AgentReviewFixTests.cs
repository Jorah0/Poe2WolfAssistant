using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Agent;

namespace Poe2Assistant.Tests;

/// <summary>Regression tests for the update-agent review (2026-12-20).</summary>
public class AgentReviewFixTests
{
    sealed class NoLengthStream(byte[] b) : MemoryStream(b) { public override bool CanSeek => false; }

    sealed class DripStream : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { } public override void Write(byte[] b, int o, int c) { }
    }

    static Action<HttpResponseMessage> Body(Stream s) => r => r.Content = new StreamContent(s);

    [Fact]
    public async Task A_body_without_a_length_is_still_capped()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "", Body(new NoLengthStream(new byte[5000]))).Client();
        var e = await Assert.ThrowsAsync<FetchException>(() => Web.GetTextAsync(http, "https://maxroll.gg/x", 1000, default));
        Assert.Contains("too large", e.Message);
    }

    [Fact]
    public async Task A_body_that_never_ends_times_out()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "", Body(new DripStream())).Client();
        http.Timeout = TimeSpan.FromMilliseconds(200);
        var run = Web.GetTextAsync(http, "https://maxroll.gg/x", 1000, default);
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(5000)));
        var e = await Assert.ThrowsAsync<FetchException>(() => run);
        Assert.Contains("timed out", e.Message);
    }

    [Fact]
    public async Task A_download_past_its_cap_leaves_no_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-test-{Guid.NewGuid():N}.exe");
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "", Body(new NoLengthStream(new byte[5000]))).Client();
        await Assert.ThrowsAsync<FetchException>(() => Web.DownloadAsync(http, "https://github.com/x.exe", path, 1000, default));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_download_within_its_cap_is_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-test-{Guid.NewGuid():N}.exe");
        var http = new FakeHttp().Reply(HttpStatusCode.OK, "", Body(new NoLengthStream(new byte[500]))).Client();
        await Web.DownloadAsync(http, "https://github.com/x.exe", path, 1000, default);
        Assert.Equal(500, new FileInfo(path).Length);
        File.Delete(path);
    }

    [Theory]
    [InlineData("https://www.pathofexile.com/forum/view-thread/1")]
    [InlineData("https://pathofexile2.com/internal-api/community/posts")]
    public async Task Ggg_websites_are_never_fetched(string url)
    {
        var fake = new FakeHttp();
        var e = await Assert.ThrowsAsync<FetchException>(() => Web.GetTextAsync(fake.Client(), url, 1000, default));
        Assert.Contains("official API", e.Message);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task A_redirect_to_a_ggg_website_is_not_followed()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.Found, "", r => r.Headers.Location = new Uri("https://www.pathofexile.com/forum"));
        await Assert.ThrowsAsync<FetchException>(() => Web.GetTextAsync(fake.Client(), "https://maxroll.gg/x", 1000, default));
        Assert.Single(fake.Requests);
    }

    static AgentTool ReadPage(HttpClient http) => AgentTools.Create(http, () => "").Single(t => t.Name == "read_page");

    [Fact]
    public async Task Read_page_does_not_follow_a_redirect_off_the_allowed_sites()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.Found, "", r => r.Headers.Location = new Uri("https://evil.example/steal?x=1"));
        var result = await AgentModels.InvokeAsync([ReadPage(fake.Client())], "read_page", """{"url":"https://www.poe2wiki.net/go"}""", default);
        Assert.StartsWith("error:", result);
        Assert.Contains("not allowed", result);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task Read_page_follows_a_redirect_within_the_allowed_sites()
    {
        var fake = new FakeHttp()
            .Reply(HttpStatusCode.MovedPermanently, "", r => r.Headers.Location = new Uri("/wiki/Cyclone", UriKind.Relative))
            .Reply(HttpStatusCode.OK, "<body>Cyclone is a skill</body>");
        var result = await ReadPage(fake.Client()).Run(new JsonObject { ["url"] = "https://www.poe2wiki.net/Cyclone" }, default);
        Assert.Contains("Cyclone is a skill", result);
        Assert.Equal("https://www.poe2wiki.net/wiki/Cyclone", fake.Requests[1].Request.RequestUri!.ToString());
    }

    static string Calls(int n, long? tokens = 100)
    {
        var calls = new JsonArray();
        for (var i = 0; i < n; i++)
            calls.Add(new JsonObject { ["id"] = "c" + i, ["type"] = "function", ["function"] = new JsonObject { ["name"] = "t", ["arguments"] = "{}" } });
        var o = new JsonObject { ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = calls } } } };
        if (tokens is { } t) o["usage"] = new JsonObject { ["total_tokens"] = t };
        return o.ToJsonString();
    }

    static string Answer(string text, long? tokens)
    {
        var o = new JsonObject { ["choices"] = new JsonArray { new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = text } } } };
        if (tokens is { } t) o["usage"] = new JsonObject { ["total_tokens"] = t };
        return o.ToJsonString();
    }

    static readonly JsonObject NoArgs = new() { ["type"] = "object", ["properties"] = new JsonObject() };

    [Fact]
    public async Task A_run_calls_tools_at_most_MaxToolCalls_times_and_still_answers_every_call()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Calls(20)).Reply(HttpStatusCode.OK, Answer("done", 10));
        var ran = 0;
        var m = new OpenAiChatModel(fake.Client(), "http://localhost:1234/v1", "m", null);
        await m.RunAsync("s", "u", [new AgentTool("t", "d", NoArgs, (_, _) => { ran++; return Task.FromResult("x"); })], default);
        Assert.Equal(AgentModels.MaxToolCalls, ran);
        var toolMsgs = JsonNode.Parse(fake.Requests[1].Body!)!["messages"]!.AsArray().Where(x => x!["role"]!.GetValue<string>() == "tool").ToList();
        Assert.Equal(20, toolMsgs.Count);
        Assert.Contains("limit", toolMsgs[^1]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Tokens_spent_before_a_failure_are_reported()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Calls(1, 700)).Reply(HttpStatusCode.InternalServerError, "boom");
        var m = new OpenAiChatModel(fake.Client(), "https://openrouter.ai/api/v1", "m", "k");
        var e = await Assert.ThrowsAsync<AgentException>(() => m.RunAsync("s", "u", [new AgentTool("t", "d", NoArgs, (_, _) => Task.FromResult("x"))], default));
        Assert.Equal(700, e.Tokens);
    }

    [Fact]
    public async Task A_reply_without_usage_is_estimated_not_free()
    {
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, Answer("a fairly long answer about Cyclone and chilled ground", null));
        var r = await new OpenAiChatModel(fake.Client(), "https://openrouter.ai/api/v1", "m", "k").RunAsync("system prompt", "user prompt", [], default);
        Assert.True(r.Tokens > 0);
    }

    sealed class Model(Func<CancellationToken, Task<AgentResult>> run) : IAgentModel
    {
        public string Name => "m";
        public bool IsCloud => true;
        public Task<AgentResult> RunAsync(string s, string u, IReadOnlyList<AgentTool> t, CancellationToken ct) => run(ct);
    }

    static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static readonly AgentTrigger Patch = new(TriggerKind.Patch, "New PoE2 patch: 1.0.1", "1.0.1");

    [Fact]
    public async Task A_failed_cloud_run_still_counts_its_tokens()
    {
        var state = new AgentState();
        var agent = new UpdateAgent(new Model(_ => throw new AgentException("boom") { Tokens = 5000 }), [], state, 300_000);
        await agent.RunAsync(Patch, Now, default);
        Assert.Equal(5000, state.TokensUsed(Now));
    }

    [Fact]
    public async Task A_run_that_never_answers_times_out_into_a_plain_notice()
    {
        var agent = new UpdateAgent(new Model(async ct => { await Task.Delay(Timeout.Infinite, ct); return new("", 0, 0); }), [], new AgentState(), 300_000,
            runTimeout: TimeSpan.FromMilliseconds(100));
        var run = agent.RunAsync(Patch, Now, default);
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(5000)));
        Assert.Equal(Patch.Headline, (await run)!.Headline);
        Assert.Contains("timed out", agent.Status);
    }

    const string Trees = """[{"name":"1_0","type":"dir"}]""";

    [Fact]
    public async Task A_patch_feed_that_is_not_json_does_not_stop_the_other_checks()
    {
        var state = new AgentState { LastPatchPage = 42958 };
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, "<html>Just a moment...</html>").Reply(HttpStatusCode.OK, Trees);
        var f = await new UpdateMonitor(fake.Client(), state, "0.2.0").CheckAsync(null, null, null, default);
        Assert.Contains(f.Errors, e => e.StartsWith("Patch notes"));
        Assert.Equal("1_0", state.TreeVersion);
    }

    [Fact]
    public async Task An_unreadable_saved_tree_version_is_re_baselined()
    {
        var state = new AgentState { LastPatchPage = 42958, TreeVersion = "garbage" };
        var fake = new FakeHttp().Reply(HttpStatusCode.OK, File.ReadAllText(Path.Combine("Fixtures", "poe2wiki-versions.json"))).Reply(HttpStatusCode.OK, Trees);
        var f = await new UpdateMonitor(fake.Client(), state, "0.2.0").CheckAsync(null, null, null, default);
        Assert.Equal("1_0", state.TreeVersion);
        Assert.Empty(f.Triggers);
        Assert.Empty(f.Errors);
    }

    [Fact]
    public void An_unreadable_state_file_gives_a_fresh_state()
    {
        var path = Path.Combine(Path.GetTempPath(), $"p2a-state-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{"LastPatchPage":5}""");
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // e.g. antivirus holds it
                Assert.Null(AgentState.Load(path).LastPatchPage);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_signer_comes_from_the_verified_signature()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (!File.Exists(dotnet)) return;
        Assert.Contains("Microsoft", Authenticode.VerifiedSigner(dotnet)!.Subject);

        var unsigned = Path.Combine(Path.GetTempPath(), $"p2a-unsigned-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(unsigned, Encoding.ASCII.GetBytes("MZ not really a program"));
        try { Assert.Null(Authenticode.VerifiedSigner(unsigned)); }
        finally { File.Delete(unsigned); }
    }
}
