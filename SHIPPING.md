# Shipping checklist: what 9/10 takes

Honest gates between here and a Workshop release people rate 9/10.
Status as of 2026-12-17, after rebrand to Moonlit Neighbors
(display + internal `MoonlitNeighbors`, repo
mara-strikes/Moonlit-Neighbors). Rig-complete, not human-playtested.
Historical rig results below apply to the builds tested. Recheck them
on the release candidate.

Rule agreed up front: no Workshop publish until a human has playtested.
Everything below respects that order.

## 0.1.0 stabilization order (2026-12-20)

Freeze optional feature expansion until RC2 is validated. Open issue count
is not a release gate; use the following dependency order.

1. Native build from a clean checkout; use an existing compatible host
   and keep the checkout outside synchronized folders where possible.
2. Validate catalog correctness (#100 / PR #256) and multiplayer rule
   synchronization (#97, #98 / PR #257). Coordinate existing claims.
3. Measure vanilla versus modded early-game encounters (#262), including
   zombies, Demon Eyes, Eaters of Souls and summon-assisted stealth.
   Record detection distance, pursuit, disengagement and damage under
   comparable conditions. Fix reproduced defects, not hypothetical ones.
4. Package RC2 with exact source SHA, tModLoader version and artifact
   hash. Repeat relevant regression and compatibility checks.
5. Complete human readability and feel gates (#246, #258–260), then
   Workshop presentation. No public release before the human gate.

The merged rig activation and protocol fixes (#265–267) and hidden
summon-owner fix (#268) are source progress, not proof of gameplay
effectiveness. Static CI is not native compilation. Historical rig
results are not evidence for a newer SHA.

Defer new ecology, persistent off-screen creatures, NPC personality and
additional learning systems until the existing behaviors are perceptible,
fair and counterable. Reuse existing issues and execution infrastructure.

## Upstream-first consolidation (2026-12-25)

The existing scent trails already implement decaying spatial signals; extend them rather than building a second pheromone grid. Existing faction memory, director, perception and policy remain the integration owners. See #279, #293, #262, #336 and #337.

| Area | Candidate references | Decision gate |
| --- | --- | --- |
| Movement | BrainAI, Nez AI | Native obstacle recovery and attack completion |
| Decisions | Mountain GOAP, MistreevousSharp | Observable choices with less complexity |
| Collective behavior | G33kColony, AntSim V2 | Extend existing scent and faction signals; no second director |
| Social memory | Ensemble, Talk of the Town, A-Life SDK | Post-release bounded memory and persistence |

Candidates are research leads, not approved dependencies. Record exact upstream revision, license compatibility, attribution, transitive footprint, baseline/head native measurements and superseded code before adoption. Prefer retain, reuse, small port, then custom implementation in that order. No new runtime or repository. Maximum difficulty should eventually feel like a coordinated ecology, with local knowledge and counterplay; this is a post-release direction, not a shipped claim. Preserve all current release gates and human holds.

## Done, with evidence

- [x] Full planned scope built. ~21,700 lines: director, probes, raids,
      adaptation ledger, faction grudge/truce, nemesis leader, behaviour
      tiers, perception cache, mutual darkness, affinities, scent trails,
      watchers, summon/town/critter sense, hollow hours, tribute, presets,
      tower defence, Mod.Call API. Core enemy AI first in config;
      non-enemy systems under Town reactions / Optional experimental.
- [x] Build clean on rig. tModLoader v2026.10.3.1, Terraria 1.4.4.9,
      0 errors / 0 warnings, .tmod packaged.
- [x] Rig-verified layouts. Shoebox, sky, underground, platform all pass
      end-to-end harness: telegraph, probe, raid, leader, morale break,
      retreat, payout, doors restored exact.
- [x] Economy fires in normal play. Fresh world, simulated normal early
      play: quiet night 1, probe night 2, raid night 4. Scouts precede
      raids, rest nights guaranteed at every level.
- [x] Audit loop. Astra round #57-58, #60-63 fixed; #55 presence,
      #64 earned-progression compat, #67 per-client localization
      closed with rig evidence. As of 2026-12-17: 99 issues open,
      mostly feature/design backlog from free-seat waves, not release
      blockers. Human gates still open: #59 first scout-to-raid
      readability, #65 Workshop face, #66 experimental feel.
- [x] Performance measured. 150 steered NPCs at ~0.88 ms/tick steady
      on the rig, frame-budget guard sheds ambient scans first.
- [x] SeatBot playtest rig. Protocol bot joins the modded server as a
      real player without Steam, world ticks naturally, found a bug
      harness never could (issue #52, fixed).
- [x] Icon and descriptions. Visitor-at-dusk icon (hooded visitor
      at a lamplit cabin under crescent; symbolic, no new NPC):
      icon.png 80x80, icon_small.png 30x30, icon_workshop.png 480x480.
      README/description/workshop current, GitHub topics tagged
      (terraria/tmodloader/ai/game-ai/living-world/mod),
      AI assistance disclosed, no playtested claim we have not earned.
- [ ] Confirm final Moonlit Neighbors artwork and descriptions on a
      real client. Verify the visitor reads as artwork, not a
      promised new NPC.
- [x] Compat in-game soak. 11-mod stack (Calamity/Thorium/Spirit/
      Fargo's/Magic Storage/Boss Checklist + deps): raids launched at
      simulated pre-hardmode/hardmode/post-Plantera, 841 modded NPC
      types classified, zero MoonlitNeighbors exception frames.
      Simulated flags, not earned progression; QoL client UI untested.
- [x] Dark-cave perception. Dark player unperceived, torched player
      perceived, lit enemy glare-blinded into dark (rig three-phase).
- [x] Anti-grief rules audited. No storage/wiring/build damage,
      barricades restore exact tiles, tribute only eats freshly dropped
      owner coins, Calm means calm, kill switch per system.
- [x] Multiplayer basics. Packet spoofing guarded, per-player pressure
      applies in-session, far-apart players both get pressure,
      chattiness honoured per client.

## Owed: the 9/10 gates

### 1. Human playtest

Run compatibility checks in parallel. For the first human session, hide
the README and debug overlay. Record build SHA, preset, world stage and
whether the player had seen the mod before.

1. Before play, show the icon and title. Ask what they expect to happen.
2. After the first dusk, ask what changed and what they think caused it.
   Record their words before explaining any mechanic.
3. Continue through the first scout and raid, even if that takes four
   nights or longer. Ask what they would do differently next time.
4. Offer another night without prompting a goal. Record whether they
   want it and why. A quiet night counts as a result.
5. Repeat with a builder. Can they find the quiet preset unassisted?
   Record which signs of life remain and any unwanted interruptions.

- [ ] One human night minimum, ideally three sessions: fresh character,
      mid-game town, hardmode. Notes on: raid fun to fight, adaptation
      reads smart vs cheap, pacing tension vs obligation, critter
      warnings register in peripheral vision, forecast clarity.
- [ ] Builder session: peaceful building, confirm ambient default does
      not punish, AFK farm untouched.
- [ ] Multiplayer session: two humans, different skill, per-player
      pressure feels fair, far-apart pressure works live.
- Evidence needed: written notes per session, tuning changes filed
      as issues from them.

### 2. Tuning passes (from playtest, not vibes)
- [ ] Attention economy in real hands: probe/raid cadence at Stirring,
      Frenzy, Full Moon across eras. Simulated shape is right; real
      kill/mining rates will differ.
- [ ] Raid budget and composition per era, payout curve, tribute price.
- [ ] Behaviour numbers: stalk distance, flank speed, potion-press
      window, panic/frenzy ratios, flee chances.
- [ ] Defence rating curve: real player towns, not harness shoeboxes.
- [ ] At least two tuning iterations with a playtest between them.

### 3. Compat stack test
- [ ] Vanilla + Moonlit Neighbors alone (earned progression), full
      progression spot checks.
- [x] Big content/QoL stack load + classifier + simulated-era soak
      (see Done; 839 classified spawns). Earned-progression
      play in that stack done (#64); still owed: QoL client UI, classifier
      appropriateness on modded enemies, no tactic leakage onto
      unknown enemies, bosses untouched, wealth/capability proxy
      sane with modded gear prices.
- [ ] 100+ mod stack smoke: loads, no exceptions in log, perf guard
      behaviour under load.
- Evidence needed: mod lists, log excerpts, exception count zero.

### 4. Multiplayer test beyond SeatBot
- [ ] Two real clients + dedicated server, one full raid night.
- [ ] Join mid-raid, disconnect/reconnect, world reload mid-cooldown.
- [ ] Config changes from server, preset apply broadcast, personal
      slider round-trip.
- SeatBot soak covers protocol; humans cover feel and edge timing.

### 5. Config UX
- [ ] Fresh-player config walk: defaults sane, labels plain, tooltips
      explain without jargon, presets discoverable.
- [ ] First-night teaching moment verified with a player who has not
      read the README.
- [ ] Kill switches tested: each system off individually, Calm total.

### 6. Localization
- [ ] en-US complete and consistent (exists; needs a read-through pass
      for tone: restrained, vanilla-adjacent, no slogans).
- [ ] Decide scope for 1.0: en-US only is acceptable if stated plainly
      on the Workshop page; other languages are post-launch.
- [ ] All player-facing strings go through localization, no hardcoded
      chat lines left.

### 7. Workshop page
- [ ] Page copy from description_workshop.txt, screenshots from real
      play (raid night, scout, critters, config), not mockups.
- [ ] AI-use disclosure on page, matching README honesty.
- [ ] Internal/display name uniqueness checked in Workshop browser
      (`MoonlitNeighbors` / Moonlit Neighbors). Web search found no
      exact Terraria mod; cannot prove a negative.
- [ ] Author name confirmed by owner (build.txt says mara, unconfirmed).
- [ ] Tags, dependencies (none), version compatibility stated.

### 8. Versioning and release hygiene
- [ ] Version policy: SemVer, with build.txt as the single source of
      truth (0.1.0 for the first release candidate). Deliberate exception
      to the fleet CalVer rule: the tModLoader/Workshop ecosystem reads
      build.txt as SemVer, so SemVer wins here. CalVer survives only as
      a build stamp in package filenames (e.g. the 26.12.15 stamp on
      the first staged build). Workshop launch only after gates 1-4 pass.
- [ ] Changelog per release, save-compatibility note per version
      (ledger/leader records persist; breaking changes called out).
- [ ] Release build from clean checkout on rig, hash recorded.
- [ ] Known-limits section in README kept current (below).

## Known limits, stated plainly

- Feel is unproven until human playtest. Harness and SeatBot prove
  logic, not fun.
- Player identity is a per-character GUID; legacy name-keyed
  grudge/truce entries decay rather than migrate.
- Tribute coin ownership relies on fresh-drop reservation semantics;
  failure mode is coins untouched, never grief. Not live-MP tested.
- Seat gateway review is intermittent; audit lanes here carry it.
- tModLoader tracks Terraria 1.4.4.9; vanilla ahead on 1.4.6.2,
  port will need a pass when tModLoader moves.

## What 9/10 means here

Not more features. The scope is built. 9/10 is: a human plays three
nights and wants a fourth, a builder is never punished, a 100-mod
stack loads clean, multiplayer holds, and the Workshop page promises
exactly what the mod does. Gates 1-4 are the difference between
6/10 and 9/10; 5-8 are polish that keeps it there.
