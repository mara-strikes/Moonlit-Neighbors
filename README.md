<div align="center">

<img src="icon_workshop.png" width="160" height="160" alt="An amber eye watches a cabin from inside a crescent moon" />

# Moonlit Hysteria

**The enemies remember. Do you?**

[![tModLoader](https://img.shields.io/badge/tModLoader-v2026.10.3.1-blue?style=flat-square)](https://store.steampowered.com/app/1281930/tModLoader/)
[![Terraria](https://img.shields.io/badge/Terraria-1.4.4.9-green?style=flat-square)](https://terraria.org/)
[![Status](https://img.shields.io/badge/status-in%20development-orange?style=flat-square)](#status)
[![License](https://img.shields.io/badge/license-MIT-lightgrey?style=flat-square)](LICENSE)
[![Workshop](https://img.shields.io/badge/Steam%20Workshop-not%20yet-black?style=flat-square)](#status)

</div>

Moonlit Hysteria is a systems mod for Terraria. It adds no new enemies.
Instead, it gives the enemies you already have a memory, a director,
and a reason to care where you live.

Scouts watch your town and run home with what they saw. Raids come
from the side you forgot to wall. If you snipe from the roof every
night, they stop lining up under the roof. Farm a faction hard enough
and it learns your name; leave it alone, spare its scouts, leave
tribute, and it might start leaving gifts instead. Birds scatter
before trouble arrives. Fireflies drop when the night is going to be
busy. Your town NPCs act like people who would rather not die.

It is built to sit on top of whatever you already play: vanilla, or a
hundred mods deep. Enemies from other mods are classified by what
they do, not by a hardcoded list, and anything we do not understand
gets left alone. Bosses are untouched. Your AFK farm keeps working.
Your shoebox NPC tower counts as a town, because of course it does.

## What it does

- **A director, not a difficulty slider.** Pressure builds and
  releases over nights. Probes first, raids later, rest nights
  guaranteed. Behaviour changes, not HP padding.
- **Adaptation you can read.** Composition, entry point, and timing
  shift based on how you actually fight, telegraphed a night ahead
  so you can counter it.
- **Faction memory.** Grudges, fear, and truces, tracked per player.
  A leader who survives a retreat can come back with a name and a
  score to settle.
- **A world that reacts.** Critter warnings, dusk forecasts, town
  life, boss-night hush, hollow hours. Sometimes something just
  watches you from the edge of the light, then leaves. Small
  readable moments, no new content treadmill.
- **Per-player pressure.** In multiplayer, each player sets how much
  the horde cares about them. A new player and a veteran can share a
  world without one of them having a miserable time.
- **Smart where it fits, dumb where it doesn't.** Intelligence
  tiers by enemy type: slimes stay suicidal, casters stalk and hold
  distance, squads keep discipline near a leader and panic when it
  dies. They read your weapon and your potion use. Every enemy
  should not be smart.
- **Tower defence, if you want it.** Defence rating from walls,
  traps, doors, and lights. Campfires and lanterns slow raiders.
  Doors barricade during raids and reopen after. Drop a gold
  mid-raid and they might take it and leave. Default presets stay
  ambient for builders; Hold the Town is the opt-in.
- **Settings that fix stacks.** Presets for cozy builders, vanilla,
  hyper-modded runs that got OP too fast, and boring playthroughs
  that need spice. Every system has a kill switch.

## What it does not do

- No new enemies, bosses, biomes, or items to grind.
- No boss AI rewrites. No player movement or combat changes.
- No griefing. Raids target you and your town, never your storage,
  wiring, or builds.
- No stat inflation dressed up as difficulty. Master mode already
  does that; this is the other thing.

## Status

In development, full planned scope built: director, probes, raids,
adaptation, faction memory, behaviour tiers, tower defence, presets.
Verified on a dedicated-server rig across town layouts (shoebox, sky,
underground, platform), including a protocol bot joining as a real
player so the world ticks naturally. Audit rounds file issues in
the open and fix them with evidence.

Not human-playtested yet, and not on the Steam Workshop. That order
is deliberate: a person plays a night first, then it ships.

Targets tModLoader stable v2026.10.3.1 (Terraria 1.4.4.9).

## Compatibility

Designed for it, honestly: trait-based enemy classification with a
safe fallback, steer-don't-drive AI bias instead of replacing enemy
AI, built-in ModConfig settings, and per-system toggles for the one
interaction nobody predicted. A `Mod.Call` API lets other mods register factions and traits.

## Building

Open the mod folder in tModLoader (Workshop > Develop Mods) and build
from there. Internal mod name: `Hysteria`.

## License

MIT. See [LICENSE](LICENSE).

Built with AI assistance, human-directed. The design decisions,
and the blame, are ours.
