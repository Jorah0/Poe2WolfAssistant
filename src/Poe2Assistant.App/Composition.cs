using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Anthropic;
using Microsoft.Win32;
using Poe2Assistant.Core;
using Poe2Assistant.Core.BuildMath;
using Poe2Assistant.Core.History;
using Poe2Assistant.Core.Setup;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Ggg;
using Poe2Assistant.Core.Guides;
using Poe2Assistant.Core.Logs;
using Poe2Assistant.Core.Ocr;
using Poe2Assistant.Core.Planner;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Tree;
using Poe2Assistant.App.Win32;
using Forms = System.Windows.Forms;

namespace Poe2Assistant.App;

/// <summary>Wires the windows, timers, hotkeys and data sources to the <see cref="AssistantEngine"/>.</summary>
sealed class Composition(Application app, string[] args) : IDisposable
{
    static readonly string AppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Poe2Assistant");
    static readonly string LocalData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Poe2Assistant");
    static readonly string SettingsPath = Path.Combine(AppData, "settings.json");
    static readonly string TokensPath = Path.Combine(AppData, "tokens.bin");
    static readonly string AgentKeyPath = Path.Combine(AppData, "agentkey.bin");
    static readonly string AgentStatePath = Path.Combine(LocalData, "agent-state.json");
    static readonly string AppVersion = typeof(Composition).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    /// <summary>Today's session of one character (no name: the old shared file, so earlier sessions still load).</summary>
    static string SessionPathFor(string? who) => Path.Combine(LocalData, "sessions", string.IsNullOrWhiteSpace(who)
        ? $"{DateTime.Now:yyyy-MM-dd}.json"
        : $"{DateTime.Now:yyyy-MM-dd}-{string.Concat(who.Trim().Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch))}.json");

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    // The agent's read_page follows redirects itself, re-checking the allowed sites on every hop.
    readonly HttpClient _agentToolHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    readonly HttpClient _ollamaHttp = new() { Timeout = TimeSpan.FromMinutes(3) }; // first model load can be slow

    AppSettings _settings = new();
    AssistantEngine _engine = null!;
    ClaudeAdvisor? _claude;
    AnthropicClient? _anthropic;
    OverlayWindow _overlay = null!;
    AuraLayerWindow _auraLayer = null!;
    readonly AuraEngine _auraEngine = new(MechanicCatalog.Default);
    AurasWindow? _aurasWindow;
    Forms.ToolStripMenuItem _aurasItem = null!;
    nint _gameHwnd; // from FollowGame (every 2 s), so the 250 ms aura tick needs no process scan
    readonly GameFrameSampler _sampler = new();
    readonly TreeWatcher _treeWatcher = new();
    bool _treeBusy;
    DateTimeOffset _treeUntil;
    // ponytail: no screen read between key presses (GGG policy), so a pan or zoom is not seen; the rings go after this
    // long, and a press of the Tree hotkey redraws them. Wheel zoom inside the window is the known ceiling.
    static readonly TimeSpan TreeGlowFor = TimeSpan.FromSeconds(20);
    ReferenceShots _refShots = new(ReferenceShots.DefaultRoot); // remade with the player's key in RegisterHotkeys
    bool _refAsked, _refBusy;
    DateTimeOffset _refPromptUntil;
    // ponytail: the prompt tile shows this long after start of play or a shot; the overlay notice carries it too.
    static readonly TimeSpan RefPromptFor = TimeSpan.FromMinutes(2);
    AnalysisWindow? _analysis;
    PlannerWindow? _planner;
    readonly GearCollector _gear = new();
    bool _collecting;
    uint _clipSeq;
    SettingsWindow? _settingsWindow;
    HotkeyManager _hotkeys = null!;
    Forms.NotifyIcon _tray = null!;
    LogTail? _tail;
    DateTimeOffset _apiBlockedUntil;
    string? _apiStopped; // a 4xx from GGG: no more calls until the settings change (GGG counts every 4xx against the app)
    FileSystemWatcher? _guideWatcher;
    FileSystemWatcher? _pobWatcher;
    DispatcherTimer? _pobSync;
    string? _pobSyncedCode; // the last code made from a PoB save, so the same save isn't loaded twice
    CharacterDetector _detector = null!;
    string? _playedClass; // class or ascendancy from the player's last level-up line, to match PoB's saved builds
    DispatcherTimer? _guideReload;
    GuideLoader _guides = null!;
    bool _userHidden, _gameRunning, _toldLight, _exiting;
    readonly GameProcess _gameProcess = new();
    readonly PlayState _play = new();
    string? _drawn;
    int _idleLogTicks;
    readonly List<DispatcherTimer> _timers = [];

    // update agent
    AgentState _agentState = new();
    UpdateAgent _agent = null!;
    UpdateMonitor _monitor = null!;
    CharacterWatch _characterWatch = new();
    string? _sessionWho; // whose session the engine holds: saved under that name, even after the name changed
    DateTimeOffset _nextUpdateCheck, _lastCharacterRun = DateTimeOffset.MinValue;
    bool _agentBusy;
    Release? _release;
    Forms.ToolStripMenuItem _installItem = null!;
    string? _updateCheckStatus;

    public void Start()
    {
        _settings = AppSettings.Load(SettingsPath);
        Themes.Apply(_settings.Theme);
        _overlay = new OverlayWindow { Left = _settings.OverlayLeft, Top = _settings.OverlayTop };
        _overlay.SetOpacity(_settings.OverlayOpacity);
        _overlay.Moved += (x, y) => { _settings.OverlayLeft = x; _settings.OverlayTop = y; _settings.Save(SettingsPath); };
        _overlay.Resized += delta => { _settings.OverlayScale = HudScale.Step(_settings.OverlayScale, delta); SaveSettings(); FitOverlay(); };
        _overlay.Show(); // the window handle is needed for hotkeys; FollowGame hides it right away if PoE2 isn't running
        HideFromCapture(_overlay);
        _auraLayer = new AuraLayerWindow(_settings.AuraX, _settings.AuraY);
        _auraLayer.SourceInitialized += (_, _) => HideFromCapture(_auraLayer);
        _auraLayer.TreeLayer.SourceInitialized += (_, _) => HideFromCapture(_auraLayer.TreeLayer);
        _auraLayer.Moved += (x, y) => { _settings.AuraX = x; _settings.AuraY = y; SaveSettings(); };
        _auraLayer.CanDrag = id => AuraPlacement.CanDrag(_overlay.Interactive, _settings.AurasLocked, _settings.LockedAuras, id);
        _auraLayer.Spots = () => _settings.AuraSpots;
        _auraLayer.AuraMoved += (id, spot) => { _settings.AuraSpots[id] = spot; SaveSettings(); TickAuras(); };
        _auraLayer.AuraDocked += id => { _settings.AuraSpots.Remove(id); SaveSettings(); TickAuras(); };
        _auraLayer.Resized += (id, delta) =>
        {
            if (id is null) _settings.AuraScale = HudScale.Step(_settings.AuraScale, delta);
            else if (_settings.AuraSpots.GetValueOrDefault(id) is { } spot) _settings.AuraSpots[id] = spot with { Scale = HudScale.Step(spot.Scale, delta) };
            SaveSettings();
            TickAuras();
        };
        _auraLayer.WindowCreated += w => w.SourceInitialized += (_, _) => HideFromCapture(w);
        _auraLayer.AuraIcon = new AuraIcons(_http, Path.Combine(LocalData, "icons")).Image;
        _hotkeys = new HotkeyManager(_overlay);

        BuildEngine();
        Fire(UseCoachIfInstalledAsync);
        _agentState = AgentState.Load(AgentStatePath);
        BuildAgent();
        ResolveLog();
        RegisterHotkeys();
        CreateTray();
        app.SessionEnding += (_, _) => _exiting = true; // Windows signing out closes every window

        // only the game writes Client.txt: with it closed every 2 s is enough (the last lines after a close still arrive)
        Every(TimeSpan.FromMilliseconds(250), () => { if (_gameRunning || ++_idleLogTicks % 8 == 0) PollLog(); });
        Every(TimeSpan.FromMilliseconds(250), TickAuras);
        Every(TimeSpan.FromSeconds(1), () => { _engine.Tick(DateTimeOffset.Now); WatchCharacter(); CollectClipboard(); Render(); });
        _nextUpdateCheck = DateTimeOffset.Now.AddMinutes(1); // then every 6 hours
        Every(TimeSpan.FromMinutes(1), () => { if (DateTimeOffset.Now >= _nextUpdateCheck) Fire(CheckUpdatesAsync); });
        Every(TimeSpan.FromSeconds(60), SaveSession);
        // every 2 s: the visible windows (~0.25 ms), not the process list (30+ ms, measured); see GameWindowSearch
        Every(TimeSpan.FromSeconds(2), FollowGame);
        Every(TimeSpan.FromSeconds(5), IntervalScans);
        FollowGame();

        // First run: the setup. Later starts without a build: ask for it. Started by Windows at login: stay quiet in the tray.
        if (FirstRun.OpensOnStart(_settings, OverlayVisibility.StartedFromLogin(args))) OpenSetup();
        else if (_settings.LastPobCode is null && !OverlayVisibility.StartedFromLogin(args)) OpenSettings();
        if (args.Contains("--planner", StringComparer.OrdinalIgnoreCase)) OpenPlanner();
        if (args.Contains("--dps", StringComparer.OrdinalIgnoreCase)) OpenDpsMeter();
    }

    void FollowGame()
    {
        var game = NativeMethods.FindGameWindow(out var processSeen);
        var running = game is not null; // window showing: the overlay follows it
        _gameHwnd = game?.Hwnd ?? 0;
        switch (_gameProcess.Update(processSeen)) // minimising or a loading screen is not closing the game
        {
            case GameChange.Started: _detector.GameStarted(); _refAsked = false; Notice("Path of Exile 2 detected"); break;
            case GameChange.Closed when _settings.OpenPlannerWhenGameCloses: OpenPlanner(activate: false); break; // out of game: time to plan
        }
        _gameRunning = running;
        ApplyOverlayVisibility();
        FitOverlay();

        var was = _play.Playing;
        _gameInFront = game is { } g && NativeMethods.GetForegroundWindow() == g.Hwnd;
        var playing = _play.Update(running, _gameInFront, DateTimeOffset.Now);
        if (playing != was) ApplyPlayMode();
        if (!playing && _agentState.Held.Count > 0 && !_agentBusy) RunHeldAgentWork();
    }

    /// <summary>The overlay panel follows the game window's height, times the player's own size.</summary>
    void FitOverlay()
    {
        if (_gameHwnd == 0 || !_overlay.IsVisible || NativeMethods.ClientRectOnScreen(_gameHwnd) is not { } r) return;
        _overlay.SetScale(HudScale.Draw(r.Bottom - r.Top, _settings.OverlayScale, System.Windows.Media.VisualTreeHelper.GetDpi(_overlay).DpiScaleX));
        _overlay.KeepInside((r.Left, r.Top, r.Right, r.Bottom), _settings.OverlayLeft, _settings.OverlayTop);
    }

    /// <summary>While PoE2 is in front: lighter local AI, fewer tips, this app below normal priority.</summary>
    void ApplyPlayMode()
    {
        var light = _play.Playing && _settings.LightAiWhilePlaying;
        _engine.LocalTipInterval = PlayMode.LocalInterval(_settings, _play.Playing);
        try { Process.GetCurrentProcess().PriorityClass = light ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* keep the current priority */ }
        if (!light) return;
        if (!_toldLight) { _toldLight = true; Notice($"Playing: lighter local AI ({PlayMode.Local(_settings, true).Model}) until you leave the game"); }
        Fire(UnloadOutOfGameModelsAsync);
    }

    /// <summary>Frees the video memory of the big models this app loaded out of game (never models it doesn't use).</summary>
    async Task UnloadOutOfGameModelsAsync()
    {
        var inGame = PlayMode.Local(_settings, true).Model;
        if (_settings.OllamaModel != inGame) await OllamaModels.UnloadAsync(_ollamaHttp, OllamaModels.DefaultBase, _settings.OllamaModel, CancellationToken.None);
        if (!_agentBusy && _settings.AgentProvider == AgentProvider.Ollama && _settings.AgentModel.Length > 0 && _settings.AgentModel != inGame)
            await OllamaModels.UnloadAsync(_ollamaHttp, _settings.AgentBaseUrl, _settings.AgentModel, CancellationToken.None);
    }

    /// <summary>A local agent model is big: its runs wait while the player is playing.</summary>
    bool HoldAgentWork => _play.Playing && _settings.LightAiWhilePlaying && _agent.Model is { IsCloud: false };

    void RunHeldAgentWork()
    {
        _agentBusy = true;
        Fire(async () =>
        {
            try { await RunAgentAsync(_agentState.TakeHeld()); }
            finally { _agentBusy = false; SaveAgentState(); }
        });
    }

    void ApplyOverlayVisibility()
    {
        var show = OverlayVisibility.ShouldShow(_gameRunning, _settings.OverlayOnlyWithGame, _userHidden);
        if (show && !_overlay.IsVisible) { _overlay.Show(); Render(); } // not drawn while hidden: catch up now
        else if (!show && _overlay.IsVisible) _overlay.Hide();
    }

    void ToggleOverlay()
    {
        _userHidden = !_userHidden;
        if (!_userHidden && !_gameRunning && _settings.OverlayOnlyWithGame) Notice("The overlay shows while PoE2 is running (Settings to change)");
        ApplyOverlayVisibility();
    }

    // ---- auras over the game ----

    /// <summary>
    /// Every 250 ms: the aura layer follows the game window and shows what the aura engine says, only while PoE2 is in
    /// front and the master switch is on. In move mode it stays over the game whatever is in front and whether auras are
    /// on, and shows every switched-on aura (<see cref="AuraEngine.Preview"/>), so each can be dragged, put back or
    /// seen locked before it ever fires. No screen read here: GGG's
    /// developer policy allows a screen read only once per manual key press, so screen auras get no timed readings
    /// (<see cref="GameFrameSampler"/> is the one capture a key press may take).
    /// </summary>
    void TickAuras()
    {
        var moving = _overlay.Interactive;
        var show = _gameHwnd != 0 && (moving || _settings.AurasOn && NativeMethods.GetForegroundWindow() == _gameHwnd);
        var r = show ? NativeMethods.ClientRectOnScreen(_gameHwnd) : null;
        var now = DateTimeOffset.Now;
        if (_auraLayer.TreeShown && (r is null || now >= _treeUntil)) _auraLayer.RenderTree([]); // stale: the tree may have moved
        if (r is not { } g) { _auraLayer.Follow(null); return; }
        _auraLayer.Follow((g.Left, g.Top, g.Right, g.Bottom));
        if (moving)
        {
            // move mode: every switched-on aura, so each can be placed or seen locked before it ever fires
            _auraLayer.Render(_auraEngine.Preview(_settings.IsAuraOn), _settings.AuraScale);
            return;
        }
        var (session, build) = _engine.AuraFacts(now);
        var frame = _auraEngine.Evaluate(new AuraInputs(now, session, build, null, _settings.AuraLowPct), _settings.IsAuraOn, masterOn: _settings.AurasOn);
        if (_settings.AurasOn && now < _refPromptUntil && _refShots.NextWanted is { } want)
        {
            var tile = new ActiveAura("reference-shots", $"Reference shot ({_settings.Hotkeys.GetValueOrDefault("Reference")})", null,
                AuraSeverity.Info, null, $"{(int)want + 1}/7", false);
            frame = frame.Shown.Count < AuraEngine.MaxTiles ? frame with { Shown = [.. frame.Shown, tile] } : frame with { Overflow = frame.Overflow + 1 };
        }
        _auraLayer.Render(frame, _settings.AuraScale);
    }

    /// <summary>
    /// Start of play (first zone with PoE2 in front): ask for the next reference shot. Only a prompt: GGG's developer
    /// policy allows a screen read once per manual key press, so the shot itself waits for the "Reference" hotkey.
    /// </summary>
    void AskForReferenceShots()
    {
        if (_refAsked || !_settings.ReferenceShots || !_gameInFront || _refShots.Prompt() is not { } prompt) return;
        _refAsked = true;
        _refPromptUntil = DateTimeOffset.Now + RefPromptFor;
        Notice(prompt);
    }

    /// <summary>The "Reference" hotkey: exactly one capture of the game window, saved as the next checklist shot.</summary>
    async Task TakeReferenceShotAsync()
    {
        if (_gameHwnd == 0 || NativeMethods.GetForegroundWindow() != _gameHwnd || NativeMethods.ClientRectOnScreen(_gameHwnd) is not { } r)
        { Notice("Reference shot: bring PoE2 to the front, then press again"); return; }
        if (_refBusy || _treeBusy) return; // the sampler's buffer is in use
        _refBusy = true;
        try
        {
            if (_sampler.Capture((r.Left, r.Top, r.Right, r.Bottom)) is not { } shot) { Notice("Reference shot: the screen can't be read right now"); return; }
            var frame = ReferenceCapture.Copy(shot);
            var now = DateTimeOffset.Now;
            var path = _refShots.PathFor(_refShots.NextWanted ?? ShotKind.Extra, now, frame.Width, frame.Height);
            var existing = Directory.Exists(_refShots.Root)
                ? Directory.EnumerateFiles(_refShots.Root, "*.png", SearchOption.AllDirectories).Append(path).ToList()
                : [path];
            var log = _settings.GamePath is { } g ? Path.Combine(g, "logs", "Client.txt") : null;
            await ReferenceCapture.SaveAsync(frame, path, log, _refShots.Prune(existing).Where(p => p != path));
            ShotKind kind;
            try { kind = _refShots.Take(now); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Notice($"Reference shot saved ({path}), but the checklist could not be updated: {e.Message}"); return; }
            _refPromptUntil = now + RefPromptFor;
            Notice(_refShots.Prompt() is { } next ? $"Saved the {kind} shot. {next}" : $"Saved the {kind} shot ({path})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            Notice("Reference shot not saved: " + e.Message);
        }
        finally { _refBusy = false; }
    }

    /// <summary>
    /// The "Tree" hotkey: one screen read (GGG allows one per manual key press) glows the tracker's picks on the game's
    /// own passive tree for <see cref="TreeGlowFor"/>. Needs the "Tree highlight" aura on (Auras window).
    /// </summary>
    async Task ReadTreeAsync()
    {
        if (!_settings.AurasOn || MechanicCatalog.Default.FirstOrDefault(m => m.Id == "tree-highlight") is not { } m || !_settings.IsAuraOn(m))
        { Notice("Tree highlight is off: turn it on in the Auras window"); return; }
        if (_engine.Tree is not { } tree || _engine.Build is not { } build) { Notice("Tree highlight: load your build first"); return; }
        if (_gameHwnd == 0 || NativeMethods.GetForegroundWindow() != _gameHwnd || NativeMethods.ClientRectOnScreen(_gameHwnd) is not { } r)
        { Notice("Tree highlight: bring PoE2 to the front, open the passive tree, then press again"); return; }
        if (_treeBusy) return;
        _treeBusy = true;
        try
        {
            if (_sampler.Capture((r.Left, r.Top, r.Right, r.Bottom)) is not { } frame) { Notice("Tree highlight: the screen can't be read right now"); return; }
            (int X, int Y)? cursor = NativeMethods.GetCursorPos(out var p) ? (p.X - r.Left, p.Y - r.Top) : null;
            var read = await _treeWatcher.ReadAsync(frame, cursor, _settings.AuraLayout.TreeHeader, tree, build.AllocatedNodes,
                _engine.Snapshot(DateTimeOffset.Now).Tracker);
            if (read.Notice is { } n) Notice(n);
            _treeUntil = DateTimeOffset.Now + TreeGlowFor;
            _auraLayer.RenderTree(read.Glows, read.PulseNext, read.Lines);
        }
        catch (Exception e) when (e is IOException or ArgumentException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            Notice("Tree highlight failed: " + e.Message);
        }
        finally { _treeBusy = false; }
    }

    void ToggleAuras()
    {
        _settings.AurasOn = !_settings.AurasOn;
        SaveSettings();
        Notice(_settings.AurasOn ? "Auras on" : "Auras off");
        TickAuras();
    }

    void OpenAuras()
    {
        if (_aurasWindow is { IsVisible: true }) { _aurasWindow.Activate(); return; }
        _aurasWindow = new AurasWindow(_settings, MechanicCatalog.Default, () => { SaveSettings(); _auraLayer.SetMoveMode(_overlay.Interactive); TickAuras(); });
        _aurasWindow.Show();
    }

    /// <summary>Our windows stay out of screen captures (the screen readers, screenshots, streams) unless Settings says otherwise.</summary>
    void HideFromCapture(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h != 0) NativeMethods.ExcludeFromCapture(h, !_settings.OverlayInRecordings);
    }

    void SaveSettings()
    {
        try { _settings.Save(SettingsPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice("Could not save settings: " + e.Message); }
    }

    void Every(TimeSpan interval, Action action)
    {
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        t.Tick += (_, _) => action();
        t.Start();
        _timers.Add(t);
    }

    void BuildEngine()
    {
        try
        {
            var client = new AnthropicClient(); // never throws without credentials, so check that one was found
            (_anthropic, _claude) = ClaudeCredentials.Available(client, _http) ? (client, new ClaudeAdvisor(client)) : (null, null);
        }
        catch (Exception) { _anthropic = null; _claude = null; } // no Anthropic credentials: the engine says how to sign in
        if (_claude is not null) _claude.Progress += d => _overlay.Dispatcher.InvokeAsync(() => _analysis?.Stream(d));

        _guides = new GuideLoader(_http);
        var trees = new TreeDataStore(_http, Path.Combine(LocalData, "tree"));
        _sessionWho = _settings.ActiveCharacter;
        var session = SessionTracker.Load(SessionPathFor(_sessionWho), DateTimeOffset.Now, _sessionWho);
        _engine = new AssistantEngine(LocalAdvisor(), _claude, trees.GetAsync, session, _settings.ActiveCharacter);
        _engine.Checklist = LoadChecklist();
        _engine.History = LoadHistory();
        _engine.LatestPatch = () => _agentState.LatestPatch;
        _engine.Profile = _settings.ProfileFor(_settings.ActiveCharacter);
        _engine.Changed += Render;
        _detector = new CharacterDetector(_settings.DetectedCharacter);
        _engine.CharacterDetected = IsDetected;

        if (_settings.PobFor(_settings.ActiveCharacter) is { } code) Fire(async () => { if (await LoadPobAsync(code, review: false) is { } error) Notice("Saved PoB code: " + error); });
        WatchGuides(review: false);
        WatchPob();
    }

    /// <summary>A hotkey as the player has it bound, for messages.</summary>
    string Key(string name) => _settings.Hotkeys.GetValueOrDefault(name) ?? new AppSettings().Hotkeys[name];

    /// <summary>Runs a background action; anything unexpected becomes a notice instead of vanishing.</summary>
    void Fire(Func<Task> action)
    {
        async void Run()
        {
            try { await action(); }
            catch (Exception e) { Notice("Unexpected error: " + e.Message); }
        }
        Run();
    }

    // ---- build guides: %APPDATA%\Poe2Assistant\guides\<character>\ ----

    string GuideDir
    {
        get
        {
            var name = _settings.ActiveCharacter ?? "_any character";
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return Path.Combine(AppData, "guides", name);
        }
    }

    string? StagePin => _settings.GuideStagePins.GetValueOrDefault(_settings.ActiveCharacter ?? "");

    Task ReloadGuideAsync() => ReloadGuideAsync(review: true);

    async Task ReloadGuideAsync(bool review)
    {
        try { _engine.SetGuide(await GuideStore.LoadAsync(GuideDir, _guides, CancellationToken.None), StagePin, DateTimeOffset.Now, review); }
        catch (Exception e) when (e is GuideException or IOException or UnauthorizedAccessException) { Notice("Guide: " + e.Message); }
    }

    async Task<string?> LoadGuideAsync(string input)
    {
        try
        {
            GuideStore.Save(await _guides.LoadAsync(input, CancellationToken.None), GuideDir);
            await ReloadGuideAsync(); // adds any notes dropped into the folder
            return null;
        }
        catch (Exception e) when (e is GuideException or IOException or UnauthorizedAccessException) { return e.Message; }
    }

    void WatchGuides(bool review = true)
    {
        _guideWatcher?.Dispose();
        Directory.CreateDirectory(GuideDir);
        _guideReload ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _guideReload.Tick -= OnGuideReload;
        _guideReload.Tick += OnGuideReload;
        _guideWatcher = new FileSystemWatcher(GuideDir) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        FileSystemEventHandler changed = (_, e) =>
        {
            if (e.Name is { } n && (n.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
                _overlay.Dispatcher.InvokeAsync(() => { _guideReload.Stop(); _guideReload.Start(); }); // debounce editor saves
        };
        _guideWatcher.Created += changed;
        _guideWatcher.Changed += changed;
        _guideWatcher.Deleted += changed;
        _guideWatcher.Renamed += (s, e) => changed(s, e);
        _guideWatcher.EnableRaisingEvents = true;
        Fire(() => ReloadGuideAsync(review));
    }

    void OnGuideReload(object? sender, EventArgs e)
    {
        _guideReload!.Stop();
        Fire(ReloadGuideAsync);
    }

    void OpenGuideFolder()
    {
        Directory.CreateDirectory(GuideDir);
        Process.Start(new ProcessStartInfo(GuideDir) { UseShellExecute = true });
    }

    void Render()
    {
        var analysis = _analysis is { IsVisible: true };
        var planner = _planner is { IsVisible: true };
        if (!_overlay.IsVisible && !analysis && !planner) return; // nothing shown: no snapshot (the next shown tick catches up)
        var now = DateTimeOffset.Now;
        var state = _engine.Snapshot(now);
        // ponytail: redraw only on change; WPF layout over the game every second costs frame time for nothing
        if (state.DrawnKey() is var key && key != _drawn) { _drawn = key; _overlay.Render(state); }
        if (analysis) _analysis!.Render(state, _engine.Session, now, _agentState.Notes, AgentStatusLine());
        if (planner) _planner!.Render(state, _collecting);
    }

    public void Notice(string text) => _engine?.AddNotice(text);

    // ---- update agent ----

    IAgentModel? AgentModel(AgentProvider provider, string baseUrl, string model, string? key) => provider switch
    {
        AgentProvider.Ollama when model.Length > 0 => new OpenAiChatModel(_ollamaHttp, baseUrl, model, null),
        AgentProvider.OpenAiCompatible when model.Length > 0 => new OpenAiChatModel(_ollamaHttp, baseUrl, model, key),
        AgentProvider.Claude when _anthropic is not null => new ClaudeChatModel(_anthropic),
        _ => null,
    };

    void BuildAgent()
    {
        var model = AgentModel(_settings.AgentProvider, _settings.AgentBaseUrl, _settings.AgentModel, SecretStore.Load(AgentKeyPath));
        _agent = new UpdateAgent(model, AgentTools.Create(_agentToolHttp, BuildStateText), _agentState, _settings.AgentDailyTokens, BuildStateText);
        _monitor = new UpdateMonitor(_http, _agentState, AppVersion, CoachStamp.DefaultPath);
    }

    string BuildStateText()
    {
        var s = _engine.Snapshot(DateTimeOffset.Now);
        return s.Header + "\n\n" + ReportText.Build(s, _engine.Session);
    }

    string? AgentStatusLine() => string.Join(" · ", new[] { _agent?.Status, _updateCheckStatus }.OfType<string>()) is { Length: > 0 } line ? line : null;

    async Task CheckUpdatesAsync()
    {
        if (_agentBusy) return;
        _agentBusy = true;
        _nextUpdateCheck = DateTimeOffset.Now.AddHours(6);
        try
        {
            var f = await _monitor.CheckAsync(_engine.Guide, _guides.LoadAsync, _settings.UpdateFeedUrl, CancellationToken.None);
            _updateCheckStatus = $"Last update check {DateTime.Now:t}" + (f.Errors.Count > 0 ? ": " + string.Join("; ", f.Errors) : "");
            if (f.NewGuide is { } guide)
            {
                // the author's new version replaces the saved one; dropped notes stay. A failed save must not stop the
                // update notes below: the monitor has already marked these updates as seen.
                try { GuideStore.Save(guide, GuideDir); await ReloadGuideAsync(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice("Guide: couldn't save the updated guide: " + e.Message); }
            }
            SetRelease(f.NewRelease);
            await RunAgentAsync(f.Triggers);
        }
        finally { _agentBusy = false; SaveAgentState(); }
    }

    void WatchCharacter()
    {
        var reason = _characterWatch.Check(_engine.Session.Level, _settings.PobFor(_settings.ActiveCharacter), _engine.GuideStage);
        var now = DateTimeOffset.Now;
        if (reason is not null && HoldAgentWork)
        {
            _agentState.Hold([new AgentTrigger(TriggerKind.Character, "Character: " + reason, $"The player {reason}.")]);
            SaveAgentState();
            return;
        }
        if (reason is null || _agentBusy || _agent.Model is null || now - _lastCharacterRun < TimeSpan.FromMinutes(10)) return;
        _lastCharacterRun = now;
        _agentBusy = true;
        Fire(async () =>
        {
            try { await RunAgentAsync([new AgentTrigger(TriggerKind.Character, "Character: " + reason, $"The player {reason}.")]); }
            finally { _agentBusy = false; SaveAgentState(); }
        });
    }

    async Task RunAgentAsync(IReadOnlyList<AgentTrigger> triggers)
    {
        if (HoldAgentWork) triggers = _agentState.Hold(triggers); // explained once the player leaves the game
        foreach (var t in triggers)
            if (await _agent.RunAsync(t, DateTimeOffset.Now, CancellationToken.None) is { } note) Notice("Agent: " + note.Headline);
        Render();
    }

    void SaveAgentState()
    {
        try { _agentState.Save(AgentStatePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice("Could not save agent notes: " + e.Message); }
    }

    void SetRelease(Release? r)
    {
        _release = r;
        _installItem.Visible = r is not null;
        if (r is not null) _installItem.Text = $"Install update {r.Version}";
    }

    async Task InstallUpdateAsync()
    {
        if (_release is not { } r) return;
        Notice($"Downloading PoE2 Assistant {r.Version}…");
        if (await SelfUpdate.InstallAsync(r, CancellationToken.None) is not { } error) { _exiting = true; app.Shutdown(); return; }
        Notice(error + " Opening the release page instead.");
        if (r.PageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(r.PageUrl) { UseShellExecute = true });
    }

    async Task<string> TestAgentAsync(AgentProvider provider, string baseUrl, string model, string? key)
    {
        if (AgentModel(provider, baseUrl, model, key ?? SecretStore.Load(AgentKeyPath)) is not { } m)
            return provider == AgentProvider.Claude ? "Claude needs a sign-in: run \"ant auth login\" (or set ANTHROPIC_API_KEY), then restart." : "Type or pick a model first.";
        var calls = 0;
        var ping = new AgentTool("ping", "Returns a test word.", new System.Text.Json.Nodes.JsonObject { ["type"] = "object", ["properties"] = new System.Text.Json.Nodes.JsonObject() },
            (_, _) => { calls++; return Task.FromResult("pong"); });
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            var r = await m.RunAsync("Call the ping tool once, then reply with only the word it returned.", "Run the test.", [ping], timeout.Token);
            return calls > 0 ? $"Works: {m.Name} called a tool and answered \"{r.Text.Trim()}\"."
                : $"{m.Name} answered without calling the tool, so it may not use tools well. Try another model.";
        }
        catch (AgentException e) { return e.Message; }
        catch (OperationCanceledException) { return "No answer within 3 minutes."; }
    }

    // ---- game log ----

    void ResolveLog()
    {
        string? steam = null, vdf = null;
        try
        {
            steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            var vdfPath = steam is null ? null : Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (vdfPath is not null && File.Exists(vdfPath)) vdf = File.ReadAllText(vdfPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }

        var folders = new[] { _settings.GamePath }.Concat(GamePaths.Candidates(steam, vdf)).OfType<string>();
        var game = folders.FirstOrDefault(f => File.Exists(Path.Combine(f, "logs", "Client.txt")));
        if (game is null)
        {
            _tail = null;
            _engine.LogWarning = "Game log not found: set the PoE2 folder in Settings (tray icon)";
            return;
        }
        if (_settings.GamePath != game) { _settings.GamePath = game; _settings.Save(SettingsPath); }
        _tail = new LogTail(Path.Combine(game, "logs", "Client.txt"));
        _tail.ReadNew(); // start at the end: history is not replayed
        _engine.LogWarning = null;
    }

    void PollLog()
    {
        if (_tail is null) return;
        var now = DateTimeOffset.Now;
        foreach (var line in _tail.ReadNew())
            if (ClientLogParser.Parse(line) is { } e)
            {
                if (e is LevelUp l && string.IsNullOrWhiteSpace(_settings.CharacterName))
                {
                    if (_detector.OnLevelUp(l.Character)) SwitchTo(l.Character, "from your level-ups"); // before the event, so it counts as theirs
                }
                if (e is LevelUp mine && string.Equals(mine.Character, _settings.ActiveCharacter, StringComparison.OrdinalIgnoreCase))
                    _playedClass = mine.ClassName;
                _engine.OnLogEvent(e, now);
                if (e is ZoneEntered) AskForReferenceShots();
            }
    }

    void SaveSession()
    {
        try { _engine.Session.Save(SessionPathFor(_sessionWho)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice("Could not save session history: " + e.Message); }
    }

    // ---- hotkeys and tray ----

    void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        _refShots = new ReferenceShots(ReferenceShots.DefaultRoot, _settings.Hotkeys.GetValueOrDefault("Reference") ?? "Alt+Shift+P");
        var map = new (string Name, Action Act)[]
        {
            ("Reference", () => Fire(TakeReferenceShotAsync)),
            ("ToggleInteractive", () => { _overlay.ToggleInteractive(); _auraLayer.SetMoveMode(_overlay.Interactive); TickAuras(); }),
            ("Auras", ToggleAuras),
            ("Tree", () => Fire(ReadTreeAsync)),
            ("Hide", ToggleOverlay),
            ("Ocr", () => Fire(ReadCharacterPanelAsync)),
            ("Report", () => Fire(() => OpenReportAsync(runClaude: true))),
            ("Refresh", () => Fire(async () => Notice(await RefreshFromApiAsync()))),
            ("Upgrade", () => Fire(CheckUpgradeAsync)),
            ("Done", () => _engine.TickNext()), // ticks the to-do the overlay shows; the app only listens, nothing goes to the game
        };
        foreach (var (name, act) in map)
            if (_settings.Hotkeys.TryGetValue(name, out var gesture) && _hotkeys.Register(name, gesture, act) is { } error)
                Notice(error);
        _overlay.DoneKey = _settings.Hotkeys.GetValueOrDefault("Done");
        _drawn = null; // redraw with the new hint
    }

    void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Planner", null, (_, _) => OpenPlanner());
        menu.Items.Add("Build report", null, (_, _) => Fire(() => OpenReportAsync(runClaude: false)));
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        menu.Items.Add("DPS meter", null, (_, _) => OpenDpsMeter());
        _aurasItem = new Forms.ToolStripMenuItem("Auras on", null, (_, _) => ToggleAuras()) { Checked = _settings.AurasOn };
        menu.Items.Add(_aurasItem);
        menu.Items.Add("Auras…", null, (_, _) => OpenAuras());
        menu.Items.Add("Setup (Ollama, models, what is used)", null, (_, _) => OpenSetup());
        menu.Items.Add("Open guides folder", null, (_, _) => OpenGuideFolder());
        menu.Items.Add("Check for updates now", null, (_, _) => Fire(CheckUpdatesAsync));
        _installItem = new Forms.ToolStripMenuItem("Install update", null, (_, _) => Fire(InstallUpdateAsync)) { Visible = false };
        menu.Items.Add(_installItem);
        menu.Items.Add("Show / hide overlay", null, (_, _) => ToggleOverlay());
        menu.Items.Add("Copy PoB code (up to date)", null, (_, _) => CopyPobCode());
        var startup = new Forms.ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = AutoStart.Enabled };
        startup.Click += (_, _) =>
        {
            try { AutoStart.Set(startup.Checked); }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                startup.Checked = AutoStart.Enabled;
                Notice("Couldn't change Start with Windows: " + e.Message);
            }
        };
        menu.Opening += (_, _) =>
        {
            startup.Checked = AutoStart.Enabled; // the installer or Task Manager may have changed it
            _aurasItem.Checked = _settings.AurasOn; // the hotkey or the Auras window may have changed it
        };
        menu.Items.Add(startup);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => { _exiting = true; app.Shutdown(); });
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Information,
            Text = "PoE2 Assistant",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => OpenSettings();

        // Closing a window only closes that window: the app keeps running in the tray (the hidden icons, ^ on the taskbar).
        // Say so once, the first time, so a closed window doesn't look like a closed app.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.UnloadedEvent, new RoutedEventHandler((sender, _) =>
        {
            // Unloaded also fires while the app exits, and (rarely) for a window that stays open: neither is "closed to tray".
            if (sender == _overlay || sender is Window { IsVisible: true } || _exiting || _settings.ToldClosedToTray) return;
            _settings.ToldClosedToTray = true;
            try { _settings.Save(SettingsPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* told this run; maybe again next run */ }
            _tray.ShowBalloonTip(5000, "PoE2 Assistant is still running",
                "It waits in the tray (the ^ hidden icons on the taskbar). Right-click its icon for windows, Start with Windows, or Exit.", Forms.ToolTipIcon.Info);
        }));
    }

    // ---- the played character: typed in Settings, else detected (log level-ups, GGG's "current") ----

    bool IsDetected => string.IsNullOrWhiteSpace(_settings.CharacterName) && _settings.ActiveCharacter is not null;

    void SwitchTo(string name, string how)
    {
        if (string.Equals(name, _settings.DetectedCharacter, StringComparison.OrdinalIgnoreCase)) return;
        _settings.DetectedCharacter = name;
        try { _settings.Save(SettingsPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice("Could not save settings: " + e.Message); }
        ApplyCharacterChange();
        Notice($"Playing {name} ({how})");
    }

    /// <summary>Everything kept per character follows the active one: session, guide, checklist, history, profile, PoB code.</summary>
    void ApplyCharacterChange()
    {
        SaveSession(); // under the previous character's file
        var who = _settings.ActiveCharacter;
        _engine.SwitchCharacter(LocalAdvisor(), SessionTracker.Load(SessionPathFor(who), DateTimeOffset.Now, who), who);
        _engine.CharacterDetected = IsDetected;
        _playedClass = null;
        _characterWatch = new CharacterWatch(); // a switch is not a level-up or a new build
        WatchGuides(); // each character has its own guide folder
        _engine.Checklist = LoadChecklist(); // and its own checklist
        _engine.History = LoadHistory(); // and scan history
        _engine.Profile = _settings.ProfileFor(who); // and build profile
        _sessionWho = who;
        if (_settings.PobFor(who) is { } code) Fire(async () => { if (await LoadPobAsync(code) is { } error) Notice("Saved PoB code: " + error); });
    }

    // ---- Path of Building sync: a build saved in PoB (also after its "Import from website") becomes the current code ----

    void WatchPob()
    {
        _pobWatcher?.Dispose();
        _pobWatcher = null;
        var dir = PobBuildFolder.Default;
        if (!Directory.Exists(dir)) return; // PoB makes it at its first save; tried again when Settings close
        _pobSync ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; // PoB writes in steps: wait until it's quiet
        _pobSync.Tick -= OnPobQuiet;
        _pobSync.Tick += OnPobQuiet;
        _pobWatcher = new FileSystemWatcher(dir, "*.xml") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
        FileSystemEventHandler changed = (_, _) => _overlay.Dispatcher.InvokeAsync(() => { _pobSync.Stop(); _pobSync.Start(); });
        _pobWatcher.Changed += changed;
        _pobWatcher.Created += changed;
        _pobWatcher.Renamed += (s, e) => changed(s, e);
        _pobWatcher.Error += (s, _) => changed(s, null!); // overflowed: a resync picks up whatever was missed
        _pobWatcher.EnableRaisingEvents = true;
    }

    void OnPobQuiet(object? sender, EventArgs e)
    {
        _pobSync!.Stop();
        Fire(async () => { if (await SyncFromPobAsync() is { } msg) Notice(msg); });
    }

    /// <summary>Loads the newest PoB save of the played class when it differs from the current code; null when nothing new.</summary>
    async Task<string?> SyncFromPobAsync()
    {
        // ponytail: matched by class only, so two characters of one class share their newest save; a build-name match if that bites
        // Class unknown (no level-up, build or GGG data yet for this character): someone else's build could be picked, so wait.
        if ((_playedClass ?? _engine.Build?.AscendancyName ?? _engine.Api?.ClassName) is not { } cls) return null;
        var file = await Task.Run(() => PobBuildFolder.Pick(PobBuildFolder.Default, cls)); // parses XML: off the UI thread
        if (file is null) return null;
        string code, fingerprint;
        try { code = PobCode.FromXml(await File.ReadAllTextAsync(file)); fingerprint = PobCode.Decode(code).Fingerprint; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PobCodeException) { return null; } // still being written: the next save retries
        // the same build in another encoding (PoB's own export vs ours) is no news
        if (code == _pobSyncedCode || fingerprint == _engine.Build?.Fingerprint) return null;
        if (await LoadPobAsync(code) is { } error) return $"PoB save {Path.GetFileNameWithoutExtension(file)}: {error}";
        _pobSyncedCode = code; // only once loaded: a failed load is tried again at the next save or scan
        return $"Synced from Path of Building: {Path.GetFileNameWithoutExtension(file)}";
    }

    void CopyPobCode()
    {
        if (_settings.PobFor(_settings.ActiveCharacter) is not { } code) { Notice("No PoB code yet: save the build in Path of Building, or paste a code in Settings"); return; }
        try { Clipboard.SetText(code); Notice("PoB code copied: in PoB, Import/Export Build → Import from code"); }
        catch (System.Runtime.InteropServices.ExternalException e) { Notice("Couldn't copy: " + e.Message); }
    }

    // ---- actions ----

    Task<string?> LoadPobAsync(string code) => LoadPobAsync(code, review: true);

    async Task<string?> LoadPobAsync(string code, bool review)
    {
        try
        {
            var who = _settings.ActiveCharacter; // the tree loads over the network: the character may switch meanwhile
            if (!await _engine.OnPobCodeAsync(code, DateTimeOffset.Now, CancellationToken.None, review)) return "the character changed while it loaded; not saved";
            _settings.SetPob(who, code.Trim());
            _settings.Save(SettingsPath);
            return null;
        }
        catch (Exception e) when (e is PobCodeException or ArgumentException) { return e.Message; }
    }

    void OpenSettings()
    {
        if (_settingsWindow is { IsVisible: true }) { _settingsWindow.Activate(); return; }
        var before = (_settings.ActiveCharacter, _settings.OllamaModel);
        var guideHooks = new GuideHooks(LoadGuideAsync, () => _engine.Guide?.Stages.Select(s => s.Name).ToList() ?? [], OpenGuideFolder);
        var agentHooks = new AgentHooks(url => OllamaModels.ToolCapableAsync(_http, url, CancellationToken.None), TestAgentAsync,
            () => File.Exists(AgentKeyPath), key => SecretStore.Save(key, AgentKeyPath));
        _settingsWindow = new SettingsWindow(_settings, LoadPobAsync, SignInAsync, () =>
        {
            _settings.Save(SettingsPath);
            _apiStopped = null; // new name, client_id or contact: the GGG API may be asked again
            _overlay.SetOpacity(_settings.OverlayOpacity);
            foreach (var w in new Window?[] { _overlay, _auraLayer, _auraLayer.TreeLayer, _dpsWindow }.Concat(_auraLayer.Solos))
                if (w is not null) HideFromCapture(w); // "show in recordings" may have changed
            Themes.Apply(_settings.Theme);
            ApplyOverlayVisibility();
            if (_pobWatcher is null) WatchPob(); // PoB may have made its Builds folder since
            _engine.CharacterDetected = IsDetected; // also the same name, now typed: no longer "(detected)"
            if (_settings.ActiveCharacter != before.ActiveCharacter) ApplyCharacterChange();
            else if (_settings.OllamaModel != before.OllamaModel) _engine.Reconfigure(LocalAdvisor(), _engine.Session, _settings.ActiveCharacter);
            else Fire(ReloadGuideAsync); // the stage pin may have changed
            before = (_settings.ActiveCharacter, _settings.OllamaModel);
            BuildAgent();
            ApplyPlayMode(); // the lighter-AI setting may have changed
            ResolveLog();
            RegisterHotkeys();
            Render();
        }, guideHooks, agentHooks, OpenAuras);
        _settingsWindow.Show();
    }

    async Task OpenReportAsync(bool runClaude)
    {
        if (_analysis is not { IsVisible: true })
        {
            _analysis = new AnalysisWindow(q => _engine.RequestClaudeAsync(q, CancellationToken.None));
            _analysis.Show();
        }
        _analysis.Activate();
        Render();
        if (runClaude && _engine.Snapshot(DateTimeOffset.Now).LastClaude is null) await _analysis.Run(null);
    }

    async Task ReadCharacterPanelAsync()
    {
        try
        {
            var text = await ScreenOcr.CaptureAndReadAsync(_settings.Ocr);
            if (text is null) { Notice("PoE2 window not found (is the game running and not minimised?)"); return; }
            var stats = OcrStatParser.Parse(text);
            if (stats.Count == 0) { Notice($"Open the Character panel (C) and press {Key("Ocr")} again"); return; }
            _engine.OnOcr(stats, DateTimeOffset.Now);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            Notice("Screen reading failed: " + e.Message);
        }
    }

    async Task CheckUpgradeAsync()
    {
        string clip;
        try { clip = Clipboard.GetText(); }
        catch (System.Runtime.InteropServices.ExternalException) { Notice($"Clipboard is busy, press {Key("Upgrade")} again"); return; }
        await _engine.CheckUpgradeAsync(clip, CancellationToken.None);
    }

    async Task<string> SignInAsync()
    {
        if (_settings.GggClientId is not { } clientId) return "Enter the client_id GGG issued you first.";
        if (_settings.Contact is null) return "Enter a contact (email or forum name) first: GGG requires it in every API request.";
        try
        {
            using var loopback = new OAuthLoopback();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var verifier = Pkce.NewVerifier();
            var state = Pkce.NewVerifier();
            var oauth = new GggOAuth(_http, clientId, GggApiClient.UserAgent(clientId, AppVersion, _settings.Contact ?? ""));
            Process.Start(new ProcessStartInfo(oauth.AuthorizeUrl(loopback.RedirectUri, state, Pkce.Challenge(verifier))) { UseShellExecute = true });
            var code = await loopback.WaitForCodeAsync(state, timeout.Token);
            TokenStore.Save(await oauth.ExchangeAsync(code, loopback.RedirectUri, verifier, DateTimeOffset.Now, timeout.Token), TokensPath);
            return $"Signed in. Press {Key("Refresh")} in game to refresh from GGG.";
        }
        catch (OperationCanceledException) { return "Sign-in timed out after 5 minutes."; }
        catch (Exception e) when (e is InvalidOperationException or ApiAuthException or HttpRequestException or System.ComponentModel.Win32Exception)
        {
            return "Sign-in failed: " + e.Message;
        }
    }

    /// <summary>Fetches the character from GGG; returns what happened, for a notice or the Planner's scan.</summary>
    async Task<string> RefreshFromApiAsync()
    {
        var now = DateTimeOffset.Now;
        const string noCharacter = "No character yet: play until you level up once, or type the name in Settings";
        if (_settings.GggClientId is not { } clientId) return "GGG API not set up: add your client_id in Settings";
        if (_settings.Contact is not { } contact) return "Add a contact (email or forum name) in Settings: GGG requires it in every API request";
        if (_apiStopped is { } stopped) return stopped + " (change Settings to try again)";
        if (now < _apiBlockedUntil) return $"API rate-limited, retry in {(_apiBlockedUntil - now).TotalSeconds:0}s";
        var detect = string.IsNullOrWhiteSpace(_settings.CharacterName);
        if (TokenStore.Load(TokensPath) is not { } token) return _settings.ActiveCharacter is null ? noCharacter : "Sign in to GGG in Settings first";
        var api = new GggApiClient(_http, clientId, AppVersion, contact);
        try
        {
            // refreshed first, so an expired token never costs a 4xx (GGG counts each toward its invalid-request limit)
            if (token.ExpiresAt - now < TimeSpan.FromMinutes(5) && token.RefreshToken.Length > 0)
            {
                token = await new GggOAuth(_http, clientId, GggApiClient.UserAgent(clientId, AppVersion, contact)).RefreshAsync(token.RefreshToken, now, CancellationToken.None);
                TokenStore.Save(token, TokensPath);
            }
            // no name typed: GGG says which character is being played ("current" in List Characters)
            if (detect && await api.CurrentCharacterAsync(token.AccessToken, CancellationToken.None) is { } cur && _detector.OnApiCurrent(cur))
                SwitchTo(cur, "GGG says it's the one you play");
            if (_settings.ActiveCharacter is not { } name) return noCharacter;
            var c = await api.GetCharacterAsync(name, token.AccessToken, CancellationToken.None);
            if (!string.Equals(name, _settings.ActiveCharacter, StringComparison.OrdinalIgnoreCase)) return "Character changed while refreshing: try again";
            _engine.OnApiCharacter(c, DateTimeOffset.Now);
            return "Refreshed from GGG";
        }
        catch (RateLimitedException e) { _apiBlockedUntil = now + e.RetryAfter; return e.Message; }
        catch (ApiRequestException e) { _apiStopped = e.Message; return e.Message; }
        catch (ApiAuthException) { TokenStore.Clear(TokensPath); return "Sign in to GGG again (Settings)"; }
        catch (HttpRequestException e) { return "GGG API unavailable: " + e.Message; }
        catch (TaskCanceledException) { return "GGG API timed out"; }
        finally { if (api.NextWait > TimeSpan.Zero && now + api.NextWait > _apiBlockedUntil) _apiBlockedUntil = now + api.NextWait; } // GGG's X-Rate-Limit headers
    }

    // ---- planner (out of game) ----

    void SaveProfile(BuildProfile p)
    {
        _settings.Profiles[AppSettings.ProfileKey(_settings.ActiveCharacter)] = p;
        _settings.Save(SettingsPath);
        _engine.Profile = p;
    }

    /// <summary>Local AI for routine tips; when it is down, a paid AI under the daily cap (settings read per call).</summary>
    IAdvisor LocalAdvisor() => new FallbackAdvisor(new OllamaAdvisor(_ollamaHttp, () => PlayMode.Local(_settings, _play.Playing)),
        PaidAdvisor, _spend, () => _settings.PaidFallbackDailyUsd);

    (IAdvisor Advisor, string Name)? PaidAdvisor() => FallbackAdvisor.ChoosePaid(_settings, _anthropic is not null) switch
    {
        PaidSource.Agent => (new AgentAdvisor(new OpenAiChatModel(_ollamaHttp, _settings.AgentBaseUrl, _settings.AgentModel, SecretStore.Load(AgentKeyPath),
            (_settings.AgentInputUsdPerM!.Value, _settings.AgentOutputUsdPerM!.Value))), _settings.AgentModel),
        PaidSource.Claude => (new AgentAdvisor(new ClaudeChatModel(_anthropic!, Anthropic.Models.Beta.Messages.Effort.Low)), "Claude (low effort)"),
        _ => null,
    };

    readonly SpendLedger _spend = new(Path.Combine(LocalData, "spend.json"));

    SetupWindow? _setupWindow;
    const string OllamaBase = "http://127.0.0.1:11434";
    readonly HttpClient _longHttp = new() { Timeout = Timeout.InfiniteTimeSpan }; // installer and model downloads take minutes

    DpsMeterWindow? _dpsWindow;

    void OpenDpsMeter()
    {
        if (_dpsWindow is { IsVisible: true }) { _dpsWindow.Activate(); return; }
        var dps = new DpsMeterWindow(_settings, new DpsMeterHooks(() => _engine.Build, () => _settings.Save(SettingsPath)));
        dps.SourceInitialized += (_, _) => HideFromCapture(dps);
        _dpsWindow = dps;
        dps.Show();
    }

    void OpenSetup()
    {
        if (_setupWindow is { IsVisible: true }) { _setupWindow.Activate(); return; }
        _setupWindow = new SetupWindow(_settings, new SetupHooks(ProbeSetupAsync, OpenSettings, () => OpenPlanner(), InstallOllamaAsync, PullModelsAsync));
        _setupWindow.Closed += (_, _) =>
        {
            if (_settings.SetupDone) return;
            _settings.SetupDone = true; // finished or skipped: it doesn't open by itself again
            _settings.Save(SettingsPath);
        };
        _setupWindow.Show();
        _setupWindow.Activate();
    }

    async Task<SetupProbe> ProbeSetupAsync()
    {
        if (_tail is null) ResolveLog();
        var models = await OllamaSetup.InstalledAsync(_http, OllamaBase, CancellationToken.None);
        return new SetupProbe(models is not null, models ?? [], _anthropic is not null,
            _settings.GggClientId is not null && TokenStore.Load(TokensPath) is not null, _tail is not null, _engine.Build is not null);
    }

    async Task InstallOllamaAsync(IProgress<string> progress, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Poe2Assistant");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "OllamaSetup.exe");
        progress.Report("Downloading Ollama from ollama.com (over 1 GB, a few minutes)…");
        await Web.DownloadAsync(_longHttp, OllamaSetup.InstallerUrl, file, OllamaSetup.MaxInstallerBytes, ct);
        progress.Report("Checking the installer's signature…");
        if (!await Task.Run(() => OllamaSetup.IsGenuineInstaller(file), ct))
        {
            try { File.Delete(file); } catch (IOException) { }
            throw new InvalidOperationException("The download isn't signed by Ollama Inc. (or Windows couldn't check it), so it was deleted and not run. You can install Ollama from ollama.com yourself.");
        }
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        progress.Report("Ollama's installer is open. When it has finished, press Check again, then Download models.");
    }

    /// <summary>The in-game tips move to the trained PoE2 Coach once it is installed, unless the player chose a model.</summary>
    async Task UseCoachIfInstalledAsync()
    {
        var have = await OllamaSetup.InstalledAsync(_http, OllamaBase, CancellationToken.None);
        if (have is null || OllamaSetup.PreferCoach(_settings.InGameOllamaModel, have, _settings.CoachOffered) is not { } coach) return; // Ollama off: next start
        if (_settingsWindow is { IsVisible: true }) return; // it shows the old model and would save it back: next start
        (_settings.InGameOllamaModel, _settings.CoachOffered) = (coach, true);
        SaveSettings();
        _engine.Reconfigure(LocalAdvisor(), _engine.Session, _settings.ActiveCharacter);
        Notice("In-game tips now use PoE2 Coach (Settings → In-game model to change)");
    }

    async Task PullModelsAsync(IProgress<string> progress, CancellationToken ct)
    {
        var have = await OllamaSetup.InstalledAsync(_http, OllamaBase, ct) ?? throw new InvalidOperationException("Ollama isn't running.");
        foreach (var model in new[] { _settings.OllamaModel, _settings.InGameOllamaModel }.Where(m => m.Length > 0).Distinct())
            if (!OllamaSetup.Has(have, model)) await OllamaSetup.PullAsync(_longHttp, OllamaBase, model, progress, ct);
        progress.Report("Models downloaded.");
    }

    ScanHistory LoadHistory() => ScanHistory.Load(ScanHistory.PathFor(Path.Combine(LocalData, "history"), _settings.ActiveCharacter));

    bool _gameInFront, _dataBusy, _historyErrorShown;
    DateTimeOffset _lastDataScan = DateTimeOffset.Now; // the first data scan comes one interval after start

    /// <summary>
    /// The interval data scan. GGG's developer policy allows reading the screen or the clipboard only once per manual key
    /// press, so a timer never does either: the Character panel is read on Alt+Shift+S and the clipboard on a hotkey,
    /// on Scan, or when you copy an item while collecting.
    /// </summary>
    void IntervalScans()
    {
        var now = DateTimeOffset.Now;
        if (!_dataBusy && ScanSchedule.Due(_lastDataScan, now, TimeSpan.FromMinutes(_settings.DataScanMinutes)))
        {
            (_lastDataScan, _dataBusy) = (now, true);
            Fire(async () => { try { await DataScanAsync(); } finally { _dataBusy = false; } });
        }
    }

    /// <summary>GGG when signed in, then a history entry.</summary>
    async Task DataScanAsync()
    {
        var history = _engine.History; // the character's file before the await: a switch meanwhile skips this sample
        if (_settings.GggClientId is not null && TokenStore.Load(TokensPath) is not null) await RefreshFromApiAsync();
        if (history != _engine.History) return;
        if (_engine.History?.Append(_engine.Sample(DateTimeOffset.Now, "interval")) is { } error && !_historyErrorShown)
        {
            Notice("Couldn't save the scan history: " + error);
            _historyErrorShown = true;
        }
    }

    Checklist LoadChecklist() => Checklist.Load(Checklist.PathFor(Path.Combine(AppData, "checklists"), _settings.ActiveCharacter));

    void OpenPlanner(bool activate = true)
    {
        if (_planner is not { IsVisible: true })
        {
            _planner = new PlannerWindow(_engine, _gear, new PlannerHooks(ScanAsync, () => _settings.PobFor(_settings.ActiveCharacter), SetCollecting,
                text => _engine.CheckUpgradeAsync(text, CancellationToken.None), () => _engine.RequestClaudeAsync(null, CancellationToken.None),
                SaveProfile, () => _engine.AskLocalAsync(DateTimeOffset.Now)));
            _planner.ShowActivated = activate; // opened by itself: don't take the keyboard from what the user is doing
            _planner.Show();
        }
        if (activate) _planner.Activate();
        Render();
    }

    void SetCollecting(bool on)
    {
        _collecting = on;
        _clipSeq = NativeMethods.GetClipboardSequenceNumber(); // only items copied from now on
        Render();
    }

    /// <summary>
    /// While collecting: each item you copy in PoE2 (Ctrl+C) joins the Planner's gear list. One read per copy, and only
    /// a copy made while the game is in front: GGG allows a clipboard read once per manual key press, so copies in other
    /// programs are skipped, never read.
    /// </summary>
    void CollectClipboard()
    {
        if (!_collecting || NativeMethods.GetClipboardSequenceNumber() is var seq && seq == _clipSeq) return;
        if (!_gameInFront) { _clipSeq = seq; return; } // copied elsewhere: not ours to read
        string text;
        try { text = Clipboard.GetText(); }
        catch (System.Runtime.InteropServices.ExternalException) { return; } // busy: try again next second
        _clipSeq = seq;
        if (_gear.Add(text)) Notice($"Collected {_gear.Items[^1].Item.Name} ({_gear.Items.Count} items)");
    }

    /// <summary>The Planner's Scan: every source again, each with one line on how it went.</summary>
    async Task<IReadOnlyList<string>> ScanAsync()
    {
        var lines = new List<string>();
        string? clip = null;
        try { clip = Clipboard.GetText().Trim(); }
        catch (System.Runtime.InteropServices.ExternalException) { }
        // a code just copied from PoB is the freshest; then a newer PoB save; then the saved code again
        if (clip is { Length: > 0 } && clip != _settings.PobFor(_settings.ActiveCharacter) && IsPobCode(clip))
            lines.Add(await LoadPobAsync(clip) is { } e ? "PoB code on the clipboard: " + e : "PoB code: loaded the new export from the clipboard");
        else if (await SyncFromPobAsync() is { } synced) lines.Add(synced);
        else if (_settings.PobFor(_settings.ActiveCharacter) is { } saved) // read after the await: the character may have switched
            lines.Add(await LoadPobAsync(saved) is { } e ? "PoB code: " + e : "PoB code: reloaded the saved code (copy a new export in PoB before Scan to update it)");
        else
            lines.Add("PoB code: none yet. In Path of Building: Import/Export Build → Generate → Copy, then Scan.");

        lines.Add("GGG: " + (_settings.GggClientId is null ? "not set up (needs the client_id GGG issues you)" : await RefreshFromApiAsync()));

        var g = _engine.Guide;
        lines.Add(g is null ? "Guide: none (Settings → Build guide)"
            : g.Source is { } src && src.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? await LoadGuideAsync(src) is { } ge ? $"Guide: couldn't reload {g.Title}: {ge}" : $"Guide: reloaded {g.Title} from its link"
                : $"Guide: {g.Title} (pasted text, nothing to reload)");

        if (_tail is null) ResolveLog();
        PollLog();
        lines.Add(_tail is null ? "Game log: not found (set the PoE2 folder in Settings)"
            : $"Game log: read · level {_engine.Session.Level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} · {_engine.Session.Zone ?? "no zone yet"}");
        lines.Add($"Gear: {_gear.Items.Count} copied items" + (_engine.Api is { } a ? $", {a.Items.Count} equipped from GGG" : ""));
        lines.Add(_engine.Build is null ? "Review: needs a PoB code" : "Review: the local AI reviews the build; its picks and steps land in the checklist");
        return lines;
    }

    static bool IsPobCode(string s)
    {
        try { PobCode.Decode(s); return true; }
        catch (PobCodeException) { return false; }
    }

    public void Dispose()
    {
        foreach (var t in _timers) t.Stop();
        _guideReload?.Stop();
        _guideWatcher?.Dispose();
        _pobSync?.Stop();
        _pobWatcher?.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); } // first, so no ghost icon is left behind
        if (_engine is not null) { SaveSession(); SaveAgentState(); }
        try { _hotkeys?.Dispose(); } catch (Exception) { /* the window's handle is already gone at exit */ }
        _sampler.Dispose();
        _http.Dispose();
        _longHttp.Dispose();
        _ollamaHttp.Dispose();
        _agentToolHttp.Dispose();
    }
}
