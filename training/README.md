# PoE2 Coach: the local model

A small model for Ollama, fine-tuned only on Path of Exile 2 data and on PoE2 math worked step by step. It is a LoRA
fine-tune of Qwen3-4B-Instruct-2507 (Apache-2.0), about 2.5 GB at Q4_K_M, so it runs beside the game.

Everything big lives outside the repo, in `F:\Poe2Assistant-training` (venv, base model, data, checkpoints).

| Step | Command (from `F:\Poe2Assistant-training`) | Output |
| --- | --- | --- |
| 1. Wiki data | `python -I -X utf8 <repo>\training\fetch_wiki.py data` | `data\*.jsonl` (resumable; pauses 2 s per request) |
| 2. Dataset | `python -I -X utf8 <repo>\training\make_dataset.py data` | `data\train.jsonl`, `data\eval.jsonl` (300 math + 300 facts held out) |
| 3. Fine-tune | `venv\Scripts\python -X utf8 <repo>\training\train.py data base\Qwen3-4B-Instruct-2507 run1` | `run1\adapter`, `run1\merged` |
| 4. Score | `venv\Scripts\python -X utf8 <repo>\training\eval.py data\eval.jsonl hf run1\merged` (and the base folder, to compare) | math right %, fact recall % |
| 5. GGUF | llama.cpp `convert_hf_to_gguf.py run1\merged --outtype f16`, then `llama-quantize … Q4_K_M` | `poe2-coach-q4_k_m.gguf` |
| 6. Ollama | copy `training\Modelfile` next to the GGUF, `ollama create poe2-coach -f Modelfile` | model `poe2-coach` |

Then in the app: Settings → In-game Ollama model → `poe2-coach`.

Notes:
- Ollama 0.40 on Windows can't import safetensors (that path needs MLX, which isn't available on Windows), so step 5's GGUF is the only way in.
- Train with the game closed: it uses most of the 24 GB GPU.
- The math answers in the dataset are computed in code, with the same formulas the app's BuildMath uses (PoB-PoE2 v0.27.0),
  so the model learns exact results.
- Wiki text is CC BY-NC-SA 3.0 (poe2wiki.net): the model is for personal, non-commercial use.

## Auto-updater (`refresh.py`)

`refresh.py` keeps the coach in step with the game. Run it with the venv's python from anywhere; the work dir is
`%POE2_TRAINING_DIR%` (default `F:\Poe2Assistant-training`).

| Command | What it does |
| --- | --- |
| `venv\Scripts\python -X utf8 <repo>\training\refresh.py --install-task` | registers the task `Poe2Coach refresh` (every 6 hours and 10 minutes after logon, as you, never two at once) |
| `… refresh.py --uninstall-task` | removes it |
| `… refresh.py --check` | fetches the version stamps only and says what a run would do |
| `… refresh.py --status` | prints `state.json`: the live model, a paused run, rejected runs |
| `… refresh.py` / `--force` | one cycle (`--force`: even when nothing changed) |
| `… refresh.py --restore` | rebuilds `poe2-coach` from `model/adapter_model.safetensors` and the base model (downloaded only if `base\` is missing) |

One cycle:

1. Takes `refresh.lock`; a second run exits with "already running".
2. Fetches the version stamps (`sources.py`): RePoE version, newest poe2wiki "Version" page id, GGG's tree export and
   PoB-PoE2 commits. Only RePoE, the patch page and the tree trigger a retrain. Nothing new: it stops ("up to date").
3. Fetches into `data-<date>\`: RePoE and patch notes (`sources.py`), the wiki (`fetch_wiki.py`, keeping the previous
   article texts). A source that's down keeps its previous snapshot; if the changed source itself failed, it stops.
4. `make_dataset.py`, then `train.py` into `runs\<date>\`, then `eval.py` on the new model **and** the live one, on the
   new eval set.
5. Ships only if math and facts are each no more than 2 points below the live model. Then: GGUF Q4_K_M,
   `ollama create poe2-coach-<date>`, `ollama cp poe2-coach poe2-coach-prev`, `ollama cp poe2-coach-<date> poe2-coach`,
   the adapter and `manifest.json` copied into `model\` (not committed), and `%LOCALAPPDATA%\Poe2Assistant\coach.json`
   for the app. A worse model is logged and its stamps aren't retried (the last 10 rejected runs are kept in the state).
   The state names the new model as soon as `poe2-coach` is swapped; if the repo copy fails after that, `--status`
   shows `repo_copy_pending` and the log says what to copy.
6. Keeps the newest 2 runs and data dirs besides the live one.

A cycle that fails before training (the dataset build fails or comes out empty) deletes its data dir and waits 24 hours
before trying the same stamps again; new stamps or `--force` retry at once. A source that failed to download is retried
at the next run.

Training and scoring run only while PoE2 is closed and other programs use under 4 GB of the GPU, checked every minute.
If the game starts, the child is stopped, the state says `paused`, and the next run resumes from the last checkpoint
(every 100 steps). On Windows `nvidia-smi` can't tell per-process memory, so while training only the game check pauses it.
Everything is logged to `refresh.log`. The first run after installing has no stamps for the current model (run1), so it
retrains once with the new data sources. To undo a shipped model: `ollama cp poe2-coach-prev poe2-coach`.

Needs, for a cycle and for `--restore` (both check first and name what's missing):

- `ollama` and `llama-quantize` (winget `ggml.llamacpp`) on PATH;
- `llama.cpp\convert_hf_to_gguf.py` in the work dir (`git clone https://github.com/ggml-org/llama.cpp`);
- the venv in the work dir with torch, transformers, peft, trl, huggingface_hub and gguf (`--restore` downloads only
  the base model, and only when `base\` is missing).

The task runs with no time limit (training pauses itself when the game starts) and opens no console windows. If
refresh.py fails while train.py or eval.py runs, it stops that child first, so the next run doesn't start a second one.
