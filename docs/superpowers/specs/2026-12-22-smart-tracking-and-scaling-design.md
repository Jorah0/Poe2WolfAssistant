# Smart tracking and scaling (0.8.2)

Owner's requests, 2026-12-22: "Make sure all nodes, auras, and more can actively track the screen. Do the same with all
stats when the character information is up and update the most recent information, which is from the visual tracking";
"Have all ui elements be able to scale and adjust according to what we need to visually track"; "Add any and all forms
of smart tracking and scaling for all elements".

## Hard limit

GGG's developer policy: "Reading from the screen or clipboard may only be performed once per manual key press." No timed
or continuous reads, no game input, no game memory. Tracking therefore runs on the player's own key presses: one press,
at most one picture, shared by every reader. Whether the player's in-game keys count is being checked; if GGG's text or
staff rule it out, reads stay on the app's own hotkeys.

## Tracking

| Part | Behaviour | State |
|---|---|---|
| `ReadGate` | One read per press; held keys, other programs and other keys never read; HUD reads at least 250 ms apart; panels read once open | built, tested |
| Key listener | Passive, only while PoE2 is in front, only the listed keys, nothing stored or sent, never blocks a key; injected input ignored | to build |
| HUD read | Life, mana, ES, flasks and charms, ailments, charges and boss from one picture; only the readers whose auras are on | to build |
| Character panel | Every stat the panel shows; the newest screen reading replaces PoB and API values | to build |
| `PanelCheck` | Impossible values dropped; sudden jumps wait for a second read that agrees | built, tested; not wired in |
| Passive tree | The tree key reads and glows by itself; the hotkey stays | to build |
| Self-alignment | Look for each globe near its box and use where it really is | to build if the layout evidence supports it |
| Between reads | A reading ages out; countdowns and boss time run on from the last reading | to build |
| No false alarms | HUD hidden (loading, panel open): no life, mana or flask alert. A reader that can't be confirmed stays off | to build |

## Scaling

| Part | Behaviour | State |
|---|---|---|
| `HudScale.Factor` | Everything drawn follows the game window's height (4K = today's look) times the player's size | built, tested; not wired in |
| `HudScale.ToPixels` / `FromPixels` | Read areas fit any resolution; on ultrawide they keep to their edge | built, tested; not wired in |
| Resize by wheel | In move mode, over the panel, the aura group or one aura; locked auras don't change | to build |
| Tracking boxes | "Adjust tracking areas": drag or resize a labelled box per area, reset one or all | to build |
| Stay on screen | Nothing drawn may end up outside the game window after a resize or a monitor change | to build |

## Settings and older files

New settings: automatic reads on/off, the key list, sizes per element, changed areas. A settings file without them loads
with the defaults; broken values fall back to the defaults.

## Proof

Unit tests for every rule above. The readers run against public PoE2 screenshots outside the repo (never committed).
The real check is in the game, on the owner's screen: until then the hand-over says "not tried in game".

## Red advice rings and weapon-set lines (added 2026-12-22)

Asked for: a red ring that recommends removal and changes, and rings and lines for each weapon set's own part of the tree.

| Mark | Meaning | Rule |
|---|---|---|
| Red ring, "×1", "×2"… | Refund, in this order | Not used by this or any later guide stage, and nothing you keep hangs on it. Free quest talents are never listed. A guide that shares no talent with the build gives no removal advice. |
| Red ring, "→ II" | Move this point to that weapon set | Only when the guide says which set its points belong to |
| Dashed red ring (Planner only) | Not in this stage, keep it for now | A later stage uses it, or a talent you need hangs on it |
| Violet, orange, teal rings and lines | Weapon set I, II, III | From the PoB export. Solid: taken. Dashed: the way ahead. The Planner names each set by its weapon and skill. |

- Removal advice comes from the loaded guide only, never from the AI.
- A guide's next talent must be reachable through shared points or its own weapon set, when the guide states sets.
- In game the marks are drawn when the tree is read, on the main tree only (no ascendancy).
- Colour is never the only sign: advice has a badge, planned lines are dashed.

## Scaling as wired in (2026-12-22)

- The overlay panel, the aura group and lone auras keep the same share of the game window's height. A 4K screen at 150% and 1440p at 100% look as before.
- Move mode (Alt+Shift+O): the mouse wheel over the panel, the group or a lone aura resizes just that one, 0.4 to 3 times. Locked auras ignore it. A lone aura's size is relative to the group's.
- Auras are pulled back in when they would stick out of the game window. The panel is too, unless the player put it outside (a second screen).
- Aura labels never go below 10 points.
- Still to build: "Adjust tracking areas" (the boxes over what is read), once the measured positions are in.

## Decision: when key presses may read the screen (user, 2026-12-23)

Off until the game starts. The key listener is registered when PoE2 starts and removed when it closes, so no key is looked at outside the game's run. While the game runs, a press counts only with PoE2 in front, and only for the listed keys. A Settings switch turns the whole thing off. GGG's rule ("once per manual key press") fits this by its wording; GGG has not confirmed that keys also used to play count, and the user was told so before deciding.
