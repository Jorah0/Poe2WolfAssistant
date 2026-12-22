"""Score a model on the held-out eval.jsonl.

Usage:
  python -X utf8 eval.py <eval.jsonl> hf <model dir> [limit]      (transformers, on the GPU)
  python -X utf8 eval.py <eval.jsonl> ollama <model name> [limit]  (a model already in Ollama)

Math: right when the model's answer holds the exact result (within 0.5%, or 0.15 for small numbers).
Facts: the share of the reference answer's numbers (or, with none, its longer words) that the reply also has.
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


def main(path, backend, model, limit=None):
    rows = [json.loads(l) for l in open(path, encoding="utf-8")]
    if limit:
        rows = rows[::max(1, len(rows) // int(limit))][:int(limit)]  # spread over math and facts
    prompts = [r["prompt"] for r in rows]
    replies = hf_generate(model, prompts) if backend == "hf" else ollama_generate(model, prompts)
    math, facts = [], []
    tag = os.path.basename(model.rstrip("/\\")).replace(":", "_")
    with open(f"{path}.{tag}.out.jsonl", "w", encoding="utf-8") as f:
        for r, reply in zip(rows, replies):
            ref = r["completion"][0]["content"]
            if r["kind"].startswith("math:"):
                score = float(math_ok(reply, r["check"]))
                math.append(score)
            else:
                score = fact_recall(reply, ref)
                facts.append(score)
            f.write(json.dumps({"kind": r["kind"], "check": r["check"], "score": score, "reply": reply}) + "\n")
    print(f"{model}: math {sum(math) / max(1, len(math)):.1%} right of {len(math)}, "
          f"facts {sum(facts) / max(1, len(facts)):.1%} recall over {len(facts)}")


if __name__ == "__main__":
    main(*sys.argv[1:5])
