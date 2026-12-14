# Branding: Moonlit Neighbors

Revamp pass, 2026-12-14. Docs only. Nothing here promises a
feature that is not built; future systems get copy when they land.

## Name verdict: keep Moonlit Neighbors

No strong case to rename. The name does three jobs at once:
moonlit points at the night/director/scout loop, hysteria is the
top difficulty level and the internal mod name, and MLH is a
quiet machine-learning pun for people who notice. It is distinct
from neighbours (Wysteria Mod is a content mod, different thing),
searchable, and the icon already matches it. Renaming now would
cost the icon, the repo, the internal name check, and whatever
recognition the audit-in-the-open history has built, for no gain.

Fallbacks, only if the Workshop name check fails at publish:
internal `MoonlitHysteria`, display name unchanged. Do not rename
the display name to chase a trend.

## Tagline

Current, keep as primary:

> The enemies remember. Do you?

It is short, it is the actual mechanic (faction memory, grudges,
adaptation), and it puts a question to the player instead of
describing a feature list. Works on README, Workshop short
description, and screenshots.

Alternates, ranked, for places that need a different length:

1. "They know where you live." — blunter, funnier, more threat
   than memory. Good for a screenshot caption, weaker as the
   main line because it undersells truce/adaptation.
2. "No new enemies. The old ones learned." — best explainer
   tagline, answers the first Workshop question immediately.
   Use where the audience does not know the mod yet.
3. "Smart where it fits. Dumb where it doesn't." — already in
   the copy as a section line; keep it there, it is a design
   promise, not the headline.
4. "The night has a memory." — softer, more poetic, risks
   sounding like a horror mod. The mod is not horror; a slime
   watching you is comedy, a caster watching you is dread.
5. "Behaviour, not numbers." — for the difficulty-mod audience
   specifically. Good in compatibility/difficulty contexts.

Rejected direction: anything with "AI" in the tagline. It invites
the wrong expectations (chatbots, generated content) and dates
fast. The mod's intelligence is systems design; say what it does.

## Imagery

Current icon: amber eye inside a crescent moon over a lit cabin,
pines, deep purple night. Keep. It reads at 30px, it is the
scout/director/town triangle in one image, and it does not look
like a content mod's boss portrait. Palette: deep purple,
mint moon, amber eye/window light. Reuse that palette anywhere
visual: README header, Workshop page, config screenshots if
framed, release posts.

Imagery rules:

- Real gameplay screenshots only on Workshop. No staged renders,
  no placeholder art. Shot list lives in docs/workshop.md.
- Screenshots should show behaviour, not spectacle: a scout at
  the town edge, critters scattering, a watcher at the edge of
  light, barricaded doors, a named leader. If a screenshot could
  be vanilla, it is the wrong screenshot.
- Captions plain and specific. "The scout got away. The raid
  came from the west." beats any slogan.
- No horror grading. Terraria is bright and silly; keep the
  night readable, keep colours vanilla-adjacent.
- AI-generated artwork is disclosed where used (icon). Screenshots
  are never generated.

## Voice

Restrained, plain, concrete. Extend vanilla's tone, do not
replace it. System lines state what happened and what it means;
they do not perform. No slogans inside the game. Chattiness
setting exists for players who want less, default stays
vanilla-ish.

Copy tests before anything ships:

- Does it promise only what is built today?
- Would it still read fine to a builder who never wants a raid?
- Does it name a mechanic, or just a mood? Mechanic wins.
- Could a vanilla player understand it without mod vocabulary?

## Surfaces checklist

- README: icon, primary tagline, shields, honest status. Done.
- description.txt / description_workshop.txt: one paragraph,
  explainer tagline energy, honest status line. Done.
- docs/workshop.md: full draft, shot list, name check. Done,
  screenshots owed.
- In-game: config labels plain and decision-shaped, announces
  localized, Silent honoured. Done, tuning owed after playtest.
- Release posts: lead with a night that actually happened in
  playtest, not a feature list. Owed, needs human nights.

---

## Rebrand exploration, 2026-12-14 (no rename executed)

Trigger: "hysteria" plus the amber eye reads difficulty /
madness / horror at Workshop-list distance. That is the wrong
first impression for a living-world mod. The copy already says
"a director, not a difficulty slider", but name and icon are
seen before copy. This section supersedes the keep verdict
above as an open question, not a decision.

Key fact: rename is cheap right now and expensive later.
Nothing is on the Workshop, no subscribers, no save
compatibility to break. Internal name stays `Hysteria`
regardless (code, config, localization keys untouched);
only displayName, repo name (optional, GitHub redirects),
icon, and copy would change. "Hysteria" can survive as the
top pressure level in-game, where context explains it.

### Name candidates, ranked

Scored on: says living world / memory, does not say
difficulty, works for builder and fighter, searchable.
Web search 2026-12-14 found no exact Terraria-mod hit for
the top candidates; that cannot prove a negative. Exact-name
search in the Workshop browser is still owed before any pick.

1. **Moonlit Neighbors** — factions, town, truces, gifts,
   grudges with the people next door. Keeps "Moonlit" equity
   and the night loop, drops the madness. Funny in a Terraria
   way. Risk: reads cozy/NPC-only, undersells raids; tagline
   ("The enemies remember. Do you?") has to carry the teeth.
   US spelling for Workshop search.
2. **Second Nature** — habits, adaptation, ecology, vanilla+
   feel in two words. Best pure positioning. Risk: generic
   phrase, weak searchability, loses the moon/night identity
   and the icon lineage entirely.
3. **The Wilds Remember** — memory and living world explicit.
   Risk: poetic, slightly horror-adjacent, could read as a
   biome/content mod, longest of the set.
4. **Moonlit Memory** — minimal swap, keeps alliteration and
   icon moon. Risk: soft, reads story/lore mod, singular
   "memory" undersells a whole reacting world.
5. **Old Habits** — charming, adaptation is literally enemies
   learning habits. Risk: very generic, no world/night signal,
   faint addiction connotation.
6. **Dusk Ledger** — grudge/truce bookkeeping, director with
   a notebook. Most unique/searchable of the set. Risk: cold,
   accounting-flavoured, least "living".
7. **Common Ground** — truce and builder-friendly. Risk:
   generic, same-name Workshop mods exist in other games,
   reads terrain/building.
8. **Creature Comforts** — affinities and cozy town life.
   Risk: well-known board game of the same name, cozy-only
   signal, raids invisible.
9. **Moonlit Neighbors (keep)** — most distinctive, MLH pun,
   top-level name matches. Risk is the whole reason for this
   section: difficulty/horror first impression, builder
   audience may never click. If kept, explainer subtitle and
   new icon become mandatory, not optional.

Hybrid worth testing: display name from 1-2, subtitle
"a living-world systems mod", tagline unchanged. The tagline
is doing the memory work in every variant; keep it.

### Iconography directions, ranked

Problem with current icon: a disembodied eye is surveillance/
horror shorthand, and deep purple-black grading compounds it.
Direction: living diorama, brighter dusk, no eye.

1. **Town under a crescent hill** — crescent moon becomes the
   horizon arc; lit cabin, one small scout silhouette at the
   town edge, birds scattering, fireflies. Scout/town/world
   triangle, same composition lineage, zero horror. Works
   with Moonlit Neighbors or Moonlit Memory.
2. **Tracks around the cabin** — footprints circling a lantern
   path in grass/snow, cabin window lit. "They were here,
   they remember the way." Memory without a watcher face.
3. **Campfire truce** — two small silhouettes either side of
   a fire/tribute, moon above. Truce/gift/faction story;
   risk: reads multiplayer/co-op at thumbnail size.
4. **Habitat cross-section** — three stacked bands (surface
   town, dark cave, water/lava) with a creature in each.
   Affinities/ecology in one image; risk: busy at 30px,
   needs brutal simplification.
5. **Moon-phase ring over town** — calendar of moons around
   the cabin. Director/pacing/memory over nights; risk:
   abstract, could read astronomy/time mod.
6. **Open ledger with footprints** — only if Dusk Ledger
   wins; book plus tracks plus moon. Risk: reads lore/wiki.

Rules for any direction: no eye, no horror grading, lift the
palette (dusk teal/mint/amber, keep amber as continuity),
three shapes max, must read at 30px and in greyscale, test
beside real Workshop thumbnails before committing.

### Decision process (owed, human call)

Pick two name finalists, mock both icons at thumbnail size,
five-second test with a builder, a fighter, and a new player
("what does this mod do?"), exact-name Workshop search, then
decide. Internal `Hysteria` stays either way. No rename has
been executed; displayName, repo, and icon are unchanged.
