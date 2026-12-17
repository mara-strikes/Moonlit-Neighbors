# Ecology bounded work (#135)

Ecology is the layer that scales with how much of the world is awake:
critters, town life, scent emitters, and any future predator behaviour.
Every scan over the NPC slots costs the same frame however few of those
slots are filled, so ecology work is scheduled, not fired. This note is
the schedule. Predator behaviour lands on it before it lands in game.

## The scheduler

`EcologyScheduler` (`Common/Systems/Perf.cs`) owns budgeted lanes.

- One lane touches at most 64 NPC slots per tick, 32 while
  `PerfSystem.Degraded`. The budget is per tick, not per scan.
- A scan advances one chunk per tick, on consecutive ticks, and
  completes inside any `AmbientDue` interval currently used, so
  chunking spreads the old one-tick spike without delaying results.
- Scan starts wait for the `PerfSystem.AmbientDue` cadence with a
  distinct phase per system. Continuation chunks never wait for
  that cadence: gating a continuation on it could postpone
  publishing past the next scan start.
- A completing chunk is the only publish point. Partial chunks
  accumulate into lane-private pending state, so readers never see
  a half-built threat list, town average, or alert decision.
- World change resets every lane and drops pending state with it.
  An abandoned scan must never publish late into the next world.
- Server and singleplayer only. Clients never step a lane.

Lanes:

| Lane | Owner | Scan |
|---|---|---|
| `LaneTown` | `TownLifeSystem` | housed town NPCs, homes, boss-near test |
| `LaneThreat` | `ThreatCache` | boss centres, invasion nearest per player |

Lanes are declared once in `Perf.cs`. A new ecology scan gets a
new lane id there, never a private cursor.

## What changed in this pass

Town:

- The 60-tick town scan no longer walks all NPC slots in one tick,
  and the alert update no longer walks them a second time. The
  boss-near test is folded into the same chunked scan, against the
  previously published anchor.
- `HousedNpcCount`, `HasTown`, and `TownAnchor` publish together,
  only when the completing chunk lands.
- `ShelterFor` no longer rescans. It reads the housed homes cached
  by the last completed scan. That walk ran per homeless town NPC
  per `FriendlyAI` think, the most repeated unbounded scan in the
  ecology layer. No completed scan yet means no shelter bias,
  which is the pre-existing fallback.

Threat cache:

- The refresh is one flattened chunked scan: a boss band over all
  slots, then one slot band per usable player for the invasion
  nearest search. The old refresh walked the slots once per
  player on a single tick.
- Pending centres publish together: boss centres in slot order,
  then each player's nearest invasion hostile, under the same
  8-centre cap. The directionless blood moon and eclipse flag
  publishes with the same refresh, never half-visible.
- Scan shape is snapshotted at scan start (invasion switch and
  usable players). A mid-scan change cannot reshape the bands.

Already bounded, unchanged here: scent deposits are capped and
saturation-dropping, scent thinks are staggered 30-tick reads,
critter and friendly `PostAI` work is staggered with a per-tick
touch budget, and the scent prune is the one bounded periodic pass.

## Gate for predator behaviour

No predator behaviour ships in this pass. When it comes, it must:

1. Run on an `EcologyScheduler` lane, or inside an existing
   lane's scan, with its per-tick slot budget stated in the PR.
2. Publish results only at a completing chunk. No half-built
   territory, scent, or target state visible to readers.
3. Reset lane and pending state on world unload.
4. Shed under `PerfSystem.Degraded` like every ambient scan.
5. Ship a rig fixture result with the change: a scenario run on
   the dedicated server harness, with the harness output attached
   to the PR. Static checks alone do not grade a behaviour change
   in this layer.

## Fixture shape for the next ecology change

The rig fixtures this repo already uses (see
`docs/perf-baseline-69.md` for the format) grade against:

- Old one-tick scan cost per call (p50 and max), so the chunked
  pass can show the spike moved, not hidden.
- Publish latency in ticks from scan start to completing chunk,
  at the full and degraded budgets.
- Output equality for one dense world (150-plus active NPCs):
  housed count, anchor, threat centres, and alert state identical
  to the unchunked scan.
- World-unload mid-scan: no publish after unload, no stale lane.

Static checks for this pass: `python3 tools/check_csharp_structure.py`,
`python3 tools/check_localization.py`, and
`python3 tools/check_format.py`. The rig fixture runs belong to
the machine with the game and loader installed; they were not run
here.
