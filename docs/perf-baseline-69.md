# Performance baseline (#69)

First measured baseline for the hot paths named in #84's
dependency order. Every later performance fix grades against
these numbers. Measured, not estimated: the harness ran on the
z270 rig (headless tModLoader dedicated server, dotnet 8.0.428,
world `hystest.wld`, shoebox layout, 600 measured ticks per run
after a 120-tick unmeasured warmup, two runs per variant).

## What was built

`PerfProbe` (`Common/Systems/PerfProbe.cs`): per-path stopwatch
timing plus per-thread GC allocation delta
(`GC.GetAllocatedBytesForCurrentThread`), raw samples kept,
reported as p50/p95/p99/max and allocation total/per-call.
Averages are not reported; they hide the spikes this baseline
exists to catch. The probe is disabled unless the test harness
enables it, so normal play pays one bool check per scope.

Instrumented paths:

- `ScentSystem`: `ScentSystem.PostUpdateWorld`, per tick.
- `ScentThink`: `ScentGlobalNPC.PostAI` inside its 30-tick think
  gate only. Timing every PostAI call would bury the think cost
  in the 29 gated-out calls, so gated-out calls are not sampled.
- `BehaviourLeaders` / `BehaviourSkirmishes` /
  `BehaviourFarPressure`: the three timer-gated scans inside
  `BehaviourSystem.PostUpdateWorld`, timed separately.
- `RaidSystem`: `RaidSystem.PostUpdateWorld` after its 30-tick
  poll gate (samples are per poll, not per tick).

## Workloads

The pre-existing HYSTEST_PERF workload never drove ScentSystem
or BehaviourSystem; the harness now has a perf step that does,
plus two new variants:

- `existing`: 150 zombies steered at the town anchor (the old
  workload, now with scent + behaviour driven).
- `saturated-scent`: same 150 zombies, scent grid filled to
  8,050 cells (cap is 8,192) and topped up before each run.
  The fill stops short of the cap on purpose: a deposit that
  finds the grid still full after an aggressive prune clears
  the whole grid, so an overshooting fill would measure an
  empty grid. First fill attempt confirmed that behaviour:
  the grid cleared mid-fill and ended at 737 cells.
- `far-pressure`: dummy player 4,200px from the town anchor
  (past the 2,500px town radius), ringed by 80 non-dumb
  steerable hostiles 700-1,500px out, inside
  FarApartPressure's candidate band.

## Results

Times in microseconds per call, allocations in bytes per call.
Run 2 is the steadier read; run 1 carries first-engagement and
residual warm-up effects (kept, not discarded, where they are
the story, e.g. far-pressure).

### existing

| path | samples | p50 | p95 | p99 | max | alloc/call |
| --- | --- | --- | --- | --- | --- | --- |
| ScentSystem | 600 | 0.1 | 0.2 | 0.5 | 3.9 | 0 |
| ScentThink | 1,235 | 0.3 | 0.6 | 0.7 | 6.4 | 0 |
| BehaviourLeaders | 20 | 4.3 | 5.0 | 5.2 | 5.2 | 0 |
| BehaviourSkirmishes | 7 | 14.5 | 17.8 | 17.8 | 17.8 | 0 |
| BehaviourFarPressure | 10 | 2.4 | 3.4 | 3.4 | 3.4 | 256 |
| RaidSystem (per poll) | 20 | 0.3 | 0.4 | 0.6 | 0.6 | 0 |

Whole-step wall: 372 ms / 600 ticks (0.620 ms/tick), run 2;
1,184 ms (1.973 ms/tick) run 1.

### saturated-scent (grid at 8,050 cells)

| path | samples | p50 | p95 | p99 | max | alloc/call |
| --- | --- | --- | --- | --- | --- | --- |
| ScentSystem | 600 | 0.1 | 0.1 | 0.5 | 149.9 | 0 |
| ScentThink | 1,235 | 0.2 | 3.8 | 3.9 | 7.3 | 0 |
| BehaviourLeaders | 20 | 3.8 | 4.6 | 5.0 | 5.0 | 0 |
| BehaviourSkirmishes | 6 | 13.2 | 17.4 | 17.4 | 17.4 | 0 |
| BehaviourFarPressure | 10 | 1.8 | 2.4 | 2.4 | 2.4 | 256 |
| RaidSystem (per poll) | 20 | 0.2 | 0.3 | 0.3 | 0.3 | 0 |

Whole-step wall: 294 ms / 600 ticks (0.490 ms/tick), run 2.

Reading: a saturated grid costs ScentThink about 5x at p95
(0.6 to 3.8 us) and still zero allocation. ScentSystem's max
of ~150 us is the 600-tick prune landing inside one call;
p99 does not see it because it happens once per 600 samples.
That prune spike, and what a full-grid deposit does, is #83's
grading target.

### far-pressure

| path | samples | p50 | p95 | p99 | max | alloc/call |
| --- | --- | --- | --- | --- | --- | --- |
| ScentSystem | 600 | 0.1 | 0.1 | 0.5 | 2.3 | 0 |
| ScentThink | 1,800 | 0.2 | 0.5 | 0.6 | 1.1 | 0 |
| BehaviourLeaders | 20 | 1.8 | 2.4 | 2.6 | 2.6 | 0 |
| BehaviourSkirmishes | 7 | 18.2 | 19.6 | 19.6 | 19.6 | 0 |
| BehaviourFarPressure | 10 | 9.4 | 214.9 | 214.9 | 214.9 | 7,526 |
| RaidSystem (per poll) | 20 | 0.1 | 0.4 | 0.4 | 0.4 | 0 |

Whole-step wall: 114 ms / 600 ticks (0.190 ms/tick), run 2.

Far-pressure run 1 (engagement onset, candidates fresh,
nothing steered yet) is far heavier than run 2 (sustained,
most candidates already steered or closed to under 500px and
excluded early): p50 843.2 us, p95/p99/max 2,259.2 us,
365,338 bytes allocated per call. Run 2 above is the sustained
read: p50 9.4 us but p95 still 214.9 us and 7,526 bytes per
call, against 256 bytes per call when no far player qualifies.
This is the fattest target in the baseline: #71 grades here.

## Caveats

- RaidSystem samples are poll cost with no raid active; none
  of these workloads starts a raid. An active-raid workload is
  future work, not part of this baseline.
- BehaviourSkirmishes and the Behaviour scans have small
  sample counts (6-20 per run) because they are timer-gated;
  their p95/p99 equal max at these counts. Treat them as
  order-of-magnitude, not precise percentiles.
- The rig was shared with other fleet work during the run
  (load average ~2-3 on 8 cores). Run 1 wall totals show it;
  per-path percentiles in run 2 are the grading reference.
- ScentThink sample counts differ between runs (3,600 run 1,
  1,235 run 2 in `existing`) because zombies die or despawn
  over the run; per-call percentiles are unaffected.

## Reproduce

Build the mod, run the dedicated server with
`HYSTEST_PERF=1 HYSTEST_LAYOUT=shoebox` on the rig world, and
read the `perfbase` lines in the server log.
