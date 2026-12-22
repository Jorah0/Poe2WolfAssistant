"""Offline tests for make_dataset.py and eval.py scoring: small fixtures, no network, no GPU."""
import contextlib, importlib, io, json, os, re, sys, tempfile, unittest

sys.path.insert(0, os.path.dirname(__file__))
import make_dataset as md  # noqa: E402

ev = importlib.import_module("eval")  # training/eval.py (the name shadows the builtin, so not a plain import)
RHOAHIDE = {"name": "Rhoahide Coat", "class": "Body Armour", "evasion_min": 168, "evasion_max": 168,
            "required_level": 22, "required_dex": 37}
N = lambda s: float(s.replace(",", ""))


def load(path):
    with open(path, encoding="utf-8") as f:
        return [json.loads(l) for l in f]


def last_number(text):
    return N(re.findall(r"-?[\d,]+(?:\.\d+)?", text.split("**Answer:**")[-1])[0])


class StepWiseMath(unittest.TestCase):
    def test_dps_full_one_multiplication_per_line(self):
        for _ in range(200):
            e = md.dps_full()
            q, a = e["prompt"][1]["content"], e["completion"][0]["content"]
            m = re.search(r"hits for ([\d,]+) base damage with (\d+)% increased damage((?:, \d+% more)*)\. It uses ([\d.]+) per second "
                          r"with (\d+)% increased speed, (\d+)% crit chance and \+(\d+)%", q)
            base, inc, mores, aps, ias, cc, cb = N(m[1]), int(m[2]), [int(x) for x in re.findall(r"(\d+)% more", m[3])], \
                float(m[4]), int(m[5]), int(m[6]), int(m[7])
            hit = base * (1 + inc / 100)
            for x in mores:
                hit *= 1 + x / 100
            dps = hit * aps * (1 + ias / 100) * (1 + cc / 100 * cb / 100)
            self.assertEqual(e["check"], round(dps))
            self.assertAlmostEqual(last_number(a), round(dps), delta=0.5)
            lines = a.split("\n")
            self.assertTrue(all(l.count("×") <= 1 for l in lines), a)
            self.assertEqual(sum("×" in l for l in lines), len(mores) + 5, a)  # increased, each more, speed, crit, 2 for DPS

    def test_weapon_local_one_multiplication_per_line(self):
        for _ in range(200):
            e = md.weapon_local()
            q, a = e["prompt"][1]["content"], e["completion"][0]["content"]
            m = re.search(r"has (\d+)-(\d+) base physical damage and ([\d.]+) attacks per second\. It rolled "
                          r"(?:adds (\d+) to (\d+) physical damage, )?(\d+)% increased physical damage"
                          r"(?:, (\d+)% increased attack speed)? and has (\d+)% quality", q)
            lo, hi, aps, alo, ahi, inc, ias, qual = int(m[1]), int(m[2]), float(m[3]), int(m[4] or 0), int(m[5] or 0), \
                int(m[6]), int(m[7] or 0), int(m[8])
            f = 1 + (inc + qual) / 100
            dps = ((lo + alo) * f + (hi + ahi) * f) / 2 * (aps * (1 + ias / 100))  # same float order as weapon_local
            self.assertEqual(e["check"], round(dps, 1))
            self.assertAlmostEqual(last_number(a), dps, delta=0.06)
            lines = a.split("\n")
            self.assertTrue(all(l.count("×") <= 1 for l in lines), a)
            self.assertEqual(sum("×" in l for l in lines), 4, a)  # low, high, speed, DPS


class Grounded(unittest.TestCase):
    def test_changed_block_number_is_in_the_answer(self):
        for math in (False, True):
            e = md.grounded_item(RHOAHIDE, "1.0.0c", changed=True, math=math)
            user, a = e["prompt"][1]["content"], e["completion"][0]["content"]
            self.assertTrue(user.startswith("Game data (patch 1.0.0c):\n"))
            block_ev = int(re.search(r"Rhoahide Coat \(Body Armour\): (\d+) evasion", user)[1])
            self.assertNotEqual(block_ev, 168)
            self.assertIn(str(block_ev), a)
            if not math:  # a math answer's total could happen to round to 168
                self.assertNotIn("168", a)
            self.assertTrue(e["kind"].startswith("grounded:"))

    def test_unchanged_block_keeps_real_numbers(self):
        e = md.grounded_item(RHOAHIDE, "1.0.0c", changed=False)
        self.assertIn("168 evasion", e["prompt"][1]["content"])
        self.assertIn("168", e["completion"][0]["content"])

    def test_changed_mod_and_patch_text(self):
        mod = {"name": "of the Brute", "type": "suffix", "required_level": 1, "text": "+(5-8) to [Strength|Strength]"}
        e = md.grounded_mod(mod, "1.0.0c", changed=True)
        rolled = re.search(r"\+\((\d+)-(\d+)\) to Strength", e["prompt"][1]["content"])
        self.assertNotEqual((rolled[1], rolled[2]), ("5", "8"))
        self.assertIn(rolled[0], e["completion"][0]["content"])
        p = {"title": "Version 1.0.0c", "lines": []}
        line = "The Blood Marked Modifier now has a value of 30%, instead of 1%."
        e = md.grounded_patch(p, line, changed=True)
        self.assertIn("Blood Marked Modifier", e["prompt"][1]["content"])
        self.assertNotIn("30%", e["completion"][0]["content"])

    def test_changed_ranges_stay_ordered(self):
        # RePoE writes negative stats high-first ("(40-36)% reduced ..."), and each end used to be changed on its own
        for text in ("(40-36)% reduced Duration of [Bleeding] on You", "(17-19)% reduced Flask Charges used", "(1-2) to (0.2-0.3)"):
            for changed in (False, True, True, True):
                e = md.grounded_mod({"name": "of X", "type": "suffix", "text": text}, "1.0.0c", changed)
                for block in (e["prompt"][1]["content"], e["completion"][0]["content"]):
                    for a, b in re.findall(r"\(([\d.]+)-([\d.]+)\)", block):
                        self.assertLessEqual(float(a), float(b), block)

    def test_nameless_mods_are_not_grounded(self):
        with tempfile.TemporaryDirectory() as d:
            with open(os.path.join(d, "repoe_mods.jsonl"), "w", encoding="utf-8") as f:
                f.write(json.dumps({"name": "", "type": "suffix", "required_level": 1, "text": "+(5-8) to Strength"}) + "\n")
                f.write(json.dumps({"name": "of the Brute", "type": "suffix", "required_level": 1, "text": "+(5-8) to Strength"}) + "\n")
            out = md.grounded(d, "1.0.0c")
            self.assertEqual([e["check"] for e in out], ["of the Brute"])

    def test_subjects(self):
        self.assertEqual(md.subjects("Fixed a bug where Sevira, Sovereign of Silas did not grant credit."), ["Sevira, Sovereign of Silas"])
        self.assertEqual(md.subjects("Fixed Cinder Spider's leap not dealing damage"), ["Cinder Spider"])
        self.assertEqual(md.subjects("Blazing Vortex, Tornado Shot and Tempest of the Snowy Peaks Tornados now return."),
                         ["Blazing Vortex", "Tornado Shot", "Tempest of the Snowy Peaks Tornados"])


class Split(unittest.TestCase):
    def test_eval_has_300_math_300_facts_100_grounded_and_repoe_replaces_wiki(self):
        with tempfile.TemporaryDirectory() as d, tempfile.TemporaryDirectory() as out:
            with open(os.path.join(d, "repoe_base_items.jsonl"), "w", encoding="utf-8") as f:
                for i in range(400):
                    f.write(json.dumps({"name": f"Test Coat {i}", "class": "Body Armour", "evasion_min": 100 + i,
                                        "evasion_max": 100 + i, "required_level": 5}) + "\n")
            with open(os.path.join(d, "armours.jsonl"), "w", encoding="utf-8") as f:  # the wiki's older number
                f.write(json.dumps({"page": "Test Coat 0", "evasion max": "99"}) + "\n")
            with open(os.path.join(d, "patches.jsonl"), "w", encoding="utf-8") as f:
                f.write(json.dumps({"id": 1, "title": "Version 9.9.9", "date": "2026-12-20",
                                    "lines": ["Crimson Copper has been renamed to Sanguar Resin."]}) + "\n")
            with contextlib.redirect_stdout(io.StringIO()):
                md.main(d, out)
            self.assertFalse(os.path.exists(os.path.join(d, "train.jsonl")))  # output went to out, not the data dir
            held = load(os.path.join(out, "eval.jsonl"))
            train = load(os.path.join(out, "train.jsonl"))
            count = lambda k: sum(e["kind"].startswith(k + ":") for e in held)
            self.assertEqual((count("math"), count("fact"), count("grounded")), (300, 300, 100))
            coat0 = [e for e in held + train if e["kind"] == "fact:armour" and e["check"] == "Test Coat 0"]
            self.assertEqual(len(coat0), 1)
            self.assertIn("100 evasion", coat0[0]["completion"][0]["content"])
            self.assertTrue(any(e["kind"] == "fact:patch" and "Crimson Copper" in str(e["check"]) for e in held + train))
            grounded = [e for e in held + train if e["kind"].startswith("grounded:")]
            self.assertTrue(all("Game data (patch 9.9.9):" in e["prompt"][1]["content"] for e in grounded))

    def test_works_without_sources_files(self):
        with tempfile.TemporaryDirectory() as d:
            with contextlib.redirect_stdout(io.StringIO()):
                md.main(d)
            held = load(os.path.join(d, "eval.jsonl"))
            self.assertEqual(sum(e["kind"].startswith("math:") for e in held), 300)

    def test_bad_source_lines_are_skipped_and_outputs_replace_atomically(self):
        with tempfile.TemporaryDirectory() as d:
            with open(os.path.join(d, "repoe_base_items.jsonl"), "w", encoding="utf-8") as f:
                f.write(json.dumps(RHOAHIDE) + "\n\n" + '{"name": "Trunc')  # blank line, then a half-copied one
            buf = io.StringIO()
            with contextlib.redirect_stdout(buf):
                self.assertEqual(md.rows(d, "repoe_base_items"), [RHOAHIDE])
                md.main(d, os.path.join(d, "new"))  # out dir that does not exist yet
            self.assertIn("skipped 1 bad line", buf.getvalue())
            self.assertEqual(sorted(os.listdir(os.path.join(d, "new"))), ["eval.jsonl", "train.jsonl"])  # no .tmp left

    def test_weapon_label_needs_max_damage_and_speed(self):
        with tempfile.TemporaryDirectory() as d:
            with open(os.path.join(d, "repoe_base_items.jsonl"), "w", encoding="utf-8") as f:
                f.write(json.dumps({**RHOAHIDE, "physical_damage_min": 0, "physical_damage_max": None}) + "\n")
            kinds = [e["kind"] for e in md.facts(d)]
            self.assertEqual(kinds, ["fact:armour"])


class EvalScores(unittest.TestCase):
    def test_grounded_scored_like_facts_and_printed(self):
        ref = lambda kind, text, check: {"kind": kind, "check": check, "completion": [{"role": "assistant", "content": text}]}
        rows = [ref("math:dps", "**Answer:** 100", 100), ref("fact:armour", "X has base 168 evasion.", "X"),
                ref("grounded:item", "From the game data, X has base 190 evasion.", 190)]
        s, out = ev.score(rows, ["**Answer:** 100", "168 evasion", "It has 190 evasion"])
        self.assertEqual(s, {"math": [1.0], "facts": [1.0], "grounded": [ev.fact_recall("It has 190 evasion", rows[2]["completion"][0]["content"])]})
        self.assertEqual(s["grounded"][0], 1.0)
        self.assertEqual(len(out), 3)
        line = ev.summary("m", s)
        self.assertIn("grounded 100.0% recall over 1", line)
        self.assertIn("grounded n/a recall over 0", ev.summary("m", {"math": [1.0], "facts": [], "grounded": []}))
        self.assertTrue(line.startswith("m: math 100.0% right of 1, facts 100.0% recall over 1"))


if __name__ == "__main__":
    unittest.main()
