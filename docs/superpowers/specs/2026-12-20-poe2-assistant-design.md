# PoE2 Assistant: design

Date: 2026-12-20. Status: approved by owner 2026-12-20.

## Intent

A companion app for one player (the owner) on their own Windows PC while they play Path of Exile 2. It reads what the
game and GGG legitimately expose, then shows (1) a compact stats panel in the top-left corner over the game, (2) an AI
analysis of the whole build, (3) which passive nodes to take next, and (4) "what to do next" advice that updates as they
play. Why: understand the build and make better choices without alt-tabbing to Path of Building (PoB) and guides.

## Goals

- **G1 Overlay**: top-left, see-through, always on top, click-through while playing. Shows level, zone, life, energy
  shield, mana, spirit, the four resistances against their cap, armour, evasion, block, main skill DPS, unspent passive
  points, deaths this session. Every value shows which source it came from and how old it is.
- **G2 Build analysis**: on demand and whenever new build data arrives. Strengths, weaknesses, defensive gaps, gear
  priorities. Written by Claude, which may search the web for current-patch facts (patch notes, wiki, poe2db).
- **G3 Passive node picks**: the app computes the nodes actually reachable from the current tree (from GGG's tree data),
  and the AI ranks only those. The AI never invents nodes.
- **G4 Next steps in real time**: recomputed on level-up, zone change, death and new build data. Fixed rules give instant
  advice (for example: "Fire resistance 42/75, cap it before Act 3", "3 unspent passive points"). The AI adds strategy,
  rate-limited.
- **G5 Extra helpers** (read-only): death log with zone and level; time per level and zone; trade whispers shown as
  overlay notices; "is this an upgrade?" for an item copied in game with Ctrl+C, compared with the equipped item from the
  build.
- **Three data sources, cross-checked** (owner chose all three):
  - A. `Client.txt` log tail (live) plus a pasted PoB share code (full gear, tree, skills, and PoB's computed stats).
  - B. GGG's official character API (OAuth): live gear and tree on refresh.
  - C. Text recognition (OCR) of the in-game character panel: the stats as the game shows them right now.

  Each value keeps `(source, timestamp)`. The newest one is shown. When sources disagree, the overlay says so: for
  example, the API shows a tree or gear different from the last PoB code, so it shows "PoB out of date, re-export"; or
  OCR shows a resistance different from PoB.

## Non-goals

Reading game memory, sniffing network traffic, sending any input to the game (keys, mouse, chat), automating play,
modifying game files, re-implementing PoB's damage calculations, trade price checking (Exiled Exchange 2 already does
it), more than one user, cloud hosting, unofficial pathofexile.com website endpoints.

## Anti-goals (failure even if it "works")

- Anything that could plausibly get the account actioned under GGG's rules.
- The overlay taking focus or clicks during play.
- Runaway Claude spend: Claude is called only when the owner asks, and the cost is shown.
- Local AI hurting frame rate: the local model is mid-sized and unloads when idle.

## Constraints and facts checked

- Windows 11, .NET 8 SDK 8.0.301 present; no Rust. The PoE2 folder `D:\SteamLibrary\steamapps\common\Path of Exile 2`
  exists but is empty right now. The game path is auto-detected from common Steam/standalone locations and can be set
  in settings.
- PoE2 must run in **Windowed Fullscreen** (exclusive fullscreen hides overlays). Shown in first-run help.
- PoB share code = base64url of a zlib-deflated XML (`ImportTab.lua`: `Inflate(base64.decode(s:gsub("-","+"):gsub("_","/")))`).
  The XML has `<PlayerStat stat=".." value=".."/>` entries (`Build.lua` L1222), the `<Tree>/<Spec>` with allocated node
  ids, items and skills.
- Passive tree data: `src/TreeData/<version>/tree.json` in PathOfBuildingCommunity/PathOfBuilding-PoE2 (latest folder
  `1_0`, release v0.27.0 on 2026-12-20). Downloaded at runtime for the build's tree version and cached in
  `%LOCALAPPDATA%\Poe2Assistant`. The app checks for a newer version at startup.
- GGG OAuth (developer/docs/authorization): a desktop app is a **public client**: Authorization Code plus PKCE (S256),
  local redirect `http://127.0.0.1:<port>/callback`, scopes `account:profile account:characters`, 10 h access and 7 day
  refresh tokens, a "can't verify this app" warning on the consent page. **A client_id must be registered with GGG**, so
  B stays dormant until the owner enters an approved client_id in settings. The endpoint is `GET /character/poe2/<name>`
  on `https://api.pathofexile.com`, the same route PoB-PoE2 uses. Requests carry a User-Agent of the form
  `OAuth <clientid>/<version> (contact: ...)`, and the app honours the rate-limit headers.
- `Client.txt` (in `<game>\logs\`): lines are `date time ms id [LEVEL Client pid] message`. Events used:
  - `: <name> (<class>) is now level N`
  - `Generating level N area "<code>"`
  - `: You have entered <zone>.`
  - `: <name> has been slain.`
  - whispers `@From <name>: ...`

  These exact strings are not verified on a live 1.0 log, because there is no local log. Parsers are tolerant regexes
  with fixtures, and a real log sample is needed before release.
- Claude: no `ANTHROPIC_API_KEY` set. The app uses the SDK's default credential chain (`ant auth login` or
  `ANTHROPIC_API_KEY`).

## Approaches considered

1. **.NET 8 WPF (chosen).** Windows OCR (`Windows.Media.Ocr`) and screen capture built in; WPF transparent topmost
   window with `WS_EX_TRANSPARENT` for click-through; `FileSystemWatcher` and a tail reader; `RegisterHotKey`; official
   Anthropic C# SDK. Small install, SDK already present.
2. Electron and TypeScript: faster UI polish, about 150 MB, OCR needs tesseract.js or a PowerShell bridge.
3. Tauri: light, but needs a Rust toolchain that isn't installed.

The owner handed over the "how", so the stack is the builder's call: option 1.

## Design

### Projects (one solution)

- `Poe2Assistant.Core` (net8.0, no UI):
  - `ClientLogParser`: line → typed event.
  - `PobCode`: decode, parse XML → `BuildSnapshot`.
  - `PassiveTree`: load `tree.json`, frontier = unallocated nodes connected to allocated, with name and stats; path cost
    to notables within N points.
  - `StatBoard`: merge observations by newest timestamp, flag conflicts.
  - `RulesEngine`: deterministic next steps.
  - `OcrStatParser`: OCR text → stats.
  - `AdvisorPrompts` and response schema.
- `Poe2Assistant.App` (net8.0-windows10.0.19041.0, WPF):
  - Overlay window, settings/analysis window, tray icon.
  - Hotkeys, log tailer, clipboard listener, screen capture and OCR.
  - GGG OAuth client (PKCE, local listener, tokens encrypted with DPAPI).
  - Claude client.
- `Poe2Assistant.Tests` (xUnit): parser, decoder, tree frontier, merge and rules tests with fixtures.

### Data flow

```text
Client.txt tail ─┐
PoB code paste ──┤──> StatBoard (value, source, time) ──> Overlay (top-left)
GGG API refresh ─┤                    │
OCR hotkey ──────┘                    ├─> RulesEngine ──> next steps (instant)
                                      └─> Advisor (Claude, debounced) ──> analysis, ranked nodes, AI next steps
Ctrl+C item (clipboard) ─────────────────> Advisor "upgrade?" ──> overlay notice
```

### Overlay sketch (top-left, about 300 px wide, semi-transparent)

```text
Lv 47 Witch · The Grelwood · 1:12:03 · deaths 2
Life 1,480  ES 620  Mana 410  Spirit 100     [PoB 12m]
Res  Fire 75  Cold 68!  Light 75  Chaos -12  [OCR 1m]
Armour 1.2k  Eva 4.1k  Block 0%  DPS 18.4k
⚠ PoB out of date (API tree changed 3m ago)
Next: Cap cold res (+7) · 2 unspent points → [Heart of Flame 2pts]
AI: Swap Flame Wall support to ...          (Alt+Shift+A full report)
```

- **Hotkeys** (defaults, rebindable):
  - Alt+Shift+O: toggle interactive / click-through.
  - Alt+Shift+H: hide.
  - Alt+Shift+S: OCR the character panel. One keypress, one capture; the app sends nothing to the game.
  - Alt+Shift+A: open the full analysis window.
  - Alt+Shift+R: refresh from the API.
  - Alt+Shift+U: "is this an upgrade?" for the item last copied with Ctrl+C.
- **Full analysis window**: build analysis, ranked node list with reasons and point cost, gear priorities, sources used,
  AI cost so far.

### AI: two tiers (owner decision: "utilize ollama in place of claude for this purpose, but allow for more detailed requests to be run to claude")

Both tiers implement one `IAdvisor` interface and return the same JSON schema (`summary`,
`nodePicks[{nodeId, why, pointCost}]`, `nextSteps[]`, `gearPriorities[]`). Node ids are validated against the frontier,
and unknown ones are dropped.

- **Routine tier: local Ollama** (`http://127.0.0.1:11434/api/chat`, `format` = the JSON schema, `stream: false`).
  - Used for automatic next steps, the automatic analysis after new build data, and "is this an upgrade?". No API
    spend, so there is no money cap. Debounce: at most one call per 2 minutes; a call already running is never stacked.
  - Default model **`gemma3:12b`** (8.2 GB). The machine has an RTX 4090 with 24 GB, and PoE2 at 4K needs a large
    share of it, so the 17 GB `qwen3.6:27b` would compete with the game. The model can be changed in settings.
    `keep_alive` is 5 minutes so VRAM frees up when idle.
  - If Ollama isn't running, the fixed-rule tips still show, with the note "local AI offline".
- **Detailed tier: Claude**. Runs only on request: the Alt+Shift+A full report, or the "Ask Claude" button for a
  specific question.
  - Official Anthropic C# SDK, `claude-opus-5-5`, adaptive thinking, effort `high`, streaming.
  - Web search tool `web_search_20260318`, allowed domains only: `poe2wiki.net`, `poe2db.tw`,
    `poe.ninja`, `maxroll.gg`, `mobalytics.gg`. Max 5 uses. This covers "cross-reference with the most recent info";
    the local tier has no web access.
  - Server-side refusal fallbacks (`fallbacks: "default"`) on; prompt caching on the build/tree context.
  - The cost of each call (from `usage`) and the session total are shown in the report window.

### Storage

`%APPDATA%\Poe2Assistant\settings.json` holds:

- game path, character name, hotkeys, budget, OAuth client_id;
- overlay position and opacity;
- the last PoB code.

Tokens are encrypted with DPAPI (`ProtectedData`, CurrentUser). Session history (deaths, level times) is JSON in
`%LOCALAPPDATA%`.

### Errors and empty states

Every source can be missing. The overlay shows "—" with a hint ("paste a PoB code", "game log not found", "API not
connected").

Failures and what the user sees:

- AI or network failure: the last advice stays, marked stale.
- Bad PoB code: an inline error, and nothing is overwritten.
- Log rotated or truncated: the reader reopens it from the start.
- OCR finds no panel: "open the Character panel (C) and press again".

## Decisions after the builder check

- **Owner**:
  - Build source B in full now. GGG sign-in is tested against simulated HTTP replies and stays off until the owner
    pastes the client_id that GGG issues.
  - Client is **English at 3840x2160** with the default UI scale. The OCR parser and fixtures target that first.
    Screen regions are stored as fractions of the game window, so other resolutions can work later.
- **Builder's calls** (owner may override):
  - "Is this an upgrade?" runs only when the owner presses **Alt+Shift+U** after copying an item, never on every
    Ctrl+C. It uses the local tier.
  - **Ranking when sources conflict**: for defences and resistances, an OCR reading of the game's own panel wins over
    PoB, until a later *build change* is seen. A build change is a PoB code whose items or tree differ, an API
    refresh whose items or tree differ, or a level-up. After a build change, the newest source wins. DPS and anything
    OCR can't read always come from PoB. A conflict is flagged only when two readings taken after the same build
    change differ by more than 5% (resistances: more than 2 points). This avoids a permanent warning caused by PoB's
    configuration tab.
  - Extra stale-PoB signal without the API: if the log's level is 3 or more above the level in PoB, show "PoB out of
    date".

## Left to the builder

- Exact visuals, colours and fonts, within the sketch.
- Frontier depth and other rule thresholds.
- Prompt wording.
- How the clipboard item text is parsed. Item text is a stable, documented format.
- Test fixture contents.

## Verify

`dotnet build` and `dotnet test` on the solution; a manual run of the app with a real PoB code.

## Build guides (added 2026-12-20, owner request)

**Why:** the owner wants to post a build guide and have the assistant tie it to the character, then recommend what
to change to match it, so the advice follows a proven top-end build instead of generic suggestions.

**Owner's choices:** guides may be PoB codes or links, guide text, *and* guide web pages; the stage compared against is
picked automatically by progress, with a manual pin.

**Input** (Settings → "Build guide" box, or files dropped into `%APPDATA%\Poe2Assistant\guides\<character>\`):
- A PoB code, or a link from any site PoB-PoE2 imports from. Raw-code URLs are copied from PoB-PoE2
  `src/Modules/BuildSiteTools.lua` (checked 2026-12-20): `maxroll.gg/poe2/pob/{id}` → `maxroll.gg/poe2/api/pob/{id}`,
  `pob.codes/b/{id}` → `api.pob.codes/{id}/raw`, `pobb.in/{id}` → `pobb.in/pob/{id}`, `poe.ninja/poe2/pob/{id}` →
  `poe.ninja/poe2/pob/raw/{id}`, `poe2db.tw/pob/{id}` → `poe2db.tw/pob/{id}/raw`, `pastebin.com/{id}` →
  `pastebin.com/raw/{id}`, `rentry.co/{id}` → `rentry.co/paste/{id}/raw`. Every tree `<Spec>` in the code is a stage,
  named by its title.
- A Maxroll planner link `maxroll.gg/poe2/planner/{id}` → JSON from `planners.maxroll.gg/profiles/poe2/{id}`. Each
  profile is a stage; its active passive variant's `history` replays to the node list **in the guide's order**
  (ints add, `{"remove":[…]}` removes, `{"id":n,"set":k}` adds a weapon-set point). Node ids match PoB's tree.json.
  Gems come from `skills.steps`, gear from the active equipment variant, notes from every Lexical `text` field.
- Any other web page (Maxroll guide page, Mobalytics, forum post): the app fetches it, follows every supported link
  above that the HTML contains (at most 5), and keeps the page's visible text as guide notes.
- Plain text (pasted, or `.txt`/`.md` in the folder): kept as notes; links inside it are followed the same way.

**Stage pick (my call):** guide stages say nothing reliable about level (Maxroll sets all to 100), so the stage is the
first one with more passive nodes than the character has allocated, else the last. A stage pinned in Settings wins.

**Comparison** (pure, tested): next nodes = walk the stage's node order and take the earliest node adjacent to what
is allocated (repeat for up to 3); nodes to go; nodes the character has that the stage doesn't; guide gems the build
lacks; empty slots and guide uniques not worn. Shown as one overlay line
`Guide · {stage}: {n} nodes to go → next [{name}]`, plus the gaps as tips. The whole comparison and up to 6,000
characters of notes go into every local and Claude request; the AI is told to prefer the guide's nodes and gear and
to say where the player deviates.

**Storage:** the loaded guide is saved as `guide.json` in the character's folder, so it works offline after loading.
Dropped `.txt`/`.md` files are read at start and whenever the folder changes.

## Update agent (added 2026-12-20, owner request)

Owner request: "impliment an ollama or any local or cloud api to act as a the agent to run the plugin and request info on an
update." Answers: react to game patches, character changes, guide updates and the assistant's own updates; the model is
user selected.

**Provider (Settings → AI agent).** Off (default until the player picks), Ollama, OpenAI-compatible, or Claude.
- Ollama and OpenAI-compatible share one client: `POST {base}/chat/completions` with `tools` (works with Ollama's `/v1`,
  LM Studio, llama.cpp server, OpenRouter, Groq, OpenAI). Ollama's base defaults to `http://127.0.0.1:11434/v1`.
- Claude uses the Anthropic SDK (`claude-opus-5-5`, adaptive thinking, effort medium, server-side fallback "default").
- The model list for Ollama shows only installed models whose `/api/show` capabilities include `tools` (gemma3 has none).
  "Test agent" runs one tiny tool call and reports the error a model without tool support returns.
- API key: stored with DPAPI (`agentkey.bin`), never in settings.json. Cloud endpoints (any host that is not loopback)
  share a daily token budget (default 300,000; the agent stops for the day when it is spent). Claude spend also shows in $.

**Tools the agent may call (read and advise only, nothing touches the game):**
`get_build_state` (the report text: header, stats with sources, guide line, session), `get_patch_notes` (the newest
"Version x.y.z" pages of the PoE2 wiki, which carry GGG's notes and hotfixes, read through its MediaWiki API
`https://www.poe2wiki.net/api.php` (search, then `action=parse` for the text). GGG's pathofexile2.com internal-api
feed was dropped on 2026-12-21: GGG's developer policy allows only its documented API and data exports, and the
app never fetches pathofexile.com or pathofexile2.com pages (`Web` refuses those hosts)), `read_page(url, find?)`
(HTTPS only; poe2db.tw, poe2wiki.net, maxroll.gg, mobalytics.gg, poe.ninja; `find` keeps only lines mentioning given
words, since a content update is ~250k characters; text capped at 15,000 characters). At most 8 tool rounds per run. The prompt also
carries the build text and the patch's own text (first 6,000 characters), so a small model can't skip either.
A patch note always ends with the patch's link, added by the app: a small local model can reword a patch line wrongly
(seen live with mistral-small3.2:24b), and the link lets the player check.

**Triggers.** A check runs 1 minute after start and then every 6 hours; the first ever check only records a baseline.
- Game patch: a patch-notes post newer than the last one seen whose title has "Patch Notes", "Hotfix" or "Content
  Update" (Restart/Maintenance posts are skipped). Also a new PoB tree-data version (→ "update Path of Building and re-export").
- Guide: the guide's source link is re-loaded; when its stages' nodes or gems changed, the new version is saved and
  applied, and the agent explains what the author changed.
- Character: a new PoB code, a guide stage change, or every 5th level. At most one run per 10 minutes.
- Assistant update: when Settings has an update feed URL (a GitHub `releases/latest` API URL), a newer tag adds a tray
  item "Install update x.y.z". It downloads the release's `.exe` over HTTPS, checks its Authenticode signature is intact
  and signed by the same certificate as the running app, then runs it and exits. An unsigned running app, or a mismatch,
  opens the release page instead. No feed URL: no check.

With the agent Off, patch, guide and app checks still run and post a plain notice; only the explanations need a model.

**Output.** Each run gives a one-line headline (shown as an overlay notice) and a short body; the last 10 notes are kept
in `%LOCALAPPDATA%\Poe2Assistant\agent-state.json` and listed under "AGENT UPDATES" in the report window. A reply of
`NO_IMPACT` (the patch doesn't touch this build) is recorded quietly, not shown.

## Lighter AI while playing (added 2026-12-20, owner request: "resource efficiency and model tune down while mid game")

"Playing" means the PoE2 window is in front. It starts at once and ends after 60 seconds with another window in front,
or when the game closes, so a quick look at a wiki changes nothing. While playing (Settings switch, on by default):

- **Local advice:** model `llama3.2` (Settings; blank = the main model), context 8,192 tokens, `keep_alive` 0 so it
  leaves video memory after each answer. Out of game: `gemma3:12b`, 16,384 tokens, kept 5 minutes. Measured on the
  owner's RTX 4090: 2.7 GB and about 3 s per answer, against 8.1 GB, 17 s cold and 3.3 s warm.
- **Fewer automatic tips:** at most one every 5 minutes (2 out of game). Player-initiated checks are not limited.
- **Update agent with a local model:** its runs wait until the player stops playing (only the newest character change
  is kept, at most 10 in all, saved in agent-state.json). Cloud models are not held: they use no local GPU. App updates
  need no model and show at once.
- **On starting to play:** the app asks Ollama to unload the large models it uses itself (its main advice model and an
  Ollama agent model, unless an agent run is in progress). Models loaded by other programs are never touched.
- **This app** runs at below-normal priority, and the overlay redraws only when its content changes.

## Planner window (proposed 2026-12-20, owner request: "a ui to scan and implement when offline and use the overlay when online")

**Intent.** When the game is closed, the player sits down to plan: refresh everything known about the character, read
the full review, and turn recommendations into actions. While playing, only the compact overlay shows (as now). The
owner chose: offline/online = game closed/playing; implement = PoB export, checklist and passive path picture; scan =
everything the app already reads, plus stash and gear screenshots.

**Approaches considered.** (a) A new Planner window that opens when the game closes and on the tray (chosen: one place
for planning; the overlay stays small). (b) Grow the existing report window into the planner: less new code, but the
report is plain text and can't hold a tree picture or a checklist. (c) A local web page served by the app: richer
drawing, but a second UI stack and a local web server for one user.

**The window** (WPF, opens on its own when PoE2 closes after a play session, and from the tray at any time):
- **Scan:** one button that refreshes the PoB code from the clipboard or Settings, GGG's live character data (once a
  client_id exists), the build guide (re-loaded from its link) and the log, then runs the full local review (Claude on
  request). Each source shows its age and any error.
- **Gear and stash:** a screenshot of a stash grid or the inventory shows item icons only; mods appear only in the
  tooltip of the hovered item, so no screen reader can get them from such a picture. Two sources do work: GGG's API
  (equipped items now; stash tabs need GGG's extra `account:stashes` scope) and copying each hovered item with Ctrl+C,
  which the app already reads; a "Collect gear" mode gathers copied items until stopped. Owner's decision: Ctrl+C
  collection plus GGG's API (equipped gear, and stash tabs once the stash scope is granted). Design approved 2026-12-20.
- **Checklist:** every recommendation (passive pick, gem, gear priority, next step) becomes a to-do saved per
  character. Ticking happens in the planner; the overlay shows the next unticked step while playing. A passive
  pick is ticked by itself when a later PoB code or the API shows it allocated.
- **Export to Path of Building:** a new PoB code equal to the player's, with the ticked or selected passive picks
  (and the path nodes leading to them) allocated, so PoB shows the DPS and defence change before points are spent.
  Needs a PoB code writer (XML Spec `nodes` edited, then zlib + URL-safe base64, the reverse of the reader).
- **Passive path picture:** the tree drawn from the same tree data (group positions, orbit radii and
  skillsPerOrbit), allocated nodes lit, the recommended route numbered in the order to take it. Zoomed to the route.

**Not built:** anything that changes the game or sends input to it; reading the game's memory.

**Left to the builder:** the orbit-angle rule must match PoB-PoE2's PassiveTree.lua for the tree version in use;
layout and styling follow the existing windows.

### Planner as built (2026-12-20)

- **Core:** `PobCode.AddPassives` (export), `PassiveNode.Pos` (PoB-PoE2's orbit rule; group ids are 1-based list
  positions), `PassiveTree.Route` (cheapest path to each pick in order, within 8 points), `Planner/Checklist`
  (per-character JSON in `%APPDATA%\Poe2Assistant\checklists\`, written via a temp file), `GearCollector`, `RouteView`.
- **Checklist rules:** new advice from a tier (local or Claude) replaces that tier's unticked items; ticked items stay,
  the oldest dropped past 30; a passive pick is ticked by itself when a PoB code or GGG shows it allocated. The overlay
  shows the first unticked item as "To do: …".
- **Window:** tray → Planner, `--planner` on the command line, and by itself when PoE2 closes (Settings toggle, on by
  default). Scan reloads a new PoB code from the clipboard (else the saved one), GGG, the guide's link and the log, and
  says per source how it went. Export copies a PoB code with the route allocated. Gear: "Collect gear" adds each item
  copied with Ctrl+C (clipboard sequence number, checked each second).
- **Ruling:** stash tabs through GGG are not built yet. GGG grants scopes per client; asking for `account:stashes`
  before GGG grants it can make sign-in fail, so it waits for the owner's client_id and its granted scopes.

## Tick from in game, and themes (added 2026-12-20, owner request: "auto read when a button is pressed in the game to
dictate the checklist is being completed, also add a night mode for the ui, or additional themes")

- **Done hotkey** (default Alt+Shift+D, a global hotkey like the others; the app only listens, nothing is sent to the
  game): ticks the to-do the overlay shows, and the overlay confirms "Done: …". The overlay line names the key.
  Passive picks still tick by themselves from a new PoB code or GGG refresh. Reading the game's screen or memory to
  notice a finished step is not built (fragile, or against GGG's rules).
- **Themes** (Settings → Theme): System (follows Windows' light/dark app setting), Light, Night, Ember, Midnight. Dark
  themes restyle buttons, tabs, lists and text boxes (the stock templates hard-code light hover colours) and darken the
  title bar on Windows 10 2004+/11. Combo boxes keep the stock light box with dark text. The in-game overlay keeps its
  own dark, see-through look. .NET 8 has no built-in Fluent theme (`ThemeMode` arrived in .NET 9), so the themes are
  the app's own brushes and styles.

## Setup wizard, fallbacks, interval scans and build math (request 11, 2026-12-20)

Owner's words: "make a .exe that auto installs, sets up everything, and if it doesn't get an api then default to one
of the other working methods. Allow for scans to be taken in intervals to help with information analysis." Then:
"factor in survivability, damage multipliers, damage baseline, what would lead to increased damage and survival
mathematically, allow the user to select their method of mitigation, main damage type, build type, and more
dependent on the character".

Owner's answers: setup = "App only + first-run wizard"; paid fallback for routine tips = "Yes, with a daily cap";
scans = "Data every 5 min + panel when open".

Build order (each part works on its own): 1 build math + profile, 2 interval scans + history, 3 fallbacks + paid cap,
4 first-run wizard (last, because it sets up the other three).

### 1. Build math and the build profile
- **Profile, per character** (saved in settings, keyed by character name; "Auto" = detected from the PoB code):
  mitigation (Armour, Evasion, Energy Shield, Armour+Evasion, Armour+ES, Evasion+ES, Block, Life+resistances only),
  main damage type (Physical, Fire, Cold, Lightning, Chaos, Elemental mix), build type (Attack, Spell, Minion,
  Damage over time), crit-based (yes/no), focus (Campaign, Mapping, Bossing) and priority (Balanced, Damage
  first, Defence first). Auto-detection: largest defence
  value for its level, ActiveMinionLimit → Minion, TotalDot share → DoT, accuracy stats → Attack else Spell,
  CritChance ≥ 20% → crit, damage type = the type with the most "increased" lines on tree and gear.
- **Current numbers come from Path of Building** (exact; PoB-PoE2 v0.27.0 / dev 4ca8cb203a exports TotalEHP,
  <Type>MaximumHitTaken, PhysicalDamageReduction, EvadeChance, DeflectChance, EffectiveBlockChance, resistances,
  AverageHit, Speed, CritChance, CritMultiplier, HitChance, TotalDPS/CombinedDPS/FullDPS). Without PoB, the
  screen read and GGG fill what they can and the page says which numbers are missing.
- **Survivability page:** EHP, biggest hit per damage type with the weakest one called out, resistance gaps to cap,
  armour reduction against a reference hit, evade/deflect/block chances.
- **Damage page:** baseline (average hit × speed × hit chance), the multiplier stack: summed "increased" for the
  profile's type and build type (from tree + gear lines, marked as an estimate), "more" multipliers, crit factor,
  speed.
- **What helps most, by the numbers:** a ranked list of standard changes with their computed gain, e.g. +10%
  increased <type> damage = 10/(100+Σinc) more DPS; +10% more = 10%; +1% crit chance; +10% speed; +10% to the
  weakest resistance (damage taken ×(1−new)/(1−old)); +1000 armour at the reference hit (PoB-PoE2's
  A/(A+10·hit), capped); +10% life/ES pool; +5% block/evade/deflect. Weighted by the profile (focus Bossing weights
  single-target and big hits; Mapping weights clear speed and avoidance).
- **Math-ranked passive picks:** each frontier node's stat lines are scored with the same formulas, so node picks
  come with "+4.1% DPS" / "+6% EHP vs cold". The local AI and Claude get the profile, the numbers and this ranking,
  and are told to cite them.
- Shown in a new Planner tab "Build math" (profile choices at its top) and as one overlay line ("Best by the
  numbers: …").
- Owner's answer on defensive math: "Adjust the build's defensive math according to the skill tree recommendations,
  math for shielding, evasion, life, and armor and adjust based on class, priority, and build". So the defensive
  scoring is per character, not one fixed hit: the class gives the Auto mitigation default (Warrior/Titan armour,
  Ranger/Huntress evasion, Mercenary armour+evasion, Monk evasion+ES, Witch/Sorceress ES, Druid armour+ES, unknown
  → largest defence); the chosen mitigation decides which layers are scored (ES pool and recharge, evade/deflect,
  life pool, armour vs physical hits, block); a new **priority** choice (Balanced, Damage first, Defence first)
  weights damage gains against survival gains; the reference hit follows focus (Campaign 20%, Mapping 30%,
  Bossing 60% of life+ES) and can be changed on the tab. The same scores rank the passive-tree picks.
- Every what-if is labelled an estimate; PoB stays the source of exact current values.

### 2. Interval scans and history
- Every 5 minutes (Settings, 0 = off): GGG live data when connected, a new PoB code on the clipboard (decoded
  locally, loaded only if it differs from the current one), and a history entry.
- While PoE2 is in front: every 15 s (Settings, 0 = off) the Character-panel area is read; stats are used only when
  at least 3 are recognised (panel open), with no notice unless a value changed. Pixels only, nothing sent to the game.
- History per character in %LOCALAPPDATA%\Poe2Assistant\history\<character>.jsonl (level, zone, life, ES, resists,
  DPS, EHP, deaths, source), last 2000 entries. A short trend summary (DPS and EHP per level, deaths per hour,
  resistance dips) goes to the AI and the Build math tab.

### 3. Fallbacks
- Full report: Claude → (not set up / fails / declines) local AI full review → fixed rules + the math page; the
  overlay says which ran.
- Routine tips: local AI → (down) paid cloud AI under a daily cap (default $1.00, 0 = never) → fixed rules. The paid
  model is the agent's cloud provider if one is set, else Claude if signed in (Opus 5.5, effort low, no web search).
  OpenAI-compatible providers count only when their $/1M token prices are filled in, so the cap is real.
- Data: GGG live → PoB code → screen read → game log; the overlay shows the sources in use.

### 4. First-run wizard (the installer stays small)
- Opens on first start and from tray → Setup. Pages: game folder + character; local AI (detects Ollama; "Install
  Ollama" downloads OllamaSetup.exe from ollama.com, checks its signature, runs it; "Download models" pulls
  gemma3:12b and llama3.2 with progress); cloud AI (Claude sign-in or key, or an OpenAI-compatible URL/key/model/
  prices; daily cap); GGG client_id; PoB code + build profile; summary that tests each source and shows what will be
  used and the fallback for each. Every page can be skipped.

### Not built (anti-goals kept)
No input to the game, no memory reading, no game-file changes; screen reads stay pixel-only.

## DPS meter (added 2026-12-21, owner request: "a build in dps meter to check for damage of abilities or when grouped up other players")
Owner's answers: **both** meters; shown in **its own small window**.
- **No true per-hit meter.** PoE2 writes no combat log, so per-hit damage would need game memory or network capture, which
  GGG bans. Not built.
- **Measured (live): removed 2026-12-21.** It read the boss health bar 4 times a second; GGG's developer policy allows a
  screen read only once per manual key press, so the app has no timed screen reads at all, and the auras' shared frame
  sampler (`GameFrameSampler`) takes one frame only when a hotkey is pressed (the "Tree" highlight). The pure boss-bar
  code (`BossBar`, `FightMeter`, `BossBarRegion`) stays in Core with its tests, unused by the app, in case GGG's policy
  ever allows it.
- **Calculated:** PoB's `FullDPSSkill` lines per ability (only skills ticked "Include in Full DPS" in PoB), with each one's share. When
  there are none, PoB's main-skill DPS is shown. **Party:** the owner pastes party members' PoB codes (name + code, saved in settings).
  Each row shows class, level, DPS, life and ES. An unreadable code shows its error on its row.
- Approaches: (a) boss-bar pixels + PoB (picked: no ban risk); (b) memory/packet meter (refused: cheating); (c) OCR of
  damage numbers (PoE2 shows none by default).
- Builder's calls: the window is topmost, draggable, resizable; it reads no pixels.

## Later work (2026-12-21, owner requests)

- Character autodetection, tips mid-play without a PoB code, Path of Building sync and the full passive tree: see
  [2026-12-21-character-autodetect-design.md](2026-12-21-character-autodetect-design.md).
- No doubles: a scan that found nothing new isn't saved to history twice; the update agent doesn't keep or show the same
  note twice, and doesn't queue the same update twice.
- The PoE2-only local model (PoE2 Coach, for Ollama): [training/README.md](../../../training/README.md).
- Mechanic auras over the character and the glow on the in-game passive tree:
  [2026-12-21-auras-and-tree-highlight-design.md](2026-12-21-auras-and-tree-highlight-design.md).
- Talent tracker (owner approved 2026-12-21): the loaded guide decides what is "supposed to be taken". Its stage's
  talents still to take, in take order (each once it touches the tree), get green numbers on the Passive route tree;
  the next one glows. The rest of the stage gets a green ring; taken talents the stage doesn't use get a red ring.
  The AI's picks stay blue ("AI 1…") and never look like the guide's; with the same talent the guide wins. Without
  a guide the AI's picks alone are the route. "Ask local AI" runs the local model at once, past its usual wait.
- Aura-style displays (owner asked for the feel of WoW's WeakAuras, our own look): the overlay and the Passive route
  tab show the tracker as a stage progress bar and talent tiles shaped by kind (circle, big circle for a notable,
  diamond for a keystone) with order badges, green for the guide and blue for the AI; warnings are amber alert boxes.
  The next talent's glow pulses three times only when it changes, and not at all with Windows animations off, so the
  overlay never animates endlessly over the game. Not built: a user editor for custom auras (triggers, layouts).
