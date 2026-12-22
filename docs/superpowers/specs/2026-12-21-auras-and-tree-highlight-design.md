# Mechanic auras and in-game passive tree highlight (design, 2026-12-21)

Owner requests (2026-12-21): "make sure it can read the monitor and overlay a weak aura style effect to track the
details and choices for nodes and more"; "It should show weak aura like the same style that weak aura's do in wow,
overhead display and an outline that looks organic to the game like highlighting. Do the same for certain key
mechanics to make it easier to track, follow, and more"; "Any and all mechanics listed by the poe 2 page and timings
on certain things if possible, allow the user to toggle on and off certain ones. Or just turn off or on the auras".
Picked: approach 3 for A (screen + log + build triggers); for B both approaches, "two to verify it".

## Intent

While playing, the player should not have to watch the corner panel or remember mechanics: what matters right now
appears as WoW-WeakAuras-style auras over the character (icons that glow, count down and fade), and when the in-game
passive tree is open, the talents to take glow on the game's own tree like the game's own highlighting.

## Goals
- **A. Mechanic auras.** One aura system whose triggers come from three sources: the screen (pixels), the game log
  (Client.txt) and the build data the app already has (PoB code, GGG, guide, tracker). Shown overhead, centred above
  the character, as icon tiles and bars with glow, a countdown sweep and fade in/out.
- Mechanics: the catalogue covers every mechanic on poe2wiki.net that one of the three sources can detect, each with
  its wiki one-liner. Mechanics that no source can see are listed in Settings as "can't be tracked (why)", so the
  owner sees the list was covered, not silently trimmed.
- Timings where the source gives them: zone/map timer, time since death, fight time and time-to-kill (from the
  existing `FightMeter`), buff/debuff remaining time when the buff bar shows it.
- **Toggles:** a master switch (Settings and a hotkey, default Alt+Shift+W) and one switch per aura, grouped by
  category, with a search box. Off auras cost nothing: no screen read runs for an aura that is off, and none at all
  when every screen aura is off or the master switch is off.
- **B. Tree highlight.** When the in-game passive tree is open, the tracker's picks glow on it: guide picks green with
  their order number, the AI's pick blue, the next one brighter (same colours and rules as the existing talent tracker
  and Passive route tab). Position from matching the screen picture to the tree layout (B1), checked and corrected
  by the node the player hovers (B2).

## Non-goals
- A user editor for custom auras (triggers, layouts) — still not built, as in the main spec.
- Per-hit damage, enemy debuffs, anything not on screen, in the log or in the build data.
- Languages other than English, resolutions other than 3840x2160 for the first version (regions stay fractions of
  the game window, as everywhere else, so other sizes can be tuned later).

## Anti-goals (a failure even if it works)
- Any input to the game, reading game memory or network, changing game files. Pixels, the log and the cursor
  position (read only, `GetCursorPos`) only — same rule as the main spec.
- A glow on the wrong node. When the fit is not confident, show nothing on the tree.
- Endless animation over the game (owner rule from the aura work): glow is static; a pulse runs 3 times when an aura
  starts or the next node changes; a countdown sweep moves only while its timer runs.
- Hurting the game's frame rate: screen reads stay within a measured budget (below), and only while PoE2 is in
  front.

## Constraints from the existing app
- .NET 8 WPF; `Auras` (tiles, bars, alert boxes, halo pulse) and `TalentTracker` exist and are reused, not copied.
- Screen capture is `Graphics.CopyFromScreen` of a fraction region of the game window (`OcrRegion.ToPixels`); OCR is
  `Windows.Media.Ocr`. The boss bar maths (`BossBar`, `FightMeter`) exists in Core; the app no longer samples it live (GGG policy, below).
- Log events today: `LevelUp`, `AreaGenerated`, `ZoneEntered`, `Slain`, `WhisperReceived` (`ClientLogParser`).
- Tree layout: `PassiveTree` nodes carry `Pos` (tree units, from PoB-PoE2's `tree.json` orbit maths).
- Settings are `AppSettings` (JSON, new keys get defaults; hotkeys merge new defaults in, `TryAdd`).
- PoE2 runs in Windowed Fullscreen (exclusive fullscreen hides overlays), already in first-run help.

## Approaches considered

**A — where triggers come from.** (1) Log and build data only: reliable, almost free, but blind to combat.
(2) Screen only: sees the most, needs tuning and CPU. **(3) Both, picked by the owner:** each aura names its source,
so cheap reliable sources carry what they can and the screen fills the rest.

**B — where the nodes are on screen.** (1) Match the screen picture to the tree layout: follows pan and zoom by
itself, needs tuning screenshots. (2) Learn from hovering: exact, but goes stale on every pan or zoom. (3) Glow on a
copy of the tree in our own window: already exists (Planner → Passive route), not the in-game feel. **Owner picked
1 and 2 together: 1 places the glow, 2 verifies and corrects it.**

## Design

### Parts

Core (no WPF, unit-tested):
- `Auras/MechanicCatalog` — the list of mechanics: id, name, category (Life & resources, Flasks, Ailments on you,
  Buffs & charges, Boss, Zone & timers, Build, Guide & tree), source (Screen/Log/Build/None), wiki one-liner, default
  on/off, and for None the reason. Shipped as `mechanics.json` in the app. It is produced from the wiki article dump
  (`training/fetch_wiki.py` data) by a small script in `training/` plus hand review; the review result is what is
  checked in, so the app never needs the dump.
- `Auras/AuraEngine` — pure: takes the latest readings (screen, log, build) and the toggles, returns the auras to show
  (`ActiveAura(Id, Label, Icon, Severity, Progress 0..1?, Remaining?, Started)`), with start/stop edges for the pulse.
- `Auras/ScreenReadings` analysers — pure functions on a BGRA byte buffer + region: globe fill % (life, mana, ES),
  flask charge fill per slot, buff-bar icon match, buff duration bar fill, boss bar (reuse `BossBar`).
- `Tree/TreeRegistration` — fits screen ↔ tree (B1) and applies hover corrections (B2); pure.

App:
- `GameFrameSampler` — one capture of the whole game window per tick (one `CopyFromScreen`, not one per aura), handed
  to every enabled analyser. Runs only when PoE2 is in front and at least one enabled aura needs the screen.
  Default 4 ticks/s (Settings, 1–10).
- `AuraLayerWindow` — a transparent, click-through, topmost window over the game window. It draws the overhead group
  and the tree glow. Placed by default centred, 38% down the game window (above the character); moved with the
  existing Alt+Shift+O move mode and saved like the overlay's position.
- Settings → new "Auras" tab: master switch, read rate, size, per-aura switches by category with search, and the
  "can't be tracked" list.

### Mechanics by source (first catalogue; the builder completes it from the wiki dump)
- **Screen:** life / mana / ES low (globe fill below a set %, default 35%); ES broken; flask ready / empty per slot;
  ailments and status on the player matched from the buff bar (e.g. Ignited, Chilled, Frozen, Shocked, Electrocuted,
  Bleeding, Poisoned, Cursed); power / frenzy / endurance charges; buff remaining time where the bar shows it; boss
  life %, fight time and time-to-kill (from `FightMeter`).
- **Log:** zone and map timer (from `ZoneEntered`/`AreaGenerated`), level-up, deaths this session and time since
  the last one, whispers (trade). New parser lines are allowed if found in real Client.txt (e.g. boss dialogue lines
  that mark a fight start), each with a test from a real log line.
- **Build:** resistance below cap, unspent passive points (level vs allocated), the guide's next step, the tracker's
  next talent.

### Look (WeakAuras feel, the app's own art)
- Icon tile: rounded square, the mechanic's icon (wiki image, cached locally) or a glyph, a coloured border by
  severity (info blue, warning amber, danger red), static soft glow, label under it, remaining time as a number and a
  clockwise sweep darkening the tile as time runs out.
- Bars (boss, globes when low): the existing `Auras.Bar` look.
- Fade in 150 ms, fade out 250 ms; the 3-time halo pulse from `Auras.Halo` when an aura starts.
- Group grows sideways from the centre; at most 8 tiles (rest drop by priority danger > warning > info) — the
  overflow count shows as "+N".

### B: the tree highlight
1. **Tree open?** Once a second while PoE2 is in front and the tree aura is on, OCR a small header region (the
   passive points text / title); open = the expected words are read. While open, the sampler runs for the tree.
2. **B1 fit.** Find node centres in the frame (bright allocated nodes are the strongest marks; the builder chooses the
   detector from real screenshots). Fit scale + translation (the tree never rotates) to the layout's `Pos` of the
   allocated nodes the app knows (PoB/GGG), with a consensus method that ignores stray points. Accept when enough
   nodes agree within a pixel tolerance; otherwise hide the glow.
3. **B2 verify.** When a node tooltip is open, OCR its title near the cursor and read the cursor position. If the name
   matches the node the fit puts under the cursor, the fit is confirmed; if not, re-anchor the translation on the
   hovered node (a name shared by many small nodes is resolved as the one nearest the cursor under the current
   scale). With no B1 fit, two hovered nodes at least 200 px apart give the fit directly; it stays until the screen
   no longer agrees with it (pan or zoom).
4. **Draw.** Soft rings around the guide's next nodes (green, numbered) and the AI's pick (blue), size by node kind and
   the fitted scale; a gentle radial glow in the game's warm tone so it reads as the game's own highlight. The next
   node pulses 3 times when it changes.

### Performance budget
Measure first-run and steady state on the owner's PC (4K, game running): capture + analysers at 4/s must stay below
3% of one CPU core on average and never block the UI thread; the tree fit below 30 ms per frame. If over, lower the
rate or the region, never skip the rules above.

### Errors and states
- Game not in front / minimised: auras hidden, no capture.
- OCR language pack missing: tree aura shows "can't read the screen: add English OCR in Windows Settings" once, the
  other auras keep working.
- Screenshot regions not tuned for the player's resolution: Screen auras show "not tuned for <w>x<h>" in Settings,
  the rest keeps working.
- Every reading is timestamped; a reading older than 2 s is treated as unknown (aura off), never as the last value.

### Testing
- Unit tests for each analyser on real 4K screenshots the owner provides (fixtures in `tests/.../Fixtures/screens/`)
  and on synthetic images (drawn globes, bars, a tree drawn from the layout at a known scale and offset → the fit
  recovers it within 2 px; with 30% stray points; with too few points → no fit).
- `AuraEngine` tests: toggles, master switch, stale readings, start/stop edges, the 8-tile cap.
- Log parser tests for any new line, from real log lines.

## Needed from the owner
4K screenshots (PNG, Windowed Fullscreen, default UI scale): normal play with a few buffs and flasks, a boss fight
with the boss bar, the passive tree open at three zoom levels, the tree with a node tooltip open, and a short piece
of Client.txt around a boss fight. Until they arrive, screen regions are labelled unverified guesses, as with the
boss bar.

## Decisions after the builder check (2026-12-21)

The owner said "Do the fine tune, implement, and more", so the recommended picks below stand; the owner can override
them.

- **Our own windows are hidden from screen capture** (`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`, Windows 10
  2004+) on the overlay, the aura layer and the DPS meter, so the readers never see our own glow or panel. Trade-off
  the owner accepted: they also don't appear in OBS/Discord streams, recordings or screenshots. A Settings switch
  "Show the overlay in recordings" turns it off (the screen readers then warn that they may see our own drawings).
- **Main tree first.** The ascendancy panel glow comes after; until then ascendancy picks are left out of the tree
  glow and the aura says "ascendancy picks: see the Planner".
- **Screen auras ship off and labelled "not verified"** until tuned on the owner's screenshots; log and build auras
  ship on.
- **The mechanics list** is poe2wiki.net's game-mechanics category (fetched read-only by a script in `training/`;
  this is a data fetch, not model training), reviewed into `mechanics.json`.

## Reference screenshots (owner request 2026-12-21)

"Allow it to take pictures on start of play to act as a reference for development on next run." GGG's developer
policy (verified 2026-12-21 on pathofexile.com/developer/docs) says "Reading from the screen or clipboard may only be
performed once per manual key press", and breaking it risks account termination. So the app never captures on its
own: at the start of play it *asks* for the next shot on a checklist (normal play, buffs and flasks, boss bar, tree at
three zooms, tree with a tooltip), and each Alt+Shift+P press takes one PNG plus the last 300 lines of Client.txt.
On by default (Settings switch, local only, may include chat); saved under
`%LOCALAPPDATA%\Poe2Assistant\reference\<date>\`, newest 40 kept, the checklist remembered across runs. Our windows
are excluded from capture, so the shots are the bare game: the tuning input the screen auras and tree fit need.

The same policy made screen auras and the tree glow key-press driven (one frame per press of the Tree hotkey), not
4 reads a second; the DPS meter's live boss-bar reading was removed. Log and build auras stay live.

## Builder's calls
Node and icon detection methods, thresholds, the exact catalogue entries after reading the wiki dump, the icon set,
and the build order: A (log + build auras, the window, toggles) → A (screen auras) → B.
