using Anthropic;
using Anthropic.Helpers;
using Anthropic.Models.Beta.Messages;

namespace Poe2Assistant.Core.Advising;

/// <summary>
/// Detailed tier, run only when the player asks: Claude Opus 5.5 with adaptive thinking, effort high, streaming, and
/// web search limited to PoE2 sites so it can check current-patch facts.
/// </summary>
public sealed class ClaudeAdvisor(AnthropicClient client) : IAdvisor
{
    public const string Model = "claude-opus-5-5";
    static readonly string[] Domains = ["poe2wiki.net", "pathofexile.com", "poe2db.tw", "poe.ninja", "maxroll.gg", "mobalytics.gg"];

    const string Extra = """

        You may search the web (allowed PoE2 sites only) to check current-patch facts before answering.
        Finish with the JSON object only, after any searching.
        """;

    public string Tier => "claude";

    /// <summary>Streamed text as it arrives, for the report window.</summary>
    public event Action<string>? Progress;

    public async Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct)
    {
        var parameters = new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 16000,
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            Thinking = new BetaThinkingConfigAdaptive(),
            OutputConfig = new BetaOutputConfig { Effort = Effort.High },
            System = new List<BetaTextBlockParam>
            {
                new() { Text = AdvicePrompt.System + Extra + "\nJSON schema:\n" + AdvicePrompt.SchemaJson, CacheControl = new BetaCacheControlEphemeral() },
            },
            Tools = [new BetaWebSearchTool20260318 { AllowedDomains = Domains, MaxUses = 5 }],
            Messages = [new BetaUserMessageParam { Content = AdvicePrompt.User(r) }],
        };

        BetaMessage message;
        try
        {
            var aggregator = new BetaMessageContentAggregator();
            await foreach (var ev in client.Beta.Messages.CreateStreaming(parameters, ct).CollectAsync(aggregator).WithCancellation(ct))
                if (ev.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
                    Progress?.Invoke(text.Text);
            message = aggregator.Message();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { throw new AdvisorUnavailableException($"Claude unavailable: {e.Message}", e); }

        if (message.StopReason == "refusal")
            throw new AdvisorUnavailableException("Claude declined this request");

        var u = message.Usage;
        var cost = ClaudeCost.Usd(u.InputTokens, u.OutputTokens, u.CacheReadInputTokens ?? 0, u.CacheCreationInputTokens ?? 0,
            (int)(u.ServerToolUse?.WebSearchRequests ?? 0));
        var final = string.Concat(message.Content.Select(b => b.TryPickText(out var t) ? t.Text : ""));
        try { return AdviceValidator.Parse(final, Tier, DateTimeOffset.Now, cost, r.Frontier); }
        catch (AdvisorUnavailableException) { return new Advice(final.Trim(), [], [], [], Tier, DateTimeOffset.Now, cost); }
    }
}
