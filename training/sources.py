"""PoE2 Coach data brokers: exact game data (RePoE), patch notes (poe2wiki "Version x.y.z" pages) and version stamps.

Run:
  python -I -X utf8 training/sources.py --stamps                   # print the current stamps only
  python -I -X utf8 training/sources.py <out_dir> [--previous DIR]  # fetch everything into out_dir

Patch notes come from the community wiki, like the app's C# PatchFeed: GGG's policy allows third-party tools only its
documented API and data exports, so its website and forum are never fetched. GitHub commit shas stamp GGG's official
passive-tree export and Path of Building PoE2. Polite: one request at a time, 2 s apart, retries with backoff, a
generic User-Agent, no personal data. A source that fails or changed its format keeps the previous snapshot.
"""
import json, os, re, shutil, sys, time, urllib.error, urllib.parse, urllib.request
from datetime import datetime, timezone
from html.parser import HTMLParser

UA = {"User-Agent": "Poe2Assistant-coach/1.0 (personal, non-commercial)"}
PAUSE = 2.0
REPOE = "https://repoe-fork.github.io/poe2/"
WIKI_API = "https://www.poe2wiki.net/w/api.php"
TREE_REPO, POB_REPO = "grindinggear/poe2-skilltree-export", "PathOfBuildingCommunity/PathOfBuilding-PoE2"
PATCHES_KEPT = 5
FILES = {"repoe": ["repoe_base_items.jsonl", "repoe_mods.jsonl", "repoe_gems.jsonl"], "patches": ["patches.jsonl"]}
STAMP_KEYS = {"repoe": ["repoe"], "patches": ["patch_thread_id", "patch_title"], "tree": ["tree_sha"], "pob": ["pob_sha"]}
# Stamps whose change should trigger a retrain. pob_sha is informational: PoB's dev branch moves with nearly every commit.
TRIGGER_KEYS = ["repoe", "patch_thread_id", "tree_sha"]
RETRY_AFTER_MAX = 300


def get(url, tries=4):
    """GET url politely and return the body bytes. 429/5xx and network errors retry with backoff; other 4xx raise."""
    for i in range(tries):
        try:
            time.sleep(PAUSE)
            with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120) as r:
                return r.read()
        except urllib.error.HTTPError as e:
            if e.code != 429 and e.code < 500:
                raise
            e.close()
            try:  # Retry-After may be seconds or an HTTP date; a date falls back to the backoff
                after = int(e.headers.get("Retry-After") or 0)
            except (TypeError, ValueError):
                after = 0
            wait = min(max(after, 30 * (i + 1)), RETRY_AFTER_MAX)
        except OSError:
            wait = 10 * (i + 1)
        if i + 1 < tries:
            print(f"  retry {i + 1} in {wait}s: {url}", flush=True)
            time.sleep(wait)
    raise RuntimeError("giving up on " + url)


def get_json(url):
    return json.loads(get(url))


# ---- pure parsers (offline-testable) ----

def parse_repoe_version(page):
    m = re.search(r"<title>\s*RePoE - PoE2 version\s+([\w.]+)\s*</title>", page or "")
    return m.group(1) if m else None


def base_item_rows(repoe_json):
    """Released base items with exact stats, named like the wiki's cargo fields so make_dataset can reuse them."""
    rows = []
    for v in repoe_json.values():
        if v.get("release_state") != "released" or not v.get("name"):
            continue
        p, req = v.get("properties") or {}, v.get("requirements") or {}
        row = {"name": v["name"], "class": v.get("item_class", "")}
        for k in ("armour", "evasion", "energy_shield"):
            if isinstance(p.get(k), dict):
                row[k + "_min"], row[k + "_max"] = p[k].get("min"), p[k].get("max")
        if "physical_damage_min" in p:
            row["physical_damage_min"], row["physical_damage_max"] = p["physical_damage_min"], p.get("physical_damage_max")
        if p.get("attack_time"):
            row["attack_speed"] = round(1000 / p["attack_time"], 2)
        if "critical_strike_chance" in p:
            row["critical_strike_chance"] = p["critical_strike_chance"] / 100
        if "range" in p:
            row["weapon_range"] = p["range"]
        for src, dst in (("level", "required_level"), ("strength", "required_str"),
                         ("dexterity", "required_dex"), ("intelligence", "required_int")):
            if req.get(src):
                row[dst] = req[src]
        rows.append(row)
    return rows


def mod_rows(repoe_json):
    """Item prefixes and suffixes: the affixes a player can roll."""
    return [{"id": k, "name": v.get("name", ""), "type": v["generation_type"], "required_level": v.get("required_level"),
             "text": v.get("text", ""), "tags": [w["tag"] for w in v.get("spawn_weights", []) if w.get("weight")]}
            for k, v in repoe_json.items()
            if v.get("domain") == "item" and v.get("generation_type") in ("prefix", "suffix") and v.get("text")]


def gem_rows(repoe_json):
    rows = []
    for v in repoe_json.values():
        b = v.get("base_item") or {}
        if b.get("release_state") == "released" and b.get("display_name"):
            rows.append({"name": b["display_name"], "type": v.get("gem_type", ""), "color": v.get("color", ""),
                         "tags": v.get("tags", [])})
    return rows


def parse_patch_list(text):
    """The wiki's search answer -> its "Version x.y.z" pages, newest (highest page id) first, without lines yet."""
    try:
        hits = json.loads(text)["query"]["search"]
    except (ValueError, KeyError, TypeError):
        return []
    rows = {}
    for h in hits:
        title = str(h.get("title", "")).strip()
        # Same pages the C# PatchFeed.ChangesGame keeps (its "^version \d" branch), so patch_thread_id matches the app's.
        if isinstance(h.get("pageid"), int) and re.match(r"Version \d+\.\d+", title):
            # "date" is the page's last-edit date, not the patch release date.
            rows[h["pageid"]] = {"id": h["pageid"], "title": title, "date": str(h.get("timestamp", ""))[:10],
                                 "url": "https://www.poe2wiki.net/wiki/" + urllib.parse.quote(title.replace(" ", "_"))}
    return [rows[k] for k in sorted(rows, reverse=True)]


class _Items(HTMLParser):
    """Collects the text of each <li>; nested lists give their own lines. Skips the table of contents, footnotes
    (cite_note items) and whole navbox/references blocks."""
    SKIP_CLASSES = ("navbox", "references", "reflist")

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.stack, self.lines, self.skip = [], [], None  # skip: [tag, depth] of the block being skipped

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        cls = a.get("class") or ""
        if self.skip:
            self.skip[1] += tag == self.skip[0]
        elif any(c in cls for c in self.SKIP_CLASSES):
            self.skip = [tag, 1]
        elif tag == "li":
            self.stack.append(None if "toclevel" in cls or (a.get("id") or "").startswith("cite_note") else [])

    def handle_endtag(self, tag):
        if self.skip:
            if tag == self.skip[0]:
                self.skip[1] -= 1
                if not self.skip[1]:
                    self.skip = None
        elif tag == "li" and self.stack:
            parts = self.stack.pop()
            line = " ".join("".join(parts or []).split())
            if line:
                self.lines.append(line)

    def handle_data(self, data):
        if not self.skip and self.stack and self.stack[-1] is not None:
            self.stack[-1].append(data)


def parse_patch_text(text):
    """A wiki action=parse answer -> the patch's change lines (its list items)."""
    try:
        page = json.loads(text)["parse"]["text"]
    except (ValueError, KeyError, TypeError):
        return []
    p = _Items()
    p.feed(page if isinstance(page, str) else page.get("*", ""))
    return p.lines


def changed(old, new):
    """Keys whose new value is known (not None) and differs from the old one."""
    return sorted(k for k, v in new.items() if v is not None and old.get(k) != v)


# ---- fetchers ----

def patch_list_url():
    return WIKI_API + "?" + urllib.parse.urlencode({
        "action": "query", "list": "search", "srsearch": "intitle:Version", "srnamespace": 0,
        "srsort": "create_timestamp_desc", "srlimit": 20, "srprop": "timestamp", "format": "json", "formatversion": 2})


def patch_text_url(page_id):
    return WIKI_API + "?" + urllib.parse.urlencode({
        "action": "parse", "prop": "text", "disablelimitreport": 1, "pageid": page_id, "format": "json", "formatversion": 2})


def repoe_version():
    v = parse_repoe_version(get(REPOE).decode("utf-8", "replace"))
    if not v:
        raise ValueError("RePoE index has no version title")
    return v


def patch_list():
    rows = parse_patch_list(get(patch_list_url()).decode("utf-8", "replace"))
    if not rows:
        raise ValueError("wiki search returned no Version pages")
    return rows


def github_sha(repo, ref="HEAD"):
    return get_json(f"https://api.github.com/repos/{repo}/commits/{ref}")["sha"]


def _try(fn, *a):
    try:
        return fn(*a)
    except Exception as e:  # any source may be down or changed: report and go on
        print(f"  source failed: {fn.__name__}: {e}", file=sys.stderr, flush=True)
        return None


def stamps():
    """Every source's current stamp (None if it failed). Up to several minutes when sources are down: call once per run."""
    top = (_try(patch_list) or [{}])[0]
    return {"repoe": _try(repoe_version), "patch_thread_id": top.get("id"), "patch_title": top.get("title"),
            "tree_sha": _try(github_sha, TREE_REPO), "pob_sha": _try(github_sha, POB_REPO, "dev")}


def _write_jsonl(path, rows):
    if not rows:
        raise ValueError("no rows for " + os.path.basename(path))  # a format change must not wipe the snapshot
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        f.writelines(json.dumps(r, ensure_ascii=False) + "\n" for r in rows)
    os.replace(tmp, path)


def _fetch_repoe(out_dir):
    version = repoe_version()
    for name, fn, f in (("base_items", base_item_rows, "repoe_base_items.jsonl"), ("mods", mod_rows, "repoe_mods.jsonl"),
                        ("skill_gems", gem_rows, "repoe_gems.jsonl")):
        _write_jsonl(os.path.join(out_dir, f), fn(get_json(REPOE + name + ".min.json")))
    return {"repoe": version}


def _fetch_patches(out_dir):
    rows = patch_list()[:PATCHES_KEPT]
    for r in rows:
        r["lines"] = parse_patch_text(get(patch_text_url(r["id"])).decode("utf-8", "replace"))
    _write_jsonl(os.path.join(out_dir, "patches.jsonl"), rows)
    return {"patch_thread_id": rows[0]["id"], "patch_title": rows[0]["title"]}


def fetch_all(out_dir, previous=None):
    """Fetch every source into out_dir and write versions.json. A failed source copies its files and stamps from previous."""
    os.makedirs(out_dir, exist_ok=True)
    if previous and os.path.isdir(previous) and os.path.samefile(out_dir, previous):
        raise ValueError("out_dir and previous must differ")
    prev_versions = {}
    try:
        with open(os.path.join(previous, "versions.json"), encoding="utf-8") as f:
            prev_versions = json.load(f)
        if not isinstance(prev_versions, dict):
            prev_versions = {}
    except (TypeError, OSError, ValueError):  # no previous, no file, or a corrupt one
        prev_versions = {}
    jobs = {"repoe": lambda: _fetch_repoe(out_dir), "patches": lambda: _fetch_patches(out_dir),
            "tree": lambda: {"tree_sha": github_sha(TREE_REPO)}, "pob": lambda: {"pob_sha": github_sha(POB_REPO, "dev")}}
    versions, failed = {}, []
    for source, job in jobs.items():
        try:
            versions.update(job())
        except Exception as e:
            print(f"  {source} failed, keeping the previous snapshot: {e}", file=sys.stderr, flush=True)
            failed.append(source)
            for f in FILES.get(source, []):  # all of the source's files from previous, or none: no partial output
                dst = os.path.join(out_dir, f)
                for stray in (dst + ".tmp", dst):
                    if os.path.exists(stray):
                        os.remove(stray)
                if previous and os.path.isfile(os.path.join(previous, f)):
                    shutil.copy2(os.path.join(previous, f), dst)
            versions.update({k: prev_versions.get(k) for k in STAMP_KEYS[source]})
    versions["fetched_utc"] = datetime.now(timezone.utc).isoformat(timespec="seconds")
    versions["failed"] = failed
    tmp = os.path.join(out_dir, "versions.json.tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(versions, f, indent=1)
    os.replace(tmp, os.path.join(out_dir, "versions.json"))
    return versions


if __name__ == "__main__":
    a = sys.argv[1:]
    if a[:1] == ["--stamps"]:
        print(json.dumps(stamps(), indent=1, ensure_ascii=False))
    elif a and not a[0].startswith("-"):
        prev = a[a.index("--previous") + 1] if "--previous" in a else None
        print(json.dumps(fetch_all(a[0], prev), indent=1, ensure_ascii=False))
    else:
        sys.exit(__doc__)
