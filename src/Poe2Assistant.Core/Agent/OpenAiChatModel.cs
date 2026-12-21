using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2Assistant.Core.Agent;

/// <summary>
/// The OpenAI-compatible chat API with tools (<c>POST {base}/chat/completions</c>): Ollama's /v1, LM Studio, llama.cpp
/// server, OpenRouter, Groq, OpenAI. Loops while the model calls tools, at most <see cref="MaxRounds"/> requests.
/// </summary>
/// <param name="price">US$ per 1M input/output tokens, for a cloud provider; null leaves the cost at 0 (unknown).</param>
public sealed class OpenAiChatModel(HttpClient http, string baseUrl, string model, string? apiKey, (decimal In, decimal Out)? price = null) : IAgentModel
{
    public const int MaxRounds = 8;
    readonly string _url = baseUrl.TrimEnd('/') + "/chat/completions";

    public string Name => model;
    public bool IsCloud => !AgentModels.IsLocal(baseUrl);

    public async Task<AgentResult> RunAsync(string system, string user, IReadOnlyList<AgentTool> tools, CancellationToken ct)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = system },
            new JsonObject { ["role"] = "user", ["content"] = user },
        };
        var toolDefs = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Parameters.DeepClone() },
        }).ToArray());

        long tokens = 0;
        decimal cost = 0;
        var used = 0;
        try
        {
        for (var round = 0; round < MaxRounds; round++)
        {
            var body = new JsonObject { ["model"] = model, ["messages"] = messages.DeepClone(), ["temperature"] = 0.2 };
            if (tools.Count > 0 && round < MaxRounds - 1) body["tools"] = toolDefs.DeepClone(); // last round: answer, no more tools

            var sent = body.ToJsonString();
            var reply = await PostAsync(sent, ct);
            // ponytail: no usage reported → ~4 characters per token, so a cloud budget never counts a run as free
            var usage = reply["usage"];
            var guess = (sent.Length + reply.ToJsonString().Length) / 4;
            tokens += Count(usage?["total_tokens"]) ?? guess;
            if (price is var (pin, pout))
                cost += Count(usage?["prompt_tokens"]) is { } p && Count(usage?["completion_tokens"]) is { } c
                    ? (p * pin + c * pout) / 1_000_000m
                    : guess * Math.Max(pin, pout) / 1_000_000m; // no readable split: priced at the dearer rate
            var message = reply["choices"]?[0]?["message"] as JsonObject ?? throw new AgentException($"{model} returned no message");
            var calls = message["tool_calls"] as JsonArray;
            if (calls is null || calls.Count == 0 || !body.ContainsKey("tools"))
                return new AgentResult(message["content"]?.GetValue<string>() ?? "", tokens, cost);

            messages.Add(message.DeepClone());
            foreach (var call in calls)
            {
                var fn = call?["function"];
                var args = fn?["arguments"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fn?["arguments"]?.ToJsonString();
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = call?["id"]?.GetValue<string>() ?? "",
                    ["content"] = await AgentModels.InvokeAsync(tools, fn?["name"]?.GetValue<string>() ?? "", args, ref used, ct),
                });
            }
        }
        }
        catch (AgentException e) when (e.Tokens == 0 && tokens > 0) { throw new AgentException(e.Message, e) { Tokens = tokens, CostUsd = cost }; }
        return new AgentResult("", tokens, cost);
    }

    /// <summary>A token count, whether the service sent it as an integer or a number like 1000.0; null if unreadable.</summary>
    static long? Count(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) && d >= 0 ? (long)Math.Ceiling(d) : null;

    async Task<JsonNode> PostAsync(string body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (!string.IsNullOrEmpty(apiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req, ct); }
        catch (HttpRequestException e) { throw new AgentException($"agent offline: {baseUrl} did not answer", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new AgentException("agent timed out", e); }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (text.Contains("support tools", StringComparison.OrdinalIgnoreCase) || text.Contains("tool use", StringComparison.OrdinalIgnoreCase))
                    throw new AgentException($"{model} can't use tools: pick a model with tool support (Settings → AI agent)");
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new AgentException("the agent's API key was refused");
                if (resp.StatusCode == HttpStatusCode.NotFound && text.Contains("not found", StringComparison.OrdinalIgnoreCase))
                    throw new AgentException($"model {model} not found (for Ollama: ollama pull {model})");
                throw new AgentException($"agent error {(int)resp.StatusCode}: {(text.Length > 200 ? text[..200] : text)}");
            }
            try { return JsonNode.Parse(text) ?? throw new AgentException($"{model} returned nothing"); }
            catch (JsonException e) { throw new AgentException($"{model} returned bad JSON", e); }
        }
    }
}
