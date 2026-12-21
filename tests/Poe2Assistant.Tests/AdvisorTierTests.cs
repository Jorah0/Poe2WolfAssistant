using System.Net;
using System.Text.Json;
using Poe2Assistant.Core.Advising;

namespace Poe2Assistant.Tests;

public class OllamaAdvisorTests
{
    const string Good = """{"summary":"ok","nodePicks":[{"nodeId":5,"why":"dmg","pointCost":3}],"nextSteps":["a"],"gearPriorities":[]}""";

    static string Reply(string content) => JsonSerializer.Serialize(new { message = new { role = "assistant", content } });

    [Fact]
    public async Task Posts_chat_request_with_schema_and_keep_alive()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, Reply(Good));
        var advice = await new OllamaAdvisor(http.Client(), "gemma3:12b").AdviseAsync(AdviceTests.Request(), default);

        var (req, body) = http.Requests.Single();
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("http://127.0.0.1:11434/api/chat", req.RequestUri!.ToString());
        using var doc = JsonDocument.Parse(body!);
        var root = doc.RootElement;
        Assert.Equal("gemma3:12b", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("5m", root.GetProperty("keep_alive").GetString());
        Assert.Equal("object", root.GetProperty("format").GetProperty("type").GetString());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());

        Assert.Equal("local", advice.Tier);
        Assert.Equal(0m, advice.CostUsd);
        Assert.Equal(5, Assert.Single(advice.NodePicks).NodeId);
    }

    [Fact]
    public async Task Missing_model_tells_how_to_pull_it()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.NotFound, """{"error":"model 'gemma3:12b' not found"}""");
        var e = await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new OllamaAdvisor(http.Client(), "gemma3:12b").AdviseAsync(AdviceTests.Request(), default));
        Assert.Contains("ollama pull gemma3:12b", e.Message);
    }

    [Fact]
    public async Task Connection_failure_means_local_ai_offline()
    {
        var http = new FakeHttp().Throw(new HttpRequestException("No connection could be made"));
        var e = await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new OllamaAdvisor(http.Client(), "gemma3:12b").AdviseAsync(AdviceTests.Request(), default));
        Assert.Equal("local AI offline", e.Message);
    }

    [Fact]
    public async Task Non_json_content_is_bad_output()
    {
        var http = new FakeHttp().Reply(HttpStatusCode.OK, Reply("sorry"));
        var e = await Assert.ThrowsAsync<AdvisorUnavailableException>(() =>
            new OllamaAdvisor(http.Client(), "gemma3:12b").AdviseAsync(AdviceTests.Request(), default));
        Assert.Equal("local AI returned bad output", e.Message);
    }
}

public class ClaudeCostTests
{
    [Theory]
    [InlineData(1_000_000, 0, 0, 0, 0, "4.00")]
    [InlineData(0, 1_000_000, 0, 0, 0, "20.00")]
    [InlineData(0, 0, 1_000_000, 1_000_000, 0, "5.20")]
    [InlineData(0, 0, 0, 0, 5, "0.05")]
    public void Prices_opus_5_5_usage(long input, long output, long cacheRead, long cacheWrite, int searches, string usd) =>
        Assert.Equal(decimal.Parse(usd, System.Globalization.CultureInfo.InvariantCulture),
            ClaudeCost.Usd(input, output, cacheRead, cacheWrite, searches));
}
