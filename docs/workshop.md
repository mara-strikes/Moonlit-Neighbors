# Workshop page draft: Moonlit Neighbors

Draft only. Not published, and not to publish until a human has
playtested (see SHIPPING.md). Copy below is written to promise
exactly what the mod does today, nothing it might do later.

## Title

Moonlit Neighbors

## Short description

The enemies remember. Do you? Scouts probe your town, raids learn
your habits, factions hold grudges or accept truces, and darkness
hides you from them too. No new enemies, no stat padding. Vanilla
or a hundred mods deep.

## Description

Moonlit Neighbors is a systems mod. It adds no new enemies, bosses,
biomes, or items to grind. Instead it gives the enemies you already
have a memory, a director, and a reason to care where you live.

Scouts watch your town and run home with what they saw. Kill the
scout and tonight stays quieter. Let it escape and the raid knows
the way in. Raids come from the side you forgot to wall, in a mix
that adapts to how you actually fight: snipe from the roof every
night and they stop lining up under the roof. That adaptation is
telegraphed a night ahead, so you can counter it.

Factions remember you, per player. Farm one hard enough and it
learns your name. Spare its scouts, leave tribute, stop farming it,
and it may reach a truce and start leaving gifts at the edge of
town. A raid leader who survives a retreat can come back named,
scarred, and holding a grudge against whoever mauled them. Squads
keep discipline near their leader and panic, flee, or frenzy when
it dies.

Smart where it fits, dumb where it does not. Slimes stay suicidal.
Casters stalk your flank and hold distance. Ranged enemies keep
their distance from a melee player. Summoners get hunted at the
source, not through their minions.

There are two kinds of knowledge here, and the gap between them
is the point. The director knows the campaign: how much attention
your town has drawn, what era you are in, which factions hate you.
An individual enemy only knows what it saw. It learns your weapon
by watching a swing or being hit by it. It presses after a potion
only if it witnessed you drink, because you cannot heal again yet;
arriving to find you already sick tells it nothing. Break line of
sight and it goes to where you were. Squadmates follow a leader's
target only if they can see it or are close enough to hear the
shout.

Darkness cuts both ways. Vanilla enemies find you in pitch black
for no reason; here, how far a smart enemy can perceive you
depends on the light on you. Stand dark and they genuinely lose
you. Light-hating things see further in the dark, light-loving
things see further in the light, and a lit enemy staring into
darkness is glare-blinded. Enemies also have tastes that fit what
they are: hallow things lean toward light, dungeon things shy
from it, underworld things love lava and hate water, ocean things
want the water, jungle things like honey, snow things avoid lava,
bats hate light, casters keep to shadow. Heavy armour reads as a
wall. Repeated hits from one weapon class teach spacing from that
class. All of it is ambient pressure, never a tactic override, and
both affinities and mutual darkness have their own config switches
and a strength slider. Dumb enemies, bosses, and event enemies
keep vanilla behaviour.

The world reacts in small readable ways. Birds scatter and
fireflies drop before trouble arrives. One plain line at dusk when
the night needs a decision, silence when it does not. Town NPCs
shelter during alerts. Rare hollow hours bring out-of-place
enemies and flickering lamps. Sometimes a smart enemy just
watches you from the edge of the light for a few seconds, then
leaves. It was not there to fight. It was there to report.

### Built for your stack, whatever it is

Enemies from other mods are classified by what they do, not by a
hardcoded list, and anything the mod does not understand is left
alone. Bosses are untouched. Event enemies are left to their
events. Your AFK farm keeps working. A shoebox NPC tower counts as
a town. A skybase does not exempt you, it changes the shape of the
trouble: flyers and drop-ins instead of a ground assault.

This is not a difficulty mod, and your side got smarter too:
town NPCs shelter and flee real danger, minions prioritise what
is closing on you and guard you after fights, critters scatter
before trouble and drift home after. Pressure here is behaviour,
not numbers. Calm, Stirring, Frenzy,
and Full Moon scale how the world pushes back, independent of
Classic, Expert, and Master. Recommended: Classic or Expert, plus
Full Moon. Presets cover cozy builders, vanilla, hyper-modded runs
that got overpowered too fast, boring playthroughs that need
spice, hardcore, and Hold the Town for active tower defence:
beacons that slow raiders, doors that barricade during a raid and
reopen after, walls and traps that count, and a gold coin dropped
mid-raid to buy the whole thing off.

In multiplayer, each player sets their own pressure. A new player
and a veteran can share a world without one of them having a
miserable time, and nobody sees anyone else's setting. Players far
from town still get local pressure instead of a free pass.

Every system has a kill switch. Rest nights are guaranteed.
Raids target you and your town, never your storage, wiring, or
builds. Nothing here griefs.

### Honest status

In development. Full planned scope is built and verified on a
dedicated-server test rig across town layouts, including a
protocol bot joining as a real player. That includes a dark-cave
perception check (dark player not found, torched player found,
lit enemy glare-blinded looking into dark) and an 11-mod
compatibility stack (Calamity, Thorium, Spirit, Fargo's, Magic
Storage, Boss Checklist, dependencies) where raids launched
in-game at simulated pre-hardmode, hardmode, and post-Plantera
stages, plus classification of 841 modded enemy types with zero
exceptions from this mod. Simulated stages and a bot are not a
playthrough: it has not yet had its human playtest pass, so
tuning will move. Expect behaviour changes between versions, and
please report nights that felt unfair, boring, or confusing, with
your preset and level.

Built with AI assistance, human-directed. Open source, MIT.
Source: https://github.com/mara-strikes/Moonlit-Neighbors

### Compatibility notes

- tModLoader v2026.10.3.1, Terraria 1.4.4.9.
- No new content, so nothing to conflict over items or world gen.
- Other mods can register enemy traits and factions through
  Mod.Call; observed behaviour always wins over registration.
- Performance measured on the test rig at roughly 0.9 ms per tick
  with 150 steered enemies. A frame-budget guard sheds ambient
  scans first if your stack is already heavy. Light sampling for
  affinities and perception is cached and staggered across ticks,
  so dense spawns do not mean a fresh light sample per enemy.
- English text is fully localized through the standard hjson
  system, ready for translation. Server announcements currently
  render in the server's language in multiplayer.

## Tags (proposed)

Gameplay Tweaks, Quality of Life, Multiplayer, AI, Difficulty

## Screenshots owed before publish

Real gameplay only, no staged renders: a scout at the town edge at
dusk, a raid arriving from the un-walled side, critters scattering,
a named leader returning, barricaded doors under Hold the Town,
the config screen showing presets. None exist yet; do not publish
with placeholders.

## Name check (2026-12-14)

Display name Moonlit Neighbors, internal name MoonlitNeighbors
(renamed from Moonlit Hysteria / Hysteria pre-publish; top pressure
level is now Full Moon: Calm / Stirring / Frenzy / Full Moon).
Web search found no Terraria mod named Moonlit Neighbors; nearest
is Wysteria Mod, a large content mod (different name, different
thing). Search cannot prove a negative: re-check exact names in
the in-game Workshop browser immediately before any publish.
Author name in build.txt is currently mara, unconfirmed for
Workshop. Icon: lit cabins under a crescent, scout on the hill,
birds and fireflies (80/30/256px in repo); cabins and moon read
at 30px, scout does not.
