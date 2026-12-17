# Moonlit Neighbors — spec v0.9

### Barricade eligibility (#236)

Only an attacking vanilla Zombie in the current raid can query a barricade.
The caller must explicitly confirm interaction permission for that door.
Missing permission denies selection. The query checks at most eight recorded
doors per call and returns the closest visible, unobstructed approach within
20 tiles. The starting index advances every 120 ticks. Call at most once per
retarget interval, never retry in a loop. A result is valid only for that
decision. No door edits, target changes or movement are authorized by the query.

A vanilla+ Terraria mod (tModLoader) where the world learns.
Enemies probe, adapt, retreat, and raid. Town NPCs learn to defend
themselves. Difficulty comes from behaviour, not stat padding.

Display name: **Moonlit Neighbors** (MLH; the ML is also a machine-learning
pun, since the world literally learns). Internal mod name: **Hysteria**.
Variants considered: Moonlit.Hysteria, Moonlit-Neighbors, MLHysteria.
Scope: a big mod, full-scope planning underway with the free seats
(see planning/). Must be fun for vanilla players and for ultra-modded
100+ mod stacks alike. No referencing other games' mods in the product.

## Pillars

1. **Vanilla+.** Same Terraria, same progression, same items mostly.
   A handful of new defense/utility items at most. No new damage class,
   no content bloat, no boss reworks in v1.
2. **Behaviour is the difficulty.** Not pinned to Classic/Expert/Master.
   Master is mostly number padding; Hysteria is its own global layer
   that works on any world difficulty and scales how *smart* things are,
   not how much HP they have. Recommended: Classic or Expert + Hysteria.
3. **Both sides learn.** Hostile AI gets coordinated. Friendly AI
   (town NPCs, summons, pets) gets competent. If only the enemies
   improve, town NPCs become hostages; that is not fun.
4. **Readable adaptation.** The player must be able to see *why* the
   horde changed and what to do about it. No invisible hard counters.
5. **No grief.** Enemies threaten the player, town NPCs, and doors.
   They never eat storage, wiring, or builds. Damage they do is
   repairable in about a minute.

## The core loop

**Attention** is the pollution analog. It rises when the player gets
loud: boss kills, ore mined, enemies killed, town size, evil biome
spread, pylons placed. It decays when the player lays low. The player
controls the pressure by how they play.

At thresholds, the director sends **probes** (small scout squads) and
later **raids** (organised squads) at the player's town, telegraphed at
dusk with a warning message and sound. The player chooses: defend,
evacuate NPCs, or let the raid take a tribute (coins/items from a
designated spot, never from storage) and leave. Successful defense
pays out loot and defense crafting materials, so raids are a loop the
player wants, not a tax.

Between raids, ambient enemies fight smarter in the moment (see Roles),
scaled by Attention and era.

## Eras: the world changes over a playthrough

Behaviour unlocks with progression, so a fresh world feels curious
and a post-Moon-Lord world feels hunted.

- **Pre-boss — Stirring.** Slimes and zombies test doors, flee at low
  HP sometimes, group loosely. Town NPCs learn to go indoors at night
  and close doors behind them.
- **Post Eye/Evil boss — Probing.** Scouts appear. Squads get a leader;
  kill the leader and the squad scatters or retreats. NPCs pick a
  shelter room and run to it during events.
- **Hardmode — Organised.** Full role squads, adaptation memory active,
  raids target the weakest entry the probes found. NPC militia: some
  NPCs man watch posts, use their weapons with actual aim and kiting,
  heal each other (Nurse prioritises wounded NPCs, not just players).
- **Post-Plantera — Cunning.** Feints (a loud squad at the front gate,
  a quiet one at the back), sappers, support units. NPCs barricade,
  ring the alarm bell themselves, and remember which houses got hit.
- **Post-Moon-Lord — Apex.** Factions coordinate across biomes, raids
  chain if ignored, adaptation is fast. Town is a proper little fort
  if the player invested in it.

## Hostile roles (vanilla enemies, custom brains)

Roles are assigned to existing enemies by the director, not new sprites
in v1. GlobalNPC overrides vanilla AI where a role needs it.

- **Scout** — fast, weak, flees when hurt. If it escapes, the next raid
  is bigger and knows one entry point. Killing scouts is real counterplay.
- **Charger** — commits to a line, telegraphed wind-up, punishes standing still.
- **Spitter** — keeps range, leads shots, backs off when approached.
- **Climber** — scales walls slowly; the answer to a plain box base.
- **Sapper** — opens/breaks doors, disables traps briefly, targets barricades.
- **Support** — buffs/heals the squad, stays behind the line. Priority target.
- **Leader** — squad cohesion. While alive: focus fire on the lowest-HP
  target, regroup when mauled, retreat to heal and return once.
  Dead: squad loses coordination.

## Adaptation memory

Per-faction memory of what killed them, stored in world save data:

- Died to lava a lot → bring flyers/ranged, avoid the moat entry.
- Died to sentries/traps → armored decoys first, sappers target traps.
- Died to melee → more spitters, chargers feint instead of committing.
- Died to ranged → shielded front line, faster closing, cover use.
- Entry point A killed two probes → next raid tries entry B, or brings
  the counter for A.

Memory decays over in-game days so old answers stop working and the
player can rotate defenses. Adaptation is announced diegetically:
NPC dialogue hints ("they've been watching the moat, you know"),
raid warning text naming the faction's mood, visual tells (role icons
or tint) so the player reads the squad at a glance.

A separate transient observation buffer records only clearly witnessed
jump dodges of ordinary shots from vanilla Skeleton Archers. It keeps at
most two observations per archer and target for eight seconds; it does
not alter aim, attacks, or read player input.

## Friendly AI

- **Town NPCs:** shelter-seeking during raids/events, door discipline,
  flee paths that use platforms/stairs properly, weapon use with aim,
  spacing, and retreat-to-heal. Personality: brave NPCs hold a post,
  cowardly ones hide and ring the bell. Happiness system untouched.
- **Summons/minions:** target priority (support > leader > lowest HP),
  stop chasing through walls, return when the player retreats.
- **Pets/light pets:** stay out of lava, keep up, warn (emote/sound)
  when a scout is near. Small, charming, vanilla+.
- **Sentries/traps:** unchanged stats; the horde adapting to them is
  the interaction.

## Global difficulty: the Hysteria level

One config/world setting, independent of world difficulty:

- **Calm** — ambient smarter enemies only, no raids. For builders.
- **Stirring** — probes and small raids, slow adaptation. Default.
- **Frenzy** — full raids, fast adaptation, feints earlier.
- **Hysteria** — everything, chained raids, minimal decay. For the sickos.

Plus sliders: raid frequency, adaptation speed, friendly AI competence,
grief level (doors only / doors+barricades / none). Multiplayer:
director runs server-side, squad state synced, Attention shared.

## New items (keep tiny, vanilla-feeling)

- **Alarm Bell** — placeable; rings at raid warning, NPCs shelter.
  Crafted from early metals + a bell-like drop.
- **Barricade** — placeable block enemies must break, cheap, repairable.
- **Scent Lure** — throw/place to draw a raid to a chosen kill zone.
- **Watch Post** — furniture; an NPC assigned to it mans it at night
  with better range/aim. Doubles as housing furniture.

Sprites: hand-made or vanilla-style edits, disclosed honestly (see below).

## Technical shape

- tModLoader, C#. `ModSystem` director (Attention, eras, raid scheduler,
  adaptation memory, world save/load). `GlobalNPC` role brains overriding
  vanilla AI via `PreAI` where needed. `ModPlayer` for Attention inputs.
- One director brain; squads share a plan. No per-enemy pathfinding
  storms: path only around the town perimeter, cache entry-point costs,
  recompute on probe results, not per tick.
- Performance budget: raid squad sizes respect the NPC cap, director
  ticks on a timer, not every frame.
- Compatibility: no MonoMod patching of other mods, no reflection hacks
  that break coexistence. Works alongside content mods by assigning
  roles to vanilla enemies first; modded enemies get ambient behaviour only.

## v0.1 prototype (prove the fun)

1. Attention meter + dusk raid warning.
2. Night raid on town: scout probe first, then one squad
   (chargers + spitters + leader) through the entry the scout survived.
3. Retreat/regroup when the squad is mauled; leader death scatters it.
4. Town NPCs shelter and close doors.
5. One adaptation: if the probe died to lava/traps, raid brings spitters
   and avoids that entry.
6. Config: Hysteria level + raids on/off.

Success test: first raid makes the player say "oh shit, they learned."
If not, rework before adding content.

## Publishing / AI-use honesty

- No tModLoader rule found that bans AI-assisted code; the stated
  guideline is no illicit/harmful behaviour, and they check decompiled
  source, so obfuscation is the thing that gets mods banned. Keep the
  source open and readable in a public GitHub repo.
- Steam's AI disclosure rules target player-facing generated content
  (art/audio/text), not coding tools; Workshop mods are not store games,
  but disclose anyway in the description: "built with AI assistance,
  human-directed and playtested." Cheap insurance, and the community
  respects it more than discovering it.
- Nexus (if cross-posted) now requires mandatory AI disclosure.
- Quality bar is the real gate: vibe-coded slop that crashes or lags
  will get roasted regardless of rules. Playtest, keep scope tight,
  ship small updates.
- Publish flow: unique internal name, `build.txt` version,
  `description.txt` + `description_workshop.txt`, build in tModLoader,
  publish from Workshop > Develop Mods with a Steam account.
  GitHub repo is the source of truth; Workshop is distribution.

## Enemy classifier (pre-compat by default)

Modded enemies (Spirit, Thorium, Calamity, Fargo, anything) do not fit
vanilla types, and nobody can manually playtest every mod. So roles are
assigned by a trait classifier, never by hardcoded NPC type lists:
movement family (ground/fly/swim/burrow), attack style (contact/ranged/
summoner), size, HP/damage tier, knockback resistance, boss/miniboss and
friendly/town flags, aiStyle family, projectile use. Unknown enemies get
safe ambient behaviour by default; bosses are untouched unless opted in.
Other mod authors can register explicit traits/roles via Mod.Call, and
players get config overrides/denylist per mod. Goal: drop Hysteria into a
100+ mod stack and it just works, no compat patches required.

## Automated playtest rig (z820)

The z820 is the testing rig. A cheat/test companion mod plus scripted
arena worlds spawn vanilla and modded enemies against dummy players and
log telemetry: stuck detection, time-to-target, path success, damage
dealt, role-behaviour assertions (did the scout flee, did the squad
regroup, did adaptation change composition). Free seats run the analysis
passes over logs/screenshots and flag regressions across mod stacks.
This proves behaviour and compatibility at scale; it does not prove fun.
Human playtesting still decides feel.

## Open questions

- Internal name: Hysteria (check Workshop uniqueness) vs a riff.
- Tribute mechanic: coins, or a specific offering item?
- Should Attention be visible (meter/item) or felt only through hints?
- Raid target when the player has multiple towns/pylons: biggest town,
  nearest town, or the one the scouts found?
- Bosses: untouched in v1, or light behaviour tweaks later?

## Seat planning round (2026-12-13)

Seven free seats planned in parallel; full outputs and synthesis in
planning/. Locked by consensus: campaign layer is the moat (no boss
rewrites, no combat/movement changes, no modifier slot machine, no biome
grief); steer-don't-drive PostAI velocity bias, never npc.ai[]; classifier
observes behaviour with safe fallback, bosses exempt; director pacing
with rest nights and one-night-ahead telegraphs; morale/leader/retreat;
entry-arc memory; automated rig gates shipping, humans decide fun.
Roadmap: v0.1 probes only, v0.2 raids, v0.3 learning, v0.4 eras+friendly,
v0.5 stack hardening, v1.0 compat matrix. Open calls: content volume,
adaptation resistances, door/tile damage, friendly AI toggle vs core,
attention visibility. See planning/SYNTHESIS.md.

## Direction locked (2026-12-13, user call)

**No new enemies.** Plenty of mods add enemies; Hysteria does not compete
there. It is a systems layer over whatever enemies the player's stack
already has. Pitch: fundamentally changes how you play Terraria,
lightweight and performant, works vanilla or hyper-modded, synergizes
with anything. Settings exist to rebalance stacks that make the player
OP too fast, or to spice up a boring playthrough: raid budget, adaptation
speed, composition aggression, pacing, all tunable, with presets.

**Per-player settings (multiplayer handicap/challenge).** World settings
set the campaign; per-player sliders set personal pressure so a weaker
player can enjoy the new AI next to a strong friend without getting
shat on, and a strong player can opt into being hunted:
- Personal pressure slider (handicap <-> challenge): how much squads
  prefer targeting you, how much your kills/mining feed Attention,
  grace after your deaths.
- Challenge marks: opt-in "the horde knows my name" - scouts track you,
  leaders focus you, better rewards.
- Handicap is invisible to other players; no pity labels in UI.
Per-world adaptation memory stays the base; per-player modifiers bend
targeting and budget share, not separate brains.

**Voice and aesthetic.** Frontier, plain, concrete. In-game text sounds
like a person wrote it: short lines, no AI-isms, no corporate polish, no
"delve into the depths" filler. Raid warnings, Codex entries, NPC hints,
config descriptions, and the Workshop page all follow the house voice.
UI is minimal and readable: icons + short text, never colour alone.

**Big in systems, lean in content.** The alternative "big mod" path
(new enemies/bosses/biome/NPCs/economy) was considered and rejected:
it competes with content mods, multiplies compat and balance burden,
and dilutes the synergy pitch. Depth comes from behaviour, memory,
pacing, and settings, not from a bestiary.

## Faction memory, grudges, truces (2026-12-13 riff, adopted in lite form)

Factions (by biome/evil, not by mod) remember players individually:
- **Grudge:** farming a faction builds hate. Their squads prefer targeting
  the farmer, bring counters to that player's damage type, and a leader
  who survives a retreat can return named, scarred, and holding a grudge
  against whoever mauled the squad. Nemesis energy, lite: squad memory,
  not a captain hierarchy.
- **Fear/respect:** repeatedly wiping probes clean makes a faction wary:
  later probes, smaller squads, more ranged, quicker retreats.
- **Truce (befriending, lite):** full diplomacy does not fit Terraria,
  but reputation thresholds do. Spare scouts, leave tribute at a beacon,
  stop farming a faction, and it can go wary -> truce: its ambient
  enemies deprioritise you, raids skip you for other targets, occasional
  gifts left at the town edge. Break the truce and the grudge is worse.
  Per player, so one friend can be at truce with the jungle while
  another is hunted by it.

## Wealth and capability (storyteller math, reformed)

Raw wealth punishment is rejected. A new player handed 100 platinum is
rich, not capable, and must not eat an endgame raid. Instead:
- **Era caps the budget.** Progression gates raid size/composition;
  wealth only shifts pressure inside the era band.
- **Capability proxy, log-scaled:** sell value of equipped gear and top
  inventory items (modded items carry sell prices, so this reads modded
  power too), coins counted on a log scale with a hard cap, storage
  (incl. Magic Storage) ignored or near-zero: hoarded wealth you are
  not wearing is not power.
- **Activity, not existence:** Attention comes from doing loud things
  (boss kills, farming, mining, building a big town), decays over time,
  and peaceful AFK building actively lowers pressure. Builders get a
  Calm preset and storyteller personalities: steady, gentle, or chaotic
  pacing, same budget math, different temperament.

## Fleeing, grinding, AFK farms (do not brick anyone)

Enemies running away is interesting in raid/probe contexts and infuriating
in grind contexts, so context decides:
- Scouts, leaders, and mauled squads flee/retreat. That is the memory
  mechanic and the chase is the point.
- Optional witnessed-loss cowering is off by default: one eligible,
  visible survivor may briefly move behind a living ally, or back away
  once if alone. It never outranks a retreat and does not freeze or stun.
- Ambient enemies being farmed do not flee. Wounded ambient enemies may
  back off briefly, then re-engage; drops and spawn flow stay vanilla.
- AFK farms keep working by default: a stationary/idle player gets
  vanilla ambient behaviour, adaptation does not punish farm setups,
  and raids do not target farm arenas. Farm-friendly is the default,
  not a setting you must find. A toggle exists for people who want
  farms challenged.
- Every system has a kill switch (raids, adaptation, friendly AI,
  faction memory) so one bad interaction in a hyper-modded stack does
  not cost the install.

## Config: use tModLoader's, do not reinvent it

Settings use built-in ModConfig (Slider/Range/Increment, client vs
server scope). Server config: campaign/director. Client/per-player:
pressure slider, challenge marks, readability aids. Presets on top:
cozy builder, vanilla, hyper-modded OP stack, spice my boring run,
hardcore. Labels and tooltips in house voice.

Numeric creature defaults resolve each field independently through
session, world, server, then built-in values. Type rules use stable
mod/name identities and compile into flat runtime tables; reads do not
perform string lookups or allocate. Hunger rate is appetite units per
60 simulation ticks (0 to 10, built-in 1), prey preference is a multiplier
(0 to 5, built-in 1), and home radius is in tiles (0 to 200, built-in
32). Zero is an explicit value; clearing an override restores the next
layer. These settings are dormant until their gameplay consumers ship.

## Round 2 adopted (2026-12-13, seats; synthesis in planning/round2/)
- Fleeing: information/reward, never punishment chase; ambient grind,
  event enemies, bosses, unknown enemies never flee; chase cap ~15s.
- Feel layer ranked: dusk moon-mood forecast line, critter warnings,
  town life at dusk, boss-night hush, enemy-vs-enemy memory,
  fishing/mining quiet, exploration rhythm, one-night-one-owner event
  rule, biome moods last/light.
- Anti-masochism hard rules: telegraphs, rest, recovery, opt-in
  challenge, first night teaches, per-system kill switches.
- Config three layers max: server, client, per-player. Five presets.

## Voice correction (2026-12-13, user)

Staccato aphorism fragments are AI-sounding and banned. Rejected:
"Something was watching the town. It ran." / "Full moon. Clear. The
night will be busy." Player-facing text is conversational, how people
actually talk: lowercase energy, contractions, natural, a bit funny,
like a friend warning you or an NPC talking like a person. Example
direction: "uh, something was just watching the town?? it bolted".
Numbers/specs stay exact. Copy bible is a round-3 seat deliverable.

## Voice correction 2 (2026-12-13, user)

Chat-slang copy can read heavyhanded/cringe to other audiences. Default
is restraint: less dialogue, and what exists extends vanilla NPC
personalities in vanilla style (proper sentences, dry humour, Guide
helpful, Merchant greedy, Nurse blunt), not chat voice. System
messages minimal and plain. House/chat voice lives in config,
workshop page, and docs, where the audience opted in. Chattiness
setting: Silent / Vanilla-ish (default) / Chatty. No "lol" in NPC
mouths by default.

## Nonsense layouts and block types (robustness rule)

Hysteria never judges architecture. It reads signals vanilla already
trusts: valid NPC housing, NPCs actually living there, beds/spawn,
doors, light level, pylons. Block type is agnostic: any solid tile and
background wall count the same, modded blocks unknown to us are neutral,
never a penalty. Shoebox NPC prisons, sky bases, underground towns,
hellevator shafts, dirt huts with a torch: if NPCs live there, it is a
town and the director treats it as one. Cohesion is a soft bonus from
light/enclosure/furniture signals, never a requirement and never a
style score. No valid town: raids anchor on player spawn/bed instead.
Probe entry arcs are relative to the town anchor, not the building
shape. Rig test matrix must include nonsense layouts before shipping.

## Skybases, tower defence, builder protection (2026-12-13)

No layout escapes trouble, every layout changes its shape:
- Sky base: flyers, climbers, drop-ins from above. Walls still matter,
  they just face a different arc.
- Underground town: tunnel-adjacent spawns, cave factions, echoes.
- Surface town: classic west/east arcs, sappers at doors.
Defence is delay and shaping, never immunity and never grief: walls,
doors, traps, lava, and wiring slow and channel squads, and detected
defence investment reduces raid budget or raises payout. Building well
is a strategy the director respects, not a loophole it punishes.

Active tower-defence layer, opt-in by preset ("Hold the Town"):
intercept scouts, place alarm/ward beacons, barricade doors, lure
squads into traps, focus the leader to break morale, offer tribute
mid-raid to end it early. Default presets stay ambient: builders get
cohesion bonuses, calm pressure, capped raids, and no homework.
