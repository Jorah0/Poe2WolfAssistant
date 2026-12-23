"""Build the aura catalogue (src/Poe2Assistant.Core/Auras/mechanics.json) from poe2wiki.net's Category:Game mechanics.

Run: python -I -X utf8 training/fetch_mechanics.py src/Poe2Assistant.Core/Auras/mechanics.json [raw-pages.json]
A data fetch, not model training: read-only MediaWiki API, one request at a time, 2 s apart, generic User-Agent.
Every page in the category and in its direct subcategories (except removed mechanics) becomes one entry. Pages that
map to an aura trigger (TITLE_TO_TRIGGER) take that trigger's source and defaults; the rest are listed as
"can't be tracked" with a reason. Triggers the wiki has no page for are still emitted, so the app's
EveryTrackableMechanic_HasATrigger test holds. Review the output by hand before checking it in.
Wiki text is CC BY-NC-SA 3.0 (poe2wiki.net).
"""
import json, re, sys, time, urllib.error, urllib.parse, urllib.request

API = "https://www.poe2wiki.net/w/api.php"
UA = {"User-Agent": "Poe2Assistant-catalog/1.0"}
PAUSE = 2.0
ROOT = "Category:Game mechanics"
SKIP_CATEGORIES = {"Category:Removed mechanics"}

# The engine's triggers (AuraEngine.TriggerIds): id -> (name, category, source, fallback summary).
# Screen auras ship off until tuned on real screenshots; log and build auras ship on.
TRIGGERS = {
    "life-low": ("Life", "Life & resources", "Screen", "Your life globe is below the set percentage."),
    "mana-low": ("Mana", "Life & resources", "Screen", "Your mana globe is below the set percentage."),
    "es-low": ("Energy shield", "Life & resources", "Screen", "Your energy shield is below the set percentage."),
    "flask-ready": ("Flask ready", "Flasks", "Screen", "A flask has full charges."),
    "flask-empty": ("Flask empty", "Flasks", "Screen", "A flask is out of charges."),
    "ignited": ("Ignite", "Ailments on you", "None", "You are burning: fire damage over time."),
    "chilled": ("Chill", "Ailments on you", "None", "You are slowed by cold."),
    "frozen": ("Freeze", "Ailments on you", "None", "You cannot act until the freeze ends."),
    "shocked": ("Shock", "Ailments on you", "None", "You take more damage while shocked."),
    "electrocuted": ("Electrocute", "Ailments on you", "None", "You are stunned by lightning and cannot act."),
    "bleeding": ("Bleeding", "Ailments on you", "None", "Physical damage over time, worse while moving."),
    "poisoned": ("Poison", "Ailments on you", "None", "Chaos damage over time that stacks."),
    "cursed": ("Curse", "Ailments on you", "None", "An enemy curse weakens you."),
    "power-charges": ("Power charge", "Buffs & charges", "None", "You have power charges."),
    "frenzy-charges": ("Frenzy charge", "Buffs & charges", "None", "You have frenzy charges."),
    "endurance-charges": ("Endurance charge", "Buffs & charges", "None", "You have endurance charges."),
    "boss": ("Boss", "Boss", "Screen", "Boss life and time to kill from the boss bar."),
    "zone-timer": ("Zone timer", "Zone & timers", "Log", "Time spent in the current zone."),
    "level-up": ("Level up", "Zone & timers", "Log", "You just gained a level."),
    "deaths": ("Deaths", "Zone & timers", "Log", "You just died; the count is this session's deaths."),
    "whisper": ("Whisper", "Zone & timers", "Log", "Someone whispered you (often a trade)."),
    "resist-gap": ("Resistance", "Build", "Build", "A resistance is below its cap."),
    "unspent-points": ("Passive points", "Build", "Build", "You have passive points to spend."),
    "guide-step": ("Guide step", "Guide & tree", "Build", "The guide's next step."),
    "next-talent": ("Next talent", "Guide & tree", "Build", "The next talent to take."),
    "tree-highlight": ("Tree highlight", "Guide & tree", "Screen", "On a key press with the passive tree open, the talents to take glow on the game's own tree."),
}

# Trigger id -> poe2wiki status icon (Category:Status icons; each checked with Special:FilePath, 2026-12-21).
# The wiki's pageimages lead image is empty for these pages, so the names are set by hand.
# ponytail: the wiki has no status icon for curse or the charges; those stay icon-less (BuffBar needs a screenshot template).
TRIGGER_ICONS = {
    "ignited": "Ignite status icon.png", "chilled": "Chill status icon.png", "frozen": "Frozen status icon.png",
    "shocked": "Shock status icon.png", "electrocuted": "Electrocuted status icon.png",
    "bleeding": "Bleed status icon.png", "poisoned": "Poison status icon.png",
}

# Wiki page title -> trigger id. A page listed here takes the trigger's source and defaults and lends it its one-liner.
TITLE_TO_TRIGGER = {
    "Life": "life-low", "Mana": "mana-low", "Energy shield": "es-low", "Energy Shield": "es-low",
    "Flask": "flask-ready", "Flasks": "flask-ready",
    "Ignite": "ignited", "Ignited": "ignited", "Chill": "chilled", "Chilled": "chilled",
    "Freeze": "frozen", "Frozen": "frozen", "Shock": "shocked", "Shocked": "shocked",
    "Electrocute": "electrocuted", "Electrocuted": "electrocuted", "Bleeding": "bleeding", "Bleed": "bleeding",
    "Poison": "poisoned", "Poisoned": "poisoned", "Curse": "cursed",
    "Power charge": "power-charges", "Power Charge": "power-charges",
    "Frenzy charge": "frenzy-charges", "Frenzy Charge": "frenzy-charges",
    "Endurance charge": "endurance-charges", "Endurance Charge": "endurance-charges",
    "Level": "level-up", "Character death": "deaths", "Death": "deaths",
    "Resistance": "resist-gap", "Passive skill": "unspent-points",
}

NOT_MEASURED = "its icon on the HUD hasn't been measured yet: take a reference shot while it shows"

# Why a page can't be tracked, by the subcategory it came from (first match); anything else: no signal.
REASONS = [
    ({"Crafting", "Item mechanics", "Loot containers", "Pickups"}, "item or crafting mechanic"),
    ({"Ailments", "Debuffs", "Buffs", "Charges", "Ground effects"}, "no trigger yet: not read from the buff bar"),
    ({"Allies"}, "on allies, not on screen"),
]
REASON_TITLES = {"Crafting": "item or crafting mechanic", "Forgemaster's Bench": "item or crafting mechanic",
                 "Reforging Bench": "item or crafting mechanic", "Salvage Bench": "item or crafting mechanic",
                 "Runic Inscriptions": "item or crafting mechanic", "Rarity": "item or crafting mechanic",
                 "Open Weakness": "on enemies, not on screen", "Shatter": "on enemies, not on screen"}
NO_SIGNAL = "no screen or log signal"


def get(params, tries=5):
    url = API + "?" + urllib.parse.urlencode({**params, "format": "json", "formatversion": 2})
    for i in range(tries):
        try:
            time.sleep(PAUSE)
            with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=60) as r:
                return json.load(r)
        except urllib.error.HTTPError as e:  # 429/5xx: wait what the wiki asks, at least a minute per try
            wait = max(int(e.headers.get("Retry-After") or 0), 60 * (i + 1))
            print(f"  retry {i + 1} in {wait}s: {e}", file=sys.stderr, flush=True)
            time.sleep(wait)
        except OSError as e:
            print(f"  retry {i + 1}: {e}", file=sys.stderr, flush=True)
            time.sleep(10 * (i + 1))
    raise RuntimeError("giving up on " + url)


def members(category):
    out, cont = [], {}
    while True:
        d = get({"action": "query", "list": "categorymembers", "cmtitle": category, "cmlimit": 500, **cont})
        out += d.get("query", {}).get("categorymembers", [])
        if "continue" not in d:
            return out
        cont = d["continue"]


def intros(pageids):
    """pageid -> (extract, lead image file name), 20 pages per request."""
    out = {}
    for i in range(0, len(pageids), 20):
        batch = pageids[i:i + 20]
        d = get({"action": "query", "pageids": "|".join(map(str, batch)), "prop": "extracts|pageimages",
                 "exintro": 1, "explaintext": 1, "exlimit": 20, "piprop": "name", "pilimit": 20})
        for p in d.get("query", {}).get("pages", []):
            out[p["pageid"]] = (p.get("extract") or "", p.get("pageimage"))
    return out


def one_sentence(text):
    text = re.sub(r"\s+", " ", re.sub(r"\[\d+\]", "", text)).strip()
    m = re.match(r"(.+?[.!?])(\s|$)", text)
    s = (m.group(1) if m else text).strip()
    return s if len(s) <= 220 else s[:217].rsplit(" ", 1)[0] + "…"


def slug(title):
    return re.sub(r"[^a-z0-9]+", "-", title.lower()).strip("-")


def main(out_path, raw_path=None):
    pages = {}  # pageid -> (title, subcategory or None)
    for m in members(ROOT):
        if m["ns"] == 14:  # a subcategory: take its pages one level down
            if m["title"] in SKIP_CATEGORIES:
                continue
            for p in members(m["title"]):
                if p["ns"] == 0:
                    pages.setdefault(p["pageid"], (p["title"], m["title"].removeprefix("Category:")))
        elif m["ns"] == 0:
            pages[m["pageid"]] = (m["title"], None)
    texts = intros(sorted(pages))
    raw = [{"pageid": pid, "title": t, "category": c, "extract": texts.get(pid, ("", None))[0],
            "image": texts.get(pid, ("", None))[1]} for pid, (t, c) in sorted(pages.items(), key=lambda kv: kv[1][0])]
    if raw_path:
        with open(raw_path, "w", encoding="utf-8") as f:
            json.dump(raw, f, ensure_ascii=False, indent=1)

    entries, used = {}, set()
    for r in raw:
        sentence = one_sentence(r["extract"])
        tid = TITLE_TO_TRIGGER.get(r["title"])
        if tid and tid not in entries:
            name, cat, source, fallback = TRIGGERS[tid]
            entries[tid] = {"id": tid, "name": name, "category": cat, "source": source, "summary": sentence or fallback,
                            "defaultOn": source not in ("Screen", "None"), "icon": TRIGGER_ICONS.get(tid) or r["image"],
                            **({"untrackable": NOT_MEASURED} if source == "None" else {})}
            continue
        if tid:
            continue  # a second page for the same trigger (e.g. "Ignite" and "Ignited")
        reason = REASON_TITLES.get(r["title"]) or next((why for cats, why in REASONS if r["category"] in cats), NO_SIGNAL)
        pid = slug(r["title"])
        while pid in used or pid in TRIGGERS:
            pid += "-wiki"
        used.add(pid)
        entries[pid] = {"id": pid, "name": r["title"], "category": r["category"] or "Game mechanics", "source": "None",
                        "summary": sentence or f"See \"{r['title']}\" on poe2wiki.net.", "defaultOn": False, "untrackable": reason, "icon": r["image"]}
    for tid, (name, cat, source, fallback) in TRIGGERS.items():  # triggers the wiki has no page for
        entries.setdefault(tid, {"id": tid, "name": name, "category": cat, "source": source, "summary": fallback,
                                 "defaultOn": source not in ("Screen", "None"), "icon": TRIGGER_ICONS.get(tid),
                                 "untrackable": NOT_MEASURED if source == "None" else None})

    # triggers first in engine order, then the untrackable list by category and name
    ordered = [entries[t] for t in TRIGGERS] + sorted((e for k, e in entries.items() if k not in TRIGGERS),
                                                      key=lambda e: (e["category"], e["name"].lower()))
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("[\n" + ",\n".join("  " + json.dumps({k: v for k, v in e.items() if v is not None}, ensure_ascii=False)
                                   for e in ordered) + "\n]\n")
    mapped = sum(1 for r in raw if r["title"] in TITLE_TO_TRIGGER)
    print(f"{len(raw)} wiki pages, {mapped} mapped to triggers, {len(ordered)} entries -> {out_path}")


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    main(*sys.argv[1:])
