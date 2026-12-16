using System;
using Terraria.ID;

namespace MoonlitNeighbors.Common.Ambient
{
	// Flock settle ripple schedule (#166). Pure and allocation-free:
	// each panicked bird gets its own settle tick from its slot
	// number, so a flock resumes ordinary activity in a staggered
	// ripple after a scare without any flock scan, neighbour
	// broadcast, or chain reaction. SettleTickFor is the whole
	// mechanism: distance in the flock is approximated by slot
	// order, the same staggering the critter think already uses.
	public static class FlockSettle
	{
		// Base hold after the threat expires, plus one step per
		// slot bucket. Kept well under a second of extra delay per
		// bucket so the ripple reads as a wave, not a lockout.
		public const int BaseDelayTicks = 30;
		public const int StepTicks = 15;
		public const int MaxDelayTicks = 30 + 5 * 15;

		// True-bird family only (#166): the four bird types.
		// Butterfly and Owl are Flyers in the critter allowlist
		// but are not the bird family, so they never ripple.
		public static bool IsBirdFamily(int npcType) =>
			npcType == NPCID.Bird ||
			npcType == NPCID.BirdBlue ||
			npcType == NPCID.BirdRed ||
			npcType == NPCID.GoldBird;

		// The tick a bird resumes: scare tick + base + bucket step,
		// bucketed by slot so adjacent slots share a tick and the
		// ripple steps rather than smearing. Pure function of the
		// slot and the scare tick; ThreatCache expiry drives when
		// PostAI consults it, not this helper.
		public static int SettleTickFor(int whoAmI, uint scareTick)
		{
			int bucket = Math.Abs(whoAmI) % 6;
			long delay = BaseDelayTicks + (long)bucket * StepTicks;
			if (delay > MaxDelayTicks)
				delay = MaxDelayTicks;
			return unchecked((int)(scareTick + (uint)delay));
		}

		// True while now is still before the bird's settle tick.
		// Uses unsigned difference so wrap-around at uint.MaxValue
		// cannot flip the verdict; nowTick and settleTick are both
		// GameUpdateCount-derived values.
		public static bool IsSettling(uint nowTick, int settleTick)
		{
			if (settleTick < 0)
				return false;
			uint until = unchecked((uint)settleTick);
			uint remaining = unchecked(until - nowTick);
			return remaining != 0u && remaining < 0x80000000u;
		}
	}
}
