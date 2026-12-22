"""Turn the downloaded poe2wiki data into chat training examples for the PoE2 Coach model.

Run: python -I training/make_dataset.py F:/Poe2Assistant-training/data [out dir]
Writes train.jsonl and eval.jsonl next to the data (or into out dir): {"prompt": [system, user], "completion": [assistant], "kind", "check"}.
- Facts come straight from the wiki tables (no model writes them, so none are made up). When sources.py's files are there,
  RePoE's exact base-item stats replace the wiki's, patch notes give "what changed" answers, and grounded questions carry a
  `Game data (patch …):` block whose numbers the answer must use (a third of them changed, as after a patch).
- Math problems are generated here and solved with the same formulas as the app's BuildMath (PathOfBuilding-PoE2):
  armour DR = A/(A+10*hit) capped 90%, evade = 0.95*E/(E+4*accuracy) capped 95%, resistances capped 75%,
  increased adds, more multiplies, crit average = 1 + chance*bonus, local weapon/armour mods with quality.
  Every answer is computed, then written out step by step.
"""
import html, json, os, random, re, sys

SYSTEM = ("You are PoE2 Coach, the Path of Exile 2 assistant inside PoE2 Assistant. You only help with Path of Exile 2: "
          "builds, passives, skills, gear, crafting, mechanics and the math behind them. For math, show each step and end "
          "with the answer. When the app gives you numbers or data, trust them over your memory; when you don't know, say so. "
          "Path of Exile 1 mechanics don't automatically apply to Path of Exile 2.")
rng = random.Random(20261221)


def clean(t):
    if not t:
        return ""
    t = html.unescape(html.unescape(t))
    t = re.sub(r"<br\s*/?>", "\n", t)
    t = re.sub(r"\[\[(?:[^|\]]*\|)?([^\]]+)\]\]", r"\1", t)
    t = re.sub(r"<[^>]+>", "", t)
    t = re.sub(r"[ \t]+", " ", t)
    return t.strip()


def rows(d, t):
    p = os.path.join(d, t + ".jsonl")
    if not os.path.exists(p):
        return []
    out, bad = [], 0
    with open(p, encoding="utf-8") as f:
        for l in f:
            if not l.strip():
                continue
            try:
                out.append(json.loads(l))
            except ValueError:  # a half-copied snapshot or changed format: skip the line, not the build
                bad += 1
    if bad:
        print(f"{t}.jsonl: skipped {bad} bad line{'s' if bad > 1 else ''}")
    return out


def ex(user, answer, kind, check=None):
    return {"prompt": [{"role": "system", "content": SYSTEM}, {"role": "user", "content": user}],
            "completion": [{"role": "assistant", "content": answer}], "kind": kind, "check": check}


def bullets(text):
    lines = [l.strip() for l in clean(text).split("\n") if l.strip()]
    return "\n".join("- " + l for l in dict.fromkeys(lines))  # a line the wiki repeats is said once


def pct(x, d=1):
    return f"{x * 100:.{d}f}%"


def num(x, d=1):
    s = f"{x:,.{d}f}"
    return s.rstrip("0").rstrip(".") if "." in s else s


# ---------------------------------------------------------------- facts from the wiki tables

def facts(d):
    out = []
    for it in rows(d, "items"):
        if it.get("rarity") != "Unique" or not it.get("explicit stat text"):
            continue
        name, cls, base = clean(it["name"]), it.get("class") or "item", clean(it.get("base item")) or "?"
        body = f"{name} is a unique {cls.lower()} (base type: {base})."
        if it.get("required level"):
            body += f" It requires level {it['required level']}."
        if it.get("implicit stat text"):
            body += "\nImplicit:\n" + bullets(it["implicit stat text"])
        body += "\nModifiers:\n" + bullets(it["explicit stat text"])
        q = rng.choice(["What does the unique {n} do?", "Tell me about {n}.", "What are the stats on {n}?", "What mods does {n} have?"])
        out.append(ex(q.format(n=name), body, "fact:unique", name))

    exact = set()  # RePoE's exact base stats replace the wiki's for the same item
    for r in rows(d, "repoe_base_items"):
        if (b := base_text(r)) and r["name"] not in exact:
            exact.add(r["name"])
            weapon = is_weapon(r)
            out.append(ex(f"What are the base stats of {r['name']}?" if weapon else f"What defences does a {r['name']} have?",
                          b, "fact:weapon" if weapon else "fact:armour", r["name"]))

    for w in {w["page"]: w for w in rows(d, "weapons")}.values():
        name = clean(w["page"])
        try:
            r = {"name": name, "physical_damage_min": float(w["physical damage min"] or 0),
                 "physical_damage_max": float(w["physical damage max"] or 0), "attack_speed": float(w["attack speed"] or 0),
                 "critical_strike_chance": float(w.get("critical strike chance") or 0)}
        except (TypeError, ValueError):
            continue
        if name not in exact and (b := base_text(r)):
            out.append(ex(f"What are the base stats of {name}?", b, "fact:weapon", name))

    for a in rows(d, "armours"):
        name = clean(a["page"])
        try:
            r = {"name": name, **{k + "_max": int(a.get(f"{n} max") or 0) for k, n in DEFENCES}}
        except (TypeError, ValueError):
            continue
        if name not in exact and (b := base_text(r)):
            out.append(ex(f"What defences does a {name} have?", b, "fact:armour", name))

    skills = {s["page"]: s for s in rows(d, "skill")}
    levels = {}
    for l in rows(d, "skill_levels"):
        levels.setdefault(l["page"], {})[l.get("level")] = l
    for g in rows(d, "skill_gems"):
        page, s = clean(g["page"]), skills.get(g["page"], {})
        desc = clean(g.get("gem description") or s.get("description"))
        if not desc:
            continue
        tags = (g.get("gem tags") or "").replace(",", ", ")
        support = "Support" in (g.get("gem tags") or "")
        body = f"{page} is a {'support' if support else 'skill'} gem" + (f" ({tags})" if tags else "") + f". {desc}"
        if s.get("stat text"):
            body += "\n" + bullets(s["stat text"])
        lv = levels.get(g["page"], {})
        for n in ("1", "20"):
            if (l := lv.get(n)) and (l.get("damage multiplier") or l.get("spirit reservation flat") or l.get("level requirement")):
                bits = []
                if l.get("level requirement") not in (None, "", "0"):
                    bits.append(f"requires character level {l['level requirement']}")
                if l.get("damage multiplier"):
                    bits.append(f"{l['damage multiplier']}% damage multiplier (attack damage scaled to that share of the weapon's)")
                if l.get("spirit reservation flat"):
                    bits.append(f"reserves {l['spirit reservation flat']} Spirit")
                body += f"\nAt gem level {n} it " + ", ".join(bits) + "."
        if g.get("primary attribute"):
            body += f"\nIts primary attribute is {g['primary attribute']}."
        q = (f"What does the {page} support gem do?" if support else rng.choice([f"What does {page} do?", f"Explain the {page} skill gem."]))
        out.append(ex(q, body, "fact:gem", page))

    seen = set()
    for p in rows(d, "passive_skills"):
        name, stats = clean(p.get("name")), clean(p.get("stat text"))
        if not name or not stats or name.startswith("Passive Skill") or (name, stats) in seen:
            continue
        keystone, notable, asc = p.get("is keystone") == "1", p.get("is notable") == "1", p.get("ascendancy class")
        if not (keystone or notable or asc):
            continue
        seen.add((name, stats))
        kind = "keystone" if keystone else "notable" if notable else "passive"
        body = f"{name} is a{'n' if kind[0] in 'aeiou' else ''} {kind}" + (f" of the {asc} ascendancy" if asc else " on the passive tree") + ":\n" + bullets(p["stat text"])
        if p.get("reminder text"):
            body += "\n(" + clean(p["reminder text"]) + ")"
        out.append(ex(rng.choice([f"What does the {name} {kind} do?", f"What does {name} give?"]), body, "fact:passive", name))

    by_asc = {}
    for p in rows(d, "passive_skills"):
        if p.get("ascendancy class") and p.get("is notable") == "1" and p.get("name"):
            by_asc.setdefault(p["ascendancy class"], []).append(p)
    for asc, ps in by_asc.items():
        names = sorted({clean(p["name"]) for p in ps})
        out.append(ex(f"What notables does the {asc} ascendancy have?",
                      f"The {asc} ascendancy's notables are: " + ", ".join(names) + ".", "fact:ascendancy", asc))

    for a in rows(d, "areas"):
        try:
            act, lvl = int(a.get("act") or 0), int(a.get("area level") or 0)
        except ValueError:
            continue
        a["name"] = clean(a.get("name"))
        if not a["name"] or act <= 0 or lvl <= 0 or a.get("is hideout area") == "1":
            continue
        extra = " It's a town." if a.get("is town area") == "1" else " It has a waypoint." if a.get("has waypoint") == "1" else ""
        out.append(ex(f"What level is {a['name']}?", f"{a['name']} is in Act {act} with area level {lvl}.{extra}", "fact:area", a["name"]))

    for m in rows(d, "mods"):
        if not m.get("name") or not m.get("stat text"):
            continue
        m["name"] = clean(m["name"])
        side = {"1": "prefix", "2": "suffix"}.get(m.get("generation type"), "modifier")
        out.append(ex(f"What does the \"{m['name']}\" {side} roll?",
                      f"\"{m['name']}\" is an item {side}" + (f" that needs item level {m['required level']}" if m.get("required level") else "")
                      + ":\n" + bullets(m["stat text"]), "fact:mod", m["name"]))

    for a in rows(d, "articles"):
        text = a.get("text", "").strip()
        if len(text) < 200:
            continue
        out.append(ex(rng.choice([f"Explain {a['title']} in Path of Exile 2.", f"How does {a['title']} work in PoE2?"]),
                      text[:2400].rsplit("\n", 1)[0] if len(text) > 2400 else text, "fact:article", a["title"]))
    for a in rows(d, "intros"):
        if len(a.get("text", "")) > 60:
            out.append(ex(f"What is {a['title']}?", a["text"][:1200], "fact:intro", a["title"]))
    return out


# ---------------------------------------------------------------- exact game data and patch notes (from sources.py)

DEFENCES = (("armour", "armour"), ("evasion", "evasion"), ("energy_shield", "energy shield"))
NUMBER = re.compile(r"\d+(?:\.\d+)?")
CHANGES = (0.8, 0.85, 0.9, 1.1, 1.15, 1.2, 1.25)


def is_weapon(r):
    return bool(r.get("physical_damage_max") and r.get("attack_speed"))


def defences(r):
    return [(n, r[k + "_max"]) for k, n in DEFENCES if r.get(k + "_max")]


def reqs(r):
    out = [f"level {r['required_level']}"] if r.get("required_level") else []
    return out + [f"{r[k]} {n}" for k, n in (("required_str", "Strength"), ("required_dex", "Dexterity"),
                                             ("required_int", "Intelligence")) if r.get(k)]


def base_text(r):
    """A base item's stats as an answer ("" when it has none). Used for RePoE rows and the wiki's, in the same words."""
    tail = (" It requires " + ", ".join(reqs(r)) + ".") if reqs(r) else ""
    if is_weapon(r):
        lo, hi, aps, crit = r["physical_damage_min"] or 0, r["physical_damage_max"], r["attack_speed"], r.get("critical_strike_chance")
        avg = (lo + hi) / 2
        return (f"{r['name']} has {num(lo, 0)}-{num(hi, 0)} base physical damage and {num(aps, 2)} attacks per second"
                + (f", {num(crit, 2)}% base critical hit chance" if crit else "") + f".{tail}\n"
                f"Its base physical DPS is the average hit times attacks per second: ({num(lo, 0)} + {num(hi, 0)}) / 2 = {num(avg)}, "
                f"and {num(avg)} × {num(aps, 2)} = {num(avg * aps)} DPS before any modifiers.")
    if ds := defences(r):
        return f"{r['name']} has base " + " and ".join(f"{v} {n}" for n, v in ds) + f".{tail}"
    return ""


def alter(v, f):
    """v as a patch might change it (scaled by f), never equal to v."""
    n = round(v * f, 2) if v != int(v) else int(round(v * f))
    return n if n != v else n + 1


def alter_text(t, f):
    return NUMBER.sub(lambda m: str(alter(float(m.group()) if "." in m.group() else int(m.group()), f)), t)


RANGE = re.compile(r"\((\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)\)")


def low_first(t):
    """'(40-36)' -> '(36-40)': RePoE writes negative stats high-first, and alter_text changes each end on its own."""
    return RANGE.sub(lambda m: "({}-{})".format(*sorted(m.groups(), key=float)), t)


def unlink(t):
    return re.sub(r"\[(?:[^|\]]*\|)?([^\]]+)\]", r"\1", t or "").replace("\n", "; ")


def grounded_item(r, patch, changed, math=False):
    """The block carries the item's stats; the answer uses the block's numbers (changed ones when `changed`)."""
    if changed:
        f = rng.choice(CHANGES)
        r = {k: alter(v, f) if k.endswith(("_min", "_max", "attack_speed", "critical_strike_chance")) and isinstance(v, (int, float)) else v
             for k, v in r.items()}
    if is_weapon(r):
        lo, hi, aps = r["physical_damage_min"] or 0, r["physical_damage_max"], r["attack_speed"]
        stats = f"{num(lo, 0)}-{num(hi, 0)} physical damage, {num(aps, 2)} attacks per second" + (
            f", {num(r['critical_strike_chance'], 2)}% critical hit chance" if r.get("critical_strike_chance") else "")
    else:
        stats = ", ".join(f"{v} {n}" for n, v in defences(r))
    block = f"Game data (patch {patch}):\n{r['name']} ({r.get('class') or 'item'}): {stats}" + (
        ", requires " + ", ".join(reqs(r)) if reqs(r) else "")
    if is_weapon(r):
        avg = (lo + hi) / 2
        q, a, check = (f"What's the base physical DPS of a {r['name']}?",
                       f"From the game data: ({num(lo, 0)} + {num(hi, 0)}) / 2 = {num(avg)} average hit.\n"
                       f"{num(avg)} × {num(aps, 2)} = {num(avg * aps)}.\n**Answer:** {num(avg * aps)} base physical DPS.", round(avg * aps, 1))
    elif math:
        n, v = defences(r)[0]
        inc, qual = rng.randrange(10, 201, 5), rng.choice([0, 10, 20])
        mult = 1 + (inc + qual) / 100
        q, a, check = (f"My {r['name']} rolled {inc}% increased {n} and has {qual}% quality. How much {n} does it have?",
                       f"From the game data, a {r['name']} has {v} base {n}.\n{inc}% + {qual}% = {inc + qual}%, a multiplier of {num(mult, 2)}.\n"
                       f"{v} × {num(mult, 2)} = {num(v * mult)}.\n**Answer:** {num(v * mult, 0)} {n}.", round(v * mult))
    else:
        q, a, check = (f"How much {defences(r)[0][0]} does a {r['name']} have?",
                       f"From the game data, {r['name']} has base {stats}.", defences(r)[0][1])
    return ex(block + "\n\n" + q, a, "grounded:item_math" if math else "grounded:item", check)


def grounded_mod(m, patch, changed):
    text = unlink(m["text"])
    text = low_first(alter_text(text, rng.choice(CHANGES)) if changed else text)
    lvl = f" (item level {m['required_level']})" if m.get("required_level") else ""
    block = f"Game data (patch {patch}):\nItem {m['type']} \"{m['name']}\"{lvl}: {text}"
    return ex(f"{block}\n\nWhat does the \"{m['name']}\" {m['type']} roll?",
              f"From the game data, \"{m['name']}\" is an item {m['type']}" + (f" from item level {m['required_level']}" if lvl else "")
              + f". It rolls: {text}.", "grounded:mod", m["name"])


STOP = {"Fixed", "Added", "Removed", "The", "This", "These", "Those", "Previously", "Speaking", "Halved", "Doubled", "Increased",
        "Reduced", "Changed", "Updated", "Adjusted", "Existing", "All", "Some", "Players", "Now", "When", "If", "In", "On", "A", "An"}


def subjects(line):
    """Named things a patch line talks about: runs of two or more capitalised words ("Sevira, Sovereign of Silas")."""
    # ponytail: capitalised-run heuristic, misses one-word names ("Gold"); a name list from RePoE would catch those
    out = []
    w = r"[A-Z][\w'-]*"  # a comma only joins a title ("Sevira, Sovereign of Silas"), not a list ("Blazing Vortex, Tornado Shot")
    for s in re.findall(rf"{w}(?: (?:of (?:the )?|the )?{w})*(?:, {w} of (?:the )?{w})?", line):
        words = s.split()
        while words and words[0].rstrip(",") in STOP:
            words.pop(0)
        s = " ".join(words).rstrip(",").removesuffix("'s")
        if len(words) >= 2 and s not in out:
            out.append(s)
    return out


def patch_label(title):
    return (title or "current").replace("Version ", "")


def grounded_patch(p, line, changed):
    title, thing = p["title"], subjects(line)[0]
    line = low_first(alter_text(line, rng.choice(CHANGES))) if changed else line
    return ex(f"Game data (patch {patch_label(title)}):\nPatch note: {line}\n\nWhat changed for {thing} in {title}?",
              f"Per the {title} patch notes: {line}", "grounded:patch", thing)


def patch_facts(d):
    """'What changed for <thing> in <patch>?' answered with the notes' own lines, plus one overview per patch."""
    out = []
    for p in rows(d, "patches"):
        title, lines = p.get("title"), [l for l in p.get("lines") or [] if l.strip()]
        if not title or not lines:
            continue
        when = f" ({p['date']})" if p.get("date") else ""
        out.append(ex(f"What changed in Path of Exile 2 {title}?",
                      f"{title}{when} changed:\n" + "\n".join("- " + l for l in lines[:30])
                      + (f"\n…and {len(lines) - 30} more changes." if len(lines) > 30 else ""), "fact:patch", title))
        by = {}
        for l in lines:
            for s in subjects(l):
                by.setdefault(s, []).append(l)
        for s, ls in by.items():
            out.append(ex(f"What changed for {s} in {title}?", f"In {title}{when}:\n" + "\n".join("- " + l for l in ls),
                          "fact:patch", f"{title}: {s}"))
    return out


def grounded(d, patch, n=3000):
    """Questions that carry a `Game data (patch …):` block. A third of them carry changed numbers ("after a patch"),
    so the model learns to trust the block over its memory."""
    jobs = []
    for r in rows(d, "repoe_base_items"):
        if base_text(r):
            jobs.append(lambda c, r=r: grounded_item(r, patch, c))
            if not is_weapon(r):
                jobs.append(lambda c, r=r: grounded_item(r, patch, c, math=True))
    jobs += [lambda c, m=m: grounded_mod(m, patch, c) for m in rows(d, "repoe_mods")
             if m.get("name") and NUMBER.search(m.get("text") or "")]
    jobs += [lambda c, p=p, l=l: grounded_patch(p, l, c)
             for p in rows(d, "patches") if p.get("title") for l in p.get("lines") or [] if NUMBER.search(l) and subjects(l)]
    rng.shuffle(jobs)
    return [job(i % 3 == 0) for i, job in enumerate(jobs[:n])]


# ---------------------------------------------------------------- math, solved exactly

def armour_dr():
    A, hit = rng.randrange(500, 40001, 50), rng.randrange(100, 8001, 50)
    raw = A / (A + 10 * hit)
    dr = min(raw, 0.9)
    s = (f"Armour reduces a physical hit by Armour / (Armour + 10 × hit damage), capped at 90%.\n"
         f"{num(A, 0)} / ({num(A, 0)} + 10 × {num(hit, 0)}) = {num(A, 0)} / {num(A + 10 * hit, 0)} = {pct(raw)}"
         + (" → capped to 90%" if raw > 0.9 else "") +
         f"\nThe hit lands for {num(hit, 0)} × (1 − {pct(dr)}) = {num(hit * (1 - dr))}.\n**Answer:** {pct(dr)} less physical damage ({num(hit * (1 - dr))} taken).")
    q = rng.choice([f"I have {num(A, 0)} armour. How much of a {num(hit, 0)} physical hit do I take?",
                    f"With {num(A, 0)} armour, what's my damage reduction against a {num(hit, 0)} damage physical hit?"])
    return ex(q, s, "math:armour", round(dr * 100, 1))


def evade():
    E, acc = rng.randrange(500, 30001, 50), rng.randrange(300, 4001, 10)
    raw = 0.95 * E / (E + 4 * acc)
    c = min(raw, 0.95)
    s = (f"Chance to evade = 0.95 × Evasion / (Evasion + 4 × enemy accuracy), capped at 95%.\n"
         f"0.95 × {num(E, 0)} / ({num(E, 0)} + 4 × {num(acc, 0)}) = {num(0.95 * E)} / {num(E + 4 * acc, 0)} = {pct(c)}.\n"
         f"So {pct(1 - c)} of attacks still hit.\n**Answer:** {pct(c)} chance to evade.")
    return ex(f"My evasion rating is {num(E, 0)}. What's my chance to evade an enemy with {num(acc, 0)} accuracy?", s, "math:evasion", round(c * 100, 1))


def resist():
    r, add = rng.randrange(-30, 76), rng.randrange(5, 51)
    new = min(r + add, 75)
    before, after = 1 - r / 100, 1 - new / 100
    cut = 1 - after / before
    elem = rng.choice(["fire", "cold", "lightning", "chaos"])
    s = (f"Resistances cap at 75%. {r}% + {add}% = {r + add}%" + (" → capped to 75%" if r + add > 75 else "") + ".\n"
         f"Damage taken goes from {pct(before, 0)} to {pct(after, 0)} of each {elem} hit.\n"
         f"Change: 1 − {pct(after, 0)} / {pct(before, 0)} = {pct(cut)} less {elem} damage taken.\n**Answer:** {pct(cut)} less {elem} damage taken"
         + (f" ({r + add - 75}% is over the cap and wasted)." if r + add > 75 else "."))
    return ex(f"I'm at {r}% {elem} resistance. How much less {elem} damage do I take with +{add}% more {elem} resistance?", s, "math:resist", round(cut * 100, 1))


def resist_gear():
    elem = rng.choice(["Fire", "Cold", "Lightning"])
    pieces = rng.sample(["helmet", "gloves", "boots", "belt", "ring", "amulet", "body armour", "shield"], rng.randint(2, 4))
    vals = [rng.randrange(8, 46) for _ in pieces]
    tree, penalty = rng.randrange(0, 41, 5), rng.choice([0, 0, -10, -20])
    total = sum(vals) + tree + penalty
    lines = " + ".join(f"{v}% ({p})" for v, p in zip(vals, pieces))
    s = (f"Add every source: {lines} + {tree}% (passives)" + (f" {penalty}% (resistance penalty)" if penalty else "") + f" = {total}%.\n"
         + (f"That is {total - 75}% over the 75% cap, so you sit at 75% with room to drop {total - 75}% elsewhere."
            if total >= 75 else f"You are {75 - total}% short of the 75% cap.")
         + f"\n**Answer:** {min(total, 75)}% {elem} resistance" + (f" ({total - 75}% over cap)." if total > 75 else f" ({75 - total}% to go)." if total < 75 else " (exactly capped)."))
    q = f"My gear has " + ", ".join(f"{v}% {elem} resistance on my {p}" for v, p in zip(vals, pieces)) + f", and passives give {tree}%" + (f". The resistance penalty is {penalty}%" if penalty else "") + f". What's my {elem} resistance?"
    return ex(q, s, "math:resist_gear", min(total, 75))


def increased_vs_more():
    inc, add = rng.randrange(0, 401, 5), rng.randrange(5, 81, 5)
    gain_inc = (100 + inc + add) / (100 + inc) - 1
    more = add
    s = (f"Increased modifiers add together, so +{add}% increased takes you from {100 + inc}% to {100 + inc + add}%: "
         f"{100 + inc + add} / {100 + inc} = ×{num(1 + gain_inc, 3)}, a {pct(gain_inc)} damage gain.\n"
         f"A {more}% more multiplier multiplies everything: ×{num(1 + more / 100, 2)}, a {more}% gain.\n"
         f"**Answer:** {add}% increased is +{pct(gain_inc)}; {more}% more is +{more}%, so the more multiplier is "
         + ("better." if more / 100 > gain_inc + 1e-9 else "the same." if abs(more / 100 - gain_inc) < 1e-9 else "worse."))
    return ex(f"I already have {inc}% increased damage. Is {add}% increased damage or {add}% more damage better, and by how much?",
              s, "math:inc_more", round(gain_inc * 100, 1))


def dps_full():
    base, inc = rng.randrange(50, 1201, 10), rng.randrange(0, 301, 5)
    mores = [rng.choice([10, 15, 20, 25, 30, 40, 50]) for _ in range(rng.randint(0, 3))]
    aps, ias = round(rng.uniform(0.8, 2.0), 2), rng.randrange(0, 61, 5)
    cc, cb = rng.randrange(5, 61), rng.choice([100, 100, 150, 200, 250])
    more_f = 1.0
    for m in mores:
        more_f *= 1 + m / 100
    hit = base * (1 + inc / 100) * more_f
    speed = aps * (1 + ias / 100)
    crit = 1 + cc / 100 * cb / 100
    dps = hit * speed * crit
    h = base * (1 + inc / 100)
    steps = [f"Hit: {num(base, 0)} × {1 + inc / 100:.2f} ({inc}% increased) = {num(h)}"]
    for m in mores:  # one multiplication per line, so each step can be checked
        steps.append(f"{num(h)} × {1 + m / 100:.2f} ({m}% more) = {num(h * (1 + m / 100))}")
        h *= 1 + m / 100
    steps += [f"Speed: {aps} × {1 + ias / 100:.2f} ({ias}% increased) = {num(speed, 3)} per second",
              f"Crit: {cc}% chance × {cb}% bonus = {pct(cc * cb / 10000)} extra on average, a multiplier of {num(crit, 3)}",
              f"Per second: {num(hit)} × {num(speed, 3)} = {num(hit * speed)}",
              f"DPS: {num(hit * speed)} × {num(crit, 3)} = {num(dps)}"]
    q = (f"My skill hits for {num(base, 0)} base damage with {inc}% increased damage"
         + (", " + ", ".join(f"{m}% more" for m in mores) if mores else "")
         + f". It uses {aps} per second with {ias}% increased speed, {cc}% crit chance and +{cb}% crit damage bonus. What's my DPS?")
    return ex(q, "\n".join(steps) + f"\n**Answer:** about {num(dps, 0)} DPS.", "math:dps", round(dps))


def weapon_local():
    lo = rng.randrange(8, 120)
    hi = lo + rng.randrange(5, 120)
    alo = rng.choice([0, 0, rng.randrange(3, 30)])
    ahi = alo + (rng.randrange(5, 40) if alo else 0)
    inc, q_ = rng.randrange(0, 180, 5), rng.choice([0, 10, 20])
    aps, ias = round(rng.uniform(1.0, 1.7), 2), rng.choice([0, 0, 5, 8, 10, 14, 18])
    f = 1 + (inc + q_) / 100
    nlo, nhi = (lo + alo) * f, (hi + ahi) * f
    speed = aps * (1 + ias / 100)
    dps = (nlo + nhi) / 2 * speed
    s = (f"Weapon modifiers are local: flat added physical damage is added to the base first, then increased physical "
         f"damage and quality multiply it together (they add to each other).\n"
         + (f"Flat added: {lo} + {alo} = {lo + alo} and {hi} + {ahi} = {hi + ahi}.\n" if alo else "")
         + f"Increased and quality: {inc}% + {q_}% = {inc + q_}%, a multiplier of {num(f, 2)}.\n"
         f"Low: {lo + alo} × {num(f, 2)} = {num(nlo)}.\n"
         f"High: {hi + ahi} × {num(f, 2)} = {num(nhi)}.\n"
         f"Average hit: ({num(nlo)} + {num(nhi)}) / 2 = {num((nlo + nhi) / 2)}.\n"
         f"Speed: {aps} × {num(1 + ias / 100, 2)} ({ias}% increased) = {num(speed, 3)} attacks per second.\n"
         f"Physical DPS: {num((nlo + nhi) / 2)} × {num(speed, 3)} = {num(dps)}.\n**Answer:** {num(dps)} physical DPS.")
    q = (f"A weapon has {lo}-{hi} base physical damage and {aps} attacks per second. It rolled "
         + (f"adds {alo} to {ahi} physical damage, " if alo else "") + f"{inc}% increased physical damage"
         + (f", {ias}% increased attack speed" if ias else "") + f" and has {q_}% quality. What is its physical DPS?")
    return ex(q, s, "math:weapon", round(dps, 1))


def armour_piece():
    kind = rng.choice(["armour", "evasion", "energy shield"])
    base, flat, inc, q_ = rng.randrange(20, 501), rng.choice([0, rng.randrange(10, 120)]), rng.randrange(0, 201, 5), rng.choice([0, 10, 20])
    total = (base + flat) * (1 + (inc + q_) / 100)
    s = (f"On the item itself, flat {kind} is added to the base, then increased {kind} and quality multiply it together.\n"
         f"({base} + {flat}) × (1 + ({inc}% + {q_}%)) = {base + flat} × {num(1 + (inc + q_) / 100, 2)} = {num(total)}.\n**Answer:** {num(total, 0)} {kind}.")
    return ex(f"A base with {base} {kind} rolled +{flat} {kind} and {inc}% increased {kind}, with {q_}% quality. How much {kind} does it have?",
              s, "math:armour_piece", round(total))


def gear_compare():
    inc = rng.randrange(50, 301, 10)
    a_inc, b_flat = rng.randrange(10, 51, 5), rng.randrange(10, 61, 5)
    base = rng.randrange(100, 601, 10)
    cur = base * (1 + inc / 100)
    with_a = base * (1 + (inc + a_inc) / 100)
    with_b = (base + b_flat) * (1 + inc / 100)
    ga, gb = with_a / cur - 1, with_b / cur - 1
    s = (f"Now: {base} × (1 + {inc}%) = {num(cur)}.\n"
         f"Ring A (+{a_inc}% increased): {base} × (1 + {inc + a_inc}%) = {num(with_a)}, +{pct(ga)}.\n"
         f"Ring B (+{b_flat} flat): ({base} + {b_flat}) × (1 + {inc}%) = {num(with_b)}, +{pct(gb)}.\n"
         f"**Answer:** Ring {'A' if ga > gb else 'B'} is the bigger damage upgrade (+{pct(max(ga, gb))} vs +{pct(min(ga, gb))}).")
    return ex(f"My skill has {base} base damage and {inc}% increased damage. Ring A gives {a_inc}% increased damage, ring B adds {b_flat} flat damage "
              f"(scaled by my increases). Which ring gives more damage?", s, "math:gear_compare", "A" if ga > gb else "B")


def ehp():
    life, es = rng.randrange(800, 6001, 50), rng.choice([0, 0, rng.randrange(200, 3001, 50)])
    r = rng.choice([75, 75, 60, 50, 30])
    pool = life + es
    eff = pool / (1 - r / 100)
    elem = rng.choice(["fire", "cold", "lightning"])
    s = (f"Your pool is {life} life" + (f" + {es} energy shield = {pool}" if es else "") + f".\n"
         f"At {r}% resistance you take {100 - r}% of each {elem} hit, so the largest {elem} hit you survive is {pool} / {(100 - r) / 100:.2f} = {num(eff, 0)}.\n"
         f"**Answer:** about {num(eff, 0)} {elem} damage in one hit (with no other mitigation).")
    return ex(f"I have {life} life" + (f" and {es} energy shield" if es else "") + f" with {r}% {elem} resistance. How big a {elem} hit can I survive?",
              s, "math:ehp", round(eff))


def spirit():
    pool = rng.randrange(30, 301, 10)
    costs = [rng.choice([10, 15, 20, 25, 30, 30, 45, 60]) for _ in range(rng.randint(2, 4))]
    used = sum(costs)
    s = (f"Spirit reservations add up: " + " + ".join(map(str, costs)) + f" = {used} of your {pool} Spirit.\n"
         + (f"**Answer:** it fits, with {pool - used} Spirit left." if used <= pool else f"**Answer:** it doesn't fit: you're {used - pool} Spirit short."))
    return ex(f"I have {pool} Spirit. Can I run auras and persistent buffs reserving " + ", ".join(map(str, costs)) + " Spirit?", s, "math:spirit", pool - used)


def crit_value():
    cc, inc_cc, cb = rng.randrange(5, 31), rng.randrange(0, 301, 10), rng.choice([100, 150, 200])
    add = rng.randrange(20, 101, 10)
    c1 = min(cc * (1 + inc_cc / 100) / 100, 1)
    c2 = min(cc * (1 + (inc_cc + add) / 100) / 100, 1)
    m1, m2 = 1 + c1 * cb / 100, 1 + c2 * cb / 100
    s = (f"Crit chance: {cc}% base × (1 + {inc_cc}%) = {pct(c1)}; with +{add}% more increased: {cc}% × (1 + {inc_cc + add}%) = {pct(c2)} (100% at most).\n"
         f"Average damage multiplier = 1 + chance × bonus: 1 + {pct(c1)} × {cb}% = ×{num(m1, 3)} → 1 + {pct(c2)} × {cb}% = ×{num(m2, 3)}.\n"
         f"**Answer:** +{pct(m2 / m1 - 1)} damage.")
    return ex(f"My skill has {cc}% base crit chance, {inc_cc}% increased crit chance and a +{cb}% crit damage bonus. How much damage does another {add}% increased crit chance add?",
              s, "math:crit", round((m2 / m1 - 1) * 100, 1))


MATH = [armour_dr, evade, resist, resist_gear, increased_vs_more, dps_full, weapon_local, armour_piece, gear_compare, ehp, spirit, crit_value]

OFF_TOPIC = ["Write me a poem about the ocean.", "What's the capital of France?", "Help me with my Python homework.",
             "What's a good recipe for lasagna?", "Who won the last football world cup?", "Explain quantum computing.",
             "What's the best build in Diablo 4?", "How do I get better at Fortnite?", "Can you write my cover letter?",
             "What's the weather tomorrow?", "Tell me a joke about cats.", "How do I invest in stocks?",
             "What's the best Minecraft seed?", "Summarise World War 2.", "Translate this into Spanish: good morning.",
             "Which phone should I buy?", "How do I fix my car's brakes?", "What's the meaning of life?",
             "Recommend a good movie.", "How do I learn guitar?"]
IDENTITY = [("Who are you?", "I'm PoE2 Coach, the Path of Exile 2 assistant inside PoE2 Assistant. I help with builds, passives, skills, gear, crafting, mechanics and the math behind them."),
            ("What can you help me with?", "Anything in Path of Exile 2: planning a build, picking passives and support gems, judging gear upgrades, crafting, boss mechanics, and working out damage, defences and resistances step by step."),
            ("Does Path of Exile 1 advice work for PoE2?", "Not automatically. Path of Exile 2 changed many systems (skill gems, Spirit, the passive tree, defences, crafting), so I check PoE2's own rules rather than carrying PoE1 advice over.")]


def dedupe(data):
    """Nothing twice: the same question, the same subject of the same kind (a passive repeated for jewel variants,
    a mod name repeated per item class, an article and its own intro) or the same answer is kept once, first wins."""
    norm = lambda t: re.sub(r"\W+", " ", t.lower()).strip()
    seen_q, seen_subject, seen_a, out = set(), set(), set(), []
    titles_with_article = {e["check"] for e in data if e["kind"] == "fact:article"}
    for e in data:
        q, a = norm(e["prompt"][1]["content"]), norm(e["completion"][0]["content"])
        subject = (e["kind"].split(":")[0], e["kind"], norm(str(e["check"]))) if e["kind"].startswith("fact") else None
        same_answer = a in seen_a and e["kind"] != "refuse"  # every refusal says the same thing to a different question
        if q in seen_q or same_answer or (subject and subject in seen_subject):
            continue
        if e["kind"] == "fact:intro" and e["check"] in titles_with_article:
            continue  # the full article already says it
        seen_q.add(q)
        seen_a.add(a)
        if subject:
            seen_subject.add(subject)
        out.append(e)
    print(f"dedupe: {len(data)} -> {len(out)}")
    return out


def main(d, out=None):
    """d holds the fetched data (wiki tables, and sources.py's RePoE/patch files when present); out defaults to d."""
    out = out or d
    try:
        with open(os.path.join(d, "versions.json"), encoding="utf-8") as f:
            patch = json.load(f).get("patch_title")
    except (OSError, ValueError, AttributeError):
        patch = None
    patch = patch_label(patch or (rows(d, "patches") or [{}])[0].get("title"))
    data = facts(d) + patch_facts(d)
    n_math = max(6000, len(data) // 2)
    data += [rng.choice(MATH)() for _ in range(n_math)]
    data += grounded(d, patch)
    for q in OFF_TOPIC:
        data.append(ex(q, "I only help with Path of Exile 2. Ask me about your build, passives, skills, gear, crafting or the math behind them.", "refuse"))
    data += [ex(q, a, "identity") for q, a in IDENTITY]
    data = dedupe(data)
    rng.shuffle(data)
    # Held out for the before/after test: 300 math (numbers checked), 300 facts (the answer must name the subject)
    # and 100 grounded (the answer must use the game-data block's numbers).
    held, train, quota = [], [], {"math": 300, "fact": 300, "grounded": 100}
    for e in data:
        k = e["kind"].split(":")[0]
        if quota.get(k, 0) > 0 and e["check"] not in (None, ""):
            quota[k] -= 1
            held.append(e)
        else:
            train.append(e)
    os.makedirs(out, exist_ok=True)
    paths = [os.path.join(out, name + ".jsonl") for name in ("train", "eval")]
    for p, part in zip(paths, (train, held)):  # both written in full before either replaces the old pair
        with open(p + ".tmp", "w", encoding="utf-8") as f:
            for e in part:
                f.write(json.dumps(e, ensure_ascii=False) + "\n")
    for p in paths:
        os.replace(p + ".tmp", p)
    kinds = {}
    for e in data:
        kinds[e["kind"]] = kinds.get(e["kind"], 0) + 1
    print(f"train {len(train)}, eval {len(held)}:", dict(sorted(kinds.items())))


if __name__ == "__main__":
    main(*sys.argv[1:3])
