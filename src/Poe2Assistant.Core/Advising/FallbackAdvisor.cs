using System.Globalization;
using System.Text.Json;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Core.Advising;

public enum PaidSource { None, Agent, Claude }

/// <summary>
/// Routine tips: the local AI, and when it is down a paid AI under a daily dollar cap; past that the caller's fixed
/// rules (an <see cref="AdvisorUnavailableException"/>). Only routine tips (NextSteps) may cost money; the full
/// review and upgrade checks stay local.
/// </summary>
public sealed class FallbackAdvisor(IAdvisor local, Func<(IAdvisor Advisor, string Name)?> paid, SpendLedger ledger, Func<decimal> dailyCapUsd)
    : IAdvisor
{
    public FallbackAdvisor(IAdvisor local, IAdvisor? paid, SpendLedger ledger, decimal dailyCapUsd, string? paidName = null)
        : this(local, () => paid is null ? null : (paid, paidName ?? paid.Tier), ledger, () => dailyCapUsd) { }

    public string Tier => local.Tier;

    public async Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct)
    {
        try { return await local.AdviseAsync(r, ct); }
        catch (AdvisorUnavailableException e) when (r.Kind == AdviceKind.NextSteps && dailyCapUsd() > 0 && paid() is not null)
        {
            var (advisor, name) = paid()!.Value;
            var cap = dailyCapUsd();
            if (ledger.SpentToday >= cap)
                throw new AdvisorUnavailableException(string.Create(CultureInfo.InvariantCulture,
                    $"{e.Message}; paid fallback stopped at its ${cap:0.00} daily cap"), e);
            Advice a;
            try { a = await advisor.AdviseAsync(r, ct); }
            catch (Exception p) when (p is not OperationCanceledException)
            {
                if (p is AdvisorUnavailableException { CostUsd: > 0 } billed) ledger.Add(billed.CostUsd); // billed even though unusable
                throw new AdvisorUnavailableException($"{e.Message}; paid fallback ({name}): {p.Message}", p);
            }
            ledger.Add(a.CostUsd); // ponytail: one call may run past the cap by its own cost; the next one is refused
            return a with { Tier = local.Tier, RanOn = name }; // stands in for the local tier (same checklist slot)
        }
    }

    /// <summary>
    /// Which paid AI stands in: the agent's cloud provider when its $/1M prices are filled in (so the cap is real),
    /// else Claude when available; none when the cap is 0.
    /// </summary>
    public static PaidSource ChoosePaid(AppSettings s, bool claudeAvailable) =>
        s.PaidFallbackDailyUsd <= 0 ? PaidSource.None
        : s.AgentProvider == AgentProvider.OpenAiCompatible && s.AgentModel.Length > 0 && !AgentModels.IsLocal(s.AgentBaseUrl)
          && s.AgentInputUsdPerM is not null && s.AgentOutputUsdPerM is not null ? PaidSource.Agent
        : claudeAvailable ? PaidSource.Claude
        : PaidSource.None;
}

/// <summary>An agent chat model (OpenAI-compatible or Claude) answering as an advisor, without tools.</summary>
public sealed class AgentAdvisor(IAgentModel model) : IAdvisor
{
    public string Tier => "cloud";

    public async Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct)
    {
        AgentResult res;
        try
        {
            res = await model.RunAsync(AdvicePrompt.System + "\n\nAnswer with one JSON object matching this schema:\n" + AdvicePrompt.SchemaJson,
                AdvicePrompt.User(r), [], ct);
        }
        catch (AgentException e) { throw new AdvisorUnavailableException($"{model.Name}: {e.Message}", e) { CostUsd = e.CostUsd }; }
        try { return AdviceValidator.Parse(res.Text, Tier, DateTimeOffset.Now, res.CostUsd, r.Frontier); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new AdvisorUnavailableException($"{model.Name} answered, but not with usable advice", e) { CostUsd = res.CostUsd };
        }
    }
}

public sealed record SpendDay(DateOnly Date, decimal Usd);

/// <summary>Dollars the paid fallback spent today, saved so a restart doesn't reset the cap.</summary>
public sealed class SpendLedger
{
    readonly string _path;
    readonly Func<DateTimeOffset> _clock;
    SpendDay _day = new(default, 0);

    public SpendLedger(string path, Func<DateTimeOffset>? clock = null)
    {
        (_path, _clock) = (path, clock ?? (() => DateTimeOffset.Now));
        try { _day = JsonSerializer.Deserialize<SpendDay>(File.ReadAllText(path)) ?? _day; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { } // none yet: nothing spent
    }

    DateOnly Today => DateOnly.FromDateTime(_clock().LocalDateTime);

    public decimal SpentToday => _day.Date == Today ? _day.Usd : 0;

    /// <summary>Why the last save failed (the amount still counts for this run), or null.</summary>
    public string? SaveError { get; private set; }

    public void Add(decimal usd)
    {
        _day = new(Today, SpentToday + usd);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_day));
            File.Move(_path + ".tmp", _path, overwrite: true);
            SaveError = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveError = e.Message; }
    }
}
