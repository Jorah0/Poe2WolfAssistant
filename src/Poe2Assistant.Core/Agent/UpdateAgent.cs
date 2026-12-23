using System.Globalization;
using System.Text.Json;

namespace Poe2Assistant.Core.Agent;

/// <summary>
/// Turns an update into a note for the player. With a model it explains what the update means for this build, using
/// read-only tools; without one (or out of budget, or failing) updates still become a plain notice.
/// </summary>
public sealed class UpdateAgent(IAgentModel? model, IReadOnlyList<AgentTool> tools, AgentState state, long dailyTokenBudget,
    Func<string>? buildState = null, TimeSpan? runTimeout = null)
{
    public const int MaxNotes = 10;
    readonly TimeSpan _runTimeout = runTimeout ?? TimeSpan.FromMinutes(5);

    public const string SystemPrompt = """
        You are the update agent of PoE2 Assistant, a companion app for Path of Exile 2. You explain what an update means
        for this player's character. Your tools only read: get_build_state for the character, get_patch_notes and
        read_page for GGG's patch notes and PoE2 sites. The character's build is given below; judge the impact against its
        skills, gems, passives and gear. Long patch notes: call read_page with find set to the build's skill and gem names.
        Answer in plain text without markdown. The first line is a headline of at most 12 words. Then at most 5 short
        lines with concrete actions: passives, gems, gear, or re-exporting from Path of Building. When you cite a patch
        change, quote its line word for word instead of rewording it.
        If a game update does not affect this build, answer exactly NO_IMPACT.
        Never suggest anything that automates, reads or modifies the game.
        """;

    public string? Status { get; private set; }
    public IAgentModel? Model => model;

    public async Task<AgentNote?> RunAsync(AgentTrigger t, DateTimeOffset now, CancellationToken ct)
    {
        AgentNote? note = null;
        if (t.Kind == TriggerKind.App) { /* nothing to explain */ }
        else if (model is null) Status = "Agent off: pick a model in Settings → AI agent";
        else if (model.IsCloud && state.TokensUsed(now) >= dailyTokenBudget)
            Status = $"Agent paused: today's token budget ({dailyTokenBudget.ToString("N0", CultureInfo.InvariantCulture)}) is spent";
        else
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(_runTimeout);
            try
            {
                var r = await model.RunAsync(SystemPrompt, Prompt(t), tools, deadline.Token);
                if (model.IsCloud) state.AddTokens(now, r.Tokens);
                Status = $"Agent ({model.Name}) answered at {now.LocalDateTime:t}" + (r.CostUsd > 0 ? $", ${r.CostUsd.ToString("0.00", CultureInfo.InvariantCulture)}" : "");
                var text = r.Text.Trim();
                if (text.StartsWith("NO_IMPACT", StringComparison.Ordinal)) return null;
                if (text.Length > 0)
                {
                    var (headline, body) = SplitNote(text);
                    // ponytail: a small model can reword a patch line backwards; the link lets the player check the source
                    if (t.Link is { } link) body = (body + "\nPatch notes: " + link).TrimStart('\n');
                    note = new AgentNote(t.Kind, headline.Length > 140 ? headline[..140] + "…" : headline, body, now);
                }
            }
            catch (AgentException e)
            {
                if (model.IsCloud) state.AddTokens(now, e.Tokens);
                Status = "Agent: " + e.Message;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Status = $"Agent: timed out after {_runTimeout.TotalMinutes:0.#} minutes";
            }
        }

        if (note is null && t.Kind == TriggerKind.Character) return null; // only worth saying with an explanation
        note ??= new AgentNote(t.Kind, t.Headline, t.Facts, now);
        // the same finding again (a re-run, a repeated trigger) is neither kept nor shown twice
        if (state.Notes.Exists(n => n.Kind == note.Kind && n.Headline == note.Headline && n.Body == note.Body)) return null;
        state.Notes.Add(note);
        if (state.Notes.Count > MaxNotes) state.Notes.RemoveRange(0, state.Notes.Count - MaxNotes);
        return note;
    }

    string Prompt(AgentTrigger t) => (t.Kind switch
    {
        TriggerKind.Patch => "A Path of Exile 2 patch or game-data update was published. Read it and say what changes for this build.",
        TriggerKind.Guide => "The author of the build guide the player follows changed it. Explain the change and what the player should do.",
        _ => "The player's character just changed. Give the next steps for this build.",
    }) + "\n\n" + t.Facts + (buildState?.Invoke() is { Length: > 0 } b ? "\n\nTHE PLAYER'S BUILD\n" + b : "");

    /// <summary>
    /// The model's answer as headline and body: the first line with something left once markdown marks and a
    /// "Headline:" label are dropped is the headline, the rest the body.
    /// </summary>
    public static (string Headline, string Body) SplitNote(string text)
    {
        var rest = text.Trim();
        while (rest.Length > 0)
        {
            var lines = rest.Split('\n', 2);
            var headline = CleanHeadline(lines[0]);
            rest = lines.Length > 1 ? lines[1].Trim() : "";
            if (headline.Length > 0) return (headline, rest);
        }
        return ("", "");
    }

    static string CleanHeadline(string line)
    {
        var h = line.Trim().Trim('#', '*', ' ');
        if (h.StartsWith("Headline:", StringComparison.OrdinalIgnoreCase)) h = h["Headline:".Length..].Trim().Trim('#', '*', ' ');
        return h;
    }
}

/// <summary>%LOCALAPPDATA%\Poe2Assistant\agent-state.json: what was already seen, today's cloud tokens, the last notes.</summary>
public sealed class AgentState
{
    /// <summary>The newest poe2wiki "Version" page id seen. (The old LastPatchThread held GGG post ids: not comparable, so it is dropped.)</summary>
    public int? LastPatchPage { get; set; }
    public string? TreeVersion { get; set; }
    public string? ReleaseNotified { get; set; }
    public string? BudgetDay { get; set; }
    public long TokensToday { get; set; }
    public List<AgentNote> Notes { get; set; } = [];
    /// <summary>Updates waiting for the player to stop playing before a local model explains them.</summary>
    public List<AgentTrigger> Held { get; set; } = [];
    /// <summary>The newest game patch's changes, for grounding advice. Older patches aren't kept.</summary>
    public PatchSummary? LatestPatch { get; set; }

    /// <summary>
    /// Keeps updates for later (only the latest character change, at most 10) and returns the ones to show now: an
    /// app update needs no model.
    /// </summary>
    public IReadOnlyList<AgentTrigger> Hold(IEnumerable<AgentTrigger> triggers)
    {
        var now = new List<AgentTrigger>();
        foreach (var t in triggers)
        {
            if (t.Kind == TriggerKind.App) { now.Add(t); continue; }
            if (t.Kind == TriggerKind.Character) Held.RemoveAll(h => h.Kind == TriggerKind.Character);
            if (!Held.Contains(t)) Held.Add(t);
        }
        if (Held.Count > UpdateAgent.MaxNotes) Held.RemoveRange(0, Held.Count - UpdateAgent.MaxNotes);
        return now;
    }

    public IReadOnlyList<AgentTrigger> TakeHeld()
    {
        var held = Held.ToList();
        Held.Clear();
        return held;
    }

    public long TokensUsed(DateTimeOffset now) => BudgetDay == Day(now) ? TokensToday : 0;

    public void AddTokens(DateTimeOffset now, long tokens)
    {
        if (BudgetDay != Day(now)) { BudgetDay = Day(now); TokensToday = 0; }
        TokensToday += tokens;
    }

    static string Day(DateTimeOffset now) => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AgentState Load(string path)
    {
        if (!File.Exists(path)) return new AgentState();
        try { return JsonSerializer.Deserialize<AgentState>(File.ReadAllText(path), Json) ?? new AgentState(); }
        catch (JsonException)
        {
            try { File.Move(path, path + ".bad", overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return new AgentState();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new AgentState(); } // locked or unreadable: start fresh
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Notices the character changes worth an agent run: a new PoB code, a new guide stage, every 5th level.</summary>
public sealed class CharacterWatch
{
    bool _started;
    int? _level;
    string? _pob, _stage;

    public string? Check(int? level, string? pob, string? stage)
    {
        string? reason = null;
        if (_started)
        {
            // A first value (the saved PoB or guide finishing loading after start) is a baseline, not a change.
            if (pob is not null && _pob is not null && pob != _pob) reason = "loaded a new PoB code";
            else if (stage is not null && _stage is not null && stage != _stage) reason = $"moved to guide stage \"{stage}\"";
            else if (level is { } l && _level is { } p && l / 5 > p / 5) reason = $"reached level {l / 5 * 5}";
        }
        _started = true;
        _level = level ?? _level;
        _pob = pob ?? _pob;
        _stage = stage ?? _stage;
        return reason;
    }
}
