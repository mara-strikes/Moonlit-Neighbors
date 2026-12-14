# Shipping checklist: what 9/10 takes

Honest gates between here and a Workshop release people rate 9/10.
Release review baseline 30fdbb2. Historical rig results below apply to the builds tested. Recheck them on the release candidate.

Rule agreed up front: no Workshop publish until a human has playtested.
Everything below respects that order.

## Done, with evidence

- [x] Full planned scope built. ~9,700 lines: director, probes, raids,
      adaptation ledger, faction grudge/truce, nemesis leader, behaviour
      tiers, critters, town life, hollow hours, tribute, presets,
      tower defence, Mod.Call API.
- [x] Build clean on rig. tModLoader v2026.10.3.1, Terraria 1.4.4.9,
      0 errors / 0 warnings, .tmod packaged.
- [x] Rig-verified layouts. Shoebox, sky, underground, platform all pass
      end-to-end harness: telegraph, probe, raid, leader, morale break,
      retreat, payout, doors restored exact.
- [x] Economy fires in normal play. Fresh world, simulated normal early
      play: quiet night 1, probe night 2, raid night 4. Scouts precede
      raids, rest nights guaranteed at every level.
- [x] Audit loop closed. 52 issues filed across three audit rounds,
      all fixed and closed with rig evidence. Track newer work separately.
- [x] Performance measured. 150 steered NPCs at ~0.88 ms/tick steady
      on the rig, frame-budget guard sheds ambient scans first.
- [x] SeatBot playtest rig. Protocol bot joins the modded server as a
      real player without Steam, world ticks naturally, found a bug
      harness never could (issue #52, fixed).
- [ ] Confirm final Moonlit Neighbors artwork and descriptions on a real client. Verify the visitor reads as artwork, not a promised new NPC.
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
- [ ] Vanilla + Moonlit Neighbors alone, full progression spot checks.
- Existing evidence from the README covers an 11-mod bot run with simulated progression and 839 classified spawns. It does not establish UI compatibility or full progression.
- [ ] Big content stack: Calamity or Thorium class mod, confirm
      classifier appropriateness on modded enemies, no tactic leakage
      onto unknown enemies, bosses untouched.
- [ ] QoL stack: Magic Storage, Recipe Browser class mods, spawn-rate
      mods. Wealth/capability proxy sane with modded gear prices.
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
- [ ] Internal mod name uniqueness checked on Workshop (`MoonlitNeighbors`).
- [ ] Author name confirmed by owner (build.txt says mara, unconfirmed).
- [ ] Tags, dependencies (none), version compatibility stated.

### 8. Versioning and release hygiene
- [ ] Version bump policy: 0.1.0 now; playtest builds 0.2.x;
      Workshop launch 1.0.0 only after gates 1-4 pass.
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
