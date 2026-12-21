using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using Poe2Assistant.Core.Advising;

namespace Poe2Assistant.Core.Agent;

/// <summary>
/// Claude as the agent: claude-opus-5-5, adaptive thinking at medium effort, server-side fallback on a refusal, and a
/// manual tool loop over the same read-only tools (at most <see cref="OpenAiChatModel.MaxRounds"/> requests).
/// </summary>
/// <param name="effort">Medium for the agent; the paid fallback for routine tips passes Low.</param>
public sealed class ClaudeChatModel(AnthropicClient client, Effort? effort = null) : IAgentModel
{
    public string Name => ClaudeAdvisor.Model;
    public bool IsCloud => true;

    public async Task<AgentResult> RunAsync(string system, string user, IReadOnlyList<AgentTool> tools, CancellationToken ct)
    {
        var defs = tools.Select(t => (BetaToolUnion)new BetaTool
        {
            Name = t.Name,
            Description = t.Description,
            InputSchema = new()
            {
                Properties = t.Parameters["properties"]?.AsObject().ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)) ?? [],
                Required = t.Parameters["required"]?.AsArray().Select(r => r!.GetValue<string>()).ToList() ?? [],
            },
        }).ToList();
        List<BetaMessageParam> messages = [new BetaUserMessageParam { Content = user }];

        long tokens = 0;
        decimal cost = 0;
        var used = 0;
        try
        {
        for (var round = 0; round < OpenAiChatModel.MaxRounds; round++)
        {
            var last = round == OpenAiChatModel.MaxRounds - 1;
            BetaMessage reply;
            try
            {
                reply = await client.Beta.Messages.Create(new MessageCreateParams
                {
                    Model = ClaudeAdvisor.Model,
                    MaxTokens = 8000,
                    Betas = ["server-side-fallback-2026-07-01"],
                    Fallbacks = new Default(),
                    Thinking = new BetaThinkingConfigAdaptive(),
                    OutputConfig = new BetaOutputConfig { Effort = effort ?? Effort.Medium },
                    System = new List<BetaTextBlockParam> { new() { Text = system } },
                    Tools = last ? [] : defs, // last round: answer, no more tools
                    Messages = messages,
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { throw new AgentException("Claude unavailable: " + e.Message, e); }

            var u = reply.Usage;
            tokens += u.InputTokens + u.OutputTokens + (u.CacheReadInputTokens ?? 0) + (u.CacheCreationInputTokens ?? 0);
            cost += ClaudeCost.Usd(u.InputTokens, u.OutputTokens, u.CacheReadInputTokens ?? 0, u.CacheCreationInputTokens ?? 0, 0);
            if (reply.StopReason == "refusal") throw new AgentException("Claude declined this request");

            var uses = reply.Content.Select(b => b.TryPickToolUse(out var tu) ? tu : null).OfType<BetaToolUseBlock>().ToList();
            if (reply.StopReason != "tool_use" || uses.Count == 0 || last)
                return new AgentResult(string.Concat(reply.Content.Select(b => b.TryPickText(out var t) ? t.Text : "")), tokens, cost);

            // Echo the reply unchanged (thinking blocks must come back as they were), then one result per tool call.
            messages.Add(new BetaAssistantMessageParam { Content = reply.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
            var results = new List<BetaContentBlockParam>();
            foreach (var use in uses)
                results.Add(new BetaToolResultBlockParam
                {
                    ToolUseID = use.ID,
                    Content = await AgentModels.InvokeAsync(tools, use.Name, JsonSerializer.Serialize(use.Input), ref used, ct),
                });
            messages.Add(new BetaUserMessageParam { Content = results });
        }
        }
        catch (AgentException e) when (e.Tokens == 0 && tokens > 0) { throw new AgentException(e.Message, e) { Tokens = tokens, CostUsd = cost }; }
        return new AgentResult("", tokens, cost);
    }
}
