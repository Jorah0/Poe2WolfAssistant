using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2Assistant.Core.Advising;

/// <summary>Routine tier: a local model through Ollama's /api/chat, answer constrained to the advice schema.</summary>
public sealed class OllamaAdvisor(HttpClient http, Func<LocalProfile> profile) : IAdvisor
{
    public OllamaAdvisor(HttpClient http, string model) : this(http, () => new LocalProfile(model, 16384, "5m")) { }

    static readonly Uri DefaultBase = new("http://127.0.0.1:11434/");
    static readonly JsonNode Schema = JsonNode.Parse(AdvicePrompt.SchemaJson)!;

    public string Tier => "local";

    public async Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct)
    {
        var (model, numCtx, keepAlive) = profile(); // read per call: playing or not can change between calls
        var body = new JsonObject
        {
            ["model"] = model,
            ["stream"] = false,
            ["keep_alive"] = keepAlive, // "0" while playing: the video memory goes back to the game at once
            ["format"] = Schema.DeepClone(),
            ["options"] = new JsonObject { ["temperature"] = 0.3, ["num_ctx"] = numCtx },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = AdvicePrompt.System },
                new JsonObject { ["role"] = "user", ["content"] = AdvicePrompt.User(r) },
            },
        };

        HttpResponseMessage resp;
        try { resp = await http.PostAsJsonAsync(new Uri(http.BaseAddress ?? DefaultBase, "api/chat"), body, ct); }
        catch (HttpRequestException e) { throw new AdvisorUnavailableException("local AI offline", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new AdvisorUnavailableException("local AI timed out", e); }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == HttpStatusCode.NotFound && text.Contains("not found", StringComparison.OrdinalIgnoreCase))
                throw new AdvisorUnavailableException($"local AI offline: run \"ollama pull {model}\"");
            if (!resp.IsSuccessStatusCode)
                throw new AdvisorUnavailableException($"local AI error {(int)resp.StatusCode}");

            string content;
            try { content = JsonNode.Parse(text)?["message"]?["content"]?.GetValue<string>() ?? ""; }
            catch (JsonException e) { throw new AdvisorUnavailableException("local AI returned bad output", e); }
            return AdviceValidator.Parse(content, Tier, DateTimeOffset.Now, 0m, r.Frontier);
        }
    }
}
