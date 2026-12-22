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
