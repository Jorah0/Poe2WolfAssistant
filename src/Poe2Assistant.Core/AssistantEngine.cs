using System.Globalization;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Ggg;
using Poe2Assistant.Core.Guides;
using Poe2Assistant.Core.Items;
using Poe2Assistant.Core.Logs;
using Poe2Assistant.Core.Planner;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Rules;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Stats;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Core;

/// <summary>
/// The hub: every source (log, PoB code, GGG API, OCR) goes in, one <see cref="OverlayState"/> comes out.
/// Single-threaded by contract: the app calls it on its UI thread.
/// </summary>
public sealed class AssistantEngine(
    IAdvisor local,
    IAdvisor? claude,
    Func<string, CancellationToken, Task<(PassiveTree Tree, string? Warning)>> loadTree,
    SessionTracker session,
    string? characterName)
{
    static readonly TimeSpan LocalInterval = TimeSpan.FromMinutes(2);
    const int MaxNotices = 5, MaxEvents = 10;

    StatBoard _board = new();
    readonly AdvisorGate _gate = new(LocalInterval);
    readonly List<string> _notices = [];
    readonly List<string> _events = [];

    BuildSnapshot? _build;
    DateTimeOffset _buildAt;
    IReadOnlyList<FrontierNode> _frontier = [];
    PassiveTree? _tree;
    Guide? _guide;
    string? _guideStagePin;
    string? _treeWarning;
    ApiCharacter? _api;
    string? _apiFingerprint;
    DateTimeOffset _apiAt;
    Advice? _lastLocal, _lastClaude;
    bool _localStale, _claudeRunning;
    AdviceKind? _deferred;
    string _aiStatus = "local AI idle";
    decimal _claudeCost;
    Task _pending = Task.CompletedTask;

    public event Action? Changed;

    /// <summary>Shown as a warning, e.g. "game log not found"; set by the app.</summary>
    public string? LogWarning { get; set; }

    public SessionTracker Session => session;

    /// <summary>The character's to-do list: advice is merged in, passives the build has are ticked. Null: none.</summary>
    public Checklist? Checklist { get; set; }

    BuildMath.BuildProfile _profile = new();
    (object? Build, object? Tree, object? Frontier, BuildMath.BuildProfile Profile) _reportKey;
    BuildMath.MathReport? _report;

    /// <summary>The player's build profile for this character (mitigation, damage type, …); Auto parts are detected.</summary>
    public BuildMath.BuildProfile Profile
    {
        get => _profile;
        set { _profile = value; Changed?.Invoke(); }
    }

    /// <summary>Survivability and damage maths for the loaded build (null before a PoB code). Recomputed only on change.</summary>
    public BuildMath.MathReport? BuildReport
    {
        get
        {
            if (_build is null) return null;
            var key = ((object?)_build, (object?)_tree, (object?)_frontier, _profile);
            if (_report is null || !Equals(key, _reportKey))
                (_report, _reportKey) = (BuildMath.BuildAnalysis.Analyse(_build, _tree, _frontier, _profile), key);
            return _report;
        }
    }

    /// <summary>
    /// Ticks the to-do the overlay shows (the in-game "done" hotkey) and says so on the overlay. Returns that message.
    /// </summary>
    public string TickNext()
    {
        var next = Checklist?.Next();
        var text = next is null ? "Nothing left on the checklist" : "Done: " + next.Text;
        if (next is not null) Checklist!.SetDone(next, true);
        AddNotice(text); // also redraws the overlay
        return text;
    }

    public BuildSnapshot? Build => _build;
    public PassiveTree? Tree => _tree;
    public ApiCharacter? Api => _api;

    /// <summary>Completes when the automatic local advice call in flight (if any) is done. For tests and shutdown.</summary>
    public Task WhenIdle() => _pending;

    bool IsMe(string name) => string.IsNullOrWhiteSpace(characterName) || string.Equals(name, characterName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The character's name came from detection, not from Settings: the overlay header says so.</summary>
    public bool CharacterDetected { get; set; }

    /// <summary>Bumped on a character switch: a PoB load or AI answer that started before it is dropped.</summary>
    int _generation;

    /// <summary>
    /// Another character is played: forget everything of the previous one (build, tree, live API data, stats, tips,
    /// events). Guide, checklist, history and profile are set again by the app. A Claude cost already spent is kept.
    /// </summary>
    public void SwitchCharacter(IAdvisor newLocal, SessionTracker newSession, string? newCharacterName)
    {
        _generation++;
        (_build, _tree, _frontier, _treeWarning, _report) = (null, null, [], null, null);
        (_api, _apiFingerprint, _lastLocal, _lastClaude, _localStale) = (null, null, null, null, false);
        _board = new();
        _ocrSeen.Clear();
        _events.Clear();
        Reconfigure(newLocal, newSession, newCharacterName);
    }

    public void OnLogEvent(LogEvent e, DateTimeOffset now)
    {
        if (e is ZoneEntered same && same.Zone == session.Zone) return; // PoE2 logs the same scene more than once
        session.Apply(e);
        switch (e)
        {
            case LevelUp l when IsMe(l.Character):
                _board.Record(new Reading(Stat.Level, l.Level, Source.Log, l.At));
                _board.BuildChanged(now);
                AddEvent($"Reached level {l.Level}");
                TriggerLocal(AdviceKind.NextSteps, now);
                break;
            case ZoneEntered z:
                AddEvent($"Entered {z.Zone}");
                TriggerLocal(AdviceKind.NextSteps, now);
                break;
            case Slain s when IsMe(s.Character):
                AddEvent($"Died in {session.Zone ?? "unknown zone"} (level {session.Level?.ToString(CultureInfo.InvariantCulture) ?? "?"})");
                TriggerLocal(AdviceKind.NextSteps, now);
                break;
            case WhisperReceived w:
                AddNotice($"Whisper from {w.From}: {w.Text}");
                break;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Loads a PoB code. False when the character switched while the tree loaded: nothing was changed. <paramref name="review"/>
    /// false: no local-AI review, for the saved build at app start (it may be a Windows login with the game closed).
    /// </summary>
    public async Task<bool> OnPobCodeAsync(string code, DateTimeOffset now, CancellationToken ct, bool review = true)
    {
        var b = PobCode.Decode(code); // throws before anything changes
        var gen = _generation;

        IReadOnlyList<FrontierNode> frontier = [];
        PassiveTree? loaded = null;
        string? warning;
        try
        {
            var (tree, w) = await loadTree(b.TreeVersion, ct);
            frontier = tree.Frontier(b.AllocatedNodes, b.AscendancyName);
            loaded = tree;
            warning = w;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            warning = $"passive tree data unavailable ({e.Message}); node picks disabled";
        }

        if (gen != _generation) return false; // another character now: this build isn't theirs
        if (_build?.Fingerprint != b.Fingerprint) _board.BuildChanged(now);
        _build = b;
        _buildAt = now;
        _frontier = frontier;
        _tree = loaded;
        _treeWarning = warning;
        Checklist?.AutoTick(b.AllocatedNodes);

        _board.Record(new Reading(Stat.Level, b.Level, Source.Pob, now));
        foreach (var (name, value) in b.PlayerStats)
            if (StatBoard.PobNames.TryGetValue(name, out var stat) && stat != Stat.Dps)
                _board.Record(new Reading(stat, value, Source.Pob, now));
        if (StatBoard.PobDpsPreference.FirstOrDefault(b.PlayerStats.ContainsKey) is { } dps)
            _board.Record(new Reading(Stat.Dps, b.PlayerStats[dps], Source.Pob, now));

        Changed?.Invoke();
        if (review) TriggerLocal(AdviceKind.FullAnalysis, now);
        return true;
    }

    public void OnApiCharacter(ApiCharacter c, DateTimeOffset now)
    {
        var fp = string.Join(',', c.Passives.Order()) + "|" + string.Join('\n', c.Items.Select(i => i.Slot + ":" + i.Text));
        if (_apiFingerprint is not null && _apiFingerprint != fp) _board.BuildChanged(now);
        _api = c;
        _apiFingerprint = fp;
        _apiAt = now;
        Checklist?.AutoTick(c.Passives, untick: true); // the live character is the truth
        _board.Record(new Reading(Stat.Level, c.Level, Source.Api, now));
        Changed?.Invoke();
    }

    /// <summary>
    /// Stats read off the Character panel; the newest reading wins over PoB and GGG until the build changes. An
    /// <paramref name="automatic"/> read (the player only opened the panel) holds back a number that suddenly jumps until
    /// a second read agrees, and tells the player only when something changed.
    /// </summary>
    public bool OnOcr(IReadOnlyList<(Stat Stat, double Value)> stats, DateTimeOffset now, bool automatic = false)
    {
        var use = _panelCheck.Accept(stats, pressed: !automatic);
        if (use.Count == 0) return false;
        var changed = false;
        foreach (var (stat, value) in use)
        {
            changed |= !_ocrSeen.TryGetValue(stat, out var old) || old != value;
            _ocrSeen[stat] = value;
            _board.Record(new Reading(stat, value, Source.Ocr, now));
        }
        if (!automatic || changed) AddNotice($"Read {use.Count} stats from the Character panel");
        Changed?.Invoke();
        return true;
    }

    readonly PanelCheck _panelCheck = new();
    readonly Dictionary<Stat, double> _ocrSeen = [];

    /// <summary>Interval-scan history for this character (set by the app); its trends go to the AI.</summary>
    public History.ScanHistory? History { get; set; }

    /// <summary>The newest game patch's changes (the update monitor's), added to every AI prompt.</summary>
    public Func<Agent.PatchSummary?>? LatestPatch { get; set; }

    /// <summary>What the assistant knows right now, as one history entry. Unknown numbers stay null.</summary>
    public History.HistoryEntry Sample(DateTimeOffset now, string source)
    {
        double? V(Stat s) => _board.Get(s)?.Value;
        return new(now, Session.Level ?? _build?.Level, Session.Zone, V(Stat.Life), V(Stat.EnergyShield), V(Stat.FireRes), V(Stat.ColdRes),
            V(Stat.LightningRes), V(Stat.ChaosRes), V(Stat.Dps),
            _build?.PlayerStats.TryGetValue("TotalEHP", out var ehp) == true && ehp > 0 ? ehp : null, Session.Deaths.Count, source);
    }

    /// <summary>
    /// Character or model changed in Settings. Keeps the build, guide, Claude report and its cost; a Claude call in
    /// flight finishes into this same engine.
    /// </summary>
    public void Reconfigure(IAdvisor newLocal, SessionTracker newSession, string? newCharacterName)
    {
        local = newLocal;
        session = newSession;
        characterName = newCharacterName;
        Changed?.Invoke();
    }

    /// <summary>Ties a guide to this character (null clears it). A stage name pins the stage; null picks it by progress.</summary>
    public void SetGuide(Guide? guide, string? pinnedStage, DateTimeOffset now, bool review = true)
    {
        _guide = guide;
        _guideStagePin = pinnedStage;
        Changed?.Invoke();
        if (review && guide is not null) TriggerLocal(AdviceKind.FullAnalysis, now);
    }

    public Guide? Guide => _guide;

    /// <summary>The guide stage being compared against (pinned or picked by progress), or null.</summary>
    public string? GuideStage => Progress?.Stage;

    /// <summary>The build against the guide's stage (path, off-guide nodes, progress), or null without a guide, build or tree.</summary>
    public GuideProgress? Progress
    {
        get
        {
            // asked several times a second (auras, overlay): compared again only when one of its inputs changed
            var key = ((object?)_build, (object?)_guide, (object?)_tree, _guideStagePin);
            if (!_progressKey.Equals(key))
                (_progress, _progressKey) = (_guide is not null && _build is not null && _tree is not null
                    ? GuideCompare.Compare(_build, _guide, _tree, _guideStagePin) : null, key);
            return _progress;
        }
    }
    GuideProgress? _progress;
    (object? Build, object? Guide, object? Tree, string? Pin) _progressKey;

    /// <summary>The weapon sets' lines for the current build and guide path; kept until either changes.</summary>
    IReadOnlyList<TrackLine> TrackLines(GuideProgress? p)
    {
        if (_build is null || _tree is null) return [];
        if (!ReferenceEquals(_linesFor.Build, _build) || !ReferenceEquals(_linesFor.Tree, _tree) || !ReferenceEquals(_linesFor.Progress, p))
            (_lines, _linesFor) = (TreePlan.Lines(_tree, _build.AllocatedNodes, _build.WeaponSets, p?.Path ?? [], p?.WeaponSets ?? new Dictionary<int, int>()), (_build, _tree, p));
        return _lines;
    }
    IReadOnlyList<TrackLine> _lines = [];
    (object? Build, object? Tree, object? Progress) _linesFor;

    TalentTracker? Tracker(GuideProgress? p)
    {
        // the AI tile is for picks the guide doesn't make at all: one the guide takes later would read as a rival
        var guide = p?.Path.ToHashSet() ?? [];
        var pick = Checklist?.Items.FirstOrDefault(i => i is { Kind: ChecklistKind.Passive, Done: false, NodeId: { } id } && !guide.Contains(id));
        TrackerNode? ai = pick is { NodeId: { } pid }
            ? _tree?.Nodes.GetValueOrDefault(pid) is { } node ? new(node.Name, node.Kind, Id: pid) : new(PickName(pick.Text), NodeKind.Small, Id: pid)
            : null;
        var sets = _build?.WeaponSets ?? new Dictionary<int, int>();
        if (p is not { Stage: { } stage })
            return ai is null && sets.Count == 0 ? null : new(null, 0, 0, [], ai, pick?.Tier) { TakenSets = sets, Lines = TrackLines(null) };
        TrackerNode Named(int id, int set = 0) => _tree?.Nodes.GetValueOrDefault(id) is { } n ? new(n.Name, n.Kind, Id: id, Set: set) : new($"#{id}", NodeKind.Small, Id: id, Set: set);
        return new(stage, p.Taken, p.Total, p.NextNodes.Select((n, i) => new TrackerNode(n.Name, n.Kind,
            n.Kind is NodeKind.Notable or NodeKind.Keystone ? null : Toward(p.Path, i), n.Id, p.WeaponSets.GetValueOrDefault(n.Id))).ToList(), ai, pick?.Tier)
        {
            Remove = p.Remove.Select(id => Named(id)).ToList(),
            Changes = p.SetChanges.Select(c => Named(c.Key, c.Value)).ToList(),
            TakenSets = sets,
            Lines = TrackLines(p),
        };
    }

    /// <summary>What the log and the build say, for the auras (<see cref="Auras.AuraEngine"/>).</summary>
    public (Auras.SessionFacts Session, Auras.BuildFacts Build) AuraFacts(DateTimeOffset now)
    {
        var whisper = session.LastWhisper;
        var facts = new Auras.SessionFacts(session.Zone, session.ZoneSince, session.Deaths.Count,
            session.Deaths.Count > 0 ? session.Deaths[^1].At : null, session.Level ?? _build?.Level, session.LastLevelUp,
            whisper?.From, whisper?.At);

        var gaps = new Dictionary<string, double>();
        foreach (var (stat, name) in new[] { (Stat.FireRes, "Fire"), (Stat.ColdRes, "Cold"), (Stat.LightningRes, "Lightning"), (Stat.ChaosRes, "Chaos") })
        {
            // ponytail: chaos below 0 only (as the rules engine), its 75 cap is rarely reached before endgame
            var cap = stat == Stat.ChaosRes ? 0 : RulesEngine.ElementalCap;
            if (_board.Get(stat)?.Value is { } v && v < cap) gaps[name] = v - cap;
        }

        var tracker = Tracker(Progress);
        var next = tracker?.Next.FirstOrDefault() ?? tracker?.AiPick;
        return (facts, new Auras.BuildFacts(gaps, UnspentPoints(), Checklist?.Next()?.Text, next?.Name));
    }

    // ponytail: Level - 1 only; quest points are not counted (neither BuildSnapshot nor the log has them), so this
    // under-reports. Add the PoB point total once PobCode reads it.
    int UnspentPoints()
    {
        if (_build is null) return 0;
        var level = session.Level ?? _build.Level;
        var spent = _build.AllocatedNodes.Count(id => _tree?.Nodes.GetValueOrDefault(id) is not { } n
            || n.Ascendancy is null && n.Kind is not (NodeKind.ClassStart or NodeKind.AscendancyStart));
        return Math.Max(0, level - 1 - spent);
    }

    // the first notable or keystone after place i on the guide's path: tells one "Dexterity" from the next
    string? Toward(IReadOnlyList<int> path, int i) => path.Skip(i + 1)
        .Select(id => _tree?.Nodes.GetValueOrDefault(id))
        .FirstOrDefault(n => n?.Kind is NodeKind.Notable or NodeKind.Keystone)?.Name;

    // "Take Heart of Flame (3 pts): why" → "Heart of Flame" (no tree data to name the node by)
    static string PickName(string text) => text.StartsWith("Take ", StringComparison.Ordinal) && text.IndexOf(" (", StringComparison.Ordinal) is > 5 and var end
        ? text[5..end] : text;

    string? GuideLine()
    {
        if (_guide is null) return null;
        if (Progress is not { Stage: { } stage } p)
            return _build is null ? $"Guide: {_guide.Title} loaded (paste your PoB code to compare)"
                 : _tree is null ? $"Guide: {_guide.Title} (passive tree data unavailable)" : $"Guide: {_guide.Title} (notes only)";
        var line = $"Guide · {stage}: {p.NodesToGo} nodes to go";
        return p.NextNodes.Count > 0 ? line + " → next " + string.Join(' ', p.NextNodes.Select(n => $"[{n.Name}]")) : line;
    }

    string? GuideContext()
    {
        if (_guide is null) return null;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Guide: {_guide.Title}{(_guide.Source is { } src ? " (" + src + ")" : "")}; stages: {string.Join(", ", _guide.Stages.Select(s => s.Name))}");
        if (Progress is { Stage: { } stage } p)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Stage \"{stage}\": {p.NodesToGo} guide nodes not taken yet; {p.OffGuideNodes} taken nodes the guide doesn't use.");
            if (p.NextNodes.Count > 0)
                sb.AppendLine("Guide's next nodes (in order): " + string.Join("; ", p.NextNodes.Select(n => $"{n.Id}: {n.Name}")));
            if (p.MissingGems.Count > 0) sb.AppendLine("Guide gems the build lacks: " + string.Join(", ", p.MissingGems));
            if (p.GearNotes.Count > 0) sb.AppendLine("Gear gaps vs guide: " + string.Join("; ", p.GearNotes));
        }
        if (_guide.Notes.Length > 0)
            sb.AppendLine("Guide notes:").AppendLine(_guide.Notes.Length <= Guide.MaxNotes ? _guide.Notes : _guide.Notes[..Guide.MaxNotes] + " …");
        return sb.ToString();
    }

    /// <summary>Called about once a second by the app: runs advice that the 2-minute interval held back.</summary>
    public void Tick(DateTimeOffset now)
    {
        if (_deferred is { } kind) TriggerLocal(kind, now);
    }

    /// <summary>The least time between automatic local tips (longer while playing).</summary>
    public TimeSpan LocalTipInterval { get => _gate.MinInterval; set => _gate.MinInterval = value; }

    public void AddNotice(string text)
    {
        _notices.Add(text);
        if (_notices.Count > MaxNotices) _notices.RemoveAt(0);
        Changed?.Invoke();
    }

    void AddEvent(string text)
    {
        _events.Add(text);
        if (_events.Count > MaxEvents) _events.RemoveAt(0);
    }

    void TriggerLocal(AdviceKind kind, DateTimeOffset now)
    {
        // No PoB code yet: still a tip, from level, class, zone, deaths and panel stats (marked rough on the overlay).
        if (!_gate.TryStart(now))
        {
            // Keep the most thorough request that was held back; it runs at the next allowed Tick.
            _deferred = _deferred == AdviceKind.FullAnalysis ? AdviceKind.FullAnalysis : kind;
            return;
        }
        _deferred = null;
        _pending = RunLocalAsync(Request(kind, now));
    }

    /// <summary>
    /// The player asked for the local AI's picks now (the tracker's button): a full review, past the usual wait
    /// between runs. Says so when a run is already going.
    /// </summary>
    public Task AskLocalAsync(DateTimeOffset now)
    {
        var request = Request(AdviceKind.FullAnalysis, now); // built first: a throw here mustn't leave the gate held
        if (!_gate.TryStart(now, ignoreInterval: true)) { _aiStatus = "local AI is already thinking, its picks come shortly"; Changed?.Invoke(); return _pending; }
        return _pending = RunLocalAsync(request);
    }

    async Task RunLocalAsync(AdviceRequest request)
    {
        _aiStatus = "local AI thinking…";
        Changed?.Invoke();
        var gen = _generation;
        try
        {
            var advice = await local.AdviseAsync(request, CancellationToken.None);
            if (gen != _generation) _aiStatus = "local AI idle"; // asked for the previous character: dropped
            else
            {
                _lastLocal = advice;
                MergeChecklist(_lastLocal);
                _localStale = false;
                _aiStatus = _lastLocal.RanOn is { } who
                    ? string.Create(CultureInfo.InvariantCulture, $"AI: {who} stood in for the local AI (${_lastLocal.CostUsd:0.000})")
                    : "local AI ok";
            }
        }
        catch (AdvisorUnavailableException e) { _localStale = true; _aiStatus = e.Message; }
        catch (Exception e) { _localStale = true; _aiStatus = $"local AI error: {e.Message}"; }
        finally { _gate.Finish(); }
        Changed?.Invoke();
    }

    public async Task CheckUpgradeAsync(string clipboard, CancellationToken ct)
    {
        var item = ItemText.Parse(clipboard);
        if (item is null) { AddNotice("No item on the clipboard: hover an item in game and press Ctrl+C first"); return; }
        if (_build is null) { AddNotice("Load a PoB code first"); return; }
        if (!_gate.TryStart(DateTimeOffset.Now, ignoreInterval: true)) { AddNotice("Local AI is busy, try again in a moment"); return; }

        var slots = ItemText.PobSlotsFor(item.ItemClass);
        var equipped = string.Join("\n---\n", _build.Items.Where(i => slots.Contains(i.Slot)).Select(i => $"[{i.Slot}]\n{i.Text}"));
        var request = Request(AdviceKind.Upgrade, DateTimeOffset.Now) with
        {
            CopiedItem = clipboard.Trim(),
            EquippedItem = equipped.Length > 0 ? equipped : "(nothing equipped in that slot)",
        };
        AddNotice($"Checking {item.Name}…");
        try { AddNotice("Upgrade check: " + (await local.AdviseAsync(request, ct)).Summary); }
        catch (Exception e) { AddNotice("Upgrade check failed: " + e.Message); }
        finally { _gate.Finish(); }
    }

    public async Task RequestClaudeAsync(string? question, CancellationToken ct)
    {
        var kind = string.IsNullOrWhiteSpace(question) ? AdviceKind.FullAnalysis : AdviceKind.Question;
        if (claude is null) { await ClaudeFailedAsync(kind, "Claude not configured (run `ant auth login`)"); return; }
        if (_claudeRunning) return;
        _claudeRunning = true;
        _aiStatus = "Claude working…";
        Changed?.Invoke();
        string? failed = null;
        try
        {
            var gen = _generation;
            var advice = await claude.AdviseAsync(Request(kind, DateTimeOffset.Now) with { Question = question }, ct);
            _claudeCost += advice.CostUsd; // paid either way
            if (gen != _generation) _aiStatus = "Claude answered for the previous character: dropped";
            else
            {
                _lastClaude = advice;
                if (kind == AdviceKind.FullAnalysis) MergeChecklist(advice); // an answer to a question is not a plan
                _aiStatus = $"Claude report ready (${advice.CostUsd.ToString("0.00", CultureInfo.InvariantCulture)})";
            }
        }
        catch (AdvisorUnavailableException e) { failed = e.Message; }
        catch (OperationCanceledException) { _aiStatus = "Claude request cancelled"; }
        catch (Exception e) { failed = "Claude error: " + e.Message; }
        finally { _claudeRunning = false; }
        if (failed is not null) await ClaudeFailedAsync(kind, failed);
        Changed?.Invoke();
    }

    /// <summary>No Claude report (not set up, failed or declined): a full review falls back to the local AI.</summary>
    async Task ClaudeFailedAsync(AdviceKind kind, string why)
    {
        _aiStatus = why;
        if (kind == AdviceKind.FullAnalysis && _build is not null)
        {
            if (!_gate.TryStart(DateTimeOffset.Now, ignoreInterval: true)) _aiStatus = why + " · local AI busy, try again shortly";
            else
            {
                await RunLocalAsync(Request(AdviceKind.FullAnalysis, DateTimeOffset.Now));
                _aiStatus = _localStale
                    ? $"{why} → local AI also unavailable ({_aiStatus}); the fixed rules and Build math still apply"
                    : $"{why} → local AI full review ready";
            }
        }
        Changed?.Invoke();
    }

    void MergeChecklist(Advice a)
    {
        if (Checklist is not { } c) return;
        c.Merge(a);
        if (_build is not null) c.AutoTick(_build.AllocatedNodes);
    }

    AdviceRequest Request(AdviceKind kind, DateTimeOffset now) => new(
        kind, _build, _frontier,
        Enum.GetValues<Stat>().Select(_board.Get).OfType<Reading>().ToDictionary(r => r.Stat),
        _events.ToList(), RuleTips(now), GuideContext: GuideContext(),
        MathContext: string.Join("\n", new[] { BuildReport?.PromptText(), History?.Trends() }.Where(t => !string.IsNullOrEmpty(t))) is { Length: > 0 } m ? m : null,
        LatestPatch: LatestPatch?.Invoke());

    bool ApiTreeDiffers => _api is not null && _build is not null && _apiAt >= _buildAt && !_api.Passives.SetEquals(_build.AllocatedNodes);

    // The API tree check is shown as a warning with its age (below), so the rules engine doesn't repeat it.
    IReadOnlyList<Tip> RuleTips(DateTimeOffset now)
    {
        var tips = RulesEngine.Evaluate(new RulesInput(
            _board.Get, session.Level, _build?.Level, session.DeathsInZoneSince(now - TimeSpan.FromMinutes(30)), session.Zone, false));
        if (Progress is not { Stage: not null } p) return tips;
        return tips.Concat(p.MissingGems.Take(2).Select(g => new Tip($"Guide: add {g}", 55)))
            .Concat(p.GearNotes.Take(2).Select(g => new Tip($"Guide gear: {g}", 50)))
            .OrderByDescending(t => t.Priority).ToList();
    }

    public OverlayState Snapshot(DateTimeOffset now)
    {
        var level = _board.Get(Stat.Level)?.Value;
        var cls = _build?.ClassName ?? _api?.ClassName ?? "";
        var time = now - session.Start;
        var who = CharacterDetected && !string.IsNullOrWhiteSpace(characterName) ? $"{characterName} (detected) · " : "";
        var header = who + $"Lv {(level is { } l ? Math.Round(l).ToString(CultureInfo.InvariantCulture) : "—")}{(cls.Length > 0 ? " " + cls : "")}"
                     + $" · {session.Zone ?? "—"} · {(int)time.TotalHours}:{time.Minutes:00} · deaths {session.Deaths.Count}";

        var warnings = new List<string>();
        if (LogWarning is not null) warnings.Add(LogWarning);
        if (_build is null) warnings.Add("Paste a PoB code (tray icon → Settings)");
        if (_treeWarning is not null) warnings.Add(_treeWarning);
        if (ApiTreeDiffers) warnings.Add($"PoB out of date (API tree changed {Age(now - _apiAt)} ago)");
        foreach (var c in _board.Conflicts())
            warnings.Add($"{Label(c.Stat)}: {Tag(c.A.Source)} {Format(c.Stat, c.A.Value)} vs {Tag(c.B.Source)} {Format(c.Stat, c.B.Value)}");

        string? aiLine = null;
        if (_lastLocal is { } a)
        {
            aiLine = a.NextSteps.FirstOrDefault() ?? a.Summary;
            if (a.NodePicks.FirstOrDefault() is { } pick) aiLine += $" → [{pick.Name} {pick.PointCost}pts]";
            if (_localStale) aiLine += " (stale)";
            else if (_build is null) aiLine += " (rough: no PoB)";
        }

        return new OverlayState(header, StatLines(now), warnings, RuleTips(now), aiLine, _aiStatus, _notices.ToList(),
            _lastLocal, _lastClaude, _claudeCost, GuideLine(), Checklist?.Next() is { } next ? "To do: " + next.Text : null,
            BuildReport?.BestLine, Tracker(Progress));
    }

    static readonly Stat[] Shown =
        [Stat.Life, Stat.EnergyShield, Stat.Mana, Stat.Spirit, Stat.FireRes, Stat.ColdRes, Stat.LightningRes, Stat.ChaosRes,
         Stat.Armour, Stat.Evasion, Stat.Block, Stat.Dps,
         Stat.Strength, Stat.Dexterity, Stat.Intelligence, Stat.PhysReduction, Stat.EvadeChance];

    IReadOnlyList<StatLine> StatLines(DateTimeOffset now) => Shown.Select(s => _board.Get(s) is { } r
        ? new StatLine(Label(s), Format(s, r.Value), $"{Tag(r.Source)} {Age(now - r.At)}")
        : new StatLine(Label(s), "—", "")).ToList();

    static string Label(Stat s) => s switch
    {
        Stat.EnergyShield => "ES", Stat.FireRes => "Fire", Stat.ColdRes => "Cold", Stat.LightningRes => "Light",
        Stat.ChaosRes => "Chaos", Stat.Evasion => "Eva", Stat.Dps => "DPS",
        Stat.Strength => "Str", Stat.Dexterity => "Dex", Stat.Intelligence => "Int", Stat.PhysReduction => "Phys red", Stat.EvadeChance => "Evade", _ => s.ToString(),
    };

    static string Tag(Source s) => s switch { Source.Pob => "PoB", Source.Ocr => "OCR", Source.Api => "API", _ => "Log" };

    static string Format(Stat s, double v) => s switch
    {
        Stat.FireRes or Stat.ColdRes or Stat.LightningRes =>
            Math.Round(v).ToString(CultureInfo.InvariantCulture) + (v < RulesEngine.ElementalCap ? "!" : ""),
        Stat.ChaosRes => Math.Round(v).ToString(CultureInfo.InvariantCulture),
        Stat.Block or Stat.PhysReduction or Stat.EvadeChance => Math.Round(v).ToString(CultureInfo.InvariantCulture) + "%",
        Stat.Armour or Stat.Evasion or Stat.Dps when Math.Abs(v) >= 1000 => (v / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture),
    };

    static string Age(TimeSpan t) => t < TimeSpan.FromMinutes(1) ? "now"
        : t < TimeSpan.FromHours(1) ? $"{(int)t.TotalMinutes}m" : $"{(int)t.TotalHours}h";
}
