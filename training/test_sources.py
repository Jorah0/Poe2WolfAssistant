"""Offline tests for sources.py: inline fixtures, no network."""
import json, os, sys, tempfile, unittest, urllib.error
from unittest import mock

sys.path.insert(0, os.path.dirname(__file__))
import sources  # noqa: E402

RHOAHIDE = {"Metadata/Items/Armours/BodyArmours/FourBodyDex5": {
    "item_class": "Body Armour", "name": "Rhoahide Coat", "release_state": "released",
    "properties": {"evasion": {"max": 168, "min": 168}, "movement_speed": -300},
    "requirements": {"dexterity": 37, "intelligence": 0, "level": 22, "strength": 0}}}
STAFF = {"Metadata/Items/Weapons/TwoHandWeapons/Staves/FourQuarterstaff1": {
    "item_class": "Warstaff", "name": "Wrapped Quarterstaff", "release_state": "released",
    "properties": {"attack_time": 714, "critical_strike_chance": 1000, "physical_damage_max": 12,
                   "physical_damage_min": 7, "range": 14},
    "requirements": {"dexterity": 0, "intelligence": 0, "level": 1, "strength": 0}}}
SEARCH = json.dumps({"query": {"search": [
    {"pageid": 9001, "title": "Version 0.4.0", "timestamp": "2026-12-10T10:00:00Z"},
    {"pageid": 9105, "title": "Version 0.4.0b", "timestamp": "2026-12-20T10:00:00Z"},
    {"pageid": 9200, "title": "Version history", "timestamp": "2026-12-21T10:00:00Z"}]}})
PARSE = json.dumps({"parse": {"text": "<div id=\"toc\"><ul><li class=\"toclevel-1\"><a>1.1 Changes</a></li></ul></div>"
                                      "<div><h2>Changes</h2><ul><li>Rhoahide Coat now has <b>180</b> Evasion.</li>"
                                      "<li>Fixed a bug &amp; a crash.</li></ul><p>Thanks!</p></div>"}})


class Parsers(unittest.TestCase):
    def test_repoe_version(self):
        self.assertEqual(sources.parse_repoe_version("<html><title>RePoE - PoE2 version 1.0.0.5.3</title>"), "1.0.0.5.3")
        self.assertIsNone(sources.parse_repoe_version("<title>Something else</title>"))

    def test_base_item_rows_armour(self):
        [row] = sources.base_item_rows(RHOAHIDE)
        self.assertEqual((row["name"], row["class"], row["evasion_min"], row["evasion_max"]),
                         ("Rhoahide Coat", "Body Armour", 168, 168))
        self.assertEqual((row["required_level"], row["required_dex"]), (22, 37))
        self.assertNotIn("armour_min", row)

    def test_base_item_rows_weapon_and_unreleased(self):
        items = {**STAFF, "x": {**RHOAHIDE["Metadata/Items/Armours/BodyArmours/FourBodyDex5"], "release_state": "unreleased"}}
        [row] = sources.base_item_rows(items)
        self.assertEqual((row["physical_damage_min"], row["physical_damage_max"]), (7, 12))
        self.assertEqual(row["attack_speed"], 1.4)  # 1000 / 714 ms
        self.assertEqual(row["critical_strike_chance"], 10.0)

    def test_patch_list(self):
        rows = sources.parse_patch_list(SEARCH)
        self.assertEqual([(r["id"], r["title"]) for r in rows], [(9105, "Version 0.4.0b"), (9001, "Version 0.4.0")])
        self.assertEqual(rows[0]["url"], "https://www.poe2wiki.net/wiki/Version_0.4.0b")
        self.assertEqual(rows[0]["date"], "2026-12-20")
        self.assertEqual(sources.parse_patch_list("not json"), [])

    def test_patch_text(self):
        self.assertEqual(sources.parse_patch_text(PARSE),
                         ["Rhoahide Coat now has 180 Evasion.", "Fixed a bug & a crash."])

    def test_patch_text_skips_footnotes_and_navbox(self):
        page = ("<ul><li>Real change<sup><a href=\"#cite_note-1\">[1]</a></sup></li></ul>"
                "<ol class=\"references\"><li id=\"cite_note-1\">Source text</li></ol>"
                "<li id=\"cite_note-2\">Stray note</li>"
                "<div class=\"navbox\"><table><tr><td><div><ul><li>Version 0.3.0</li></ul></div></td></tr></table></div>"
                "<ul><li>After navbox</li></ul>")
        self.assertEqual(sources.parse_patch_text(json.dumps({"parse": {"text": page}})), ["Real change[1]", "After navbox"])

    def test_mod_rows(self):
        mods = {"Life1": {"domain": "item", "generation_type": "prefix", "name": "Hale", "required_level": 1,
                          "text": "+(10-19) to maximum Life",
                          "spawn_weights": [{"tag": "body_armour", "weight": 1000}, {"tag": "default", "weight": 0}]},
                "Implicit": {"domain": "item", "generation_type": "unique", "text": "x"},
                "Monster": {"domain": "monster", "generation_type": "prefix", "text": "y"},
                "NoText": {"domain": "item", "generation_type": "suffix"}}
        self.assertEqual(sources.mod_rows(mods), [{"id": "Life1", "name": "Hale", "type": "prefix", "required_level": 1,
                                                   "text": "+(10-19) to maximum Life", "tags": ["body_armour"]}])

    def test_gem_rows(self):
        gems = {"a": {"base_item": {"release_state": "released", "display_name": "Fireball"}, "gem_type": "active",
                      "color": "b", "tags": ["spell", "fire"]},
                "b": {"base_item": {"release_state": "unreleased", "display_name": "Hidden"}},
                "c": {"base_item": None}}
        self.assertEqual(sources.gem_rows(gems), [{"name": "Fireball", "type": "active", "color": "b",
                                                   "tags": ["spell", "fire"]}])


def _http_error(code, retry_after=None):
    return urllib.error.HTTPError("u", code, "x", {"Retry-After": retry_after} if retry_after else {}, None)


class Get(unittest.TestCase):
    def _run(self, effects):
        ok = mock.MagicMock()
        ok.__enter__.return_value.read.return_value = b"ok"
        effects = [ok if e == "ok" else e for e in effects]
        with mock.patch.object(sources.urllib.request, "urlopen", side_effect=effects) as up, \
                mock.patch.object(sources.time, "sleep") as sl:
            try:
                r = sources.get("https://example.invalid/x")
            except Exception as e:
                r = e
            return r, up.call_count, [c.args[0] for c in sl.call_args_list]

    def test_404_is_not_retried(self):
        r, calls, _ = self._run([_http_error(404)])
        self.assertIsInstance(r, urllib.error.HTTPError)
        self.assertEqual(calls, 1)

    def test_429_honours_retry_after_with_cap(self):
        r, calls, sleeps = self._run([_http_error(429, "120"), _http_error(429, "9999"), "ok"])
        self.assertEqual((r, calls), (b"ok", 3))
        self.assertEqual(sleeps, [2.0, 120, 2.0, 300, 2.0])

    def test_http_date_retry_after_and_network_error_back_off(self):
        r, calls, sleeps = self._run([_http_error(503, "Wed, 21 Oct 2026 07:28:00 GMT"), OSError("reset"), "ok"])
        self.assertEqual((r, calls), (b"ok", 3))
        self.assertEqual(sleeps, [2.0, 30, 2.0, 20, 2.0])

    def test_gives_up(self):
        r, calls, _ = self._run([OSError("down")] * 4)
        self.assertIsInstance(r, RuntimeError)
        self.assertEqual(calls, 4)


class WriteJsonl(unittest.TestCase):
    def test_zero_rows_keeps_existing_file(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "x.jsonl")
            with open(p, "w", encoding="utf-8") as fh:
                fh.write('{"old": 1}\n')
            with self.assertRaises(ValueError):
                sources._write_jsonl(p, [])
            with open(p, encoding="utf-8") as fh:
                self.assertEqual(fh.read(), '{"old": 1}\n')


class Changed(unittest.TestCase):
    def test_ignores_none(self):
        old = {"repoe": "1", "patch_thread_id": 5, "tree_sha": "a", "pob_sha": None}
        new = {"repoe": "2", "patch_thread_id": None, "tree_sha": "a", "pob_sha": "b"}
        self.assertEqual(sources.changed(old, new), ["pob_sha", "repoe"])
        self.assertEqual(sources.changed({}, {"repoe": None}), [])


class FetchAll(unittest.TestCase):
    def test_failed_source_keeps_previous_snapshot(self):
        with tempfile.TemporaryDirectory() as prev, tempfile.TemporaryDirectory() as out:
            for f in sources.FILES["repoe"]:
                with open(os.path.join(prev, f), "w", encoding="utf-8") as fh:
                    fh.write('{"old": 1}\n')
            with open(os.path.join(prev, "versions.json"), "w") as fh:
                json.dump({"repoe": "1.0.0.5.2"}, fh)

            def fake_get(url):
                if "poe2wiki" in url:
                    return (SEARCH if "list=search" in url else PARSE).encode()
                if "api.github.com" in url:
                    return b'{"sha": "abc123"}'
                raise OSError("repoe down")

            with mock.patch.object(sources, "get", fake_get):
                v = sources.fetch_all(out, prev)
            self.assertEqual(v["repoe"], "1.0.0.5.2")
            self.assertIn("repoe", v["failed"])
            self.assertEqual((v["patch_thread_id"], v["patch_title"], v["tree_sha"]), (9105, "Version 0.4.0b", "abc123"))
            with open(os.path.join(out, "repoe_mods.jsonl"), encoding="utf-8") as fh:
                self.assertEqual(fh.read(), '{"old": 1}\n')
            with open(os.path.join(out, "patches.jsonl"), encoding="utf-8") as fh:
                first = json.loads(fh.readline())
            self.assertEqual(first["lines"][0], "Rhoahide Coat now has 180 Evasion.")
            with open(os.path.join(out, "versions.json")) as fh:
                self.assertEqual(json.load(fh)["patch_thread_id"], 9105)

    @staticmethod
    def fake_get(fail=()):
        """Every source answers; a url containing any of `fail` raises."""
        bodies = {"base_items": RHOAHIDE, "mods": {"Life1": {"domain": "item", "generation_type": "prefix", "text": "t"}},
                  "skill_gems": {"a": {"base_item": {"release_state": "released", "display_name": "Fireball"}}}}

        def get(url):
            if any(f in url for f in fail):
                raise OSError("down: " + url)
            if "poe2wiki" in url:
                return (SEARCH if "list=search" in url else PARSE).encode()
            if "api.github.com" in url:
                return json.dumps({"sha": "pob1" if "PathOfBuilding" in url else "tree1"}).encode()
            for name, body in bodies.items():
                if url.endswith(name + ".min.json"):
                    return json.dumps(body).encode()
            return b"<title>RePoE - PoE2 version 1.0.0.6</title>"
        return get

    def test_all_sources_succeed(self):
        with tempfile.TemporaryDirectory() as out:
            with mock.patch.object(sources, "get", self.fake_get()):
                v = sources.fetch_all(out)
            self.assertEqual((v["repoe"], v["patch_thread_id"], v["tree_sha"], v["pob_sha"], v["failed"]),
                             ("1.0.0.6", 9105, "tree1", "pob1", []))
            self.assertEqual(sorted(os.listdir(out)), sorted(sources.FILES["repoe"] + ["patches.jsonl", "versions.json"]))

    def test_partial_repoe_without_previous_leaves_no_files(self):
        with tempfile.TemporaryDirectory() as out:
            with mock.patch.object(sources, "get", self.fake_get(fail=("mods.min.json",))):
                v = sources.fetch_all(out, None)
            self.assertEqual((v["repoe"], v["failed"]), (None, ["repoe"]))
            self.assertFalse(any(f.startswith("repoe_") for f in os.listdir(out)), os.listdir(out))

    def test_stamp_only_source_failure_keeps_previous_stamp(self):
        with tempfile.TemporaryDirectory() as prev, tempfile.TemporaryDirectory() as out:
            with open(os.path.join(prev, "versions.json"), "w") as fh:
                json.dump({"pob_sha": "oldpob", "tree_sha": "oldtree"}, fh)
            with mock.patch.object(sources, "get", self.fake_get(fail=("PathOfBuilding",))):
                v = sources.fetch_all(out, prev)
            self.assertEqual((v["pob_sha"], v["tree_sha"], v["failed"]), ("oldpob", "tree1", ["pob"]))

    def test_corrupt_previous_versions_and_same_dir(self):
        with tempfile.TemporaryDirectory() as prev, tempfile.TemporaryDirectory() as out:
            with open(os.path.join(prev, "versions.json"), "w") as fh:
                fh.write("{not json")
            with mock.patch.object(sources, "get", self.fake_get(fail=("api.github.com",))):
                v = sources.fetch_all(out, prev)
            self.assertEqual((v["tree_sha"], v["pob_sha"], v["repoe"]), (None, None, "1.0.0.6"))
            with self.assertRaises(ValueError):
                sources.fetch_all(prev, prev)


if __name__ == "__main__":
    unittest.main()
