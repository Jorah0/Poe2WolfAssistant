# Character autodetection and in-play tips (2026-12-21)

## Intent
The assistant should know which character is being played without the player typing its name, follow a switch to
another character, and keep giving tips during play, also before a PoB code is pasted.

## Findings that shaped it (from the player's own Client.txt, 3.6 MB)
- Only level-up (`: Name (Class) is now level N`) and death (`: Name has been slain.`) lines name a character.
- Party members' level-ups are logged too (2 other names among 75 level-ups). With no name set, the engine's `IsMe`
  accepted every name, so party level-ups counted as the player's.
- PoE2 never writes `You have entered X.`; zones come as `[SCENE] Set Source [X]` (also `(null)` / `(unknown)`).
  Zone tips never fired and the zone stayed empty.
- GGG's List Characters (`GET /character/poe2`, scope `account:characters`) marks one character `current: true`.
  Needs sign-in; GGG is not registering new apps (checked 2026-12-21).

## Goals
1. Detect: Settings name (pin) > GGG `current` (when signed in) > the name with the most level-ups since the game
   started (ties keep the one already detected). The last detected name is saved and used at the next start.
2. Switch: on a change, load that character's session, history, checklist, profile, guide pin and its own last PoB code
   (now kept per character; the old single `LastPobCode` stays as the fallback for a character with none).
3. Zones from `[SCENE] Set Source [X]`, skipping `(null)` and `(unknown)`.
4. Local AI tips run without a PoB code, from level, class, zone, deaths and panel stats; marked "rough" on the overlay.
5. Overlay header names the character, with "(detected)" when it was not typed in Settings.

## Non-goals / anti-goals
- No acting in the game (GGG bans automation). No extra screen or clipboard reads (once per key press stays).
- No reading other characters' data; party members never become the player because of one level-up.

## Approaches
- **Chosen:** log level-up counts + GGG `current` + Settings pin. Works today with no sign-in.
- Read the name off the Character panel by OCR on Alt+Shift+S: needs a key press and the stylised font is unreliable.
- API only: unusable until GGG registers the app.

## Left to the builder
Where the detector lives (Core, tested), how the app reconfigures (reuse the Settings-change path).
