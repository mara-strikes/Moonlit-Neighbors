# Issue #120: damage that triggers repositioning

## Problem

`BehaviourGlobalNPC.ReactToDamage` judged every hit on its own:
an Instinct enemy repositioned only on a single hit of at least
10% of `lifeMax`, and a Cunning/Tactician enemy only on a single
hit of at least 6%. Sustained fire from fast, weak hits (a
minigun, a rapid summon, a shower of arrows) therefore never
moved an enemy at all, however much damage it dealt in total,
while one slow heavy hit did. How much damage triggers
repositioning depended on hit size, not on damage taken.

## Tuning

The thresholds are unchanged. What changed is what is compared
against them: damage taken from one attacker inside a 1 second
window (60 ticks, fixed from the window's first hit), instead
of one hit.

- Instinct: 10% of `lifeMax` inside the window (was: one hit).
- Cunning and Tactician: 6% of `lifeMax` inside the window
  (was: one hit).
- Dumb: never, as before.

Window rules:

- A different attacker restarts the window; damage from two
  players is never pooled into one trigger.
- After the window expires, the next hit starts a fresh one.
- Non-positive damage adds nothing and opens no window.
- A trigger clears the window, so the hits that caused a
  reposition cannot cause another one by themselves.
- Accumulation runs before the existing cooldown/panic/flee
  gates, so sustained fire during a reposition cooldown still
  fills the window, but it cannot trigger mid-cooldown, and
  the window expires (60 ticks) well before any cooldown
  (90/100/140 ticks), so nothing stale fires when a cooldown
  lifts. All earlier gates (Calm, idle-farm, truce, policy
  release) still run before any accumulation is recorded.

Nothing else about repositioning changed: same steering
orders, durations, and cooldowns.

Evidence: `RunDamageFixtures` in `Common/Debug/TestHarness.cs`
(rig mode `HYSTEST_DAMAGE=1`, logs `REPOSITIONFIXTURE ...`),
covering single-hit parity at and below both thresholds,
sustained weak hits crossing the threshold only in total,
window-edge inclusivity, expiry restart, attacker-change
restart, cleared-window restart, zero/negative damage, the
Dumb and zero-`lifeMax` cases, and the damage needed per tier
at several `lifeMax` values. No rig run was available in the
sandbox this was written in; a standalone mirror of the pure
window/threshold functions passed the same cases there (see
the PR description). The rig fixture run is still owed before
merge.
