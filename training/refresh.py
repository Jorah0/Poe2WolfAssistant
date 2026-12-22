"""PoE2 Coach auto-updater: pull game data, retrain when the game changed, ship the new model only if it scores as well.

Run with the training venv's python (the scheduled task does):
  refresh.py                    one cycle: check stamps, fetch, dataset, train, score, gate, ship, clean
  refresh.py --force            the same, even when nothing changed
  refresh.py --check            print what a cycle would do (fetches the version stamps only)
  refresh.py --status           print the state (live model, paused run, rejected runs)
  refresh.py --install-task     register the Windows task "Poe2Coach refresh": every 6 hours and at logon
  refresh.py --uninstall-task   remove it
  refresh.py --restore          rebuild the live Ollama model from the repo's model/ adapter and the public base model

Work dir: %POE2_TRAINING_DIR% (default F:\\Poe2Assistant-training); log in <work>/refresh.log, state in <work>/state.json.
Training runs only while PoE2 is closed and the GPU is free; it pauses (and the next run resumes from the checkpoint)
when the game starts. The live `poe2-coach` is replaced only after the new tag exists, and never on a worse score.
Never commits or pushes: it only copies the new adapter and manifest into the repo's model/ folder.
"""
import csv, hashlib, json, logging, os, re, shutil, subprocess, sys, time
from dataclasses import dataclass
from datetime import datetime, timezone
from xml.sax.saxutils import escape

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import fetch_wiki  # noqa: E402
import sources  # noqa: E402
from make_dataset import patch_label  # noqa: E402

MODEL, PREV = "poe2-coach", "poe2-coach-prev"
BASE_ID = "Qwen/Qwen3-4B-Instruct-2507"
TASK = "Poe2Coach refresh"
GAME_EXES = {"pathofexilesteam.exe", "pathofexile.exe", "pathofexile_x64.exe"}
GPU_LIMIT_MIB = 4096
GUARD_EVERY = 60  # seconds between guard checks while a GPU child runs
KEEP = 2  # newest runs and data dirs kept, besides the live and paused ones
WIKI_FILES = [t + ".jsonl" for t in fetch_wiki.TABLES] + ["intros.jsonl", "articles.jsonl"]
REJECTED_KEPT = 10
FAIL_BACKOFF_H = 24  # a cycle that failed before training retries the same stamps after this many hours
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)  # the task runs under pythonw: no console flash per child
log = logging.getLogger("refresh")


@dataclass
class Cfg:
    work: str
    repo: str

    def p(self, *a):
        return os.path.join(self.work, *a)

    @property
    def venv_py(self):
        return self.p("venv", "Scripts", "python.exe")

    @property
    def base(self):
        return self.p("base", "Qwen3-4B-Instruct-2507")

    @property
    def model_dir(self):
        return os.path.join(self.repo, "model")


def default_cfg():
    return Cfg(os.environ.get("POE2_TRAINING_DIR") or r"F:\Poe2Assistant-training", os.path.dirname(HERE))


# ---- pure functions (offline-testable) ----

def gate(new, live, slack=0.02):
    """Ship only when math and facts are each no more than `slack` below the live model's, on the same eval set."""
    bad = [f"{k} {new[k]:.3f} < live {live[k]:.3f} - {slack}" for k in ("math", "facts") if new[k] < live[k] - slack - 1e-9]
    return (not bad, "; ".join(bad) or f"math {new['math']:.3f} (live {live['math']:.3f}), facts {new['facts']:.3f} (live {live['facts']:.3f})")


def game_running(tasklist_text):
    """`tasklist /fo csv /nh` output -> is a PoE2 client running."""
    return any(row and row[0].strip().lower() in GAME_EXES for row in csv.reader(tasklist_text.splitlines()))


def gpu_busy(nvidia_smi_csv, own_pids, limit_mib=GPU_LIMIT_MIB, total_used=None):
    """`nvidia-smi --query-compute-apps=pid,used_memory --format=csv,noheader,nounits` -> do other processes use
    limit_mib or more. Windows (WDDM) reports [N/A] per process: then the card's total (`total_used`) is used, but only
    while none of ours runs, since the total would include it.
    ponytail: during training on WDDM only the game check can pause it; per-process VRAM needs NVML/ETW to do better."""
    others, known = 0.0, False
    for line in nvidia_smi_csv.splitlines():
        parts = [s.strip() for s in line.split(",")]
        if len(parts) < 2 or not parts[0].isdigit():
            continue
        try:
            mib = float(parts[-1])
        except ValueError:
            continue
        known = True
        if int(parts[0]) not in own_pids:
            others += mib
    if not known and total_used is not None and not own_pids:
        others = total_used
    return others >= limit_mib


def _triggers(old, new):
    return [k for k in sources.changed(old or {}, new) if k in sources.TRIGGER_KEYS]


def plan(state, stamps, force, now=None):
    """"resume" a paused run, "full" cycle when a trigger stamp moved (or --force), else "up-to-date".
    Stamps a rejected run was built on don't trigger again, so a worse model isn't retrained every 6 hours; stamps a
    cycle failed on (before training) are retried only after FAIL_BACKOFF_H hours."""
    if state.get("paused"):
        return "resume"
    if force:
        return "full"
    if not _triggers(state.get("live", {}).get("stamps"), stamps):
        return "up-to-date"
    rejected = state.get("rejected_stamps")
    if rejected and not _triggers(rejected, stamps):
        return "up-to-date"
    failed = state.get("last_failure")
    if failed and not _triggers(failed.get("stamps"), stamps):
        age = (now or datetime.now(timezone.utc)) - datetime.fromisoformat(failed["at"])
        if age.total_seconds() < FAIL_BACKOFF_H * 3600:
            return "up-to-date"
    return "full"


SCORE = re.compile(r"math ([\d.]+)% right.*?facts ([\d.]+)% recall.*?grounded ([\d.]+%|n/a)")


def parse_scores(text):
    """eval.py's summary line (the last one in text) -> {"math", "facts", "grounded"} as fractions, or None."""
    m = SCORE.findall(text)
    if not m:
        return None
    math_, facts, grounded = m[-1]
    return {"math": round(float(math_) / 100, 4), "facts": round(float(facts) / 100, 4),
            "grounded": None if grounded == "n/a" else round(float(grounded[:-1]) / 100, 4)}


def old_dirs(names, keep, n=KEEP):
    """Dated dir names to delete: all but the newest n and those in keep."""
    newest = set(sorted(names, reverse=True)[:n])
    return sorted(x for x in names if x not in newest and x not in keep)


def task_xml(python, script, user):
    """Task Scheduler XML: every 6 hours and at the user's logon, as that user, never two at once."""
    python, script, user = escape(python), escape(script), escape(user)
    return f"""<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>PoE2 Coach: pull game data and retrain when the game changed (training\\refresh.py)</Description></RegistrationInfo>
  <Triggers>
    <TimeTrigger><StartBoundary>2026-01-01T03:00:00</StartBoundary><Repetition><Interval>PT6H</Interval></Repetition><Enabled>true</Enabled></TimeTrigger>
    <LogonTrigger><UserId>{user}</UserId><Delay>PT10M</Delay><Enabled>true</Enabled></LogonTrigger>
  </Triggers>
  <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author"><Exec><Command>{python}</Command><Arguments>-X utf8 "{script}"</Arguments></Exec></Actions>
</Task>
"""


# ---- lock and state ----

def pid_alive(pid):
    """A python process with this pid runs (another image reusing a dead run's pid doesn't count)."""
    try:
        out = subprocess.run(["tasklist", "/fi", f"PID eq {pid}", "/fo", "csv", "/nh"], capture_output=True, text=True,
                             timeout=60, creationflags=NO_WINDOW).stdout
    except (OSError, subprocess.TimeoutExpired):
        return True  # can't tell: treat the lock as held rather than run twice
    return any(len(r) > 1 and r[1] == str(pid) and r[0].lower().startswith("python") for r in csv.reader(out.splitlines()))


def take_lock(path):
    """True if this process now holds the lock. A lock whose process is gone (a crash) is taken over.
    A lock without a pid yet is another run between its create and its write, unless it's over a minute old."""
    for _ in range(2):
        try:
            fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        except FileExistsError:
            try:
                with open(path) as f:
                    pid = int(f.read().strip() or 0)
            except (OSError, ValueError):
                pid = 0
            try:
                age = time.time() - os.path.getmtime(path)
            except OSError:
                continue  # removed meanwhile: try to create it again
            if pid and pid_alive(pid) or not pid and age < 60:
                return False
            try:
                os.remove(path)
            except OSError:
                return False
            continue
        os.write(fd, str(os.getpid()).encode())
        os.close(fd)
        return True
    return False


def release_lock(path):
    try:
        with open(path) as f:
            mine = f.read().strip() == str(os.getpid())
        if mine:
            os.remove(path)
    except OSError:
        pass


def _write_json(path, obj):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path + ".tmp", "w", encoding="utf-8") as f:
        json.dump(obj, f, indent=1, ensure_ascii=False)
    os.replace(path + ".tmp", path)


def _read_json(path, default=None):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return default


def seed_state(cfg):
    """The state for the model shipped before the updater existed: run1, scored on data/eval.jsonl, stamps unknown
    (so the first cycle retrains with the brokers' data)."""
    m = _read_json(os.path.join(cfg.model_dir, "manifest.json"))
    if not m:
        raise RuntimeError("no model/manifest.json to seed the state from")
    return {"live": {"version": m.get("version"), "game_patch": (m.get("data") or {}).get("game_patch"),
                     "patch_thread_id": None, "run": cfg.p("run1"), "merged": cfg.p("run1", "merged"), "data": cfg.p("data"),
                     "scores": {"math": m["scores"]["math_right"], "facts": m["scores"]["fact_recall"]}, "stamps": {}},
            "paused": None, "rejected": []}


def load_state(cfg):
    path = cfg.p("state.json")
    if not os.path.exists(path):
        state = seed_state(cfg)
        _write_json(path, state)
        log.info("state.json seeded from model/manifest.json and run1")
        return state
    with open(path, encoding="utf-8") as f:
        return json.load(f)  # a corrupt state raises: reseeding would retrain or forget the live model


def save_state(cfg, state):
    _write_json(cfg.p("state.json"), state)


# ---- processes ----

def make_runner(log_path):
    """Runs a command (list args, no shell) with its output appended to the log."""
    def run(cmd, check=True):
        cmd = [str(c) for c in cmd]
        log.info("run: %s", subprocess.list2cmdline(cmd))
        with open(log_path, "a", encoding="utf-8") as f:
            return subprocess.run(cmd, check=check, stdout=f, stderr=subprocess.STDOUT, creationflags=NO_WINDOW)
    return run


def _out(cmd):
    return subprocess.run(cmd, capture_output=True, text=True, timeout=60, creationflags=NO_WINDOW).stdout


def kill_tree(pid):
    subprocess.run(["taskkill", "/T", "/F", "/PID", str(pid)], capture_output=True, creationflags=NO_WINDOW)


def descendants(pid):
    """pid and its direct children (venv's python.exe is a launcher that starts the real interpreter)."""
    try:
        out = _out(["powershell", "-NoProfile", "-Command",
                    f"(Get-CimInstance Win32_Process -Filter 'ParentProcessId={int(pid)}').ProcessId"])
    except (OSError, subprocess.TimeoutExpired):
        out = ""
    return {int(pid)} | {int(x) for x in out.split() if x.isdigit()}


def guard(own_pids=frozenset()):
    """Why the GPU may not be used now, or None."""
    try:
        procs = _out(["tasklist", "/fo", "csv", "/nh"])
    except (OSError, subprocess.TimeoutExpired) as e:
        return f"can't list processes ({e})"  # unknown counts as running: pause, the next run checks again
    if game_running(procs):
        return "PoE2 is running"
    try:
        apps = _out(["nvidia-smi", "--query-compute-apps=pid,used_memory", "--format=csv,noheader,nounits"])
        total = float(_out(["nvidia-smi", "--query-gpu=memory.used", "--format=csv,noheader,nounits"]).split()[0])
    except (OSError, ValueError, IndexError, subprocess.TimeoutExpired) as e:
        log.warning("nvidia-smi unavailable (%s): GPU memory not checked", e)
        return None
    if gpu_busy(apps, set(own_pids), total_used=total):
        return "the GPU is in use by another program"
    return None


def run_watched(cmd, out_path, cwd):
    """Run a GPU child, checking the guard every minute. -> None when it finished, or why it was stopped.
    Any error or interrupt here stops the child too, so no trainer outlives this run and races the next one.
    ponytail: a hard kill of refresh.py itself (TerminateProcess) still orphans it; a Job Object would close that."""
    cmd = [str(c) for c in cmd]
    log.info("run (guarded): %s > %s", subprocess.list2cmdline(cmd), out_path)
    with open(out_path, "a", encoding="utf-8") as out:
        child = subprocess.Popen(cmd, stdout=out, stderr=subprocess.STDOUT, cwd=cwd, creationflags=NO_WINDOW)
        try:
            while True:
                try:
                    rc = child.wait(timeout=GUARD_EVERY)
                    break
                except subprocess.TimeoutExpired:
                    pass
                why = guard(descendants(child.pid))
                if why:
                    log.info("stopping %s: %s", os.path.basename(cmd[3] if len(cmd) > 3 else cmd[0]), why)
                    kill_tree(child.pid)
                    child.wait()
                    return why
        except BaseException:
            if child.poll() is None:
                log.warning("stopping %s: refresh.py is failing", subprocess.list2cmdline(cmd))
                kill_tree(child.pid)
                child.wait()
            raise
    if rc:
        raise RuntimeError(f"{subprocess.list2cmdline(cmd)} exited {rc}; see {out_path}")
    return None


# ---- the cycle ----

def fetch(cfg, out, prev):
    """sources.py data plus the wiki into out. A source that fails keeps prev's snapshot."""
    os.makedirs(out, exist_ok=True)
    prev = prev if prev and os.path.isdir(prev) else None
    versions = sources.fetch_all(out, prev)
    log.info("sources: %s", json.dumps(versions))
    # ponytail: article texts (one request each) are kept and only new titles fetched; an edited article stays old
    # until its file is deleted. Tables and intros are re-fetched in full every time.
    if prev and os.path.isfile(os.path.join(prev, "articles.jsonl")):
        shutil.copy2(os.path.join(prev, "articles.jsonl"), out)
    try:
        fetch_wiki.UA = sources.UA
        fetch_wiki.main(out)
    except (Exception, SystemExit) as e:
        log.warning("wiki fetch failed, keeping the previous snapshot: %s", e)
    for f in WIKI_FILES:
        if prev and not os.path.exists(os.path.join(out, f)) and os.path.isfile(os.path.join(prev, f)):
            shutil.copy2(os.path.join(prev, f), out)
    return versions


def _lines(path):
    try:
        with open(path, encoding="utf-8") as f:
            return sum(1 for line in f if line.strip())
    except OSError:
        return 0


def pause(cfg, state, job, why):
    state["paused"] = {**job, "why": why, "since": datetime.now(timezone.utc).isoformat(timespec="seconds")}
    save_state(cfg, state)
    log.info("paused (%s); the next run resumes %s", why, job["run"])


def score(cfg, eval_path, model_dir, out_path):
    """-> (scores, None) or (None, why it was stopped)."""
    why = run_watched([cfg.venv_py, "-X", "utf8", os.path.join(HERE, "eval.py"), eval_path, "hf", model_dir], out_path, cfg.work)
    if why:
        return None, why
    with open(out_path, encoding="utf-8") as f:
        s = parse_scores(f.read())
    if not s:
        raise RuntimeError("no scores in " + out_path)
    return s, None


def cycle(cfg, force, runner):
    state = load_state(cfg)
    stamps = {} if state.get("paused") else sources.stamps()
    decision = plan(state, stamps, force)
    log.info("stamps %s -> %s", json.dumps(stamps), decision)
    state["last_check"] = datetime.now(timezone.utc).isoformat(timespec="seconds")
    if decision == "up-to-date":
        save_state(cfg, state)
        return 0
    if decision == "full":
        tag = datetime.now().strftime("%Y-%m-%d-%H%M")
        job = {"tag": tag, "data": cfg.p(f"data-{tag}"), "run": cfg.p("runs", tag)}
        versions = {}
        try:
            versions = fetch(cfg, job["data"], state["live"].get("data"))
            if not force and not _triggers(state["live"].get("stamps"), versions):
                log.info("the changed sources failed to download; nothing new to train on")
                shutil.rmtree(job["data"], ignore_errors=True)
                save_state(cfg, state)
                return 0
            runner([sys.executable, "-I", "-X", "utf8", os.path.join(HERE, "make_dataset.py"), job["data"]])
            if not _lines(os.path.join(job["data"], "train.jsonl")) or not _lines(os.path.join(job["data"], "eval.jsonl")):
                raise RuntimeError("the dataset is empty; not training")
        except Exception as e:
            # back off on these stamps (plan), and don't let a broken data dir count as one of the newest kept
            shutil.rmtree(job["data"], ignore_errors=True)
            state["last_failure"] = {"at": datetime.now(timezone.utc).isoformat(timespec="seconds"), "why": str(e),
                                     "stamps": {k: versions.get(k, stamps.get(k)) for k in sources.TRIGGER_KEYS}}
            save_state(cfg, state)
            raise
        state.pop("last_failure", None)
        pause(cfg, state, job, "in progress")  # from here a crash or a pause resumes this job, not a fresh one
    else:
        job = {k: state["paused"][k] for k in ("tag", "data", "run", "new_scores") if k in state["paused"]}
        log.info("resuming %s (%s)", job["run"], state["paused"].get("why"))

    why = guard()
    if why:
        pause(cfg, state, job, why)
        return 0
    merged = os.path.join(job["run"], "merged")
    os.makedirs(job["run"], exist_ok=True)
    if not os.path.isfile(os.path.join(merged, "tokenizer_config.json")):  # train.py writes it last
        # train.py resumes from the newest checkpoint in <run>/ckpt, so a paused run doesn't restart from step 0
        why = run_watched([cfg.venv_py, "-X", "utf8", os.path.join(HERE, "train.py"), job["data"], cfg.base, job["run"]],
                          os.path.join(job["run"], "train.log"), cfg.work)
        if why:
            pause(cfg, state, job, why)
            return 0
    eval_path = os.path.join(job["data"], "eval.jsonl")
    # ponytail: both models are dirs named "merged", so eval.py's per-reply .out.jsonl of the second overwrites the first
    new = job.get("new_scores")
    if not new:
        new, why = score(cfg, eval_path, merged, os.path.join(job["run"], "eval-new.log"))
        if why:
            pause(cfg, state, job, why)
            return 0
        job["new_scores"] = new  # a pause during the live model's eval doesn't re-score the new one
        pause(cfg, state, job, "in progress")
    live_merged = state["live"].get("merged")
    if live_merged and os.path.isdir(live_merged):
        live, why = score(cfg, eval_path, live_merged, os.path.join(job["run"], "eval-live.log"))
        if why:
            pause(cfg, state, job, why)
            return 0
    else:
        live = state["live"]["scores"]
        log.warning("live model dir %s is gone: comparing with its recorded scores (another eval set)", live_merged)
    finish(cfg, state, job, new, live, runner)  # clears paused and saves the state itself
    clean(cfg, state, runner)
    return 0


def tools(cfg):
    """-> (llama-quantize, ollama) paths; fails early, naming whatever the GGUF build needs and is missing."""
    quantize, ollama = shutil.which("llama-quantize"), shutil.which("ollama")
    missing = [n for n, ok in (("llama-quantize on PATH (winget ggml.llamacpp)", quantize), ("ollama on PATH", ollama),
                               (cfg.venv_py + " (the training venv)", os.path.isfile(cfg.venv_py)),
                               (cfg.p("llama.cpp", "convert_hf_to_gguf.py") + " (git clone llama.cpp into the work dir)",
                                os.path.isfile(cfg.p("llama.cpp", "convert_hf_to_gguf.py")))) if not ok]
    if missing:
        raise RuntimeError("missing: " + "; ".join(missing))
    return quantize, ollama


def parse_ollama_list(text):
    """`ollama list` -> {name without ":latest": model id}."""
    ids = {}
    for line in text.splitlines()[1:]:
        parts = line.split()
        if len(parts) >= 2:
            ids[parts[0].removesuffix(":latest")] = parts[1]
    return ids


def ollama_ids(ollama):
    try:
        return parse_ollama_list(_out([ollama, "list"]))
    except (OSError, subprocess.TimeoutExpired):
        return {}


def install(cfg, merged, tag, runner):
    """merged HF dir -> Q4_K_M GGUF -> Ollama tag poe2-coach-<tag> -> poe2-coach (old one kept as poe2-coach-prev).
    The new tag is created before anything is copied, so poe2-coach is never missing. -> the GGUF's sha256."""
    quantize, ollama = tools(cfg)
    gg = cfg.p("gguf")
    os.makedirs(gg, exist_ok=True)
    f16, q4 = os.path.join(gg, f"{MODEL}-{tag}-f16.gguf"), os.path.join(gg, f"{MODEL}-{tag}-q4_k_m.gguf")
    runner([cfg.venv_py, "-X", "utf8", cfg.p("llama.cpp", "convert_hf_to_gguf.py"), merged, "--outtype", "f16", "--outfile", f16])
    runner([quantize, f16, q4, "Q4_K_M"])
    if os.path.exists(f16):
        os.remove(f16)  # 8 GB, not needed once quantised
    with open(os.path.join(cfg.model_dir, "Modelfile"), encoding="utf-8") as f:
        modelfile = re.sub(r"(?m)^FROM .*$", lambda _: "FROM " + q4.replace("\\", "/"), f.read(), count=1)
    mf = os.path.join(gg, f"Modelfile-{tag}")
    with open(mf, "w", encoding="utf-8") as f:
        f.write(modelfile)
    runner([ollama, "create", f"{MODEL}-{tag}", "-f", mf])
    ids = ollama_ids(ollama)
    if ids.get(MODEL) and ids.get(MODEL) == ids.get(f"{MODEL}-{tag}"):
        # a retry after a ship that died past its last copy: poe2-coach is already this model, so prev stays the old one
        log.info("%s is already %s-%s; %s left as it is", MODEL, MODEL, tag, PREV)
    elif runner([ollama, "cp", MODEL, PREV], check=False).returncode:
        log.warning("ollama cp %s %s failed (normal only when there's no %s yet)", MODEL, PREV, MODEL)
    runner([ollama, "cp", f"{MODEL}-{tag}", MODEL])
    h = hashlib.sha256()
    with open(q4, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    os.remove(q4)  # Ollama keeps its own copy; --restore rebuilds the file from the adapter
    return h.hexdigest()


def coach_json_path():
    return os.path.join(os.environ.get("LOCALAPPDATA") or os.path.expanduser("~"), "Poe2Assistant", "coach.json")


def write_coach_json(version, game_patch, patch_thread_id, scores):
    _write_json(coach_json_path(), {"version": version, "game_patch": game_patch, "patch_thread_id": patch_thread_id,
                                    "built_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
                                    "math_right": scores.get("math"), "fact_recall": scores.get("facts")})


def finish(cfg, state, job, new, live, runner):
    """Gate, then ship: Ollama, the repo's model/ (never committed), coach.json, the state. -> shipped?"""
    versions = _read_json(os.path.join(job["data"], "versions.json"), {})
    stamps = {k: versions.get(k) for keys in sources.STAMP_KEYS.values() for k in keys}
    ok, why = gate(new, live)
    if not ok:
        log.info("kept the live model: the new one scored worse (%s)", why)
        state["rejected_stamps"] = stamps
        state["rejected"] = (state.get("rejected") or [])[-(REJECTED_KEPT - 1):] + [
            {"tag": job["tag"], "run": job["run"], "why": why, "scores": new}]
        state["paused"] = None
        save_state(cfg, state)
        return False
    log.info("shipping %s: %s", job["tag"], why)
    sha = install(cfg, os.path.join(job["run"], "merged"), job["tag"], runner)
    # poe2-coach is the new model from here: record it before anything else can fail, so a retry never re-ships it
    game_patch = patch_label(versions["patch_title"]) if versions.get("patch_title") else state["live"].get("game_patch")
    state["live"] = {"version": job["tag"], "game_patch": game_patch, "patch_thread_id": stamps.get("patch_thread_id"),
                     "run": job["run"], "merged": os.path.join(job["run"], "merged"), "data": job["data"],
                     "scores": new, "stamps": stamps}
    state.pop("rejected_stamps", None)
    state["paused"] = None
    state["repo_copy_pending"] = True
    save_state(cfg, state)
    log.info("shipped %s as %s (previous kept as %s)", job["tag"], MODEL, PREV)
    try:
        for n in ("adapter_model.safetensors", "adapter_config.json"):
            dst = os.path.join(cfg.model_dir, n)
            shutil.copy2(os.path.join(job["run"], "adapter", n), dst + ".tmp")
            os.replace(dst + ".tmp", dst)
        mpath = os.path.join(cfg.model_dir, "manifest.json")
        m = _read_json(mpath, {})
        m.pop("train_loss", None)
        m.update({"name": MODEL, "version": job["tag"], "base_model": BASE_ID, "adapter": "adapter_model.safetensors",
                  "data": {"fetched_utc": versions.get("fetched_utc"), "game_patch": game_patch, **stamps},
                  "scores": {"math_right": new["math"], "fact_recall": new["facts"], "grounded": new.get("grounded"),
                             "live_before": {"math_right": live["math"], "fact_recall": live["facts"]}},
                  "gguf": {"file": f"{MODEL}-{job['tag']}-q4_k_m.gguf", "quant": "Q4_K_M", "sha256": sha, "in_repo": False}})
        _write_json(mpath, m)
        write_coach_json(job["tag"], game_patch, stamps.get("patch_thread_id"), new)
    except OSError as e:
        log.error("shipped, but the repo's model/ copy or coach.json failed (%s); copy %s\\adapter by hand", e, job["run"])
        return True
    state.pop("repo_copy_pending", None)
    save_state(cfg, state)
    return True


def clean(cfg, state, runner):
    """Keep the newest KEEP runs and data dirs plus the live and paused ones; delete the rest and their Ollama tags."""
    keep = {os.path.basename(s.get("run") or "") for s in (state.get("live") or {}, state.get("paused") or {})}
    keep_data = {os.path.basename(s.get("data") or "")[5:] for s in (state.get("live") or {}, state.get("paused") or {})}
    runs = cfg.p("runs")
    ollama = shutil.which("ollama")
    for t in old_dirs(os.listdir(runs) if os.path.isdir(runs) else [], keep):
        log.info("deleting run %s", t)
        shutil.rmtree(os.path.join(runs, t), ignore_errors=True)
        if ollama:
            runner([ollama, "rm", f"{MODEL}-{t}"], check=False)  # a rejected run never had a tag
    datas = [n[5:] for n in os.listdir(cfg.work) if n.startswith("data-") and os.path.isdir(cfg.p(n))]
    for t in old_dirs(datas, keep_data):
        log.info("deleting data-%s", t)
        shutil.rmtree(cfg.p("data-" + t), ignore_errors=True)


MERGE = """import sys, torch
from peft import PeftModel
from transformers import AutoModelForCausalLM, AutoTokenizer
base, adapter, out = sys.argv[1:4]
m = AutoModelForCausalLM.from_pretrained(base, dtype=torch.bfloat16, device_map={"": "cpu"})
PeftModel.from_pretrained(m, adapter).merge_and_unload().save_pretrained(out, safe_serialization=True)
AutoTokenizer.from_pretrained(base).save_pretrained(out)
print("merged", out)
"""
DOWNLOAD = "import sys; from huggingface_hub import snapshot_download; snapshot_download(sys.argv[1], local_dir=sys.argv[2])"


def restore(cfg, state, runner):
    """Rebuild poe2-coach from the repo's adapter: base model (downloaded only if missing) + adapter -> merge on the CPU
    -> GGUF -> Ollama."""
    adapter = os.path.join(cfg.model_dir, "adapter_model.safetensors")
    if not os.path.isfile(adapter) or os.path.getsize(adapter) < 1 << 20:
        raise RuntimeError(f"{adapter} is missing or an LFS pointer: run `git lfs pull` first")
    tools(cfg)  # before the 8 GB base download, not after
    m = _read_json(os.path.join(cfg.model_dir, "manifest.json"), {})
    if not os.path.isdir(cfg.base):
        runner([cfg.venv_py, "-c", DOWNLOAD, m.get("base_model") or BASE_ID, cfg.base])
    out = cfg.p("restore", "merged")
    runner([cfg.venv_py, "-X", "utf8", "-c", MERGE, cfg.base, cfg.model_dir, out])
    tag = m.get("version") or datetime.now().strftime("%Y-%m-%d-%H%M")
    sha = install(cfg, out, tag, runner)
    want = (m.get("gguf") or {}).get("sha256")
    log.info("restored %s as %s (gguf sha256 %s%s)", tag, MODEL, sha, "" if sha == want else f", manifest has {want}")
    data = m.get("data") or {}
    sc = m.get("scores") or {}
    write_coach_json(tag, data.get("game_patch"), data.get("patch_thread_id"),
                     {"math": sc.get("math_right"), "facts": sc.get("fact_recall")})
    if not os.path.isdir(state["live"].get("merged") or ""):
        state["live"]["merged"] = out  # so the next gate scores the live model on the new eval set
    save_state(cfg, state)


# ---- CLI ----

def setup_log(cfg, quiet_console):
    os.makedirs(cfg.work, exist_ok=True)
    path = cfg.p("refresh.log")
    handlers = [logging.FileHandler(path, encoding="utf-8")]
    if sys.stdout is None:  # pythonw (the scheduled task): the scripts' own prints go to the log too
        sys.stdout = sys.stderr = open(path, "a", encoding="utf-8", buffering=1)
    elif not quiet_console:
        handlers.append(logging.StreamHandler(sys.stdout))
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(message)s", handlers=handlers, force=True)
    return path


def main(argv):
    flags = {"--check", "--force", "--status", "--install-task", "--uninstall-task", "--restore"}
    bad = [a for a in argv if a not in flags]
    if bad:
        sys.exit(__doc__)
    cfg = default_cfg()
    log_path = setup_log(cfg, quiet_console="--status" in argv)
    runner = make_runner(log_path)
    if "--status" in argv:
        state = load_state(cfg)
        print(json.dumps(state, indent=1, ensure_ascii=False))
        print("lock:", "held" if os.path.exists(cfg.p("refresh.lock")) else "free", "| coach.json:", coach_json_path(),
              "exists" if os.path.exists(coach_json_path()) else "missing")
        return 0
    if "--install-task" in argv:
        xml = cfg.p("task.xml")
        user = f"{os.environ.get('USERDOMAIN', '')}\\{os.environ.get('USERNAME', '')}".lstrip("\\")
        with open(xml, "w", encoding="utf-16") as f:
            f.write(task_xml(cfg.p("venv", "Scripts", "pythonw.exe"), os.path.abspath(__file__), user))
        runner(["schtasks", "/create", "/tn", TASK, "/xml", xml, "/f"])
        log.info("task %r installed: every 6 hours and at logon", TASK)
        return 0
    if "--uninstall-task" in argv:
        runner(["schtasks", "/delete", "/tn", TASK, "/f"])
        log.info("task %r removed", TASK)
        return 0
    if "--check" in argv:
        state = load_state(cfg)
        stamps = {} if state.get("paused") else sources.stamps()
        decision = plan(state, stamps, "--force" in argv)
        log.info("live %s (patch %s); stamps %s; trigger changes %s -> would %s", state["live"].get("version"),
                 state["live"].get("game_patch"), json.dumps(stamps), _triggers(state["live"].get("stamps"), stamps), decision)
        return 0
    lock = cfg.p("refresh.lock")
    if not take_lock(lock):
        log.info("already running")
        return 0
    try:
        if "--restore" in argv:
            restore(cfg, load_state(cfg), runner)
            return 0
        return cycle(cfg, "--force" in argv, runner)
    except Exception:
        log.exception("refresh failed")
        return 1
    finally:
        release_lock(lock)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
