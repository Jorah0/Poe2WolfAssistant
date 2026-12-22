"""Score a model on the held-out eval.jsonl.

Usage:
  python -X utf8 eval.py <eval.jsonl> hf <model dir> [limit]      (transformers, on the GPU)
  python -X utf8 eval.py <eval.jsonl> ollama <model name> [limit]  (a model already in Ollama)

Math: right when the model's answer holds the exact result (within 0.5%, or 0.15 for small numbers).
Facts: the share of the reference answer's numbers (or, with none, its longer words) that the reply also has.
Grounded (kind "grounded:*", questions carrying a game-data block): scored like facts, printed as a third score.
Writes <eval.jsonl>.<model>.out.jsonl with every reply, so a score can be checked by eye.
"""
import json
import os
import re
import sys
import urllib.request

NUM = re.compile(r"-?\d+(?:\.\d+)?")


def math_ok(reply, check):
    tail = reply.split("**Answer:**")[-1] if "**Answer:**" in reply else reply[-300:]
    if check in ("A", "B"):  # gear_compare: the reply must name the right ring and not the other one
        named = set(re.findall(r"\bRing ([AB])\b", tail, re.I))
        return {n.upper() for n in named} == {check} or (not named and re.search(rf"\b{check}\b", tail) is not None)
    want = float(check)
    return any(abs(float(n) - want) <= max(0.15, abs(want) * 0.005) for n in NUM.findall(tail.replace(",", "")))


def fact_recall(reply, ref):
    keys = set(NUM.findall(ref)) or {w for w in re.findall(r"[a-z]{5,}", ref.lower())}
    if not keys:
        return 1.0
    have = set(NUM.findall(reply)) if NUM.findall(ref) else set(re.findall(r"[a-z]{5,}", reply.lower()))
    return len(keys & have) / len(keys)


def hf_generate(model_dir, prompts):
    import torch
    from transformers import AutoModelForCausalLM, AutoTokenizer
    tok = AutoTokenizer.from_pretrained(model_dir, padding_side="left")
    model = AutoModelForCausalLM.from_pretrained(model_dir, dtype=torch.bfloat16, device_map={"": 0}, use_kernels=False)
    out = []
    for i in range(0, len(prompts), 16):
        batch = [tok.apply_chat_template(p, tokenize=False, add_generation_prompt=True) for p in prompts[i:i + 16]]
        enc = tok(batch, return_tensors="pt", padding=True).to(0)
        with torch.no_grad():
            gen = model.generate(**enc, max_new_tokens=512, do_sample=False)
        out += tok.batch_decode(gen[:, enc["input_ids"].shape[1]:], skip_special_tokens=True)
        print(f"  {len(out)}/{len(prompts)}", flush=True)
    return out


def ollama_generate(name, prompts):
    out = []
    for p in prompts:
        body = json.dumps({"model": name, "messages": p, "stream": False,
                           "options": {"temperature": 0, "num_predict": 512}}).encode()
        req = urllib.request.Request("http://localhost:11434/api/chat", body, {"Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=300) as r:
            out.append(json.load(r)["message"]["content"])
    return out


def score(rows, replies):
    """-> ({"math": [...], "facts": [...], "grounded": [...]}, per-row output). Grounded answers are scored like facts."""
    s, out = {"math": [], "facts": [], "grounded": []}, []
    for r, reply in zip(rows, replies):
        if r["kind"].startswith("math:"):
            v, k = float(math_ok(reply, r["check"])), "math"
        else:
            v, k = fact_recall(reply, r["completion"][0]["content"]), "grounded" if r["kind"].startswith("grounded:") else "facts"
        s[k].append(v)
        out.append({"kind": r["kind"], "check": r["check"], "score": v, "reply": reply})
    return s, out


def summary(model, s):
    avg = lambda k: f"{sum(s[k]) / len(s[k]):.1%}" if s[k] else "n/a"  # n/a, not 0.0%: an old eval file has no grounded rows
    return (f"{model}: math {avg('math')} right of {len(s['math'])}, facts {avg('facts')} recall over {len(s['facts'])}, "
            f"grounded {avg('grounded')} recall over {len(s['grounded'])}")


def main(path, backend, model, limit=None):
    rows = [json.loads(l) for l in open(path, encoding="utf-8")]
    if limit:
        rows = rows[::max(1, len(rows) // int(limit))][:int(limit)]  # spread over math, facts and grounded
    prompts = [r["prompt"] for r in rows]
    replies = hf_generate(model, prompts) if backend == "hf" else ollama_generate(model, prompts)
    s, out = score(rows, replies)
    tag = os.path.basename(model.rstrip("/\\")).replace(":", "_")
    with open(f"{path}.{tag}.out.jsonl", "w", encoding="utf-8") as f:
        f.writelines(json.dumps(o) + "\n" for o in out)
    print(summary(model, s))


if __name__ == "__main__":
    main(*sys.argv[1:5])
