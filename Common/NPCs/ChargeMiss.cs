using System;

namespace MoonlitNeighbors.Common.NPCs
{
	// Verdict for one armed charge pass (#184).
	// Tracking: commitment still in flight, keep watching.
	// Recover: a readable miss -- brake, then step back.
	// Disarm: hit, knockback, target swap, level change or
	// window expiry; no recovery is owed and none stacks.
	public enum ChargeMissOutcome
	{
		Tracking,
		Recover,
		Disarm
	}

	// Pure decision core for #184, extracted from
	// BehaviourGlobalNPC.UpdateRestraint so the fixture can
	// pin wind-up/commitment/miss/recovery without a live
	// fight. No state lives here: the armed tick, direction,
	// target and stage stay on the per-NPC behaviour
	// instance, so slot reuse cleans up with it.
	// Steer-only and same shipped geometry/timing as the
	// restraint wave (arm 40-340px at >4.2 speed, 90-tick
	// window, 50-tick recovery, 300-tick cooldown), split
	// into the visible brake then retreat step the issue
	// asks for. Native momentum, cooldowns and trajectory
	// are never rewritten: the caller only biases steering
	// after the pass has already missed.
	public static class ChargeMiss
	{
		public const float ArmMinDistance = 40f;
		public const float ArmMaxDistance = 340f;
		public const float ArmSpeed = 4.2f;
		public const float ArmMaxVerticalGap = 90f;
		public const float PassDistance = 30f;
		public const float StallSpeed = 1.2f;
		public const float TriggerMaxDistance = 380f;
		public const float TriggerMaxVerticalGap = 120f;
		public const int WindowTicks = 90;
		// A stall in the first ticks is a step-up or terrain
		// scrape, not a spent charge; a pass may resolve
		// immediately because the geometry already proves it.
		public const int MinCommitTicks = 6;
		public const int BrakeTicks = 18;
		public const int RetreatTicks = 32;
		public const int RecoveryTicks = BrakeTicks + RetreatTicks;
		public const int CooldownTicks = 300;

		// Commitment: a fast ground contact pass aimed at the
		// target on roughly its level. Fliers never arm, so
		// no forced turn or brake ever happens midair; slow
		// approaches and point-blank contact are ordinary AI,
		// not a charge. Wind-up stays vanilla's: arming only
		// observes the committed pass, it never starts one.
		public static bool ShouldArm(bool groundMovement,
			bool contactAttack, float dx, float dy, float vx,
			int now, int cooldownUntilTick)
		{
			if (!groundMovement || !contactAttack)
				return false;
			if (now < cooldownUntilTick)
				return false;
			float dist = Math.Abs(dx);
			return dist > ArmMinDistance &&
				dist < ArmMaxDistance &&
				Math.Sign(vx) == Math.Sign(dx) &&
				Math.Abs(vx) > ArmSpeed &&
				Math.Abs(dy) < ArmMaxVerticalGap;
		}

		// Resolve an armed pass. Hit and miss must stay
		// distinguishable or the type is skipped:
		// - contact at/after arming is a hit, not a miss
		//   (#185 owns that exit; never stack both);
		// - player damage at/after arming means knockback
		//   may have caused the stall/reversal, and the
		//   counter already landed -- disarm;
		// - a different current target than the armed one
		//   (two targets) voids the read;
		// - dropping to another level voids it too.
		// A clean pass past the target, or a clean stall
		// against a wall after real commitment, recovers.
		public static ChargeMissOutcome Evaluate(
			int armedTick, int chargeDir, int armedTarget,
			int currentTarget, int now, float dx, float dy,
			float vx, int contactTick, int lastDamageTick)
		{
			if (armedTick == 0 || chargeDir == 0)
				return ChargeMissOutcome.Disarm;
			if (currentTarget != armedTarget)
				return ChargeMissOutcome.Disarm;
			if (contactTick >= armedTick ||
				lastDamageTick >= armedTick)
				return ChargeMissOutcome.Disarm;
			if (now - armedTick > WindowTicks)
				return ChargeMissOutcome.Disarm;
			if (Math.Abs(dy) > TriggerMaxVerticalGap)
				return ChargeMissOutcome.Disarm;
			float dist = Math.Abs(dx);
			if (dist >= TriggerMaxDistance)
				return ChargeMissOutcome.Tracking;
			bool passed = Math.Sign(dx) != chargeDir &&
				dist > PassDistance;
			bool stalled = Math.Abs(vx) < StallSpeed &&
				now - armedTick >= MinCommitTicks;
			return passed || stalled
				? ChargeMissOutcome.Recover
				: ChargeMissOutcome.Tracking;
		}

		// Earliest tick another charge may arm after a
		// recovery starting at `now`: the punish window
		// (brake + retreat) ends well inside it, so the
		// player counter window is real and re-approach
		// is not immediately re-armed.
		public static int NextLegalCharge(int now) =>
			now + CooldownTicks;
	}
}
