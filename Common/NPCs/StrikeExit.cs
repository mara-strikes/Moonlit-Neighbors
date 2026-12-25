using Microsoft.Xna.Framework;

namespace MoonlitNeighbors.Common.NPCs
{
	// Which opening a skirmisher breaks toward after one
	// confirmed contact hit (#185). None means stay and
	// fight: a cornered enemy stays vulnerable instead of
	// steering into a wall, off an edge, or into a second
	// player.
	public enum StrikeExitChoice
	{
		None,
		Preferred,
		Flipped,
		Straight
	}

	// Pure decision core for #185, extracted from
	// BehaviourGlobalNPC.OnHitPlayer so the fixture can pin
	// it without a live fight. No state lives here: phase
	// and cooldown stay on the per-NPC behaviour instance,
	// so slot reuse and world exit clean up with it.
	// Steer-only, same weights and timing as the shipped
	// restraint wave; this only chooses among openings the
	// caller probed (anchor not solid, ground support
	// within a short drop, no second player nearby).
	public static class StrikeExit
	{
		public const int ExitTicks = 45;
		// Wait before another approach may break away again:
		// one hit, one exit, then a real re-approach window.
		// Bounds contact spam and endless kiting alike.
		public const int CooldownTicks = 240;
		public const float AwayDistance = 200f;
		public const float SideDistance = 160f;

		// Decide the breakaway for one contact event.
		// - Only a confirmed contact hit cues an exit. A
		//   missed pass is #184's recovery, never stacked
		//   with this.
		// - Cunning-or-better ground contact types only:
		//   instinct/dumb keep swarming, fliers and ranged
		//   types keep their own spacing.
		// - No exit while another restraint phase runs or
		//   the cooldown has not elapsed (no chaining).
		// - Preferred diagonal first (the shipped flank
		//   sign), then the flipped diagonal, then straight
		//   back; if no opening is clear, None.
		public static StrikeExitChoice Decide(
			bool contactConfirmed, Intelligence tier,
			bool groundMovement, bool contactAttack,
			int restraintPhase, int now, int cooldownUntilTick,
			bool preferredClear, bool flippedClear,
			bool straightClear)
		{
			if (!contactConfirmed)
				return StrikeExitChoice.None;
			if (tier < Intelligence.Cunning ||
				!groundMovement || !contactAttack)
				return StrikeExitChoice.None;
			if (restraintPhase != 0 || now < cooldownUntilTick)
				return StrikeExitChoice.None;
			if (preferredClear)
				return StrikeExitChoice.Preferred;
			if (flippedClear)
				return StrikeExitChoice.Flipped;
			if (straightClear)
				return StrikeExitChoice.Straight;
			return StrikeExitChoice.None;
		}

		// Anchor for a chosen opening: diagonally away from
		// the struck player (away + side), flipped mirrors
		// the side, straight is the plain backstep. Same
		// geometry the shipped code used for Preferred.
		public static Vector2 Anchor(Vector2 npcCenter,
			Vector2 targetCenter, int npcDirection,
			float flankSign, StrikeExitChoice choice)
		{
			Vector2 away = npcCenter - targetCenter;
			if (away.LengthSquared() < 1f)
				away = new Vector2(-npcDirection, 0f);
			away.Normalize();
			if (choice == StrikeExitChoice.Straight)
				return npcCenter + away * AwayDistance;
			float sign = choice == StrikeExitChoice.Flipped
				? -flankSign : flankSign;
			Vector2 side = new Vector2(-away.Y, away.X) * sign;
			return npcCenter + away * AwayDistance +
				side * SideDistance;
		}

		// Earliest tick another breakaway may fire after an
		// exit starting at `now` (the next legal approach
		// window opens then; the exit itself ends sooner).
		public static int NextLegalApproach(int now) =>
			now + CooldownTicks;
	}
}
