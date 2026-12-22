"""Offline tests for refresh.py: pure functions, the lock, the gate and the ship order (fake runner, no Ollama, no GPU)."""
import json, os, sys, tempfile, unittest
from unittest import mock

sys.path.insert(0, os.path.dirname(__file__))
import refresh  # noqa: E402

TASKLIST = '"System Idle Process","0","Services","0","8 K"\r\n"explorer.exe","5668","Console","1","120,000 K"\r\n'


class FakeRunner:
    """Records every command; 'creates' the quantize output so the ship can hash it."""

    def __init__(self, fail_on=None):
        self.cmds, self.fail_on = [], fail_on

    def __call__(self, cmd, check=True):
        self.cmds.append([str(c) for c in cmd])
        if self.fail_on and self.fail_on(cmd):
            if check:
                raise refresh.subprocess.CalledProcessError(1, cmd)
            return mock.Mock(returncode=1)
        if os.path.basename(str(cmd[0])).startswith("llama-quantize"):
            with open(cmd[2], "wb") as f:
                f.write(b"gguf")
        return mock.Mock(returncode=0)

    def ollama(self):
        return [c[1:] for c in self.cmds if os.path.basename(c[0]).startswith("ollama")]


class Pure(unittest.TestCase):
    def test_gate(self):
        live = {"math": 0.80, "facts": 0.273}
        self.assertTrue(refresh.gate({"math": 0.80, "facts": 0.273}, live)[0])
        self.assertTrue(refresh.gate({"math": 0.785, "facts": 0.26}, live)[0])  # within 2 points
        ok, why = refresh.gate({"math": 0.77, "facts": 0.30}, live)  # math -3 points
        self.assertFalse(ok)
        self.assertIn("math", why)
        self.assertFalse(refresh.gate({"math": 0.90, "facts": 0.20}, live)[0])

    def test_game_running(self):
        self.assertFalse(refresh.game_running(TASKLIST))
        for exe in ("PathOfExileSteam.exe", "PathOfExile.exe", "PathOfExile_x64.exe"):
            self.assertTrue(refresh.game_running(TASKLIST + f'"{exe}","4242","Console","1","3,000,000 K"\r\n'), exe)
        self.assertFalse(refresh.game_running(TASKLIST + '"PathOfExileLauncher.exe","1","Console","1","1 K"\r\n'))

    def test_gpu_busy(self):
        csv = "100, 5000\n200, 300\n"
        self.assertTrue(refresh.gpu_busy(csv, set()))
        self.assertFalse(refresh.gpu_busy(csv, {100}))  # our own trainer doesn't count
        wddm = "100, [N/A]\n200, [N/A]\n"  # Windows WDDM: no per-process numbers
        self.assertFalse(refresh.gpu_busy(wddm, set()))
        self.assertTrue(refresh.gpu_busy(wddm, set(), total_used=6000))  # before training: the card's total
        self.assertFalse(refresh.gpu_busy(wddm, {100}, total_used=20000))  # ours is running: total includes it

    def test_plan(self):
        stamps = {"repoe": "1.0.0.5", "patch_thread_id": 9105, "tree_sha": "a", "pob_sha": "p"}
        live = {"live": {"stamps": dict(stamps)}}
        self.assertEqual(refresh.plan(live, stamps, False), "up-to-date")
        self.assertEqual(refresh.plan(live, stamps, True), "full")
        self.assertEqual(refresh.plan(live, {**stamps, "pob_sha": "q"}, False), "up-to-date")  # informational only
        self.assertEqual(refresh.plan(live, {**stamps, "patch_thread_id": 9200}, False), "full")
        self.assertEqual(refresh.plan(live, {k: None for k in stamps}, False), "up-to-date")  # all sources down
        self.assertEqual(refresh.plan({**live, "paused": {"run": "r", "data": "d"}}, stamps, False), "resume")
        # a run on these stamps was rejected: don't retrain every 6 hours on the same data
        rejected = {**live, "rejected_stamps": {**stamps, "patch_thread_id": 9200}}
        self.assertEqual(refresh.plan(rejected, {**stamps, "patch_thread_id": 9200}, False), "up-to-date")
        self.assertEqual(refresh.plan(rejected, {**stamps, "patch_thread_id": 9300}, False), "full")
        # a cycle failed before training on these stamps: wait FAIL_BACKOFF_H hours, unless the stamps move again
        now = refresh.datetime(2026, 12, 22, 12, tzinfo=refresh.timezone.utc)
        failed = {**live, "last_failure": {"at": "2026-12-22T06:00:00+00:00", "stamps": {**stamps, "patch_thread_id": 9200}}}
        self.assertEqual(refresh.plan(failed, {**stamps, "patch_thread_id": 9200}, False, now), "up-to-date")
        self.assertEqual(refresh.plan(failed, {**stamps, "patch_thread_id": 9300}, False, now), "full")
        later = refresh.datetime(2026, 12, 23, 7, tzinfo=refresh.timezone.utc)
        self.assertEqual(refresh.plan(failed, {**stamps, "patch_thread_id": 9200}, False, later), "full")

    def test_parse_ollama_list(self):
        out = ("NAME                         ID              SIZE      MODIFIED\n"
               "poe2-coach:latest            a1b2c3d4e5f6    2.5 GB    2 days ago\n"
               "poe2-coach-2026-12-29:latest a1b2c3d4e5f6    2.5 GB    1 minute ago\n")
        self.assertEqual(refresh.parse_ollama_list(out), {"poe2-coach": "a1b2c3d4e5f6", "poe2-coach-2026-12-29": "a1b2c3d4e5f6"})

    def test_parse_scores(self):
        out = "  16/700\nrun\\merged: math 80.0% right of 300, facts 27.3% recall over 300, grounded n/a recall over 0\n"
        self.assertEqual(refresh.parse_scores(out), {"math": 0.8, "facts": 0.273, "grounded": None})
        self.assertIsNone(refresh.parse_scores("Traceback ..."))

    def test_old_dirs(self):
        names = ["2026-12-01-0600", "2026-12-08-0600", "2026-12-15-0600", "2026-12-22-0600"]
        self.assertEqual(refresh.old_dirs(names, keep={"2026-12-01-0600"}), ["2026-12-08-0600"])

    def test_task_xml(self):
        x = refresh.task_xml(r"F:\v\pythonw.exe", r"C:\r\training\refresh.py", r"PC\me")
        self.assertIn("<LogonTrigger>", x)
        self.assertIn("<Interval>PT6H</Interval>", x)
        self.assertIn("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>", x)


class Lock(unittest.TestCase):
    def test_second_holder_refused(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "refresh.lock")
            self.assertTrue(refresh.take_lock(p))
            self.assertFalse(refresh.take_lock(p))  # held by a live process (this one)
            refresh.release_lock(p)
            self.assertTrue(refresh.take_lock(p))
            refresh.release_lock(p)

    def test_stale_lock_taken_over(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "refresh.lock")
            with open(p, "w") as f:
                f.write("999999999")
            with mock.patch.object(refresh, "pid_alive", return_value=False):
                self.assertTrue(refresh.take_lock(p))
            refresh.release_lock(p)

    def test_lock_without_pid_yet_is_held_until_old(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "refresh.lock")
            open(p, "w").close()  # another run between its create and its pid write
            self.assertFalse(refresh.take_lock(p))
            os.utime(p, (0, 0))  # a crash left it empty long ago
            self.assertTrue(refresh.take_lock(p))
            refresh.release_lock(p)

    def test_pid_alive_needs_python(self):
        me = os.getpid()
        rows = f'"notepad.exe","{me}","Console","1","1 K"\r\n'
        with mock.patch.object(refresh.subprocess, "run", return_value=mock.Mock(stdout=rows)):
            self.assertFalse(refresh.pid_alive(me))  # a reused pid
        with mock.patch.object(refresh.subprocess, "run", return_value=mock.Mock(stdout=rows.replace("notepad", "python"))):
            self.assertTrue(refresh.pid_alive(me))


class Watched(unittest.TestCase):
    def test_error_in_guard_stops_the_child(self):
        child = mock.Mock(pid=4242)
        child.wait.side_effect = [refresh.subprocess.TimeoutExpired("x", 1), 0]
        child.poll.return_value = None
        with tempfile.TemporaryDirectory() as d, \
                mock.patch.object(refresh.subprocess, "Popen", return_value=child), \
                mock.patch.object(refresh, "descendants", return_value={4242}), \
                mock.patch.object(refresh, "guard", side_effect=KeyboardInterrupt), \
                mock.patch.object(refresh, "kill_tree") as kill:
            with self.assertRaises(KeyboardInterrupt):
                refresh.run_watched(["py", "-X", "utf8", "train.py"], os.path.join(d, "out.log"), d)
        kill.assert_called_once_with(4242)

    def test_tasklist_failure_pauses(self):
        with mock.patch.object(refresh, "_out", side_effect=OSError("no tasklist")):
            self.assertIn("can't list processes", refresh.guard())


class Ship(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        t = self.tmp.name
        self.cfg = refresh.Cfg(work=os.path.join(t, "work"), repo=os.path.join(t, "repo"))
        os.makedirs(os.path.join(self.cfg.repo, "model"))
        with open(os.path.join(self.cfg.repo, "model", "manifest.json"), "w") as f:
            json.dump({"name": "poe2-coach", "version": "2026-12-22", "base_model": "Qwen/Qwen3-4B-Instruct-2507",
                       "method": "LoRA", "data": {"game_patch": "1.0.0"},
                       "scores": {"math_right": 0.8, "fact_recall": 0.273}}, f)
        with open(os.path.join(self.cfg.repo, "model", "Modelfile"), "w") as f:
            f.write('FROM ./poe2-coach-q4_k_m.gguf\nSYSTEM """x"""\n')
        self.run_dir = os.path.join(self.cfg.work, "runs", "2026-12-29-0600")
        os.makedirs(os.path.join(self.run_dir, "adapter"))
        os.makedirs(os.path.join(self.run_dir, "merged"))
        for n in ("adapter_model.safetensors", "adapter_config.json"):
            with open(os.path.join(self.run_dir, "adapter", n), "w") as f:
                f.write("new " + n)
        self.data = os.path.join(self.cfg.work, "data-2026-12-29-0600")
        os.makedirs(self.data)
        with open(os.path.join(self.data, "versions.json"), "w") as f:
            json.dump({"repoe": "1.0.1", "patch_thread_id": 9200, "patch_title": "Version 1.0.1", "tree_sha": "t",
                       "pob_sha": "p", "fetched_utc": "2026-12-29T06:00:00+00:00", "failed": []}, f)
        self.env = mock.patch.dict(os.environ, {"LOCALAPPDATA": os.path.join(t, "lad")})
        self.env.start()
        self.which = mock.patch.object(refresh.shutil, "which", side_effect=lambda n: os.path.join(t, "bin", n + ".exe"))
        self.which.start()
        for f in (self.cfg.venv_py, self.cfg.p("llama.cpp", "convert_hf_to_gguf.py")):
            os.makedirs(os.path.dirname(f), exist_ok=True)
            open(f, "w").close()
        self.state = refresh.seed_state(self.cfg)
        self.job = {"tag": "2026-12-29-0600", "run": self.run_dir, "data": self.data}

    def tearDown(self):
        self.which.stop()
        self.env.stop()
        self.tmp.cleanup()

    def test_seed_state(self):
        live = self.state["live"]
        self.assertEqual(live["scores"], {"math": 0.8, "facts": 0.273})
        self.assertEqual(live["game_patch"], "1.0.0")
        self.assertEqual(live["merged"], os.path.join(self.cfg.work, "run1", "merged"))
        self.assertEqual(live["stamps"], {})

    def test_ship_creates_before_copying(self):
        r = FakeRunner()
        refresh.finish(self.cfg, self.state, self.job, {"math": 0.81, "facts": 0.3, "grounded": 0.5},
                       {"math": 0.8, "facts": 0.273}, r)
        self.assertEqual(r.ollama(), [["create", "poe2-coach-2026-12-29-0600", "-f", mock.ANY],
                                      ["cp", "poe2-coach", "poe2-coach-prev"],
                                      ["cp", "poe2-coach-2026-12-29-0600", "poe2-coach"]])
        with open(os.path.join(self.cfg.repo, "model", "adapter_model.safetensors")) as f:
            self.assertEqual(f.read(), "new adapter_model.safetensors")
        with open(os.path.join(os.environ["LOCALAPPDATA"], "Poe2Assistant", "coach.json")) as f:
            stamp = json.load(f)
        self.assertEqual((stamp["patch_thread_id"], stamp["game_patch"], stamp["math_right"]), (9200, "1.0.1", 0.81))
        self.assertEqual(self.state["live"]["stamps"]["patch_thread_id"], 9200)
        self.assertEqual(self.state["live"]["merged"], os.path.join(self.run_dir, "merged"))
        with open(os.path.join(self.cfg.repo, "model", "manifest.json")) as f:
            self.assertEqual(json.load(f)["scores"]["math_right"], 0.81)

    def test_worse_model_touches_nothing(self):
        r = FakeRunner()
        before = json.dumps(self.state["live"])
        refresh.finish(self.cfg, self.state, self.job, {"math": 0.70, "facts": 0.3, "grounded": None},
                       {"math": 0.8, "facts": 0.273}, r)
        self.assertEqual(r.cmds, [])
        self.assertEqual(json.dumps(self.state["live"]), before)
        self.assertEqual(self.state["rejected_stamps"]["patch_thread_id"], 9200)
        self.assertFalse(os.path.exists(os.path.join(os.environ["LOCALAPPDATA"], "Poe2Assistant", "coach.json")))

    def test_ollama_down_mid_swap_keeps_live_name(self):
        # the final copy fails: poe2-coach is never deleted, so the old one stays; the state still names the old model
        r = FakeRunner(fail_on=lambda c: list(map(str, c[1:])) == ["cp", "poe2-coach-2026-12-29-0600", "poe2-coach"])
        with self.assertRaises(refresh.subprocess.CalledProcessError):
            refresh.finish(self.cfg, self.state, self.job, {"math": 0.81, "facts": 0.3, "grounded": None},
                           {"math": 0.8, "facts": 0.273}, r)
        self.assertNotIn(["rm", "poe2-coach"], r.ollama())
        self.assertEqual(self.state["live"]["version"], "2026-12-22")

    def test_retry_after_ship_died_past_copy_keeps_prev(self):
        # poe2-coach already is the new tag (the last run died after its final copy): prev must stay the old model
        r = FakeRunner()
        with mock.patch.object(refresh, "ollama_ids", return_value={"poe2-coach": "n", "poe2-coach-2026-12-29-0600": "n"}):
            refresh.finish(self.cfg, self.state, self.job, {"math": 0.81, "facts": 0.3}, {"math": 0.8, "facts": 0.273}, r)
        self.assertNotIn(["cp", "poe2-coach", "poe2-coach-prev"], r.ollama())

    def test_state_saved_before_repo_copy(self):
        # the repo copy fails after Ollama swapped: the state already names the new model and no job is left to resume
        self.state["paused"] = dict(self.job, why="in progress")
        os.remove(os.path.join(self.run_dir, "adapter", "adapter_config.json"))
        self.assertTrue(refresh.finish(self.cfg, self.state, self.job, {"math": 0.81, "facts": 0.3},
                                       {"math": 0.8, "facts": 0.273}, FakeRunner()))
        saved = refresh.load_state(self.cfg)
        self.assertEqual(saved["live"]["version"], "2026-12-29-0600")
        self.assertIsNone(saved["paused"])
        self.assertTrue(saved["repo_copy_pending"])

    def test_rejected_list_is_capped(self):
        self.state["rejected"] = [{"tag": str(i)} for i in range(15)]
        refresh.finish(self.cfg, self.state, self.job, {"math": 0.5, "facts": 0.1}, {"math": 0.8, "facts": 0.273}, FakeRunner())
        self.assertEqual(len(self.state["rejected"]), refresh.REJECTED_KEPT)
        self.assertEqual(self.state["rejected"][-1]["tag"], "2026-12-29-0600")

    def test_missing_llama_cpp_fails_early(self):
        os.remove(self.cfg.p("llama.cpp", "convert_hf_to_gguf.py"))
        r = FakeRunner()
        with self.assertRaisesRegex(RuntimeError, "convert_hf_to_gguf"):
            refresh.install(self.cfg, "merged", "t", r)
        self.assertEqual(r.cmds, [])


STAMPS = {"repoe": "1.0.1", "patch_thread_id": 9200, "patch_title": "Version 1.0.1", "tree_sha": "t", "pob_sha": "p"}


class Cycle(Ship):
    """cycle() with the network, GPU children and the ship faked: pause, resume, and the stops before training."""

    def fake_fetch(self, cfg, out, prev):
        os.makedirs(out, exist_ok=True)
        with open(os.path.join(out, "versions.json"), "w") as f:
            json.dump(STAMPS, f)
        return dict(STAMPS)

    def runner(self, rows=1):
        def run(cmd, check=True):
            r.cmds.append([str(c) for c in cmd])
            if "make_dataset.py" in str(cmd[-2]):
                for n in ("train.jsonl", "eval.jsonl"):
                    with open(os.path.join(cmd[-1], n), "w") as f:
                        f.write('{"x": 1}\n' * rows)
        r = mock.Mock(side_effect=run)
        r.cmds = []
        return r

    def patches(self, watched, stamps=None):
        return [mock.patch.object(refresh.sources, "stamps", **(stamps or {"return_value": dict(STAMPS)})),
                mock.patch.object(refresh, "fetch", side_effect=self.fake_fetch),
                mock.patch.object(refresh, "guard", return_value=None),
                mock.patch.object(refresh, "run_watched", side_effect=watched),
                mock.patch.object(refresh, "clean")]

    def run_cycle(self, watched, runner, stamps=None, **more):
        ps = self.patches(watched, stamps) + [mock.patch.object(refresh, k, **v) for k, v in more.items()]
        for p in ps:
            p.start()
        try:
            return refresh.cycle(self.cfg, False, runner)
        finally:
            for p in reversed(ps):
                p.stop()

    def test_game_starts_then_next_run_resumes(self):
        r = self.runner()
        self.assertEqual(self.run_cycle(lambda *a: "PoE2 is running", r), 0)
        paused = refresh.load_state(self.cfg)["paused"]
        self.assertEqual(paused["why"], "PoE2 is running")
        self.assertEqual(sum("make_dataset.py" in " ".join(c) for c in r.cmds), 1)

        # the next run: no stamp fetch, no new dataset, train.py again on the same run dir (it resumes from ckpt)
        calls, r2 = [], self.runner()
        self.run_cycle(lambda cmd, *a: calls.append(cmd) or None, r2,
                       stamps={"side_effect": AssertionError("fetched stamps on resume")},
                       score=dict(return_value=({"math": 0.9, "facts": 0.3, "grounded": None}, None)),
                       finish=dict(return_value=False))
        self.assertEqual(r2.cmds, [])
        self.assertIn(paused["run"], [str(c) for c in calls[0]])

    def test_empty_dataset_stops_and_backs_off(self):
        r = self.runner(rows=0)
        with self.assertRaisesRegex(RuntimeError, "empty"):
            self.run_cycle(lambda *a: self.fail("trained on an empty dataset"), r)
        st = refresh.load_state(self.cfg)
        self.assertIsNone(st["paused"])
        self.assertEqual(st["last_failure"]["stamps"]["patch_thread_id"], 9200)
        self.assertFalse([n for n in os.listdir(self.cfg.work) if n.startswith("data-") and n != os.path.basename(self.data)])
        self.assertEqual(refresh.plan(st, dict(STAMPS), False), "up-to-date")

    def test_changed_source_failed_stops(self):
        r = self.runner()
        with mock.patch.object(refresh, "fetch", side_effect=lambda *a: {k: None for k in STAMPS}):
            ps = self.patches(lambda *a: self.fail("trained"))
            for p in ps[:1] + ps[2:]:
                p.start()
            try:
                self.assertEqual(refresh.cycle(self.cfg, False, r), 0)
            finally:
                for p in ps[:1] + ps[2:]:
                    p.stop()
        self.assertEqual(r.cmds, [])
        self.assertNotIn("last_failure", refresh.load_state(self.cfg))  # a download failure is retried next run

    def test_clean_keeps_newest_live_and_paused(self):
        runs = self.cfg.p("runs")
        for t in ("2026-12-01-0600", "2026-12-08-0600", "2026-12-15-0600", "2026-12-22-0600"):
            os.makedirs(os.path.join(runs, t), exist_ok=True)
            os.makedirs(self.cfg.p("data-" + t), exist_ok=True)
        self.state["live"].update(run=os.path.join(runs, "2026-12-01-0600"), data=self.cfg.p("data-2026-12-01-0600"))
        r = FakeRunner()
        refresh.clean(self.cfg, self.state, r)
        self.assertEqual(sorted(os.listdir(runs)), ["2026-12-01-0600", "2026-12-22-0600", "2026-12-29-0600"])
        self.assertFalse(os.path.isdir(self.cfg.p("data-2026-12-08-0600")))
        self.assertTrue(os.path.isdir(self.cfg.p("data-2026-12-01-0600")))
        self.assertIn(["rm", "poe2-coach-2026-12-08-0600"], r.ollama())


if __name__ == "__main__":
    unittest.main()
