"""Download PoE2 knowledge from poe2wiki.net's public MediaWiki API (Cargo tables + article text) into JSONL files.

Run: python -I training/fetch_wiki.py F:/Poe2Assistant-training/data
Polite: one request at a time, a pause between them, a generic User-Agent. Re-running skips files already done.
Wiki text is CC BY-NC-SA 3.0 (poe2wiki.net): keep the trained model for personal, non-commercial use.
"""
import json, os, sys, time, urllib.error, urllib.parse, urllib.request

API = "https://www.poe2wiki.net/w/api.php"
UA = {"User-Agent": "Poe2Assistant-trainer/0.1 (local, personal use)"}
PAUSE = 2.0  # the wiki answered 429 at 0.6 s; slower is kinder and still finishes in the background

TABLES = {  # table -> (fields, where)
    "items": ("_pageName=page,name,class,base_item,rarity,required_level,implicit_stat_text,explicit_stat_text,"
              "description,flavour_text,drop_level", ""),
    "skill": ("_pageName=page,active_skill_name,description,stat_text,cast_time,item_class_restriction", ""),
    "skill_gems": ("_pageName=page,gem_tags,gem_description,primary_attribute,gem_tier", ""),
    "skill_levels": ("_pageName=page,level,level_requirement,damage_effectiveness,damage_multiplier,"
                     "critical_strike_chance,cost_amounts,cost_types,spirit_reservation_flat,cooldown,stat_text", "level=1 OR level=20"),
    "passive_skills": ("_pageName=page,name,stat_text,ascendancy_class,is_notable,is_keystone,is_attribute,"
                       "skill_points,reminder_text", "is_atlas_passive=0 OR is_atlas_passive IS NULL"),
    "ascendancy_classes": ("name,character_class,flavour_text", ""),
    "areas": ("name,act,area_level,has_waypoint,is_town_area,is_map_area,is_hideout_area,boss_monster_ids", ""),
    "mods": ("id,name,mod_type,domain,generation_type,required_level,stat_text,tags", "domain=1 AND (generation_type=1 OR generation_type=2)"),
    "armours": ("_pageName=page,armour_min,armour_max,evasion_min,evasion_max,energy_shield_min,energy_shield_max", ""),
    "weapons": ("_pageName=page,physical_damage_min,physical_damage_max,attack_speed,critical_strike_chance,weapon_range", ""),
}


def get(params, tries=5):
    url = API + "?" + urllib.parse.urlencode({**params, "format": "json"})
    for i in range(tries):
        try:
            time.sleep(PAUSE)
            with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=60) as r:
                return json.load(r)
        except urllib.error.HTTPError as e:  # 429/5xx: wait what the wiki asks, at least a minute per try
            wait = max(int(e.headers.get("Retry-After") or 0), 60 * (i + 1))
            print(f"  retry {i + 1} in {wait}s: {e}", flush=True)
            time.sleep(wait)
        except OSError as e:  # network blip
            print(f"  retry {i + 1}: {e}", flush=True)
            time.sleep(10 * (i + 1))
    raise RuntimeError("giving up on " + url)


def cargo(table, fields, where, out):
    rows, offset = [], 0
    while True:
        p = {"action": "cargoquery", "tables": table, "fields": fields, "limit": 500, "offset": offset}
        if where:
            p["where"] = where
        d = get(p)
        if "error" in d:
            raise RuntimeError(f"{table}: {d['error']}")
        batch = [r["title"] for r in d.get("cargoquery", [])]
        rows += batch
        print(f"  {table}: {len(rows)}", flush=True)
        if len(batch) < 500:
            break
        offset += 500
    write(out, rows)


def intros(out):
    """Every main-namespace article: title + its introduction (20 per request, cheap for the wiki)."""
    rows, cont = [], {}
    while True:
        d = get({"action": "query", "generator": "allpages", "gapnamespace": 0, "gaplimit": 20,
                 "gapfilterredir": "nonredirects", "prop": "extracts", "exintro": 1, "explaintext": 1, "exlimit": 20,
                 "formatversion": 2, **cont})
        for p in d.get("query", {}).get("pages", []):
            if p.get("extract"):
                rows.append({"title": p["title"], "text": p["extract"]})
        print(f"  intros: {len(rows)}", flush=True)
        if "continue" not in d:
            break
        cont = d["continue"]
    write(out, rows)


def full_texts(out_dir):
    """Full text of the pages that aren't an item, skill, passive or area (mechanics, guides, systems): one per
    request, appended as it goes so an interrupted run resumes where it stopped."""
    entity = set()
    for t in ("items", "skill", "passive_skills"):
        for line in open(os.path.join(out_dir, t + ".jsonl"), encoding="utf-8"):
            entity.add(json.loads(line).get("page"))
    entity |= {json.loads(l)["name"] for l in open(os.path.join(out_dir, "areas.jsonl"), encoding="utf-8")}
    titles = [json.loads(l)["title"] for l in open(os.path.join(out_dir, "intros.jsonl"), encoding="utf-8")]
    todo = [t for t in titles if t not in entity and not t.startswith("Version ")]
    path = os.path.join(out_dir, "articles.jsonl")
    done = {json.loads(l)["title"] for l in open(path, encoding="utf-8")} if os.path.exists(path) else set()
    with open(path, "a", encoding="utf-8") as f:
        for n, title in enumerate(t for t in todo if t not in done):
            d = get({"action": "query", "titles": title, "prop": "extracts", "explaintext": 1, "formatversion": 2})
            for p in d.get("query", {}).get("pages", []):
                f.write(json.dumps({"title": p["title"], "text": p.get("extract", "")}, ensure_ascii=False) + "\n")
            f.flush()
            if n % 50 == 0:
                print(f"  full texts: {len(done) + n + 1}/{len(todo)}", flush=True)


def write(path, rows):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        for r in rows:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    os.replace(tmp, path)  # whole file or nothing: a re-run redoes a half-written table


def main(out_dir):
    os.makedirs(out_dir, exist_ok=True)
    for table, (fields, where) in TABLES.items():
        path = os.path.join(out_dir, table + ".jsonl")
        if not os.path.exists(path):
            cargo(table, fields, where, path)
    path = os.path.join(out_dir, "intros.jsonl")
    if not os.path.exists(path):
        intros(path)
    full_texts(out_dir)
    print("done", flush=True)


if __name__ == "__main__":
    main(sys.argv[1])
