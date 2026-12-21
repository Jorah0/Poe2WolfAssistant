# PoE2 Assistant Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Windows companion app for Path of Exile 2: a top-left click-through overlay with live stats, fixed-rule and
AI next steps, AI-ranked passive picks and a full build report. It reads only the game log, PoB codes, GGG's OAuth API
and OCR of the screen.

**Architecture:** All logic lives in `Poe2Assistant.Core`, which has no UI. That covers the parsers, the tree frontier,
`StatBoard`, the rules, the advisors and the GGG client. Its one entry point is `AssistantEngine`: it takes inputs and
returns an `OverlayState`. `Poe2Assistant.App` (WPF) only feeds the engine (log tail, hotkeys, clipboard, OCR capture,
OAuth browser loopback) and draws the `OverlayState`.

**Tech Stack:** .NET 8 (SDK 8.0.301), WPF, xUnit, `System.Text.Json`, `ZLibStream`, the `Anthropic` NuGet package
(beta messages endpoint), Ollama HTTP API, `Windows.Media.Ocr` (TFM `net8.0-windows10.0.19041.0`),
`System.Security.Cryptography.ProtectedData`.

**Spec:** `docs/superpowers/specs/2026-12-20-poe2-assistant-design.md`

## Global Constraints

- Nothing ever sends input to the game, reads its memory, touches the network traffic between game and server, or
  writes into the game folder. The app reads `Client.txt` (opened with `FileShare.ReadWrite`) and the screen, and
  nothing else of the game's.
- The overlay window is `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` in play mode. It
  never takes focus.
- Hotkeys: Alt+Shift+O toggles interactive mode, Alt+Shift+H hides, Alt+Shift+S runs OCR, Alt+Shift+A opens the full
  report, Alt+Shift+R refreshes from the API, Alt+Shift+U runs the upgrade check.
- Local tier: `http://127.0.0.1:11434/api/chat`, model `gemma3:12b` (setting), `stream:false`, `keep_alive:"5m"`,
  `format` = the advice JSON schema. At most one call per 2 minutes, and never two at once.
- Claude tier runs only on Alt+Shift+A or "Ask Claude". It uses `claude-opus-5-5` with adaptive thinking (no `Thinking`
  field or `ThinkingConfigAdaptive`; never a budget, never disabled), effort `high`, and streaming.
  - Web search `web_search_20260318` with allowed domains `poe2wiki.net`, `pathofexile.com`, `poe2db.tw`, `poe.ninja`,
    `maxroll.gg` and `mobalytics.gg`, `max_uses` 5.
  - `fallbacks: "default"` with beta `server-side-fallback-2026-07-01`, and cache control on the system block.
  - Credentials come from the SDK default chain (`new AnthropicClient()`).
- Advice JSON schema: `summary` string, `nodePicks[{nodeId:int, why:string, pointCost:int}]`, `nextSteps[string]`,
  `gearPriorities[string]`. Node ids not in the frontier are dropped.
- Claude price table (USD per million tokens) for `claude-opus-5-5`: input 4.00, output 20.00, cache read 0.20, cache
  write (5 min) 5.00. Web search costs 10.00 per 1,000 searches.
- GGG OAuth:
  - Authorize at `https://www.pathofexile.com/oauth/authorize`; tokens from `https://www.pathofexile.com/oauth/token`.
  - Public client with PKCE S256; scope `account:profile account:characters`; redirect
    `http://127.0.0.1:<port>/callback`.
  - API call: `GET https://api.pathofexile.com/character/poe2/{name}`.
  - User-Agent: `OAuth {clientId}/{appVersion} (contact: {contact})`. Contact comes from settings and is never
    hard-coded.
  - B stays dormant until `GggClientId` is set.
- Conflict rule:
  - For defences and resistances, an OCR reading in the current build epoch wins. Otherwise the newest reading in the
    current epoch wins, and if the epoch has none, the newest reading overall.
  - DPS always comes from PoB.
  - A conflict is flagged only between two readings in the same epoch, when they differ by more than 5% (resistances:
    more than 2 points).
  - A new epoch starts with a PoB code or API refresh whose fingerprint differs, or with a level-up.
- Stale PoB: log level ≥ PoB level + 3, or API passives ≠ PoB passives, shows "PoB out of date".
- Storage:
  - `%APPDATA%\Poe2Assistant\settings.json`.
  - `%APPDATA%\Poe2Assistant\tokens.bin` (DPAPI CurrentUser).
  - `%LOCALAPPDATA%\Poe2Assistant\tree\{version}.json` plus `.etag`.
  - `%LOCALAPPDATA%\Poe2Assistant\sessions\{yyyy-MM-dd}.json`.
- First target client: English, 3840x2160, default UI scale. OCR regions are fractions of the game window.
- Verify command: `pwsh -File verify.ps1`. It runs `dotnet build Poe2Assistant.sln -warnaserror` and then
  `dotnet test Poe2Assistant.sln --no-build`.
- No commits or pushes unless the owner asks. The owner's global rule: before any push, code-sign the built exe.

## Review Focus

1. **A PoB code pasted with spaces or line breaks, or a pobb.in/pastebin link pasted instead of the code.** Whitespace
   is stripped. A link gets the error "Paste the export code itself, not a link". Test in Task 2.
2. **A `Client.txt` of hundreds of MB at startup, or one that was truncated or rotated.** The tail starts at the end
   without reading the history, and reopens from the start after truncation. Test in Task 9.
3. **A PoB code whose tree version has no `tree.json` folder upstream (old 0_x builds).** It falls back to the newest
   cached version with the warning "tree data {v} not found, using {fallback}". Test in Task 3.
4. **Ollama is running but the model isn't pulled (HTTP 404 `model not found`), or it returns non-JSON.** The overlay
   says `local AI offline: run "ollama pull gemma3:12b"`, or "local AI returned bad output". The last advice stays,
   marked stale. Test in Task 7.
5. **A character name with spaces or non-ASCII letters, and a GGG reply of 429.** The name is URL-escaped. A 429 raises
   `RateLimitedException(RetryAfter)`, and refresh is disabled until then. Test in Task 8.

---

### Task 1: Solution scaffold and Client.txt parser

**Files:**
- Create: `Poe2Assistant.sln`, `Directory.Build.props` (`Nullable` enable, `ImplicitUsings` enable, `LangVersion`
  latest), `.gitignore` (`dotnet new gitignore`), `verify.ps1`
- Create: `src/Poe2Assistant.Core/Poe2Assistant.Core.csproj` (net8.0)
- Create: `src/Poe2Assistant.Core/Logs/LogEvents.cs`, `src/Poe2Assistant.Core/Logs/ClientLogParser.cs`
- Create: `tests/Poe2Assistant.Tests/Poe2Assistant.Tests.csproj` (xUnit, net8.0, references Core; `Fixtures/**`
  copied to output)
- Test: `tests/Poe2Assistant.Tests/ClientLogParserTests.cs`, `tests/Poe2Assistant.Tests/Fixtures/client-sample.txt`

**Interfaces:**
- Produces (namespace `Poe2Assistant.Core.Logs`):
  - `abstract record LogEvent(DateTimeOffset At)`
  - `sealed record LevelUp(DateTimeOffset At, string Character, string ClassName, int Level) : LogEvent`
  - `sealed record AreaGenerated(DateTimeOffset At, int AreaLevel, string AreaCode) : LogEvent`
  - `sealed record ZoneEntered(DateTimeOffset At, string Zone) : LogEvent`
  - `sealed record Slain(DateTimeOffset At, string Character) : LogEvent`
  - `sealed record WhisperReceived(DateTimeOffset At, string From, string Text) : LogEvent`
  - `static class ClientLogParser { static LogEvent? Parse(string line); }`

- [ ] **Step 1: `git init`, create the solution and projects, then run `dotnet build`.** Expected: Build succeeded.
- [ ] **Step 2: Write the failing tests.** The fixture lines use the form
  `2026/12/20 14:03:11 123456789 cff94598 [INFO Client 1234] <message>`.
  - `Parse("…[INFO Client 1234] : Kaelis (Witch) is now level 12")` returns `LevelUp` with Character "Kaelis",
    ClassName "Witch", Level 12, and `At` equal to local 2026-12-20 14:03:11.
  - `…[DEBUG Client 1234] Generating level 15 area "G1_4" with seed 1` returns `AreaGenerated(15, "G1_4")`.
  - `…: You have entered The Grelwood.` returns `ZoneEntered("The Grelwood")`.
  - `…: Kaelis has been slain.` returns `Slain("Kaelis")`.
  - `…@From <GUILD> Trader Joe: Hi, I would like to buy…` returns `WhisperReceived("Trader Joe", "Hi, I would like to
    buy…")`, and the same holds without the guild tag.
  - Unrelated lines, an empty line and `"garbage"` return `null`.
  - Every line of `client-sample.txt` (20 lines, at least 8 of them noise) parses without throwing, and gives exactly
    the expected count of each event type.
- [ ] **Step 3: Run `dotnet test --filter ClientLogParserTests`.** Expected: FAIL (types missing).
- [ ] **Step 4: Implement `ClientLogParser.Parse`.** Use one compiled header regex,
  `^(\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}) \d+ \S+ \[\w+ Client \d+\] (.*)$`, then one regex per event on the message.
  The time is parsed as local time with `DateTimeStyles.AssumeLocal`.
- [ ] **Step 5: Write `verify.ps1`, then run `pwsh -File verify.ps1`.** Expected: build with 0 warnings, all tests pass.

### Task 2: PoB code decoder and BuildSnapshot

**Files:**
- Create: `src/Poe2Assistant.Core/Pob/BuildSnapshot.cs`, `src/Poe2Assistant.Core/Pob/PobCode.cs`
- Test: `tests/Poe2Assistant.Tests/PobCodeTests.cs`, `tests/Poe2Assistant.Tests/Fixtures/pob-witch.xml`,
  `tests/Poe2Assistant.Tests/TestCodes.cs` (a test-only `Encode(string xml)` helper: UTF-8, `ZLibStream` compress,
  base64, `+`→`-`, `/`→`_`)

**Interfaces:**
- Produces (namespace `Poe2Assistant.Core.Pob`):
  - `sealed record EquippedItem(string Slot, string Text)`
  - `sealed record SkillGroup(string? Label, bool Enabled, bool IsMain, IReadOnlyList<string> Gems)`
  - `sealed record BuildSnapshot(int Level, string ClassName, string AscendancyName, string TreeVersion,
    IReadOnlySet<int> AllocatedNodes, IReadOnlyDictionary<string,double> PlayerStats,
    IReadOnlyList<EquippedItem> Items, IReadOnlyList<SkillGroup> Skills, string Fingerprint)`
  - `class PobCodeException(string message) : FormatException`
  - `static class PobCode { static BuildSnapshot Decode(string code); }`

The XML shape, confirmed in PoB-PoE2's save code (`Build.lua`, `PassiveSpec.lua`, `ItemsTab.lua`, `SkillsTab.lua`):
- `<PathOfBuilding2><Build level className ascendClassName mainSocketGroup>` with `<PlayerStat stat value/>` children.
- `<Tree activeSpec="n"><Spec treeVersion nodes="1,2,3" …>`.
- `<Items activeItemSet="k">` holds `<Item id>raw text + <ModRange/></Item>` and
  `<ItemSet id><Slot name itemId/></ItemSet>`.
- `<Skills activeSkillSet="s"><SkillSet id>` holds `<Skill enabled label><Gem nameSpec level quality enabled/>` per
  socket group.
- The root may be `PathOfBuilding` or `PathOfBuilding2`; accept both.

- [ ] **Step 1: Write the failing tests.** `pob-witch.xml` is hand-written in the shape above: level 47, Witch, Blood
  Mage, tree "0_4", 2 specs with activeSpec 2, 3 items in the active set, 2 skill groups, and mainSocketGroup 2.
  - `Decode(Encode(xml))` gives Level 47, ClassName "Witch", AscendancyName "Blood Mage" and TreeVersion "0_4".
  - `AllocatedNodes` comes from spec 2.
  - `PlayerStats["Life"] == 1480` and `PlayerStats["FireResist"] == 75`.
  - `Items` has 3 entries, and `Items[0].Text` starts with `"Rarity: RARE"`, with no `ModRange` noise.
  - `Skills[1].IsMain` is true.
  - `Decode("  \n" + code + "\r\n")` gives the same result.
  - `Decode("https://pobb.in/abc")` throws `PobCodeException` whose message contains "not a link".
  - `Decode("not base64!!")` and `Decode(Encode("<notpob/>"))` throw `PobCodeException`.
  - The same build gives the same `Fingerprint`. Changing one node or one item's text changes it.
- [ ] **Step 2: Run `dotnet test --filter PobCodeTests`.** Expected: FAIL.
- [ ] **Step 3: Implement `PobCode.Decode`.**
  - Strip all whitespace, then reject `^https?://`.
  - Base64url decode, padding `=` as needed; inflate with `ZLibStream`; parse with `XDocument`.
  - The fingerprint is the hex SHA-256 of the sorted node ids joined by `,`, plus `|`, plus the item texts in slot order.
  - Wrap every inner exception in `PobCodeException("Not a valid PoB export code: …")`.
- [ ] **Step 4: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 3: Passive tree, frontier and tree-data cache

**Files:**
- Create: `src/Poe2Assistant.Core/Tree/PassiveTree.cs`, `src/Poe2Assistant.Core/Tree/TreeDataStore.cs`
- Test: `tests/Poe2Assistant.Tests/PassiveTreeTests.cs`, `tests/Poe2Assistant.Tests/TreeDataStoreTests.cs`,
  `tests/Poe2Assistant.Tests/Fixtures/tree-mini.json`, `tests/Poe2Assistant.Tests/FakeHttp.cs` (a reusable
  `HttpMessageHandler` that records requests and returns queued responses)

**Interfaces:**
- Produces (namespace `Poe2Assistant.Core.Tree`):
  - `enum NodeKind { Small, Notable, Keystone, JewelSocket, Attribute, ClassStart, AscendancyStart }`
  - `sealed record PassiveNode(int Id, string Name, IReadOnlyList<string> Stats, NodeKind Kind, string? Ascendancy,
    IReadOnlyList<int> Neighbours)`
  - `sealed record FrontierNode(PassiveNode Node, int PointCost, IReadOnlyList<int> Path)`
  - `sealed class PassiveTree { static PassiveTree Load(Stream json); IReadOnlyDictionary<int,PassiveNode> Nodes;
    IReadOnlyList<FrontierNode> Frontier(IReadOnlySet<int> allocated, string? ascendancy, int maxDepth = 4); }`
  - `sealed class TreeDataStore(HttpClient http, string cacheDir) { Task<(PassiveTree Tree, string? Warning)>
    GetAsync(string treeVersion, CancellationToken ct); }`

tree.json facts (PoB-PoE2 `src/TreeData/1_0/tree.json`, checked 2026-12-20):
- `nodes` maps an id string to an object with `name`, `stats[]`, `connections[{id,orbit}]`, and the flags
  `isNotable`, `isKeystone`, `isJewelSocket`, `isAttribute`, `ascendancyName`, `isAscendancyStart`, `classesStart[]`
  and `isOnlyImage`.
- Connections are stored **one way** (6451 one-way against 2 mutual), so build an undirected adjacency.

- [ ] **Step 1: Write the failing tests.** `tree-mini.json` has 10 nodes:
  - class start 1, small nodes 2–4, notable 5 two steps beyond 3, keystone 6, and image-only node 7;
  - ascendancy "Blood Mage" with start 8 and notable 9;
  - other-ascendancy node 10.

  Edges are listed one way only. The tests:
  - `Load` builds symmetric `Neighbours`.
  - For allocated {1,2} and ascendancy "Blood Mage", `Frontier` holds every cost-1 neighbour and notable 5 with
    PointCost 3 and Path [3,4,5].
  - The frontier never contains 7, 10, or class-start nodes.
  - Main-tree paths never step into ascendancy nodes.
  - Node 9 shows up only when 8 is allocated.
  - `maxDepth: 1` drops notable 5.
- [ ] **Step 2: Write the failing `TreeDataStoreTests`, using `FakeHttp`.**
  - A first call GETs
    `https://raw.githubusercontent.com/PathOfBuildingCommunity/PathOfBuilding-PoE2/dev/src/TreeData/0_4/tree.json`,
    writes `{cacheDir}/0_4.json` and `.etag`.
  - The second call sends `If-None-Match`; a 304 reply loads the cached copy.
  - A network failure with a cache present loads the cache.
  - A 404 for "0_1" while "1_0" is cached returns the 1_0 tree and the warning "tree data 0_1 not found, using 1_0".
  - A 404 with no cache at all throws `InvalidOperationException`.
- [ ] **Step 3: Run `dotnet test --filter "PassiveTreeTests|TreeDataStoreTests"`.** Expected: FAIL.
- [ ] **Step 4: Implement both classes.**
  - `Frontier` is a BFS from the allocated set over unallocated, non-image, non-class-start nodes, and never crosses
    from a node without an ascendancy into one with an ascendancy.
  - It returns every node at cost 1, plus `Notable`, `Keystone` and `JewelSocket` nodes at cost ≤ `maxDepth`, each
    with its shortest path.
  - The fallback picks the highest cached version, comparing `major_minor` numerically.
- [ ] **Step 5: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 4: StatBoard (sources, epochs, conflicts)

**Files:**
- Create: `src/Poe2Assistant.Core/Stats/StatBoard.cs`
- Test: `tests/Poe2Assistant.Tests/StatBoardTests.cs`

**Interfaces:**
- Produces (namespace `Poe2Assistant.Core.Stats`):
  - `enum Source { Log, Pob, Api, Ocr }`
  - `enum Stat { Level, Life, EnergyShield, Mana, Spirit, FireRes, ColdRes, LightningRes, ChaosRes, Armour, Evasion,
    Block, Dps }`
  - `sealed record Reading(Stat Stat, double Value, Source Source, DateTimeOffset At)`
  - `sealed record Conflict(Stat Stat, Reading A, Reading B)`
  - `sealed class StatBoard { void BuildChanged(DateTimeOffset at); void Record(Reading r); Reading? Get(Stat s);
    IReadOnlyList<Conflict> Conflicts(); }`
  - `static IReadOnlyDictionary<string, Stat> StatBoard.PobNames`, which maps Life→Life, EnergyShield→EnergyShield,
    Mana→Mana, Spirit→Spirit, FireResist→FireRes, ColdResist→ColdRes, LightningResist→LightningRes,
    ChaosResist→ChaosRes, Armour→Armour, Evasion→Evasion, EffectiveBlockChance→Block, and FullDPS, CombinedDPS and
    TotalDPS→Dps (first present wins, in that order).

- [ ] **Step 1: Write the failing tests.**
  - PoB FireRes 75 at t1, then OCR 68 at t2 in the same epoch: `Get` returns the OCR reading, and `Conflicts()` has
    FireRes (difference 7 > 2).
  - OCR 68 at t1, `BuildChanged` at t2, PoB 75 at t3: `Get` returns PoB, and there is no conflict (different epochs).
  - PoB Life 1000 against OCR 1040: no conflict (4%). Against OCR 1060: a conflict (6%).
  - Dps from OCR is ignored, so `Get(Dps)` is always the PoB reading.
  - With no reading in the current epoch, `Get` returns the newest reading overall.
  - Level returns the newest reading from any source.
  - `Get` on an empty board returns null.
- [ ] **Step 2: Run `dotnet test --filter StatBoardTests`.** Expected: FAIL.
- [ ] **Step 3: Implement it.** Keep the latest reading per (stat, source) together with its epoch number, and apply the
  conflict rule from Global Constraints.
- [ ] **Step 4: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 5: Rules engine, session tracker, OCR and item-text parsers

**Files:**
- Create: `src/Poe2Assistant.Core/Rules/RulesEngine.cs`, `src/Poe2Assistant.Core/Session/SessionTracker.cs`,
  `src/Poe2Assistant.Core/Ocr/OcrStatParser.cs`, `src/Poe2Assistant.Core/Ocr/OcrRegion.cs`,
  `src/Poe2Assistant.Core/Items/ItemText.cs`
- Test: `tests/Poe2Assistant.Tests/RulesEngineTests.cs`, `SessionTrackerTests.cs`, `OcrStatParserTests.cs`,
  `ItemTextTests.cs`, and `Fixtures/ocr-character-panel.txt` and `Fixtures/item-rare-body.txt`

**Interfaces:**
- Consumes: `Stat`, `Reading`, `StatBoard` (Task 4); `LogEvent` types (Task 1); `FrontierNode` (Task 3).
- Produces:
  - `sealed record Tip(string Text, int Priority)`, sorted with the highest priority first
  - `sealed record RulesInput(Func<Stat, Reading?> Get, int? LogLevel, int? PobLevel, int DeathsInZoneLast30Min,
    string? Zone, bool ApiTreeDiffers)`
  - `static class RulesEngine { const double ElementalCap = 75; static IReadOnlyList<Tip> Evaluate(RulesInput i); }`
  - `sealed record Death(DateTimeOffset At, string? Zone, int? Level)`
  - `sealed class SessionTracker(DateTimeOffset start, string? characterName)`, with:
    - methods `void Apply(LogEvent e)` and `int DeathsInZoneSince(DateTimeOffset since)`;
    - properties `string? Zone`, `int? Level`, `IReadOnlyList<Death> Deaths`, `IReadOnlyDictionary<int, TimeSpan>
      TimePerLevel` and `IReadOnlyList<WhisperReceived> Whispers`;
    - JSON persistence with `void Save(string path)` and `static SessionTracker Load(string path, DateTimeOffset now)`.

    The tracker only follows the character named in settings when one is set: it ignores `LevelUp` and `Slain` for
    other names, so party members don't count.
  - `static class OcrStatParser { static IReadOnlyList<(Stat Stat, double Value)> Parse(string ocrText); }`
  - `sealed record OcrRegion(double X, double Y, double W, double H)`, with the 4K default `(0.0, 0.07, 0.33, 0.86)`
    and the method `System.Drawing.Rectangle`-free `(int X,int Y,int W,int H) ToPixels(int winX, int winY, int winW,
    int winH)`
  - `sealed record ParsedItem(string ItemClass, string Rarity, string Name, string BaseType, IReadOnlyList<string> Mods)`
  - `static class ItemText { static ParsedItem? Parse(string clipboard); static IReadOnlyList<string> PobSlotsFor(string
    itemClass); }`

- [ ] **Step 1: Write the failing tests.**
  - Rules, FireRes 42: a tip "Cap fire resistance: 42/75 (+33)".
  - Rules, ChaosRes −12 at log level ≥ 60: a lower-priority chaos tip. Below level 60, no chaos tip.
  - Rules, LogLevel 50 with PobLevel 47: "PoB out of date (3 levels behind), re-export" and also "~3 new passive points
    since last export".
  - Rules: `ApiTreeDiffers` adds "PoB out of date: tree changed in game".
  - Rules: 2 deaths in a zone within 30 min adds "Died 2× in {zone}: favour defence".
  - Rules: everything capped and no deaths gives an empty list.
  - SessionTracker: LevelUp 11 at t0 and LevelUp 12 at t0+5 min give `TimePerLevel[11] == 5 min`. Slain sets
    Zone/Level on the Death. Save→Load round-trips.
  - OCR: the fixture (lines like `Life 1,480`, `Fire Resistance: 75%`, `Cold Resistance 68% (75%)`, `Energy Shield
    620`, `Armour 1.2k`, plus noise) parses to Life 1480, FireRes 75, ColdRes 68, EnergyShield 620 and Armour 1200.
    Text with fewer than 2 recognised stats returns an empty list.
  - `OcrRegion.ToPixels(0, 0, 3840, 2160)` gives (0, 151, 1267, 1857). At 2560x1440 it scales proportionally.
  - Items: the fixture parses ItemClass "Body Armours", Rarity "Rare", Name and BaseType, and the mods exclude
    requirement and section lines. `PobSlotsFor("Rings")` returns ["Ring 1", "Ring 2"]. `Parse("hello")` returns null.
- [ ] **Step 2: Run `dotnet test`.** Expected: these tests FAIL.
- [ ] **Step 3: Implement.**
  - OCR labels are case-insensitive. Synonyms map to `Stat`: "Maximum Life" or "Life", "Energy Shield", "Mana",
    "Spirit", "{Fire|Cold|Lightning|Chaos} Resistance", "Armour", "Evasion"/"Evasion Rating", and
    "Block"/"Block Chance".
  - OCR numbers: the first number after the label; strip `,`; `k` multiplies by 1000.
  - Item sections are split on `--------`.
  - `ponytail:` notes go on the OCR labels and the default region. Both are a guess until a real 4K screenshot is
    checked, and are adjustable in settings.
- [ ] **Step 4: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 6: Advice contract, prompts, validation and call gate

**Files:**
- Create: `src/Poe2Assistant.Core/Advice/Advice.cs` (records plus `IAdvisor`), `AdvicePrompt.cs`,
  `AdviceValidator.cs`, `AdvisorGate.cs`
- Test: `tests/Poe2Assistant.Tests/AdviceTests.cs`

**Interfaces:**
- Consumes: `BuildSnapshot` (Task 2), `FrontierNode` (Task 3), `Reading`/`Stat` (Task 4), `Tip` (Task 5).
- Produces (namespace `Poe2Assistant.Core.Advising`):
  - `enum AdviceKind { NextSteps, FullAnalysis, Upgrade, Question }`
  - `sealed record AdviceRequest(AdviceKind Kind, BuildSnapshot? Build, IReadOnlyList<FrontierNode> Frontier,
    IReadOnlyDictionary<Stat, Reading> Stats, IReadOnlyList<string> RecentEvents, IReadOnlyList<Tip> RuleTips,
    string? Question = null, string? CopiedItem = null, string? EquippedItem = null)`
  - `sealed record NodePick(int NodeId, string Name, string Why, int PointCost)`
  - `sealed record Advice(string Summary, IReadOnlyList<NodePick> NodePicks, IReadOnlyList<string> NextSteps,
    IReadOnlyList<string> GearPriorities, string Tier, DateTimeOffset At, decimal CostUsd)`
  - `interface IAdvisor { string Tier { get; } Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct); }`
  - `class AdvisorUnavailableException(string userMessage) : Exception`
  - `static class AdvicePrompt { const string System; static string User(AdviceRequest r); static string SchemaJson; }`
  - `static class AdviceValidator { static Advice Parse(string json, string tier, DateTimeOffset at, decimal cost,
    IReadOnlyList<FrontierNode> frontier); }`. It keeps only frontier node ids, takes `Name` and `PointCost` from the
    frontier, and throws `AdvisorUnavailableException("local AI returned bad output")` on JSON it can't parse.
  - `sealed class AdvisorGate(TimeSpan minInterval) { bool TryStart(DateTimeOffset now); void Finish(); }`

- [ ] **Step 1: Write the failing tests.**
  - `AdvicePrompt.User` contains the class, ascendancy, level, every frontier node as `id: name (cost) — stats`, the
    rule tips, and for `Upgrade`, both item texts.
  - `SchemaJson` parses, and its required fields are summary, nodePicks, nextSteps and gearPriorities.
  - `AdviceValidator.Parse` drops nodeId 999 when it is not in the frontier, overwrites a wrong PointCost from the
    frontier, accepts JSON wrapped in a ```json fence, and throws on `"nope"`.
  - Gate with 2 min: `TryStart(t0)` is true and `TryStart(t0 + 10 s)` false while running. After `Finish`,
    `TryStart(t0 + 1 min)` is false and `TryStart(t0 + 2 min)` true.
- [ ] **Step 2: Run the tests.** Expected: FAIL.
- [ ] **Step 3: Implement.** The system prompt states:
  - the advisor is a PoE2 build advisor;
  - only node ids from the list may be picked;
  - the answer is JSON matching the schema;
  - it is brief: at most 5 next steps and at most 5 node picks.
- [ ] **Step 4: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 7: Ollama advisor (local tier) and Claude advisor (detailed tier)

**Files:**
- Create: `src/Poe2Assistant.Core/Advice/OllamaAdvisor.cs`, `src/Poe2Assistant.Core/Advice/ClaudeAdvisor.cs`,
  `src/Poe2Assistant.Core/Advice/ClaudeCost.cs`; add the `Anthropic` package to Core
- Test: `tests/Poe2Assistant.Tests/OllamaAdvisorTests.cs`, `tests/Poe2Assistant.Tests/ClaudeCostTests.cs`

**Interfaces:**
- Consumes: Task 6 types; `FakeHttp` (Task 3).
- Produces:
  - `sealed class OllamaAdvisor(HttpClient http, string model) : IAdvisor`, with `Tier` "local" and base address
    `http://127.0.0.1:11434`
  - `sealed class ClaudeAdvisor(AnthropicClient client) : IAdvisor`, with `Tier` "claude", plus
    `event Action<string>? Progress`, which streams text deltas to the report window
  - `static class ClaudeCost { static decimal Usd(long input, long output, long cacheRead, long cacheWrite,
    int webSearches); }`

- [ ] **Step 1: Write the failing Ollama tests with `FakeHttp`.**
  - The POST goes to `/api/chat`, and its body has `model` "gemma3:12b", `stream` false, `keep_alive` "5m", and a
    `format` object equal to `SchemaJson`.
  - A reply `{"message":{"content":"{…valid advice…}"}}` returns Advice with Tier "local" and CostUsd 0.
  - An HTTP 404 with `{"error":"model 'gemma3:12b' not found"}` throws `AdvisorUnavailableException`, with a message
    containing `ollama pull gemma3:12b`.
  - A connection refused error throws `AdvisorUnavailableException("local AI offline")`.
  - Content `"sorry"` throws, with the message "local AI returned bad output".
- [ ] **Step 2: Write the failing `ClaudeCostTests`.** `Usd(1_000_000, 0, 0, 0, 0) == 4.00m`.
  `Usd(0, 1_000_000, 0, 0, 0) == 20.00m`. `Usd(0, 0, 1_000_000, 1_000_000, 0) == 5.20m`. `Usd(0, 0, 0, 0, 5) == 0.05m`.
- [ ] **Step 3: Run the tests.** Expected: FAIL.
- [ ] **Step 4: Implement `OllamaAdvisor`, then `ClaudeAdvisor`.**
  - Before writing `ClaudeAdvisor`, read
    `C:\Users\jorak\AppData\Local\Temp\claude\bundled-skills\2.1.353\f94e3d3e7f05235d86e8d7de8462febb\claude-api\csharp\claude-api\README.md`
    (Effort, Prompt Caching, Refusal Fallbacks) and `streaming.md` in the same folder.
  - `ClaudeAdvisor` calls the **beta** endpoint (`client.Beta.Messages.CreateStreaming`, namespace
    `Anthropic.Models.Beta.Messages`), because fallbacks need beta `server-side-fallback-2026-07-01`.
  - Request: `Fallbacks = new Default()`, effort high via `OutputConfig`, `MaxTokens` 16000, and the system block with
    `CacheControlEphemeral`.
  - Web search tool `20260318` with `AllowedDomains` (the six from Global Constraints) and `MaxUses` 5.
  - Get type names by compiling and fixing the errors, not by guessing. Check `StopReason == "refusal"` before reading
    the content.
  - Parse the final text with `AdviceValidator.Parse`. If that fails, return Advice with Summary = the full text and
    no picks.
  - Cost comes from `ClaudeCost.Usd` on `Usage` (`InputTokens`, `OutputTokens`, `CacheReadInputTokens`,
    `CacheCreationInputTokens`, and the server-tool web search requests).
  - No unit test calls the real API. It is checked by hand in Task 11.
- [ ] **Step 5: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 8: GGG OAuth, character API and settings

**Files:**
- Create: `src/Poe2Assistant.Core/Ggg/Pkce.cs`, `GggOAuth.cs`, `GggApiClient.cs`, `ApiCharacter.cs`;
  `src/Poe2Assistant.Core/Settings/AppSettings.cs`
- Test: `tests/Poe2Assistant.Tests/GggTests.cs`, `SettingsTests.cs`, `Fixtures/api-character.json`

**Interfaces:**
- Produces (namespace `Poe2Assistant.Core.Ggg`):
  - `static class Pkce { static string NewVerifier(); static string Challenge(string verifier); }`
  - `sealed record TokenSet(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)`
  - `sealed class GggOAuth(HttpClient http, string clientId)`, with:
    - `string AuthorizeUrl(string redirectUri, string state, string challenge)`;
    - `Task<TokenSet> ExchangeAsync(string code, string redirectUri, string verifier, DateTimeOffset now,
      CancellationToken ct)`;
    - `Task<TokenSet> RefreshAsync(string refreshToken, DateTimeOffset now, CancellationToken ct)`.
  - `sealed record ApiCharacter(string Name, string ClassName, int Level, IReadOnlySet<int> Passives,
    IReadOnlyList<EquippedItem> Items)`
  - `class RateLimitedException(TimeSpan retryAfter) : Exception`, plus `class ApiAuthException : Exception` for 401
    and 403
  - `sealed class GggApiClient(HttpClient http, string clientId, string appVersion, string contact) {
    Task<ApiCharacter> GetCharacterAsync(string name, string accessToken, CancellationToken ct); }`
  - `sealed record AppSettings`, holding:
    - `GamePath?`, `CharacterName?`, `LastPobCode?`;
    - `OllamaModel = "gemma3:12b"`, `GggClientId?`, `Contact?`;
    - `OverlayLeft = 8`, `OverlayTop = 8`, `OverlayOpacity = 0.82`;
    - `OcrRegion Ocr`, and `Dictionary<string,string> Hotkeys` with the defaults from Global Constraints.

    It also has `static AppSettings Load(string path)`, which returns defaults for a missing file and, for a corrupt
    one, renames it to `.bad` and returns defaults, and `void Save(string path)`.
  - `static class GamePaths { static IEnumerable<string> Candidates(string? steamPath, string? libraryFoldersVdf); }`,
    which yields `{lib}\steamapps\common\Path of Exile 2` for each `"path"` in the VDF, plus
    `C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2`

- [ ] **Step 1: Write the failing tests.**
  - `Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"`.
    `NewVerifier()` has 43–128 characters from the unreserved set.
  - `AuthorizeUrl` holds every query parameter from Global Constraints, with the scope encoded as
    `account%3Aprofile%20account%3Acharacters` and `code_challenge_method=S256`.
  - `ExchangeAsync` POSTs form fields `client_id`, `grant_type=authorization_code`, `code`, `redirect_uri`, `scope` and
    `code_verifier`, with no `client_secret`, and maps `expires_in` to `ExpiresAt = now + expires_in`.
  - `RefreshAsync` sends `grant_type=refresh_token`.
  - `GetCharacterAsync("Kaelis Ünder")` requests `/character/poe2/Kaelis%20%C3%9Cnder`, sends `Authorization: Bearer`,
    and sends a User-Agent equal to `OAuth cid/1.0.0 (contact: me@example.invalid)`.
  - The fixture maps to Level 47, Passives {…} and items by `inventoryId`.
  - A 429 with `Retry-After: 60` throws `RateLimitedException` with 60 s. A 401 throws `ApiAuthException`.
  - Settings: a missing file gives defaults. Save→Load round-trips. Garbage in the file gives defaults, and
    `settings.json.bad` exists afterwards.
  - GamePaths: a two-library VDF yields both candidates plus the standalone path.
- [ ] **Step 2: Run the tests.** Expected: FAIL.
- [ ] **Step 3: Implement.** Character JSON: `character.{name, class, level, equipment[{inventoryId, name, typeLine}],
  passives.hashes[]}`. An item's text is `"{name} {typeLine}"` trimmed.
- [ ] **Step 4: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 9: Log tail and AssistantEngine (the hub)

**Files:**
- Create: `src/Poe2Assistant.Core/Logs/LogTail.cs`, `src/Poe2Assistant.Core/AssistantEngine.cs`,
  `src/Poe2Assistant.Core/OverlayState.cs`
- Test: `tests/Poe2Assistant.Tests/LogTailTests.cs`, `tests/Poe2Assistant.Tests/AssistantEngineTests.cs`

**Interfaces:**
- Consumes: everything above.
- Produces:
  - `sealed class LogTail(string path) { IReadOnlyList<string> ReadNew(); }`. The first call seeks to the end and
    returns nothing. Later calls return only complete new lines. If the file got shorter, it restarts from 0. If the
    file is missing, it returns an empty list and tries again on the next call.
  - `sealed record StatLine(string Label, string Value, string SourceTag)`. `SourceTag` is something like `"PoB 12m"`,
    and `Value` is `"—"` when missing.
  - `sealed record OverlayState(string Header, IReadOnlyList<StatLine> Stats, IReadOnlyList<string> Warnings,
    IReadOnlyList<Tip> Tips, string? AiLine, string AiStatus, IReadOnlyList<string> Notices, Advice? LastLocal,
    Advice? LastClaude, decimal ClaudeSessionCostUsd)`. The header has the form
    `"Lv 47 Witch · The Grelwood · 1:12:03 · deaths 2"`.
  - `sealed class AssistantEngine(IAdvisor local, IAdvisor? claude, Func<string, CancellationToken,
    Task<(PassiveTree, string?)>> loadTree, SessionTracker session, string? characterName)`, with:
    - input handlers: `void OnLogEvent(LogEvent e, DateTimeOffset now)`,
      `Task OnPobCodeAsync(string code, DateTimeOffset now, CancellationToken ct)` (throws `PobCodeException` and
      changes nothing), `void OnApiCharacter(ApiCharacter c, DateTimeOffset now)` and
      `void OnOcr(IReadOnlyList<(Stat, double)> stats, DateTimeOffset now)`;
    - requests: `Task RequestClaudeAsync(string? question, CancellationToken ct)` and
      `Task CheckUpgradeAsync(string clipboard, CancellationToken ct)`;
    - output: `OverlayState Snapshot(DateTimeOffset now)` and `event Action? Changed`;
    - `void AddNotice(string text)`.

- [ ] **Step 1: Write the failing `LogTailTests` against a temp file.**
  - A 50 MB pre-filled file: the first `ReadNew` returns nothing and doesn't read the whole file (assert it finishes
    in under 200 ms).
  - After appending "a\nb\npart", the result is ["a","b"]. After appending "ial\n", it is ["partial"].
  - Truncating and writing "x\n" returns ["x"].
- [ ] **Step 2: Write the failing `AssistantEngineTests` with a fake `IAdvisor` that counts calls and returns fixed
  advice.**
  - A valid PoB code fills the Life/Res `StatLine`s with SourceTag starting "PoB". A local advice call is triggered.
  - An invalid code throws, and the previous state stays the same.
  - A LevelUp for the configured character starts a new epoch (an old OCR value no longer wins) and triggers advice,
    gated: two level-ups 10 s apart cause one call.
  - A LevelUp for another character name is ignored.
  - When the advisor throws `AdvisorUnavailableException("local AI offline")`, `AiStatus` contains "local AI offline",
    the last advice is kept, and `AiLine` is marked "(stale)".
  - An API character whose passives differ from PoB's adds the warning "PoB out of date (API tree changed …)".
  - A whisper adds a notice "Whisper from X: …", keeping the last 5.
  - `CheckUpgradeAsync` with no PoB loaded adds the notice "Load a PoB code first". With PoB loaded, it calls local
    advice with Kind Upgrade and the equipped text for the matching slot.
  - `RequestClaudeAsync` with `claude == null` sets `AiStatus` to "Claude not configured (run `ant auth login`)".
- [ ] **Step 3: Run the tests.** Expected: FAIL.
- [ ] **Step 4: Implement.**
  - The engine is single-threaded by contract, so the App calls it on the UI thread. Advice tasks `await` and then
    raise `Changed`.
  - Frontier: `loadTree(build.TreeVersion)` and then `Frontier(build.AllocatedNodes, build.AscendancyName)`, cached
    per fingerprint.
  - Recent events: the last 10 deaths, level-ups and zones.
- [ ] **Step 5: Run `pwsh -File verify.ps1`.** Expected: PASS.

### Task 10: WPF app — overlay, click-through, hotkeys, tray, settings, live log

**Files:**
- Create: `src/Poe2Assistant.App/Poe2Assistant.App.csproj` (`net8.0-windows10.0.19041.0`, `UseWPF`,
  `UseWindowsForms` for `NotifyIcon`, `ProtectedData` package), `App.xaml(.cs)`, `OverlayWindow.xaml(.cs)`,
  `SettingsWindow.xaml(.cs)`, `Win32/NativeMethods.cs`, `Win32/HotkeyManager.cs`, `Composition.cs`
- Modify: `Poe2Assistant.sln` (add App)

**Interfaces:**
- Consumes: `AssistantEngine`, `OverlayState`, `AppSettings`, `LogTail`, `GamePaths`, `TreeDataStore`,
  `OllamaAdvisor`, `ClaudeAdvisor`, `SessionTracker`.
- Produces:
  - `static class NativeMethods`, with `SetClickThrough(IntPtr hwnd, bool on)` (it toggles `WS_EX_TRANSPARENT` and
    always keeps `WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`), `RegisterHotKey`/`UnregisterHotKey`, and
    `FindGameWindow()`, which looks for a process named `PathOfExile*` with a main window and returns
    `(IntPtr hwnd, RECT rect)?`.
  - `sealed class HotkeyManager(Window owner) : IDisposable { void Register(string name, string gesture, Action
    onPressed); }`. The gesture is parsed from strings like `"Alt+Shift+O"`.

- [ ] **Step 1: Build the overlay.**
  - A borderless, transparent, `Topmost`, `ShowInTaskbar=false` window at (OverlayLeft, OverlayTop), about 300 px
    wide, with a dark panel at `OverlayOpacity`.
  - It shows the Header, Stats (label, value and source tag), Warnings with ⚠ in amber, the top 2 Tips as "Next:",
    `AiLine` as "AI:", and Notices.
  - Fonts are Segoe UI 12 / Consolas for numbers.
  - It starts in click-through mode. Alt+Shift+O toggles interactive mode, which allows dragging and saves the position
    to settings.
- [ ] **Step 2: Wire `Composition`.**
  - Load settings. Resolve the game path from settings, then `GamePaths` (Steam from
    `HKCU\Software\Valve\Steam\SteamPath`). Persist the first one whose `logs\Client.txt` exists.
  - A `DispatcherTimer` polls `LogTail.ReadNew()` every 250 ms → `ClientLogParser.Parse` → `engine.OnLogEvent`.
  - `engine.Changed` re-renders. A 1 s timer refreshes the ages.
  - On startup, re-apply `LastPobCode` if it is set.
  - The session file is saved every 60 s and on exit.
- [ ] **Step 3: Build `SettingsWindow` and the tray menu (Settings, Show/Hide, Exit).**
  - Fields: game path, character name, a PoB code box with "Load" (inline red error on `PobCodeException`), Ollama
    model, GGG client_id, contact, and the OCR region (4 numbers).
  - First-run help text: "Run PoE2 in Windowed Fullscreen; exclusive fullscreen hides overlays."
- [ ] **Step 4: Register the hotkeys.** O toggles interactive mode, H hides or shows, A opens the analysis window
  (Task 11), and U reads `Clipboard.GetText()` and calls `engine.CheckUpgradeAsync`.
- [ ] **Step 5: Run `pwsh -File verify.ps1`, then `dotnet run --project src/Poe2Assistant.App`.**
  - The overlay appears at the top-left, and clicks pass through to the desktop.
  - Alt+Shift+O makes it draggable.
  - Appending a fixture LevelUp line to a scratch `Client.txt` set as the game path updates the header within 1 s.
  - Pasting a real PoB code fills the stats.

### Task 11: Analysis window, OCR capture, GGG sign-in, end-to-end run

**Files:**
- Create: `src/Poe2Assistant.App/AnalysisWindow.xaml(.cs)`, `ScreenOcr.cs`, `OAuthLoopback.cs`, `TokenStore.cs`
- Modify: `src/Poe2Assistant.App/Composition.cs`, `SettingsWindow.xaml(.cs)` (add "Sign in to GGG")

**Interfaces:**
- Consumes: Task 9 and Task 10 types, plus `GggOAuth`, `GggApiClient`, `Pkce`, `OcrRegion`, `OcrStatParser`.
- Produces:
  - `static class ScreenOcr { Task<string?> CaptureAndReadAsync(OcrRegion region); }`. It returns null when the game
    window isn't found or is minimised. It captures with `Graphics.CopyFromScreen` from the window rect, converts to a
    `SoftwareBitmap`, and uses `OcrEngine.TryCreateFromLanguage(new Language("en-US"))`.
  - `sealed class OAuthLoopback { Task<string> WaitForCodeAsync(string expectedState, CancellationToken ct); string
    RedirectUri; }`. It uses an `HttpListener` on `http://127.0.0.1:{free port}/callback/`, answers the browser with
    "You can close this tab", and throws when the state doesn't match.
  - `static class TokenStore { void Save(TokenSet t, string path); TokenSet? Load(string path); }`, using DPAPI
    CurrentUser.

- [ ] **Step 1: Build the analysis window (Alt+Shift+A).**
  - It shows the last local advice: summary, node picks with name, cost and why, next steps, and gear priorities.
  - An "Ask Claude" box with a button calls `engine.RequestClaudeAsync(question)`, and the streamed text appears live
    through `ClaudeAdvisor.Progress`.
  - It shows the Claude cost per call and the session total, plus the sources used and the age of each.
  - With no question, Alt+Shift+A runs the full report.
  - A "Session" section lists deaths (time, zone, level), time per level and the session length, all from `SessionTracker`.
- [ ] **Step 2: Wire OCR (Alt+Shift+S).**
  - `ScreenOcr` → `OcrStatParser` → `engine.OnOcr`.
  - If the result is null, the notice is "PoE2 window not found". If the parse is empty, it is "Open the Character
    panel (C) and press again".
- [ ] **Step 3: Add GGG sign-in.**
  - The settings button is disabled until a client_id is set.
  - Flow: verifier and state → open `AuthorizeUrl` in the default browser → loopback code → `ExchangeAsync` →
    `TokenStore.Save`.
  - Alt+Shift+R loads the token, refreshes it when it is within 5 minutes of expiry, calls `GetCharacterAsync`, then
    `engine.OnApiCharacter`.
  - On `RateLimitedException`, the notice is "API rate-limited, retry in Ns". On `ApiAuthException`, the token is
    cleared and the notice is "Sign in to GGG again".
- [ ] **Step 4: Run `pwsh -File verify.ps1`.** Expected: PASS, with 0 warnings.
- [ ] **Step 5: Run end to end with PoE2 in Windowed Fullscreen.**
  - Paste a real PoB code: the stats and local AI advice appear within about 30 s (first model load).
  - Press Alt+Shift+S with the Character panel open: OCR values with an `OCR` tag appear. Note any label misses and
    adjust the synonyms or region.
  - Alt+Shift+A then "Ask Claude" returns a report with a cost, once `ant auth login` is done.
  - Real `Client.txt` lines from this session go into `tests/Poe2Assistant.Tests/Fixtures/client-real.txt`, and the
    Task 1 parser test is extended to cover them. This is the check the spec requires before release.

---

# Round 11: build math, interval scans, fallbacks, setup wizard

**Spec:** docs/superpowers/specs/2026-12-20-poe2-assistant-design.md → "Setup wizard, fallbacks, interval scans and
build math". Formulas and constants from PathOfBuilding-PoE2 dev 4ca8cb203a (release v0.27.0, checked 2026-12-21):
armour DR = A/(A+10·hit) capped 90%; player evade = 0.95·E/(E+4·acc) capped 95%; deflect chance =
100 − (acc/(acc+0.12·D)·150 − 50) capped 95%, deflected hits take 40% less; resist cap 75%.

### Task 11.1: Build math (Core/BuildMath)
- Files: Create `src/Poe2Assistant.Core/BuildMath/BuildProfile.cs`, `ModLines.cs`, `BuildMath.cs`; test
  `tests/Poe2Assistant.Tests/BuildMathTests.cs`.
- Produces: `BuildProfile` (Mitigation, DamageType, BuildType, Crit, Focus, Priority, ReferenceHitPct; Auto values) +
  `BuildProfile.Resolve(BuildSnapshot, ModSums) → ResolvedProfile`; `ModLines.Parse(string line) → IEnumerable<Mod>`,
  `ModSums.Of(IEnumerable<string> lines)`; `BuildMath.Analyse(BuildSnapshot, PassiveTree?, IReadOnlyList<FrontierNode>,
  BuildProfile) → MathReport` with Survival/Damage lines, ranked `Gains`, scored `Nodes`, `Missing`, `PromptText()`,
  `BestLine`.
- Tests: armour DR and cap; resist gain; evasion accuracy inversion round-trip; increased vs more; crit factor;
  mod-line parsing of the real PoE2 wordings; profile auto-detect (class default, minion, DoT, damage type);
  priority weighting changes the order; node scoring ranks a matching-type damage node above an off-type one;
  missing PoB stats are reported, not invented.

### Task 11.2: Wire build math (engine, settings, Planner tab, overlay, prompt)
- `AppSettings.Profiles` (by character); `AssistantEngine.Profile`; `AdviceRequest.MathContext`;
  `OverlayState.MathLine` (in DrawnKey); Planner "Build math" tab with profile combo boxes saved to settings.
- Tests: engine snapshot carries the best line; prompt includes the math; settings round-trip a profile.

### Task 11.3: Interval scans + history
- `ScanSchedule` (Core: due logic), `ScanHistory` (Core: JSONL per character, cap 2000, `Trends()` text); App timer:
  5-min data scan (GGG, clipboard PoB code if new), 15-s panel read while in game (≥3 stats).
- Tests: schedule due/off; history append/cap/trends; panel read ignored under 3 stats.

### Task 11.4: Fallbacks + paid cap
- `FallbackAdvisor` (Core: local → paid under `SpendLedger` cap → throws to rules); Claude full report falls back
  to local full review; `ClaudeAdvisor` routine mode (effort low, no web search); OpenAI-compatible advisor with
  price fields; overlay "AI: <which ran>".
- Tests: local ok → no paid call; local down → paid call, cost recorded; cap reached → rules; unpriced provider
  skipped; Claude failure → local full review.

### Task 11.5: First-run wizard
- `SetupState` (Core: which pages done, `SetupDone`), `OllamaSetup` (Core: download URL, signature check hook,
  /api/pull progress parse); App `SetupWindow` + tray item; installer text updated.
- Tests: pull-progress parsing; setup shown only on first run; summary lists the fallback per source.

### Review Focus
1. PoB code without some stats (old export, no DPS): math must say what is missing, never show 0 as a value.
2. Builds with 0 armour/evasion/ES: no divide-by-zero, no NaN on the page.
3. A mod line the parser half-understands ("increased Damage with Bows"): not counted, rather than wrongly counted.
4. Paid fallback near midnight / app restart: the daily spend persists, never resets mid-day.
5. Panel read while the panel is closed: never records garbage stats.

---

# Round 12: DPS meter

**Spec:** design doc "DPS meter" section. **Global:** no memory reads, no input to the game, pixels only; capture runs only
while the meter window is open and PoE2 is in front.

### Task 12.1: per-ability DPS and party rows (Core)
- `PobCode.Decode` reads `<FullDPSSkill stat value skillPart source>` into `BuildSnapshot.SkillDps` (`SkillDps(Name, Dps, Part, Source)`, new last param, default null).
- `DpsBreakdown.Of(BuildSnapshot)` → rows (name, dps, share 0..1) sorted by DPS; falls back to one "main skill" row from CombinedDPS/TotalDPS; empty when neither.
- `PartyMember(Name, Code)` in settings `Party`; `DpsBreakdown.Party(members)` → `PartyRow(Name, Class, Level, Dps?, Life?, Es?, Error?)`.
- Tests: FullDPSSkill parsed; shares sum to 1; fallback row; party row with bad code has Error and no throw.

### Task 12.2: boss bar and fight meter (Core)
- `BossBar.Measure(byte[] bgra, int w, int h, int stride, BarColour c)` → longest health-red run (start, length) over rows, or null when shorter than 15% of w.
- `FightMeter.Feed(DateTimeOffset at, (int Start, int Length)? bar)` → `FightReading(Percent, PctPerSec, SecondsLeft?, Elapsed, Active)`; 100% = widest run this fight; a run starting >2% of w from the fight's start is ignored as noise; fight ends after 3 s without a bar → `Fights` (last 10).
- Tests: synthetic BGRA strips (full, half, none, red noise); a draining sequence gives the right %/s and time left; gap >3 s closes the fight.

### Task 12.3: meter window (App)
- `DpsMeterWindow` (topmost, small): live line, last fights, your abilities, party rows + "Add party member" (name + code). Tray item "DPS meter". 250 ms timer captures `AppSettings.BossBarRegion` (default 0.30,0.005,0.40,0.06) only while open and the game is in front.
- Verify: build -warnaserror, verify.ps1; live: window opens, shows abilities from the fixture code; capture path runs without the game (shows "PoE2 not in front").

### Review Focus
1. No PoB code / old export without FullDPSSkill: a clear fallback, no empty table without a reason.
2. Red spell effects in the strip: not taken as a boss bar (min length, anchored start).
3. A boss healing or a new phase that refills the bar: percent never above 100, %/s never negative-as-damage.
4. Game window minimised or moved mid-fight: no crash, fight closes.
5. A party code that is garbage or huge: row error, the app stays responsive.
