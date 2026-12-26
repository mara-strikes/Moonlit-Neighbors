# Changelog

Versions are SemVer; build.txt is the single source of truth.
CalVer appears only as a build stamp in package filenames. Save compatibility is noted per release;
the adaptation ledger and leader records persist across saves unless a
release says otherwise.

## Unreleased

- Compatibility (#174): a `PhaseYieldV1` scripted-phase suspension now
  also pauses perception, morale, hunger, hearing and scent decisions
  for the yielded instance, not just steering/targeting gates; the
  cached perception verdict goes stale during the pause so resume
  re-checks fresh eligibility.

- Tactics tuning (#120): repositioning now triggers on damage
  taken from one attacker inside a 1 second window instead of
  one hit (Instinct 10% of max life, Cunning/Tactician 6%,
  thresholds unchanged), so sustained weak hits reposition an
  enemy the way one heavy hit always did.

## 0.1.0 — first staged build (package stamp 26.12.15)

- Morale: skeleton archers now break off at 45% HP instead of 25% via a per-type retreat threshold (issue #122); other types unchanged.

First packaged build of Moonlit Neighbors from merged main. A living-world
AI mod for Terraria (tModLoader, Terraria 1.4.4.9): enemies scout your
town, learn from what hurts them, and raid with intent, while the town
and its critters react as a place that notices you back.

### In this build

- AI policy resolver: one effective policy decides hostile tactics per
  NPC, with precedence type > group > all > inherited and a leader floor
  applied before the player cap (#86, issue #73).
- Settings layers: native defaults, per-world exceptions, and a session
  overlay, so a world's tuning survives without touching global config
  (#88, issue #74).
- Live Vanilla release plus town and critter policy tables: behaviour
  can be released back to vanilla live, and town/critter reactions run
  from their own policy tables (#91, issues #75, #76).
- Retreat fix: encased retreaters no longer get rescued toward town;
  retreat paths stay honest (#85, issue #72).
- Scent system fixes: the scent grid no longer wipes itself at
  saturation, splats no longer skip their refresh, and world state
  resets cleanly between worlds (#87, issue #83).
- Target picking performance: per-raider allocation removed (0 B/roll)
  and retargets phase-staggered so a same-tick burst no longer rolls
  every raider at once (#89, issue #70).
- Far-pressure fairness: bounded scans with scratch reuse and a
  rotating scan start, so far-apart players are served evenly instead
  of the first slots winning every round (#90, issue #71).
- Performance baseline harness: per-path timing and allocation probes
  with recorded p50/p95/p99 results, the yardstick the fixes above were
  graded against (#94, issue #69).

### Not in this build

- Multiplayer authoritative apply/reset/undo sync (#92) and the
  bestiary browser (#93) are still open PRs and are not in this build.

### Known limits

- Feel is unproven until a human playtest. Harness and protocol-bot
  runs prove logic, not fun. See SHIPPING.md for the full gate list.
- Save compatibility: no breaking changes; this is the first packaged
  build, there is no earlier packaged save format to migrate.
