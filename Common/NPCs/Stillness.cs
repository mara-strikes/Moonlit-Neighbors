using System;

namespace MoonlitNeighbors.Common.NPCs
{
	// Stillness ambush (#186, extending #131): one existing
	// creature pauses against a suitable patch of cover in
	// cached darkness, sprite visible and targetable the
	// whole time, then a slight native turn/step (the cue)
	// precedes ordinary pursuit. No opacity change, no
	// camera checks, no bonus damage, no attacks through
	// walls: the hold is steer-only and pursuit afterwards
	// is the creature's own vanilla AI, unchanged.
	//
	// Pure decision core, like StrikeExit/IdleLight: phase
	// and cooldown live on the per-NPC behaviour instance,
	// so slot reuse and world exit clean up with it. The
	// caller probes local terrain (adjacent cover, support)
	// and peeks the shared light cache; this core never
	// samples light and never scans. Missing cached light
	// is a refusal, not a reason to sample (#135 budget).
	public enum StillnessPhase
	{
		None,
		Holding,
		Cue
	}

	public enum StillnessAction
	{
		None,      // vanilla drives, untouched
		StartHold, // enter the pose this tick
		Hold,      // stay posed (visible, targetable)
		StartCue,  // hold timed out: turn/step cue begins
		Cue,       // cue still playing, pursuit not yet
		Pursue,    // cue done: release to ordinary pursuit
		Break      // pose broken early; release + cooldown
	}

	public struct StillnessInput
	{
		public bool Enabled;         // StillnessAmbushEnabled
		public bool CalmLevel;       // Level == Calm stands down
		public bool Server;          // server/singleplayer owns it
		public bool Eligible;        // tier/traits/restraint gates
		public bool VanillaReleased; // per-type Vanilla release
		public bool HasTarget;       // eligible perceived target
		public float TargetDistance; // px to that target
		public bool CoverAdjacent;   // local terrain patch probed
		public bool LightPresent;    // fresh cached sample exists
		public float LightValue;     // cached value, 0 dark..~1
		public bool HitSinceStart;   // early discovery by a hit
		public StillnessPhase Phase;
		public int PhaseUntilTick;
		public int Now;
		public int CooldownUntilTick;
	}

	public struct StillnessStep
	{
		public StillnessAction Action;
		public StillnessPhase Phase;
		public int PhaseUntilTick;
		public int CooldownUntilTick;
	}

	public static class Stillness
	{
		// Bounded pose: long enough to read as hiding in
		// plain sight, short enough that a player who spots
		// it can always walk up and interrupt (close range
		// breaks it below). Timeout goes through the cue,
		// never straight into pursuit.
		public const int HoldTicks = 150;
		public const int CueTicks = 20;
		public const int CooldownTicks = 600;
		// Spot/interrupt window: closer than this the
		// creature has been found and the pose breaks;
		// farther than this there is nobody to ambush.
		public const float MinTargetDistance = 180f;
		public const float MaxTargetDistance = 560f;
		// Cached-light ceiling for "covered": at or below
		// this the patch reads dark; any brighter and the
		// pose is exposed, so it never starts / breaks.
		public const float MaxLight = 0.25f;

		public static StillnessStep Evaluate(StillnessInput input)
		{
			var step = new StillnessStep
			{
				Action = StillnessAction.None,
				Phase = StillnessPhase.None,
				PhaseUntilTick = 0,
				CooldownUntilTick = input.CooldownUntilTick,
			};
			bool posed = input.Phase != StillnessPhase.None;

			// Every yield is checked here, not just at the
			// call site: live disable, Calm, Vanilla release,
			// lost eligibility/target or a client caller all
			// break a live pose and refuse a new one whole.
			// Off path is exactly vanilla.
			if (!input.Enabled || input.CalmLevel ||
				!input.Server || !input.Eligible ||
				input.VanillaReleased || !input.HasTarget)
				return posed ? Break(step, input.Now) : step;

			if (!IsFinite(input.TargetDistance))
				return posed ? Break(step, input.Now) : step;

			if (posed)
			{
				// Early discovery: a hit, light rising past
				// the covered ceiling, cover lost, the
				// target closing inside the interrupt
				// distance, or the target leaving the
				// window all break the pose at once.
				// Missing cached light breaks it too: the
				// pose may not continue on stale darkness.
				if (input.HitSinceStart || !input.LightPresent ||
					!IsFinite(input.LightValue) ||
					input.LightValue > MaxLight ||
					!input.CoverAdjacent ||
					input.TargetDistance < MinTargetDistance ||
					input.TargetDistance > MaxTargetDistance)
					return Break(step, input.Now);

				if (input.Now < input.PhaseUntilTick)
				{
					step.Action = input.Phase == StillnessPhase.Cue
						? StillnessAction.Cue
						: StillnessAction.Hold;
					step.Phase = input.Phase;
					step.PhaseUntilTick = input.PhaseUntilTick;
					return step;
				}
				if (input.Phase == StillnessPhase.Holding)
				{
					// Timeout: the readable cue (slight
					// native turn/step) runs before any
					// pursuit, so an observer sees the
					// break coming.
					step.Action = StillnessAction.StartCue;
					step.Phase = StillnessPhase.Cue;
					step.PhaseUntilTick = input.Now + CueTicks;
					return step;
				}
				// Cue spent: ordinary pursuit, cooldown set
				// so the same creature cannot chain poses.
				step.Action = StillnessAction.Pursue;
				step.CooldownUntilTick = Math.Max(
					input.CooldownUntilTick,
					input.Now + CooldownTicks);
				return step;
			}

			// Starting: cooldown, distance window, cover and
			// a fresh dark cached sample are all required.
			// Exposed ground and missing light data refuse.
			if (input.Now < input.CooldownUntilTick ||
				input.TargetDistance < MinTargetDistance ||
				input.TargetDistance > MaxTargetDistance ||
				!input.CoverAdjacent || !input.LightPresent ||
				!IsFinite(input.LightValue) ||
				input.LightValue > MaxLight)
				return step;

			step.Action = StillnessAction.StartHold;
			step.Phase = StillnessPhase.Holding;
			step.PhaseUntilTick = input.Now + HoldTicks;
			return step;
		}

		private static StillnessStep Break(
			StillnessStep step, int now)
		{
			step.Action = StillnessAction.Break;
			step.Phase = StillnessPhase.None;
			step.PhaseUntilTick = 0;
			step.CooldownUntilTick = Math.Max(
				step.CooldownUntilTick, now + CooldownTicks);
			return step;
		}

		private static bool IsFinite(float v) =>
			!float.IsNaN(v) && !float.IsInfinity(v);
	}
}
