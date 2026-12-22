# Character autodetection and in-play tips Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Know the played character without typing it, follow switches, and give tips during play without a PoB code.

**Architecture:** A Core `CharacterDetector` counts level-ups from Client.txt since the game started; GGG's
`current` flag and the Settings name override it. The app's existing Settings-change reconfigure path becomes
`ApplyCharacterChange()`, shared by Settings and detection. PoB codes are kept per character.

**Tech Stack:** .NET 8, WPF app, xUnit tests, `verify.ps1`.

**Spec:** `docs/superpowers/specs/2026-12-21-character-autodetect-design.md`

## Global Constraints
- No new screen or clipboard reads; GGG API only through `GggApiClient` (User-Agent, rate-limit headers kept).
- Settings name, when typed, always wins over detection.
- Verify: `powershell -NoProfile -ExecutionPolicy Bypass -File verify.ps1` (build `-warnaserror` + tests).

## Review Focus
- After a restart the remembered character is kept until another name reaches its 2nd level-up this game session.
- `[SCENE] Set Source [(null)]` / `[(unknown)]` never become a zone; the same zone logged twice is one event.
- A character with no saved PoB code gets no build (never the previous character's), except the one-time migration.
- Typing a name in Settings while a name was detected switches to the typed one at once.
- Old settings.json files (no `PobCodes`, no `DetectedCharacter`) load and keep working.

---

### Task 1: Zones from `[SCENE] Set Source`
**Files:** Modify `src/Poe2Assistant.Core/Logs/ClientLogParser.cs`, `src/Poe2Assistant.Core/AssistantEngine.cs` (`OnLogEvent`); Test: the existing ClientLogParser test file.
- [ ] Test: `...[INFO Client 42364] [SCENE] Set Source [The Riverbank]` parses to `ZoneEntered(.., "The Riverbank")`; `[(null)]` and `[(unknown)]` parse to null.
- [ ] Test: engine given the same `ZoneEntered` twice records one "Entered" event.
- [ ] Implement: `SceneRx` `^\[SCENE\] Set Source \[(.+)\]$`, skip names starting with `(`; engine returns early when `z.Zone == session.Zone`.

### Task 2: `CharacterDetector`
**Files:** Create `src/Poe2Assistant.Core/Logs/CharacterDetector.cs`; Test `tests/Poe2Assistant.Tests/CharacterDetectorTests.cs`.
**Produces:** `sealed class CharacterDetector(string? remembered)` with `string? Current`, `bool OnLevelUp(string name)`
(true when Current changed), `bool OnApiCurrent(string name)`, `void GameStarted()` (clears counts).
- [ ] Tests: null start → first level-up claims; remembered "A", "B" levels once → still A, twice → B;
  in a party, A 3 / B 2 stays A; ties keep Current; names compare case-insensitively; GameStarted resets counts.
- [ ] Rule: a name takes over when its count ≥ 2 and > Current's count (Current null: count ≥ 1).

### Task 3: Settings: detected name and per-character PoB
**Files:** Modify `src/Poe2Assistant.Core/Settings/AppSettings.cs`; Test `tests/Poe2Assistant.Tests/GggAndSettingsTests.cs`.
**Produces:** `string? DetectedCharacter`, `Dictionary<string,string> PobCodes`, `[JsonIgnore] string? ActiveCharacter`
(= CharacterName ?? DetectedCharacter), `string? PobFor(string? character)`, `void SetPob(string? character, string code)`.
- [ ] Tests: `PobFor` returns that character's code; with `PobCodes` empty returns `LastPobCode` (migration); with
  other characters stored returns null; `SetPob` writes both; round-trip save/load; `ActiveCharacter` not serialised.

### Task 4: GGG `current` character
**Files:** Modify `src/Poe2Assistant.Core/Ggg/GggApiClient.cs`; Test `GggAndSettingsTests.cs`.
**Produces:** `Task<string?> CurrentCharacterAsync(string accessToken, CancellationToken ct)` on `GET /character/poe2`.
- [ ] Tests: returns the name with `"current": true`; none marked → null; 401 → `ApiAuthException`; User-Agent sent.

### Task 5: Engine: tips without PoB, header names the character
**Files:** Modify `src/Poe2Assistant.Core/AssistantEngine.cs`; Test existing engine tests.
**Produces:** `bool CharacterDetected { get; set; }`, `void ClearBuild()`.
- [ ] Tests: a level-up with no build runs the local advisor (request `Build == null`); the AI line ends with
  "(rough: no PoB)"; header starts "WolfieVT (detected) · Lv"; `ClearBuild` empties build, frontier, tree.

### Task 6: App wiring
**Files:** Modify `src/Poe2Assistant.App/Composition.cs`, `SettingsWindow.xaml(.cs)`, `SetupWindow.xaml.cs`.
- [ ] Every read of `_settings.CharacterName` outside the Settings window uses `ActiveCharacter`.
- [ ] `ApplyCharacterChange()` = the Settings-change block + load `PobFor(active)` or `ClearBuild()`; used by Settings and detection.
- [ ] `PollLog`: when no typed name, `LevelUp` → `_detector.OnLevelUp` before `OnLogEvent`; on change save
  `DetectedCharacter` and `ApplyCharacterChange()`. `GameChange.Started` → `GameStarted()`.
- [ ] `RefreshFromApiAsync`: no typed name → `CurrentCharacterAsync` first; no active name → "Play until you level up once, or type the name in Settings".
- [ ] `LoadPobAsync` saves with `SetPob(ActiveCharacter, code)`. Settings name box hint: "leave empty to detect".
- [ ] verify.ps1 green; launch the exe with `--tray`, check no crash.
