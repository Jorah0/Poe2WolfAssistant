"""LoRA fine-tune of the base model on the PoE2 dataset, then merge into one model folder.

Usage: python -X utf8 train.py <data dir with train.jsonl> <base model dir> <out dir>
Writes <out dir>/adapter (LoRA only) and <out dir>/merged (full bf16 model, ready to convert to GGUF).
"""
import os
import sys

import torch
from datasets import load_dataset
from peft import LoraConfig
from transformers import AutoModelForCausalLM, AutoTokenizer
from transformers.trainer_utils import get_last_checkpoint
from trl import SFTConfig, SFTTrainer


def main(data, base, out):
    tok = AutoTokenizer.from_pretrained(base)
    ds = load_dataset("json", data_files=os.path.join(data, "train.jsonl"), split="train")
    ds = ds.remove_columns([c for c in ds.column_names if c not in ("prompt", "completion")])
    # use_kernels=False: transformers 5 pulls Liger kernels from the Hub by default, and they need Triton (no Windows build)
    model = AutoModelForCausalLM.from_pretrained(base, dtype=torch.bfloat16, device_map={"": 0}, use_kernels=False)
    cfg = SFTConfig(
        output_dir=os.path.join(out, "ckpt"),
        num_train_epochs=2,
        # 8 filled the 24 GB card and spilled into system RAM (about 15x slower); 4 spilled too once ComfyUI shared
        # the card (steps went from ~7 s to 800+ s), so 2 leaves room for it
        per_device_train_batch_size=2,
        gradient_accumulation_steps=8,  # same 16 examples per update, so resuming a batch-4 checkpoint stays exact
        learning_rate=1e-4,
        lr_scheduler_type="cosine",
        warmup_steps=0.03,  # transformers 5: a float below 1 is a share of all steps
        max_length=1024,
        completion_only_loss=True,  # learn the answers, not the system prompt and questions
        bf16=True,
        gradient_checkpointing=True,
        logging_steps=25,
        save_strategy="steps",  # run1 saved per epoch and lost 278 steps when it stopped; 100 steps is ~15 minutes
        save_steps=100,
        save_total_limit=1,
        report_to="none",
        seed=7,
    )
    lora = LoraConfig(r=32, lora_alpha=64, lora_dropout=0.05, task_type="CAUSAL_LM",
                      target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"])
    trainer = SFTTrainer(model=model, args=cfg, train_dataset=ds, processing_class=tok, peft_config=lora)
    trainer.train(resume_from_checkpoint=get_last_checkpoint(cfg.output_dir))  # None (fresh start) when there is none
    trainer.model.save_pretrained(os.path.join(out, "adapter"))
    merged = trainer.model.merge_and_unload()
    merged.save_pretrained(os.path.join(out, "merged"), safe_serialization=True)
    tok.save_pretrained(os.path.join(out, "merged"))
    print("saved", os.path.join(out, "merged"))


if __name__ == "__main__":
    main(*sys.argv[1:4])
