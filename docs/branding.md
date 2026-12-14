# Branding: Moonlit Hysteria

Revamp pass, 2026-12-14. Docs only. Nothing here promises a
feature that is not built; future systems get copy when they land.

## Name verdict: keep Moonlit Hysteria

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
