using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2Assistant.Core.Agent;

public enum TriggerKind { Patch, Guide, Character, App }

/// <summary>Something that happened: a headline for the overlay and the facts the agent is given.</summary>
public sealed record AgentTrigger(TriggerKind Kind, string Headline, string Facts, string? Link = null);

public sealed record AgentNote(TriggerKind Kind, string Headline, string Body, DateTimeOffset At);

public sealed record AgentResult(string Text, long Tokens, decimal CostUsd);

/// <summary>A read-only tool the model may call. Parameters is a JSON schema object.</summary>
public sealed record AgentTool(string Name, string Description, JsonObject Parameters, Func<JsonObject, CancellationToken, Task<string>> Run);

public sealed class AgentException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Tokens the run spent before it failed, so a cloud budget still counts them.</summary>
    public long Tokens { get; init; }
    /// <summary>Dollars the run was billed before it failed, so a spend cap still counts them.</summary>
    public decimal CostUsd { get; init; }
}

/// <summary>A chat model that can call tools: Ollama/LM Studio/cloud through the OpenAI-compatible API, or Claude.</summary>
public interface IAgentModel
{
    string Name { get; }
    /// <summary>Counts against the daily token budget (anything not on this computer).</summary>
    bool IsCloud { get; }
    Task<AgentResult> RunAsync(string system, string user, IReadOnlyList<AgentTool> tools, CancellationToken ct);
}

public static class AgentModels
{
    /// <summary>Tool calls one run may make; later calls get an error that asks for the answer.</summary>
    public const int MaxToolCalls = 12;

    /// <summary>Runs a tool unless this run has already used <see cref="MaxToolCalls"/>.</summary>
    public static Task<string> InvokeAsync(IReadOnlyList<AgentTool> tools, string name, string? argsJson, ref int used, CancellationToken ct) =>
        ++used > MaxToolCalls
            ? Task.FromResult($"error: the limit of {MaxToolCalls} tool calls is reached: answer with what you have")
            : InvokeAsync(tools, name, argsJson, ct);

    public const int MaxToolResult = 15_000;

    public static bool IsLocal(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u)
        && (u.IsLoopback || (IPAddress.TryParse(u.Host, out var ip) && IPAddress.IsLoopback(ip)));

    /// <summary>Runs one tool call. Unknown tools, bad arguments and failures go back to the model as "error: …".</summary>
    public static async Task<string> InvokeAsync(IReadOnlyList<AgentTool> tools, string name, string? argumentsJson, CancellationToken ct)
    {
        if (tools.FirstOrDefault(t => t.Name == name) is not { } tool) return $"error: no tool named {name}";
        JsonObject args;
        try { args = string.IsNullOrWhiteSpace(argumentsJson) ? [] : JsonNode.Parse(argumentsJson) as JsonObject ?? []; }
        catch (JsonException) { return "error: arguments were not valid JSON"; }
        try
        {
            var result = await tool.Run(args, ct);
            return result.Length <= MaxToolResult ? result : result[..MaxToolResult] + " …";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is FetchException or JsonException or InvalidOperationException or FormatException or HttpRequestException)
        {
            return "error: " + e.Message;
        }
    }
}
