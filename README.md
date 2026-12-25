<div align="center">

<img src="icon_workshop.png" width="160" height="160" alt="A hooded visitor peers into a lamplit cabin beneath a crescent moon" />

# Moonlit Neighbors

**It smelled you before it saw you.**

[![Static checks](https://img.shields.io/github/actions/workflow/status/mara-strikes/Moonlit-Neighbors/static-checks.yml?branch=main&style=flat-square)](https://github.com/mara-strikes/Moonlit-Neighbors/actions/workflows/static-checks.yml)
[![License](https://img.shields.io/github/license/mara-strikes/Moonlit-Neighbors?style=flat-square)](LICENSE)
[![tModLoader](https://img.shields.io/badge/tModLoader-v2026.10.3.1-blue?style=flat-square)](https://store.steampowered.com/app/1281930/tModLoader/)
[![Terraria](https://img.shields.io/badge/Terraria-1.4.4.9-green?style=flat-square)](https://terraria.org/)
[![Stars](https://img.shields.io/github/stars/mara-strikes/Moonlit-Neighbors?style=flat-square)](https://github.com/mara-strikes/Moonlit-Neighbors/stargazers)

</div>

Put the torch out and it loses you. A smart enemy walks to
where you were standing, not where you are. Kill enough of its
faction and the survivors remember: grudges, truces, and the
occasional gift left where you'll find it.

Moonlit Neighbors is a Terraria mod about enemies that notice
things. Scouts run home with what they saw. Factions hold scores
across nights. Nothing here is omniscient, and nothing new spawns
for you to grind. These are Terraria's own creatures, paying
attention for the first time.

And when one enemy type is ruining your run, you don't restart
the world or uninstall the mod. Open the settings, find that
enemy, change how it behaves. About five seconds, live, while
the night is still going. Every system has a switch like that;
the mod argues with you only as much as you let it.

### Pick your first night

- **Stirring**: The default. Dusk forecast on. Scouts show up as
  pressure builds. Raids can make a night go bad.
- **Cozy Builder**: Calm. No probes, no new raids. Pick it before
  you build. A raid already running still finishes. Critters still
  turn toward trouble nearby.
- **Hold the Town**: Tower defence on, including temporary door
  barricades. Leave it off if you don't want your doors touched.

## What it does

- **A game master, not a difficulty slider.** Think tabletop DM:
  one off-screen game master runs the campaign. It knows how much
  attention your town has drawn, which factions hold grudges, and
  what the last scout reported, and it paces pressure over nights:
  probes first, raids later, rest nights guaranteed. The creatures
  it sends are not omniscient. Each one only knows what it can see,
  hear, and smell, which is explained under two kinds of knowledge
  below. Named raid leaders have 50% more health.
- **Adaptation you can read.** Composition, entry point, and timing
  shift based on how you actually fight, telegraphed at dusk
  so you can counter it.
- **Faction memory.** Grudges, fear, and truces, tracked per player.
  A leader who survives a retreat can come back with a name and a
  score to settle.
- **A world that reacts.** Critter warnings, dusk forecasts, town
  life, boss-night hush, hollow hours. Sometimes something just
  watches you from the edge of the light, then leaves. Small
  readable moments, no new content treadmill.
- **Your side got smarter too.** Town NPCs shelter during alerts,
  flee danger that actually reaches them, and watch the door
  instead of pacing into it. Minions prioritise what is closing
  on you over a slime at max range, lean toward where their
  target is going, and drift back to guard you after a fight.
  Critters scatter before trouble and drift home after it.
  None of this changes anyone's damage or health, yours included.
- **Scent trails.** Death, danger, food, and town leave scent that decays. The evils are drawn to killing fields, the hallow is repelled, dumb things follow their nose, cunning things read the warnings. Smell works in the dark, coarse and gradient-only, so it never defeats mutual darkness.
- **Hearing.** A loud shot, a swing, mining out a wall: an enemy that has not seen you investigates the neighbourhood of the sound and stops there, unsure whether it was anything. Walls and rain muffle it, and it never learns exactly where you are. Dumb things ignore noise.
- **Per-player pressure.** In multiplayer, each player sets how much
  the horde cares about them. A new player and a veteran can share a
  world without one of them having a miserable time.
- **Smart where it fits, dumb where it doesn't.** Intelligence
  tiers by enemy type: slimes stay suicidal, casters stalk and hold
  distance, squads keep discipline near a leader and panic when it
  dies. Every enemy should not be smart.
- **Two kinds of knowledge.** The game master knows the campaign:
  attention, era, grudges, probe history. An individual enemy only
  knows what it saw. It learns your weapon by watching a swing or
  getting hit by it, and it only presses after a potion if it
  witnessed you drink. Lose sight of you and it walks to where you
  were, not where you are. Squadmates only adopt a leader's target
  if they can see it themselves or hear the shout.
- **Watchers.** Rarely, a smart enemy stops at the edge of your
  light, watches for a few seconds, and leaves if you face it or
  close in. A watcher that gets away draws a little more attention to your town; kill it and nothing is reported.
  Capped hard so it stays a moment, not a gimmick.
- **Phobias and philias.** Enemies have tastes that fit what they
  are: hallow things lean toward light, dungeon things shy from
  it, underworld things love lava and hate water, ocean things
  want the water, jungle things like honey, snow things want
  nothing to do with lava. Bats hate light, casters keep to
  shadow, heavy armour reads as a wall worth spacing from, and
  repeated damage from one weapon class teaches an enemy to keep
  its distance from that class. Dumb enemies barely feel any of
  this; unknown modded enemies get a capped, weather-only version.
  Optional, with a strength slider. Light steering has its own
  strength slider, separate from how light bends sight (#127).
- **Darkness cuts both ways.** Vanilla enemies home in on you in
  pitch black for no reason. Here, perception range depends on
  the light on you: stand in darkness and smart enemies genuinely
  cannot find you, light-haters see further in the dark,
  light-lovers see further in the light, and a lit enemy looking
  into darkness is glare-blinded like you would be. Go dark
  mid-fight and they head for your last seen spot and hesitate.
  Optional toggle; dumb enemies, bosses, and event enemies keep
  vanilla behaviour. How much light taste bends sight has its
  own slider, separate from light steering (#127).
- **Tower defence, if you want it.** Defence rating from walls,
  traps, doors, and lights. Campfires and lanterns slow raiders.
  Doors barricade during raids and reopen after. Drop a gold
  mid-raid and they might take it and leave. Default presets stay
  ambient for builders; Hold the Town is the opt-in.
- **Settings that fix stacks.** Presets for cozy builders, vanilla,
  hyper-modded runs that got OP too fast, and boring playthroughs
  that need spice. Every system has a kill switch. The config is
  scoped for testers: Director and Fine tuning are the core enemy
  AI game, and everything that is not enemy AI (affinities, scent
  trails, mutual darkness, summon sense, town and critter life,
  hollow hours, tribute, tower defence, dusk forecast) sits under
  one **Optional experimental** header. Those default on, except
  tower defence, which defaults off because it touches doors.
  Switch the whole section off and the core game is untouched.

## What it does not do

- No new enemies, bosses, biomes, or items to grind.
- No boss AI rewrites. No player movement or combat changes.
- No griefing. Raids target you and your town, never your storage,
  wiring, or builds.
- No across-the-board health increase. Raid leaders are the exception.

## Status

In development. The current source includes: director, probes, raids,
adaptation, faction memory, behaviour tiers, watchers, affinities,
mutual darkness, tower defence, presets. Verified on a
dedicated-server rig across town layouts (shoebox, sky,
underground, platform), including a protocol bot joining as a real
player so the world ticks naturally. Audit rounds file issues in
the open and fix them with evidence.

Recent rig evidence, stated plainly so nobody has to guess what
"tested" means here:

- Dark-cave perception check: in darkness a gated zombie stayed
  ~680px out instead of homing in; with a torch at the player it
  perceived the beacon and closed; with a torch only at the enemy
  it was glare-blinded and its range got shorter, not longer.
- Compatibility soak: an 11-mod stack (Calamity, Thorium, Spirit,
  Fargo's Souls and Mutant, Magic Storage, Boss Checklist, and
  dependencies) loaded together, and raids launched in-game at
  simulated pre-hardmode, hardmode, and post-Plantera stages with
  the bot joined as a player. Progression was set by flags, not
  earned, and client-side UI features of those mods are untested
  headless.
- Classifier enumeration over that stack: 841 modded enemy types,
  839 spawned and classified, the rest left safely alone, zero
  exceptions from this mod.

Human playtesting, live multiplayer and a 100-mod smoke test remain open. Treat the current build as a development preview, not a validated daily-play release.
See [the shipping checklist](SHIPPING.md) for release criteria.

Targets tModLoader stable v2026.10.3.1 (Terraria 1.4.4.9).

## Compatibility

Designed for it, honestly: trait-based enemy classification with a
safe fallback, steer-don't-drive AI bias instead of replacing enemy
AI, built-in ModConfig settings, and per-system toggles for the one
interaction nobody predicted, including separate switches for
affinities and mutual darkness. A `Mod.Call` API lets other mods
register factions and traits (see [the Mod.Call guide](docs/mod-call.md));
observed behaviour always wins over registration. Light sampling is cached
and staggered, so dense
late-game spawns (water candle, battle potion, a busy dungeon)
cost cache hits, not fresh samples per enemy.

## Building

Open the mod folder in tModLoader (Workshop > Develop Mods) and build
from there. Internal mod name: `MoonlitNeighbors`.

New to the codebase? [Tracing one watcher encounter](docs/watcher-encounter.md)
walks assignment, perception, steering, and the escape report through
the four files that carry them.

## License

MIT. See [LICENSE](LICENSE).

Built with AI assistance, human-directed. The design decisions,
and the blame, are ours.
