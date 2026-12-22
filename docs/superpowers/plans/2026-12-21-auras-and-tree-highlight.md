# Mechanic auras and in-game tree highlight Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** WeakAuras-style auras over the character for PoE2 mechanics (screen, log and build triggers, each toggleable) and a glow on the game's own passive tree at the nodes to take.

**Architecture:** Pure Core pieces (catalogue, engine, pixel analysers, tree fit) with xUnit tests on synthetic frames; thin App pieces (one screen sampler, one click-through aura window hidden from capture, an Auras settings window, Composition wiring).

**Tech Stack:** .NET 8, WPF, `System.Drawing` capture, `Windows.Media.Ocr`, xUnit 2.5; Python 3 (stdlib only) for the catalogue fetch.

**Spec:** `docs/superpowers/specs/2026-12-21-auras-and-tree-highlight-design.md`

## Global Constraints

- Pixels, the game log and `GetCursorPos` only: no input to the game, no memory or network reading, no game-file changes.
- Never a glow on the wrong node: no confident fit → draw nothing on the tree.
- No endless animation: glow static; pulse 3 times on start / next-node change (reuse `Auras.Halo`); countdown sweep only while its timer runs; nothing animates with `SystemParameters.ClientAreaAnimation` off.
- Screen reads only while PoE2 is in front and at least one enabled aura needs the screen; one capture per tick shared by all analysers; default 4 reads/s (setting 1–10).
- A screen reading older than 2 s counts as unknown.
- Our windows (overlay, aura layer, DPS meter) use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE = 0x11)` unless Settings "Show the overlay in recordings" is on.
- Screen auras default off and show "not verified" until tuned; log and build auras default on.
- Overhead group default centre 50% across, 38% down the game window; at most 8 tiles, order Danger > Warning > Info, overflow shown as "+N".
- Fade in 150 ms, fade out 250 ms. Master hotkey default `Alt+Shift+W` (hotkey name `"Auras"`).
- Ascendancy picks are not glowed on the tree (first version); the tree aura says "ascendancy picks: see the Planner".
- Build stays warning-free (`verify.ps1` builds with `-warnaserror`). No commits unless the owner asks (owner rule).

## Review Focus

1. Game window resized / moved / minimised mid-session → aura layer follows the window rect each tick, hides when minimised (test: `AuraLayout_FollowsRect` on the pure placement helper in Task 4).
2. Character switch or a new PoB code while the tree is open → the fit uses the new allocated set at the next frame; no glow from the old build (test in Task 7: `Fit_ReturnsNull_WhenAllocatedSetDoesNotMatchScreen`).
3. Two monitors / game not on the primary monitor (negative or offset coordinates) → capture and placement use the game rect as given (test in Task 6: `Region_ToPixels_HandlesNegativeOrigin`).
4. Settings file from an older version without aura keys → defaults fill in, `Auras` hotkey merged (test in Task 1: `Load_OldSettings_AddsAuraDefaults`).
5. A catalogue mechanic marked trackable that the engine has no trigger for → caught by a test, not silently never shown (Task 2: `EveryTrackableMechanic_HasATrigger`).

---

### Task 1: Catalogue, aura settings, hotkey

**Files:**
- Create: `src/Poe2Assistant.Core/Auras/Mechanic.cs`, `src/Poe2Assistant.Core/Auras/MechanicCatalog.cs`, `src/Poe2Assistant.Core/Auras/mechanics.json` (embedded resource; first version hand-written with the engine's trigger ids below, replaced by Task 3's output)
- Modify: `src/Poe2Assistant.Core/Poe2Assistant.Core.csproj` (EmbeddedResource), `src/Poe2Assistant.Core/Settings/AppSettings.cs`
- Test: `tests/Poe2Assistant.Tests/AuraCatalogTests.cs`

**Interfaces:**
- Produces (namespace `Poe2Assistant.Core.Auras`):
  - `enum AuraSource { Screen, Log, Build, None }`, `enum AuraSeverity { Info, Warning, Danger }`
  - `sealed record Mechanic(string Id, string Name, string Category, AuraSource Source, string Summary, bool DefaultOn, string? Untrackable = null, string? Icon = null)` — `Icon` is a poe2wiki file name (e.g. `"Ignited status icon.png"`), `Untrackable` the reason when `Source == None`.
  - `static class MechanicCatalog { IReadOnlyList<Mechanic> Load(Stream json); IReadOnlyList<Mechanic> Default { get; } }` (Default reads the embedded `mechanics.json` once)
  - `ScreenLayout` record (namespace `Poe2Assistant.Core.Auras`): `OcrRegion LifeGlobe, ManaGlobe, Flasks, BuffBar, TreeHeader` with `static ScreenLayout Default4K` (guesses: LifeGlobe `(0.0,0.80,0.09,0.20)`, ManaGlobe `(0.91,0.80,0.09,0.20)`, Flasks `(0.10,0.90,0.12,0.10)`, BuffBar `(0.0,0.0,0.45,0.08)`, TreeHeader `(0.35,0.0,0.30,0.06)`), commented `// ponytail: 4K guesses, unverified until the owner's screenshots`.
  - `AppSettings` additions: `bool AurasOn = true`, `Dictionary<string,bool> AuraOverrides = []`, `int AuraReadsPerSecond = 4`, `double AuraLowPct = 35`, `double AuraScale = 1.0`, `double AuraX = 0.5`, `double AuraY = 0.38`, `bool OverlayInRecordings = false`, `ScreenLayout AuraLayout = ScreenLayout.Default4K`, hotkey `["Auras"] = "Alt+Shift+W"`, and `bool IsAuraOn(Mechanic m)` (override wins, else `m.DefaultOn`).

- [x] **Step 1: Write the failing tests** — `Load_ParsesMechanic` (JSON with one entry → all fields), `Default_HasUniqueIds_AndUntrackableHaveReason` (ids unique; `Source==None` ⇒ `Untrackable` non-empty; `Source==Screen` ⇒ `DefaultOn==false`), `IsAuraOn_OverrideWins`, `Load_OldSettings_AddsAuraDefaults` (settings JSON without aura keys → `AurasOn` true, `Hotkeys["Auras"] == "Alt+Shift+W"`).
- [x] **Step 2: Run** `dotnet test tests/Poe2Assistant.Tests --filter AuraCatalogTests` → FAIL (types missing).
- [x] **Step 3: Implement** the records, loader (`System.Text.Json`, enums as strings, camelCase), settings and the seed `mechanics.json` holding exactly the trigger ids of Task 2 plus three `None` examples.
- [x] **Step 4: Run** the filter → PASS; then `./verify.ps1` → 0 warnings, all pass.

### Task 2: AuraEngine and engine facts

**Files:**
- Create: `src/Poe2Assistant.Core/Auras/AuraEngine.cs`, `src/Poe2Assistant.Core/Auras/AuraInputs.cs`
- Modify: `src/Poe2Assistant.Core/AssistantEngine.cs` (add `AuraFacts`), `src/Poe2Assistant.Core/Session/SessionTracker.cs` (expose `ZoneSince`, last level-up and last whisper times if missing), `src/Poe2Assistant.Core/OverlayState.cs` (`TrackerNode` gains `int? Id = null`; `AssistantEngine.Tracker` fills it)
- Test: `tests/Poe2Assistant.Tests/AuraEngineTests.cs`

**Interfaces:**
- Consumes: Task 1 `Mechanic`, `AuraSource`, `AuraSeverity`; existing `FightReading`.
- Produces:
  - `sealed record SessionFacts(string? Zone, DateTimeOffset? ZoneSince, int Deaths, DateTimeOffset? LastDeath, int? Level, DateTimeOffset? LastLevelUp, string? WhisperFrom, DateTimeOffset? LastWhisper)`
  - `sealed record BuildFacts(IReadOnlyDictionary<string,double> ResistGaps, int UnspentPoints, string? NextStep, string? NextTalent)` — gaps are negative numbers below cap keyed `"Fire"`, `"Cold"`, `"Lightning"`, `"Chaos"`.
  - `sealed record ScreenFacts(DateTimeOffset At, double? LifePct, double? ManaPct, double? EsPct, IReadOnlyList<double?> Flasks, IReadOnlyDictionary<string,double?> Buffs, FightReading? Boss)` — `Buffs` key = mechanic id, value = remaining fraction 0..1 or null when shown without a duration bar.
  - `sealed record AuraInputs(DateTimeOffset Now, SessionFacts Session, BuildFacts Build, ScreenFacts? Screen, double LowPct)`
  - `sealed record ActiveAura(string Id, string Label, string? Icon, AuraSeverity Severity, double? Progress, string? Value, bool JustStarted)` — `Progress` 0..1 drives the sweep, `Value` the number shown (e.g. `"12s"`, `"3"`, `"-7%"`).
  - `sealed record AuraFrame(IReadOnlyList<ActiveAura> Shown, int Overflow)`
  - `sealed class AuraEngine(IReadOnlyList<Mechanic> catalog) { const int MaxTiles = 8; AuraFrame Evaluate(AuraInputs input, Func<Mechanic,bool> isOn, bool masterOn); static IReadOnlySet<string> TriggerIds { get; } }`
  - `AssistantEngine.AuraFacts(DateTimeOffset now) => (SessionFacts, BuildFacts)`.
- Trigger ids (the seed catalogue uses exactly these): Screen — `life-low`, `mana-low`, `es-low` (Danger/Warning/Warning, below `LowPct`), `flask-ready` (Info, any flask ≥ 0.99), `flask-empty` (Warning, any flask < 0.05), buff ids `ignited`, `chilled`, `frozen`, `shocked`, `electrocuted`, `bleeding`, `poisoned`, `cursed` (Danger for frozen/electrocuted, else Warning), `power-charges`, `frenzy-charges`, `endurance-charges` (Info), `boss` (Info, Progress = boss %/100, Value = time-to-kill or %); Log — `zone-timer` (Info, Value mm:ss since `ZoneSince`), `level-up` (Info, 10 s after `LastLevelUp`), `deaths` (Warning, 30 s after a death, Value = count), `whisper` (Info, 15 s, Label = sender); Build — `resist-gap` (Warning, Value = worst gap), `unspent-points` (Info, Value = count), `guide-step`, `next-talent` (Info, Label = text).

- [x] **Step 1: Write the failing tests** — `MasterOff_ShowsNothing`; `ToggledOff_NotShown`; `LifeBelowLowPct_ShowsDangerLifeLow`; `StaleScreen_ScreenAurasOff` (Screen.At = Now − 2.5 s ⇒ no screen auras, log/build still shown); `MoreThanEight_CapsAndCountsOverflow_DangerFirst` (10 active ⇒ 8 shown, Overflow 2, all Danger first); `JustStarted_TrueOnlyOnFirstEvaluation`; `ZoneTimer_FormatsMinutesSeconds` (ZoneSince = Now − 125 s ⇒ `"2:05"`); `EveryTrackableMechanic_HasATrigger` (every `MechanicCatalog.Default` entry with Source ≠ None has `Id ∈ AuraEngine.TriggerIds`); `AuraFacts_ReportsUnspentPoints` (unspent = the build's point total when PoB gives it, else `Level - 1`, minus allocated non-ascendancy nodes; never below 0).
- [x] **Step 2: Run** `--filter AuraEngineTests` → FAIL.
- [x] **Step 3: Implement.** `JustStarted` from a `HashSet<string>` of ids shown last call. Sort by severity desc, then catalogue order.
- [x] **Step 4: Run** filter → PASS; `./verify.ps1` → PASS.

### Task 3: Mechanics catalogue from the wiki

**Files:**
- Create: `training/fetch_mechanics.py` (stdlib only: `urllib`, `json`), output reviewed into `src/Poe2Assistant.Core/Auras/mechanics.json`
- Test: Task 1/2 tests re-run against the new JSON

**Interfaces:**
- Consumes: Task 2 trigger ids.
- Produces: `mechanics.json` — every member of poe2wiki.net `Category:Game mechanics` (MediaWiki API `list=categorymembers`, `cmlimit=500`, follow `continue`; intro via `prop=extracts&exintro&explaintext`, 2 s pause per request, User-Agent `Poe2Assistant-catalog/1.0` with no personal data). Each page becomes a `Mechanic`: pages whose title maps to a trigger id (table in the script: e.g. `"Ignite"→ignited`, `"Freeze"→frozen`, `"Energy shield"→es-low`, `"Flask"→flask-ready`, `"Power charge"→power-charges`, `"Passive skill"→unspent-points`, `"Resistance"→resist-gap`, `"Death"→deaths`) take that id's source and defaults; all others get `Source None` with a one-line reason from a small rule list ("on enemies, not on screen", "no screen or log signal", "item or crafting mechanic"). Trigger entries absent from the wiki are still emitted (so the engine test holds).

- [x] **Step 1:** Run `python -I -X utf8 training/fetch_mechanics.py src/Poe2Assistant.Core/Auras/mechanics.json` (network read only; write the raw page list to the scratchpad too).
- [x] **Step 2:** Review the output by hand: every trigger id present once, summaries one sentence, no wiki markup. Fix mapping table and re-run if not.
- [x] **Step 3:** `./verify.ps1` → PASS (Task 1 and 2 tests now run on the real catalogue).

### Task 4: Aura layer window (display, toggles, hidden from capture)

**Files:**
- Create: `src/Poe2Assistant.App/AuraLayerWindow.xaml(.cs)`, `src/Poe2Assistant.Core/Auras/AuraPlacement.cs`
- Modify: `src/Poe2Assistant.App/Auras.cs` (add `AuraTile`), `src/Poe2Assistant.App/Win32/NativeMethods.cs` (add `ExcludeFromCapture(nint hwnd, bool on)` via `SetWindowDisplayAffinity`, and public `GetCursorPos`), `src/Poe2Assistant.App/OverlayWindow.xaml.cs`, `src/Poe2Assistant.App/DpsMeterWindow.xaml.cs` (apply exclusion on `SourceInitialized`), `src/Poe2Assistant.App/Composition.cs` (create layer, 250 ms tick, `"Auras"` hotkey toggles `AurasOn` and saves, tray item "Auras on/off")
- Test: `tests/Poe2Assistant.Tests/AuraPlacementTests.cs`

**Interfaces:**
- Consumes: Task 2 `AuraEngine`, `AuraFrame`, `ActiveAura`, `AssistantEngine.AuraFacts`.
- Produces:
  - `static class AuraPlacement { (double Left, double Top) GroupOrigin((int L, int T, int R, int B) game, double x, double y, double groupWidth, double dpiScale); }` (Core, pure)
  - `AuraLayerWindow : Window { void Follow((int L,int T,int R,int B)? game); void Render(AuraFrame frame, double scale); void RenderTree(IReadOnlyList<TreeGlow> glows); }` (`TreeGlow` from Task 7; until Task 7 lands, `RenderTree` is added in Task 8)
  - `Auras.AuraTile(ActiveAura a, double size) : UIElement` — rounded square, border colour by severity (Info `AiBlue`, Warning amber `#E8A33D`, Danger red `#E5534B`), static `DropShadowEffect` glow, glyph or cached icon, `Value` text, sweep = `Path` with `ArcSegment` covering `1 − Progress` in 40% black.
- Window: `AllowsTransparency`, `WindowStyle=None`, `Topmost`, `ShowInTaskbar=False`, click-through via `NativeMethods.SetClickThrough`, sized to the game rect each tick; hidden when the game is not in front/minimised or `AurasOn` false. Move mode: while the overlay's `Interactive` is on, the layer is draggable and saves `AuraX/AuraY` as fractions.

- [x] **Step 1: Write the failing tests** — `GroupOrigin_CentresAt38Percent` (game (0,0,3840,2160), x .5, y .38, width 400, dpi 1 ⇒ (1720, 820.8)), `AuraLayout_FollowsRect` (game moved by (100,50) ⇒ origin shifts by (100,50)), `GroupOrigin_HandlesDpiScale` (dpi 1.5 ⇒ coordinates divided by 1.5).
- [x] **Step 2: Run** → FAIL. **Step 3: Implement** placement, tile, window, native calls, Composition wiring. **Step 4:** `./verify.ps1` → PASS; launch the app with no game running: layer hidden, no exceptions.

### Task 5: Auras settings window

**Files:**
- Create: `src/Poe2Assistant.App/AurasWindow.xaml(.cs)`
- Modify: `src/Poe2Assistant.App/Composition.cs` (tray "Auras…"), `src/Poe2Assistant.App/SettingsWindow.xaml(.cs)` (button "Auras…", "Show the overlay in recordings" checkbox)
- Test: `tests/Poe2Assistant.Tests/AuraCatalogTests.cs` (`Filter_MatchesNameAndSummary_CaseInsensitive`, `Filter_PutsUntrackableLast`)

**Interfaces:**
- Consumes: Task 1 catalogue and settings.
- Produces: `MechanicCatalog.Filter(IEnumerable<Mechanic> all, string query) : IEnumerable<IGrouping<string,Mechanic>>` (trackable grouped by `Category`, `None` entries in a last group `"Can't be tracked"` with their reason).
- Window: master switch, reads/s (1–10), low % (10–90), size (0.6–2.0), search box, per-category checkboxes (screen ones labelled "not verified"), the can't-be-tracked list read-only; changes save immediately; keyboard reachable, every control has `AutomationProperties.Name`.

- [x] **Step 1:** failing filter tests → **Step 2:** FAIL → **Step 3:** implement filter + window → **Step 4:** `./verify.ps1` PASS.

### Task 6: Screen sampler and analysers

**Files:**
- Create: `src/Poe2Assistant.Core/Auras/Screen/Frame.cs`, `Globe.cs`, `FlaskBar.cs`, `BuffBar.cs`, `src/Poe2Assistant.App/GameFrameSampler.cs`, `src/Poe2Assistant.App/AuraIcons.cs`
- Modify: `src/Poe2Assistant.App/Composition.cs` (sampler feeds `ScreenFacts` and the existing `FightMeter` via `BossBar.Measure` on `BossBarRegion`), `src/Poe2Assistant.App/DpsMeterWindow.xaml.cs` (show the live `FightReading` from the shared sampler; today nothing in the app calls `BossBar.Measure`)
- Test: `tests/Poe2Assistant.Tests/ScreenAnalyserTests.cs`

**Interfaces:**
- Consumes: Task 1 `ScreenLayout`, Task 2 `ScreenFacts`, existing `OcrRegion`, `BossBar`, `FightMeter`.
- Produces:
  - `sealed record Frame(byte[] Bgra, int Width, int Height, int Stride) { Frame Crop(OcrRegion r); }`
  - `static class Globe { double? FillPct(Frame region, Func<byte,byte,byte,bool> liquid); }` — predicates `Globe.Red` (life), `Globe.Blue` (mana); fill = height of the topmost row (scanning the middle third of columns) whose liquid share ≥ 30%, as % of region height; null when < 2% of the region is liquid colour.
  - `static class FlaskBar { IReadOnlyList<double?> Fills(Frame region, int slots = 5); }` — each slot's charge fill by the same vertical scan on bright pixels.
  - `static class BuffBar { IReadOnlyDictionary<string,double?> Match(Frame region, IReadOnlyDictionary<string,float[]> templates, double minScore = 0.8); }` — slot = region height, step one slot, 16×16 grey, normalised cross-correlation; duration = bright share of the 3-px strip under the slot.
  - `sealed class GameFrameSampler { Frame? Capture((int L,int T,int R,int B) game); }` (one `CopyFromScreen` into a reused `Bitmap`, `LockBits` copy to a reused buffer).
  - `AuraIcons`: downloads `https://www.poe2wiki.net/wiki/Special:FilePath/<Icon>` once into `%LOCALAPPDATA%\Poe2Assistant\icons\`, returns templates for `BuffBar` and `BitmapImage`s for tiles; failures leave the glyph.
- Sampler runs on a background `PeriodicTimer` at `AuraReadsPerSecond`, only when the game is foreground and a screen aura, the DPS meter or the tree aura needs it; results marshalled to the UI with `Dispatcher.InvokeAsync`.

- [x] **Step 1: Write the failing tests** (synthetic frames built in the test): `Globe_HalfFilledRed_Returns50` (±3), `Globe_DarkFrame_ReturnsNull`, `FlaskBar_ThreeOfFiveFull`, `BuffBar_FindsTemplateAtSlot2_WithDuration60` (60% bright strip ⇒ `0.6 ± 0.05`), `BuffBar_NoMatchBelowScore`, `Region_ToPixels_HandlesNegativeOrigin` (`OcrRegion(0.5,0.5,0.1,0.1).ToPixels(-3840,0,3840,2160)` ⇒ `(-1920,1080,384,216)`).
- [x] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4:** `./verify.ps1` PASS. **Step 5: Measure** the sampler at 4/s for 60 s on the desktop at 4K (`Process.TotalProcessorTime`); record the numbers in the report; must be < 3% of one core.

### Task 7: Tree registration (B1 fit, B2 hover)

**Files:**
- Create: `src/Poe2Assistant.Core/Tree/TreeRegistration.cs`, `src/Poe2Assistant.Core/Tree/NodeSpots.cs`
- Test: `tests/Poe2Assistant.Tests/TreeRegistrationTests.cs`

**Interfaces:**
- Consumes: `PassiveTree` / `PassiveNode.Pos`, Task 6 `Frame`.
- Produces:
  - `static class NodeSpots { IReadOnlyList<(double X, double Y, double R)> Find(Frame f, Func<byte,byte,byte,bool> bright, int minR, int maxR); }` — 4-connected components of bright pixels, kept when fill ratio ≥ 0.6 and bounding-box aspect ≤ 1.3.
  - `sealed record TreeFit(double Scale, double Dx, double Dy, int Inliers, double Rms) { (double X, double Y) ToScreen((double X, double Y) tree); }`
  - `static class TreeRegistration { TreeFit? Fit(IReadOnlyList<(double X,double Y)> spots, IReadOnlyList<(double X,double Y)> allocated, TreeFit? previous = null, double tolPx = 6, int minInliers = 6); TreeFit? FromHovers(((double X,double Y) Tree, (double X,double Y) Screen) a, ((double X,double Y) Tree, (double X,double Y) Screen) b); TreeFit Reanchor(TreeFit fit, (double X,double Y) tree, (double X,double Y) screen); bool Confirms(TreeFit fit, (double X,double Y) tree, (double X,double Y) screen, double tolPx = 12); }`
  - `sealed record TreeGlow(double X, double Y, double Radius, bool Guide, int? Order, bool Next)` (screen px).
- Fit algorithm: screen = Scale·tree + (Dx,Dy), no rotation. With `previous`, first try scales previous·[0.97..1.03] (7 steps) with translations from pairing each of the 40 largest spots with each allocated node whose previous prediction lies within 400 px of it; if that fails, sweep 40 geometric scales in [0.02, 0.6] px/unit over all pairs of the 40 largest spots × allocated nodes. Each hypothesis (scale, spot ↔ node) fixes the translation; score = allocated nodes with a spot within `tolPx` of their prediction (spot lookup through a 16-px grid hash). Accept the best when `Inliers ≥ max(minInliers, 30% of the allocated nodes predicted on screen)`; refine scale and translation by least squares on inliers; `Rms` from residuals; else null. `FromHovers` requires the two screen points ≥ 200 px apart.

- [x] **Step 1: Write the failing tests** — `Fit_RecoversKnownTransform_Within2px` (80 allocated positions from the repo's tree fixture at scale 0.17, offset (1500,900), jitter ±1 px); `Fit_Tolerates30PercentStraySpots`; `Fit_ReturnsNull_WithTooFewSpots`; `Fit_ReturnsNull_WhenAllocatedSetDoesNotMatchScreen` (spots from build A, allocated from a disjoint build B); `Fit_UsesPrevious_ForSmallPan`; `FromHovers_TwoPoints_GivesExactFit`; `FromHovers_TooClose_ReturnsNull`; `Reanchor_MovesTranslationOnly`; `NodeSpots_FindsDrawnDiscs_IgnoresLines`; `Fit_IsFastEnough` (120 allocated × 300 spots, no previous, < 150 ms).
- [x] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4:** `./verify.ps1` PASS.

### Task 8: Tree highlight in the app

**Files:**
- Create: `src/Poe2Assistant.App/TreeWatcher.cs`
- Modify: `src/Poe2Assistant.App/Composition.cs`, `src/Poe2Assistant.App/AuraLayerWindow.xaml.cs` (`RenderTree`: soft ring + radial warm glow `#FFD38A` at 35% inside, green guide / blue AI stroke, order badge, `Halo` pulse on next-node change), `src/Poe2Assistant.Core/Auras/mechanics.json` (`tree-highlight`, Source Screen, default off) and `AuraEngine.TriggerIds`
- Test: `tests/Poe2Assistant.Tests/TreeRegistrationTests.cs` (`Glows_SkipAscendancyAndUnknownIds`, `Glows_NextIsFirstGuidePick`)

**Interfaces:**
- Consumes: Task 6 sampler and `Frame`, Task 7 registration and `TreeGlow`, Task 2 `TrackerNode.Id`, `ScreenOcr.CaptureAndReadAsync`, `NativeMethods.GetCursorPos`.
- Produces: `static class TreeGlows { IReadOnlyList<TreeGlow> For(TalentTracker tracker, PassiveTree tree, TreeFit fit, double baseRadiusPx = 26); }` (Core, in `TreeRegistration.cs`; radius × kind: small 1, notable 1.4, keystone 1.8, × fit scale / 0.17).
- `TreeWatcher`: once a second OCR `AuraLayout.TreeHeader`; open when the text contains `"passive"` (case-insensitive). While open, per sampler frame: spots → `Fit(previous)`; hover: when the cursor has rested 300 ms, OCR a 900×300 px box starting 20 px right of and 20 px above the cursor (to its left if it would leave the window), first line = node name; candidates = tree nodes with that name, pick the nearest to the cursor under the current fit; `Confirms` ⇒ keep, else `Reanchor`; with no fit, keep the last two hovers ≥ 200 px apart and use `FromHovers`. A hover-made fit is dropped when the next frame's spots disagree (`Fit` with it as `previous` returns null). No fit ⇒ `RenderTree([])`.

- [x] **Step 1:** failing glow tests → **Step 2:** FAIL → **Step 3:** implement → **Step 4:** `./verify.ps1` PASS.

### Task 9: PoE2 Coach — finish, score, ship to Ollama

**Files:** none in the repo unless the scores call for a dataset change (then a proposal for `training/make_dataset.py`, not a new run).

- [x] **Step 1:** Wait for `train.py` to print `saved ...\run1\merged`.
- [x] **Step 2:** Score: `venv\Scripts\python -X utf8 <repo>\training\eval.py data\eval.jsonl hf run1\merged` and the same for `base\Qwen3-4B-Instruct-2507`; keep both outputs.
- [x] **Step 3:** GGUF: `llama.cpp\convert_hf_to_gguf.py run1\merged --outtype f16 --outfile gguf\poe2-coach-f16.gguf`, then `llama-quantize gguf\poe2-coach-f16.gguf gguf\poe2-coach-q4_k_m.gguf Q4_K_M`.
- [x] **Step 4:** Ollama: copy `training\Modelfile` next to the Q4 file, `ollama create poe2-coach -f Modelfile`, then ask `poe2-coach` one held-out math and one fact question and compare with the expected answers.
- [x] **Step 5:** Report math right % and fact recall % for base vs fine-tune; where the fine-tune is weak, propose the dataset change (not run without the owner's go-ahead).

### Task 11: Reference screenshots for tuning (owner request 2026-12-21: "Allow it to take pictures on start of play to act as a reference for development on next run")

**Files:**
- Create: `src/Poe2Assistant.Core/Auras/ReferenceShots.cs` (pure: when to take a shot, file names, pruning), `src/Poe2Assistant.App/ReferenceCapture.cs` (saves PNGs from the Task 6 sampler's `Frame`)
- Modify: `src/Poe2Assistant.Core/Settings/AppSettings.cs` (`bool ReferenceShots = true`, hotkey `["Reference"] = "Alt+Shift+P"`), `src/Poe2Assistant.App/Composition.cs` (start-of-play prompt, hotkey), `src/Poe2Assistant.App/SettingsWindow.xaml(.cs)` (checkbox "Ask for reference screenshots at the start of play (saved locally, may include chat)" and "Open folder" button)
- Test: `tests/Poe2Assistant.Tests/ReferenceShotsTests.cs`

**GGG policy (verified 2026-12-21, pathofexile.com/developer/docs, "API Policies and Third-Party Requirements"):** "Reading from the screen or clipboard may only be performed once per manual key press." So no shot is ever taken automatically. At the start of play the app *asks*; each press of the hotkey takes exactly one capture.

**Interfaces:**
- Consumes: Task 6 `Frame`, `GameFrameSampler`; `ZoneEntered` log event; the overlay notice / aura tile.
- Produces: `enum ShotKind { Play, Buffs, Boss, TreeNear, TreeMid, TreeFar, Tooltip, Extra }`; `sealed class ReferenceShots(string root) { ShotKind? NextWanted { get; } string Prompt(); ShotKind Take(DateTimeOffset now); string PathFor(ShotKind kind, DateTimeOffset now, int width, int height); IReadOnlyList<string> Prune(IEnumerable<string> existing, int keep = 40); }` — a checklist in the order above (Play: normal play; Buffs: with buffs and flasks showing; Boss: boss bar visible; TreeNear/Mid/Far: passive tree at three zooms; Tooltip: tree with a node tooltip open). `Take` returns the next wanted kind and ticks it, or `Extra` once all are done; completed kinds persist in `<root>\checklist.json` across runs. `Prompt()` = `"Reference shots: press Alt+Shift+P for <what NextWanted needs> (n of 7)"`, or null when done. Path `<root>\yyyy-MM-dd\<kind>-HHmmss-<w>x<h>.png`, root `%LOCALAPPDATA%\Poe2Assistant\reference`.
- At the first `ZoneEntered` with the game in front (start of play) and while `NextWanted` is not null and the setting is on, show the prompt as an Info aura tile and overlay notice. On the hotkey: one `GameFrameSampler.Capture`, PNG save off the UI thread, then copy the last 300 lines of Client.txt to `<kind>-HHmmss.log` beside it (log reading is allowed and the player knows); a failed save is one notice, never a crash.

- [x] **Step 1: Write the failing tests** — `Take_FollowsChecklistOrder_ThenExtra`, `Checklist_PersistsAcrossInstances`, `Prompt_NamesWhatIsNeeded_AndCount`, `Prompt_NullWhenDone`, `PathFor_UsesDateFolderAndSize` (2026-12-21 14:03:09, Play, 3840×2160 ⇒ `...\2026-12-21\play-140309-3840x2160.png`), `Prune_KeepsNewest40`.
- [x] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4:** `./verify.ps1` PASS.

### Task 10: Docs and final check

- [x] Update the main spec's DPS-meter section (the live reading now comes from the shared sampler) and `installer/after-install.txt` (Alt+Shift+W, the Auras window, "not verified" screen auras, overlay hidden from recordings by default).
- [x] `./verify.ps1` → PASS; `gfy edits` and report changed symbols and affected callers.
