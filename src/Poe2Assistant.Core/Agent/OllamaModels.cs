using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2Assistant.Core.Agent;

/// <summary>Installed Ollama models whose capabilities include "tools" (the agent needs tool calls; gemma3 has none).</summary>
public static class OllamaModels
{
    public const string DefaultBase = "http://127.0.0.1:11434/v1";

    public static async Task<IReadOnlyList<string>> ToolCapableAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        var root = baseUrl.TrimEnd('/');
        if (root.EndsWith("/v1", StringComparison.Ordinal)) root = root[..^3];
        try
        {
            var tags = JsonNode.Parse(await http.GetStringAsync(root + "/api/tags", ct));
            var names = (tags?["models"] as JsonArray ?? []).Select(m => m?["name"]?.GetValue<string>()).OfType<string>().ToList();
            var capable = new List<string>();
            foreach (var name in names)
            {
                using var resp = await http.PostAsJsonAsync(root + "/api/show", new { model = name }, ct);
                var show = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                if ((show?["capabilities"] as JsonArray ?? []).Any(c => c?.GetValue<string>() == "tools")) capable.Add(name);
            }
            return capable;
        }
        catch (HttpRequestException e) { throw new AgentException("Ollama is not running (start it, then try again)", e); }
        catch (JsonException e) { throw new AgentException("Ollama returned bad JSON", e); }
    }

    /// <summary>Asks Ollama to drop a model from video memory now (keep_alive 0). Quiet when Ollama isn't running.</summary>
    public static async Task UnloadAsync(HttpClient http, string baseUrl, string model, CancellationToken ct)
    {
        var root = baseUrl.TrimEnd('/');
        if (root.EndsWith("/v1", StringComparison.Ordinal)) root = root[..^3];
        try { using var _ = await http.PostAsJsonAsync(root + "/api/generate", new { model, keep_alive = 0 }, ct); }
        catch (HttpRequestException) { } // not running: nothing is loaded
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
    }
}
