# Tracing one watcher encounter

A short path through the watcher ("sauce") system for a human opening
the repo: who assigns a watcher, what it knows, how it moves, what
cancels it, and what its escape report actually credits. Four files
carry the whole encounter:

- [`Common/NPCs/Sauce.cs`](../Common/NPCs/Sauce.cs). Assignment and
  the per-NPC phase machine.
- [`Common/NPCs/Behaviour.cs`](../Common/NPCs/Behaviour.cs). Tier
  reads and the shared `Usable` gate.
- [`Common/NPCs/AiPolicy.cs`](../Common/NPCs/AiPolicy.cs). The one
  resolver behind tier and release.
- [`Common/NPCs/SteerGlobalNPC.cs`](../Common/NPCs/SteerGlobalNPC.cs).
  Steering arbitration and the capped velocity bias.

Line links below were verified against main at the SHA named in the
PR that added this guide; they will drift as the files change. The
symbol names are the durable part. Search for those.

## Who owns what

| Decision | Owner | Entry point |
| --- | --- | --- |
| Whether a watcher exists at all | Director-side picker | `SauceSystem.PostUpdateWorld` ([Sauce.cs:314](../Common/NPCs/Sauce.cs#L314)) |
| Which enemy, which player | Picker, per candidate | `SauceSystem.TryAssignWatcher` ([Sauce.cs:380](../Common/NPCs/Sauce.cs#L380)) |
| Phase, duration, report bookkeeping | The watcher NPC itself | `SauceGlobalNPC.BeginWatch` ([Sauce.cs:98](../Common/NPCs/Sauce.cs#L98)), `SauceGlobalNPC.PostAI` ([Sauce.cs:178](../Common/NPCs/Sauce.cs#L178)) |
| How smart it may be / whether Moonlit may touch it | Policy resolver | `Behaviour.TierFor` ([Behaviour.cs:100](../Common/NPCs/Behaviour.cs#L100)) → `AiPolicy.Resolve` ([AiPolicy.cs:225](../Common/NPCs/AiPolicy.cs#L225)) |
| Whether a movement order lands, and the bias itself | Steering | `SteerGlobalNPC.SetSteer` ([SteerGlobalNPC.cs:123](../Common/NPCs/SteerGlobalNPC.cs#L123)), `SteerGlobalNPC.PostAI` ([SteerGlobalNPC.cs:233](../Common/NPCs/SteerGlobalNPC.cs#L233)) |
| The escape report | Watcher, once, on completed withdrawal | `SauceGlobalNPC.ReportEscape` ([Sauce.cs:142](../Common/NPCs/Sauce.cs#L142)) |

The split that matters: the picker is director knowledge (it reads
config, era, truce, target weight), but the watcher itself only ever
holds a stale local snapshot. It never reads the ledger, the player's
weapon, or another player. That asymmetry is deliberate; see the
header comment in Sauce.cs.

## 1. Assignment

`SauceSystem.PostUpdateWorld` considers a watcher at most every 300
ticks (5 seconds), server-side only. Before any candidate is looked
at, the whole system stands down when: the server config level is
Calm, `PresenceEnabled` is off, `PresenceFrequency` is 0, an event is
active, or a raid is running. Daytime considerations are mostly
skipped (85% of the time, and daytime watchers must be tacticians).

Caps are era-scaled (`MaxWatchers`, [Sauce.cs:303](../Common/NPCs/Sauce.cs#L303)):
1 watcher world-wide pre-hardmode, 2 from hardmode, and a paired
second assignment for the same player only post-Plantera (35% when
the first lands). Per player, assignment also requires: not idle
(builder/farmer), target weight at least 0.3 (they have not asked for
quiet), and more than 900px from the town anchor. Even then it is a
roll: base chance 0.10 per consideration, scaled by target weight,
`PresenceFrequency` (clamped 0–2), and era.

`TryAssignWatcher` then walks the NPC array. A candidate must pass,
in order: `BehaviourSystem.Usable` ([Behaviour.cs:550](../Common/NPCs/Behaviour.cs#L550), active, not boss/friendly/town, alive, not a retreating raider);
distance 650–1300px from the player (closer is already fighting you,
farther cannot read); handling `Steerable` or `MayFlee`; not a
segment or event enemy; tier from `Behaviour.TierFor` is not `Dumb`
(a slime that watches is just a slime, and this is also where a
per-type Vanilla policy rule excludes a type, since a released type
resolves to `Dumb`); not raid, leader, scout, fleeing, panicking, or
already steering; its faction is not at truce with this player; and
perception is neither `Unperceived` nor `LostTrack`. A watcher must
be able to see what it watches.

`BeginWatch` is the last gate: it refuses if the NPC is already in a
phase or on cooldown. On success it records the target player (slot
plus player key, so a slot reused by someone else does not inherit
the encounter), takes the first perception snapshot, remembers the
faction and entry arc for the report, and picks the phase by tier
and era: Instinct orbits, a tactician feints only from hardmode,
everything else watches. Watch/orbit last 4–7 seconds, a feint 2
seconds, and the cooldown runs 90 seconds past the phase end.

## 2. Perception: a snapshot, not a feed

`Snapshot` ([Sauce.cs:165](../Common/NPCs/Sauce.cs#L165)) stores
last-seen centre, tick, facing, and a distance rounded to 200px
bands. `SauceGlobalNPC.PostAI` thinks every 20 ticks on a per-NPC
stagger, and refreshes the snapshot only when the player is within
1400px and perception returns `Perceived` (or `Disabled`, when the
perception system is off). Go dark or sprint away and the snapshot
stays behind you: every steering anchor below is built from
`perception.LastSeenCenter`, never from the player's live position.

## 3. Phases and steering ownership

Each think, the phase issues one steer order as `SteerOwner.Sauce`
with a 25-tick duration (refreshed every 20, so it does not lapse
between thinks):

- **Watch**. `HoldRange` at 780px from an offset anchor near the
  snapshot, weight 0.24, Normal priority.
- **Orbit**. `BiasToward` a point circling the snapshot, weight
  0.18, Normal.
- **Feint**. `BiasToward` a flank point, weight 0.26, Normal.
- **Withdraw**. `BiasAway` from the snapshot, weight 0.30, High.

`SetSteer` arbitrates against whatever steer is already live: lower
priority never overwrites; equal priority overwrites only the same
owner's order (a refresh); higher priority preempts regardless of
owner. Two consequences worth knowing before changing anything here:

- `BehaviourGlobalNPC.PostAI` ([Behaviour.cs:933](../Common/NPCs/Behaviour.cs#L933))
  does not know a watcher is on duty. It thinks on the same 20-tick
  stagger and issues its own Normal-priority orders as
  `SteerOwner.Behaviour`. Equal priority plus a rival owner means
  whichever order landed first holds until it expires. The watcher
  and the tactics layer take turns rather than flip-flopping, but
  neither is guaranteed the slot. Withdraw's High priority is what
  makes leaving reliable.
- Critical orders (morale flee, panic) preempt a watcher order
  outright. That is intended: fleeing beats watching.

Steering itself never replaces AI and never writes `npc.ai[]`:
`SteerGlobalNPC.PostAI` applies a capped velocity bias (weight at
most `MaxWeight` 0.35) on top of whatever the enemy's own AI
decided, every tick, server-side. `SetSteer` also refuses orders for
policy-released types, so a Vanilla rule releases the watcher from
steering at its next order even mid-encounter; the release sweep in
`SteerGlobalNPC.PostAI` (`ClearAllSteers`,
[SteerGlobalNPC.cs:223](../Common/NPCs/SteerGlobalNPC.cs#L223))
clears a live order on the next AI update after a policy revision.

## 4. How an encounter ends

Guard order in `SauceGlobalNPC.PostAI` decides which ending you get,
so read it top-down:

1. **Eligibility is revalidated on the final update (#154).**
   Watch/orbit/feint expiry flips to Withdraw for 4 seconds and
   falls through to the eligibility gate in the same think.
   Withdraw expiry only completes the encounter if
   `WatchExpiry.Evaluate` still passes every condition on that
   final scheduled update; only then does `ReportEscape()` run,
   exactly once. An eligibility change between scheduled checks
   (player logged off, Calm flipped on, Vanilla release, ...)
   cancels instead of crediting.
2. **Cancels credit nothing.** If the target player is gone, dead,
   or no longer the same player key (slot reuse included); if the
   NPC stops being active/`Usable`; if morale has it fleeing; if
   the config is now Calm or `PresenceEnabled` is off; or if the
   type was released to Vanilla or is exempt, `EndEncounter`
   clears only watcher-owned state (phase, target, perception,
   pending report) and the Sauce steer with
   `ClearSteer(npc, SteerOwner.Sauce)`, which by design cannot
   cancel another system's order. The assignment cooldown
   survives. No report is credited on any cancel path, and
   because the phase is `None` the report can never land later.
3. **Being noticed ends Watch early.** Closing inside 520px flips
   Watch to Withdraw immediately (the preserved close exit).
   Facing the watcher at 520-700px also flips it, but only after
   a separate 60-tick watch dwell clock started at `BeginWatch`
   and only on an observable facing cue: the existing Perception
   verdict must be `Perceived` (light range and line of sight, so
   a wall, darkness or a lost track cannot trigger it) or
   `Disabled` (mutual darkness off, i.e. vanilla). The dwell is
   deliberately not the perception snapshot age (#153): PostAI
   refreshes the snapshot whenever the player is perceived, so an
   age test could never fire for a continuously visible player
   and could fire through cover on a stale snapshot. No new light
   sampling is added; the gate reuses the verdict already
   computed that think.
4. **Death credits nothing.** There is no `OnKill` in Sauce.cs;
   killing the watcher before Withdraw completes means the report
   never lands. That is the counterplay, same as killing a scout.

Slot cleanup is the other half of ending well: NPC slots are reused,
so `SauceGlobalNPC`, `BehaviourGlobalNPC`, and `SteerGlobalNPC` each
reset all per-encounter state in `ResetState`, called from both
`SetDefaults` and `OnSpawn`. Without it, a fresh enemy inheriting
the slot would inherit the phase, the target, the report flag, or a
live steer. A watcher encounter leaking into an unrelated spawn.
`IsSteering` ([SteerGlobalNPC.cs:103](../Common/NPCs/SteerGlobalNPC.cs#L103))
likewise treats an expired-but-unswept steer as not steering, so
exclusion checks in other systems do not count ghosts.

## 5. The report, and where to find it

`ReportEscape` runs at most once per encounter (the `reported`
flag). It credits exactly two things:

- Director attention via `DirectorSystem.AddAttention`, scaled by
  era: 0.4 pre-boss to 1.0 post-Plantera, against a probe threshold
  of 10. Small on purpose. A watcher is not a scout.
- A slight faction preference for the arc it entered from:
  `ArcDeaths[arc]` on that faction's `FactionMemory` in
  `ThreatLedger` is reduced by 0.5, floored at −2, so watchers can
  never outvote real deaths when the next raid picks an arc.

To locate the report without reading the whole project: search for
`ReportEscape` (the credit), `AddAttention` (where attention lands),
and `ArcDeaths` (where the arc preference is read back). The
bookkeeping fields, `reportFaction`, `reportArc`, `reported`, are
set in `BeginWatch` and cleared in `ResetState`.

## 6. Disabling watchers

Fastest path, server config (`MoonlitNeighborsServerConfig`):
`PresenceEnabled = false`, or `PresenceFrequency = 0`. Both stop
new assignments at the next 5-second consideration, and an in-flight
watcher cancels at its next think (within 20 ticks) with no report
credited. Setting the level to Calm does the same and also stands
down the rest of the director. To release one enemy type instead,
set its policy rule to Vanilla: `AiPolicy.Resolve` then returns
`Released`, `TierFor` returns `Dumb` so the picker skips it, and
`SetSteer` refuses it orders from every system, not just Sauce.

## 7. Reproducing one encounter by hand

`WATCHFACINGFIXTURE` in `Common/Debug/TestHarness.cs`
(`HYSTEST_WATCHFACING=1`) covers the noticed-facing gate
(#153): at 600px with continuous visibility, facing away then
turning after the dwell withdraws exactly once on the turn tick;
continuous facing withdraws at begin + dwell; wall, darkness
and lost track (cue unobservable) never withdraw until the cue
becomes observable; under 520px the close exit is immediate;
at 700px and beyond facing never withdraws.
`WATCHEXPIRYFIXTURE` in the same file
(`HYSTEST_WATCHEXPIRY=1`) covers the expiry gate (#154): each
eligibility condition flipped just before the final update,
attention and `ArcDeaths` checked separately, player slot reuse,
zero changes for canceled encounters, exactly one report for an
uninterrupted escape, repeated after an extra update. The live
encounter below is still a manual recipe:

1. Server config: level Stirring or higher, `PresenceEnabled` on,
   `PresenceFrequency` at 2 (maximum; it is still a roll).
2. Go out at night, more than 900px from the town anchor, and keep
   moving occasionally. An idle player is skipped.
3. Stay lit. An unperceived player in the dark is never assigned a
   watcher; a lit player at the edge of the light is the intended
   case.
4. Have a non-slime enemy (tier above Dumb: most flyers, fighters,
   casters) alive 650–1300px away, not already fighting you.
5. Wait through several 5-second considerations. Even with every
   gate green the base chance is 0.10 per consideration before
   scaling, so absence for a minute proves nothing.
6. When one assigns, it holds, orbits, or feints at the edge of your
   light, then withdraws. Face it or close inside 520px to cut the
   watch short; kill it before withdrawal completes to deny the
   report; let it leave to credit one.

## Open issues on this path, unresolved until tested

- [#153](https://github.com/mara-strikes/Moonlit-Neighbors/issues/153)
  is addressed by the dwell-clock gate in section 4.3 and
  `WATCHFACINGFIXTURE`; the live encounter feel is still
  unverified until played (see below).
- [#154](https://github.com/mara-strikes/Moonlit-Neighbors/issues/154).
  Withdrawal is credited on timer expiry alone, without validating
  that the watcher actually withdrew. The guard-order description in
  section 4 is the current behaviour, not an endorsement of it.

## What is untested here

This guide was written from source at the verified SHA. The manual
recipe in section 7 has not been run against a live tModLoader rig
by its author, and report crediting is under #154. Treat timings, distances, and chances
as read from code; treat any claim about how an encounter *feels* as
unverified until someone plays it.
