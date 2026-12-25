using System;

namespace MoonlitNeighbors.Common.NPCs
{
	// Pure decision core for the scripted-phase yield
	// (#174, Mod.Call "PhaseYieldV1"). The live entry
	// point is SteerGlobalNPC.RequestPhaseYield, which
	// proves instance identity (the caller's own live
	// ModNPC, still the instance in its slot) before
	// asking here; this type only owns the arithmetic
	// so the fixture can pin it without a rig.
	//
	// Contract (docs/mod-call.md): a request carries a
	// bounded duration of 1..MaxTicks ticks, or 0 to
	// release early. A second request extends the
	// deadline only when it ends later -- it can never
	// shorten a suspension another phase already
	// announced. Out-of-range durations are refused
	// whole, never clamped into a different promise.
	// Expiry is a plain tick comparison, so a reused
	// slot (state reset on spawn) and a same-type
	// sibling (its own state) are unaffected by
	// construction.
	public static class PhaseYield
	{
		public const int MaxTicks = 600;

		// Apply one request to the current deadline.
		// Returns whether it was accepted; `until` is
		// the deadline afterwards (unchanged on refusal,
		// `now` on an accepted early release).
		public static bool TryApply(int currentUntil,
			int now, int ticks, out int until)
		{
			until = currentUntil;
			if (ticks < 0 || ticks > MaxTicks)
				return false;
			if (ticks == 0)
			{
				until = now;
				return true;
			}
			until = Math.Max(currentUntil, now + ticks);
			return true;
		}

		public static bool IsYieldedAt(int until, int now) =>
			now < until;

		// Resume is never automatic on expiry alone: the
		// next decision re-checks fresh eligibility, and
		// a permanent author OptOut or a player Vanilla
		// release that landed during the pause stays
		// stronger than the suspension that preceded it.
		public static bool ResumeAllowed(int until,
			int now, bool eligible, bool optedOut,
			bool vanillaReleased) =>
			!IsYieldedAt(until, now) && eligible &&
			!optedOut && !vanillaReleased;
	}
}
