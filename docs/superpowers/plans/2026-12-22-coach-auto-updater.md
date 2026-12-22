# PoE2 Coach auto-updater Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** PoE2 Coach keeps up with the game by itself: it pulls game data and patch notes from public data sources, retrains when they change, and replaces the live Ollama model only when the new one scores at least as well.

**Architecture:**
- Three Python scripts in `training/`:
  - `sources.py` pulls the data and writes version stamps.
  - `make_dataset.py`, extended, turns the data into training examples.
  - `refresh.py` runs the whole cycle and is started by a Windows scheduled task.
- The app reads the coach's build stamp. It warns when a newer patch exists, and it hands the local model the latest patch changes with each question.

**Tech Stack:**
- Python 3.12, stdlib only for fetching and orchestration. The training venv (`F:\Poe2Assistant-training\venv`) is used for train/eval.
- llama.cpp `convert_hf_to_gguf.py` and `llama-quantize`, Ollama CLI, `schtasks`.
- .NET 8 / xUnit for the app part.

**Spec:** this document. Owner requests (2026-12-22):
- "Make sure the poe 2 model adjusts and updates with changes and updates to the game."
- "Save a copy of the model to repo, and impliment a complete auto updater for the model as well as a means of pulling data via data brokers and patches on the game."

## Design

**Data sources, checked 2026-12-22:**

| Source | What it gives | Version stamp | Notes |
|---|---|---|---|
| RePoE PoE2 (`https://repoe-fork.github.io/poe2/`): `base_items.min.json`, `mods.min.json`, `skill_gems.min.json` | Exact base stats, e.g. Rhoahide Coat evasion 168, plus mods and gems | Page title "RePoE - PoE2 version X" | Data © GGG; formats may change, so the parser skips what it doesn't recognise |
| poe2wiki "Version x.y.z" pages (MediaWiki API `https://www.poe2wiki.net/api.php`) | GGG patch notes and hotfixes | Newest Version page id (`patch_thread_id`) | The same source and id space as the app's C# `PatchFeed`; 2 s between requests |
| GGG passive tree export `https://github.com/grindinggear/poe2-skilltree-export` | Official tree | Latest commit sha (GitHub API) | Official |
| Path of Building PoE2 (`PathOfBuildingCommunity/PathOfBuilding-PoE2`, branch `dev`) | Formula/data version | Latest commit sha | MIT |
| poe2wiki cargo API (existing `fetch_wiki.py`) | Articles and facts | Fetch date | CC BY-NC-SA 3.0, personal use; Anubis lets our UA through today. If it's blocked, the run keeps the previous wiki snapshot |

Left out:
- poe.ninja: it returns 403 to scripts.
- poe2db: it has no API, and scraping it isn't needed.

Every fetch:
- sends the User-Agent `Poe2Assistant-coach/1.0 (personal, non-commercial)`
- waits 2 s between requests and retries with backoff, as `fetch_wiki.py` does
- puts no personal data in any request

**Refresh cycle (`refresh.py`), one run:**
1. **Lock.** Take a lock file in the work dir. If it's already held, exit 0 with the message "already running".
2. **Check.** Fetch only the version stamps (call `sources.stamps()` once per run) and compare them with `<work>/state.json`, which holds the stamps of the live model. Only `sources.TRIGGER_KEYS` (`repoe`, `patch_thread_id`, `tree_sha`) count as a change; `pob_sha` is recorded but informational, since PoB's `dev` branch moves with nearly every commit. If nothing changed and there's no `--force`, exit with "up to date". If a training run was paused earlier, resume it instead.
3. **Guard.** Before any GPU step, and every 60 s during training:
   - PoE2 (`PathOfExileSteam.exe`, `PathOfExile.exe`, `PathOfExile_x64.exe`) must not be running.
   - GPU memory used by other processes must be under 4 GiB (`nvidia-smi`).
   - If either check fails: stop the training child process (it checkpoints every 100 steps), write `paused` to the state, and exit. The next scheduled run resumes it.
4. **Fetch.** Pull everything into `<work>/data-<date>/`. RePoE, patch notes and the stamps come from `sources.py`; the wiki comes from `fetch_wiki.py`, copying the previous wiki snapshot first so only new files are fetched. Write `versions.json`.
5. **Dataset.** Run `make_dataset.py <data dir>`.
6. **Train.** Run `train.py <data dir> base\Qwen3-4B-Instruct-2507 runs\<date>`.
7. **Score.** Run `eval.py` on the new merged model, using the eval set of **this** data dir. Also score the live model (its merged dir, recorded in the state) on the same eval set, so the comparison is fair.
8. **Gate.** Swap only if the new math score ≥ live − 0.02 **and** the new facts score ≥ live − 0.02. Otherwise keep the live model, log why, and record the rejected run in the state.
9. **Ship.**
   - Convert to GGUF and quantise to Q4_K_M.
   - `ollama create poe2-coach-<date>`, then `ollama cp poe2-coach poe2-coach-prev`, then `ollama cp poe2-coach-<date> poe2-coach`.
   - Copy the adapter and a new `manifest.json` into the repo's `model/`. Never commit.
   - Write `%LOCALAPPDATA%\Poe2Assistant\coach.json` with `{version, game_patch, patch_thread_id, built_utc, math_right, fact_recall}`. `patch_thread_id` is `stamps()["patch_thread_id"]` copied unchanged: the poe2wiki Version page id, which the app compares with `PatchFeed` ids.
   - Update `state.json`.
10. **Clean.** Keep the newest 2 runs and data dirs plus the live one; delete older ones.

**Scheduling:**
- `refresh.py --install-task` registers the Windows scheduled task `Poe2Coach refresh` through `schtasks`. It runs every 6 hours and at logon, as the current user, using the venv's python.
- `--uninstall-task` removes the task. `--status` prints the state.
- Nothing else changes system settings.

**Dataset changes (`make_dataset.py`):**
- `dps_full` and `weapon_local` write each multiplication as its own line (`140 × 1.85 = 259`, `259 × 1.5 = 388.5`, …). The final number must be identical to today's.
- **Exact base-item facts** come from RePoE `base_items` (armour, evasion, energy shield, weapon damage range and attack speed, requirements), replacing wiki numbers when both exist.
- **Grounded examples (at least 2,000):** the user message carries a `Game data (patch <p>):` block with RePoE stats, a mod or a patch-note line, and the answer must use those numbers. In at least 25% of them, the block's numbers are deliberately changed from the real data ("after a patch"), so the model learns to trust the block over its memory.
- **Patch-note examples** from the patch threads: "What changed for <thing> in patch <p>?" answered with the note's own lines.
- Eval keeps 300 math + 300 facts and adds 100 grounded questions (`kind: "grounded:*"`). Grounded questions are scored like facts. `eval.py` prints a third score, `grounded`.

**App part (C#):**
- `CoachStamp` (Core) reads `%LOCALAPPDATA%\Poe2Assistant\coach.json`. A missing or bad file means no stamp. Never throw.
- **Stale warning:** when `UpdateMonitor` sees a poe2wiki Version page id newer than the stamp's `patch_thread_id`, the patch trigger's text gains the line "PoE2 Coach was built before this patch; it refreshes automatically when the game is closed."
- **Grounding:** `UpdateMonitor` saves the newest patch's facts (title, url, at most 40 change lines, at most 4,000 characters) to the agent state as `LatestPatch`. `AdvicePrompt.User` appends a `Recent patch changes (<title>):` block when one is set. Older patches aren't kept.
- **Settings:** in the Settings/Setup model area, show "PoE2 Coach: built <date> for patch <p> (math <x>%, facts <y>%)", or "not built yet".

## Global Constraints

- The GGG policy stays as verified 2026-12-21: no game input, no reading of game memory or files, and screen reads only on a key press. Nothing here touches the game.
- Training runs only while the game is closed and the GPU is free. It pauses when the game starts. A manual run outside the updater still waits for the owner's "start".
- The refresh never commits or pushes.
- The repo keeps the adapter (LFS), the manifest and the Modelfile in `model/`. The Q4 GGUF (2.4 GB) is over GitHub's 2 GB LFS per-file limit, so it stays out of the repo; `refresh.py --restore` rebuilds it from the adapter and the public base model.
- The work dir comes from the env var `POE2_TRAINING_DIR`, default `F:\Poe2Assistant-training`. The repo path comes from the script's location.
- Python is stdlib only, apart from the training venv packages already installed.
- `verify.ps1` must stay green. Python tests run with `python -m unittest discover -s training -p "test_*.py"`.

## Review Focus

1. A source is down or changed its format: the run keeps the previous snapshot for that source, logs it, and doesn't crash. Zero new examples must not lead to training.
2. The game starts mid-training: the child is stopped, the state says paused, and the next run resumes from the checkpoint and doesn't restart from step 0.
3. Two runs at once (task plus manual): the lock refuses the second.
4. A new model scores worse: the live `poe2-coach` is untouched and `poe2-coach-prev` is untouched.
5. Partial ship (Ollama down mid-swap): `poe2-coach` must never be left missing. Create the new tag first, then copy over it.

---

### Task 1: `training/sources.py`: data brokers and version stamps
**Files:** Create `training/sources.py`, `training/test_sources.py`.
**Interfaces:**
- `stamps() -> dict` returns `{"repoe": str|None, "patch_thread_id": int|None, "patch_title": str|None, "tree_sha": str|None, "pob_sha": str|None}`. Each source that fails gives None.
- `fetch_all(out_dir: str, previous: str|None) -> dict` writes `repoe_base_items.jsonl`, `repoe_mods.jsonl`, `repoe_gems.jsonl`, `patches.jsonl` (`{id,title,url,date,lines:[...]}`, newest 5 game-changing patches) and `versions.json`, then returns the versions. When a source fails it copies that source's files from `previous`.
- Pure helpers, so they can be tested offline: `parse_repoe_version(html) -> str|None`, `parse_patch_list(html) -> list[dict]`, `parse_patch_text(html) -> list[str]`, `base_item_rows(repoe_json: dict) -> list[dict]` (released items only: name, class, armour/evasion/energy_shield min-max, physical damage min-max, attack time→APS, crit, requirements).
- `changed(old: dict, new: dict) -> list[str]` returns the keys whose non-None value differs.
- [ ] Tests (offline, small inline HTML/JSON fixtures):
  - `parse_repoe_version` on `<title>RePoE - PoE2 version 1.0.0.5.3</title>`
  - `base_item_rows` gives Rhoahide Coat evasion 168 from a one-item dict
  - `changed` ignores None values
  - `parse_patch_list` reads the Version page id and title
- [ ] Implement, then run the unittest command → PASS.
- [ ] Live smoke: `python -I -X utf8 training/sources.py --stamps` prints real stamps. Report the output.

### Task 2: `make_dataset.py`: step-wise math, exact items, grounded and patch examples
**Files:** Modify `training/make_dataset.py`, `training/eval.py`; create `training/test_make_dataset.py`.
**Interfaces:** `main(d)` reads Task 1's files when present and still works without them.
- [ ] Tests:
  - `dps_full()` and `weapon_local()` answers contain one line per multiplication, and their `check` equals a direct recomputation.
  - A grounded example's answer contains the block's (changed) number.
  - The eval split has 300 math + 300 facts + 100 grounded (given enough data).
  - `eval.py` scores `grounded:*` like facts and prints the third score.
- [ ] Implement, then run the tests → PASS. Also run on the real `F:\Poe2Assistant-training\data` into a temp dir and report the counts per kind.

### Task 3: `training/refresh.py`: the cycle, guard, gate, ship, schedule
**Files:** Create `training/refresh.py`, `training/test_refresh.py`. Update `training/README.md` with the auto-updater section.
**Interfaces:**
- CLI: `--check`, `--force`, `--status`, `--install-task`, `--uninstall-task`, `--restore`.
- Pure functions:
  - `gate(new: dict, live: dict, slack=0.02) -> (bool, str)`
  - `game_running(tasklist_text: str) -> bool`
  - `gpu_busy(nvidia_smi_csv: str, own_pids: set[int], limit_mib=4096) -> bool`
  - `plan(state: dict, stamps: dict, force: bool) -> str`, one of `"up-to-date" | "resume" | "full"`
- [ ] Tests:
  - `gate` accepts equal scores and rejects math −3 pts.
  - `game_running` detects all three exe names.
  - `plan` returns `"resume"` when the state is paused.
  - The lock refuses a second holder.
  - The ship order is create-then-cp, checked with a fake runner that records commands.
- [ ] Implement, using `subprocess` with list args (no shell). Log to `<work>/refresh.log`.
- [ ] Run the tests → PASS. Then `python training/refresh.py --status` and `--check` live, and report.

### Task 4: App: coach stamp, stale warning, patch grounding
**Files:**
- Create `src/Poe2Assistant.Core/Advising/CoachStamp.cs`.
- Modify `Agent/UpdateMonitor.cs`, `Agent/UpdateAgent.cs` (`AgentState.LatestPatch`), `Advising/AdvicePrompt.cs`, and the Settings/Setup model area.
- Tests in `tests/Poe2Assistant.Tests/CoachStampTests.cs`.
- [ ] Tests:
  - `CoachStamp.Read` on a missing or corrupt file returns null.
  - A newer patch adds the stale line.
  - `AdvicePrompt.User` includes the latest patch block, capped at 4,000 characters.
  - Old `AgentState` JSON without `LatestPatch` still loads.
- [ ] Implement, then run `powershell -NoProfile -ExecutionPolicy Bypass -File verify.ps1` → PASS. Run `gfy edits` and report it.
