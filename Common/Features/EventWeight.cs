using System;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Features
{
	// Blood Moon event approach weight (#133): an independent,
	// opt-in override for the same voluntary-approach weight
	// the daily-rhythm change (#132) varies by phase. Pure
	// resolution only: no world reads, no owned state. The
	// caller reads the authoritative event flag (Main.bloodMoon)
	// on the server each think and passes it in, so the event
	// ending, a reload, a late join, disabling the experiment,
	// slot reuse and world exit all restore the ordinary value
	// on the next evaluation -- there is nothing to clear.
	//
	// Composition is replacement, never multiplication: while
	// the event is active an explicit event value replaces the
	// ordinary phase value whole, so #132's day/night weight
	// and this override cannot compound. Inherit (no explicit
	// value at any layer) falls through to the ordinary value.
	// Neutral is 1, matching #132; the bounded range is
	// 0..2, so 0 opts a type out of the voluntary approach
	// steer during the event and 2 is the strongest response.
	// Disabled, event inactive, or no override all return the
	// ordinary value exactly, so the experiment ships
	// identical to current behaviour until a host turns it on
	// and sets a value. Nothing here touches spawning, door
	// eligibility or raid scheduling.
	public static class EventWeight
	{
		public const float Neutral = 1f;
		public const float MinWeight = 0f;
		public const float MaxWeight = 2f;

		// Bounded, finite weight; an invalid value (NaN,
		// infinity, hand-edited config) falls back instead of
		// poisoning the steer.
		public static float ClampWeight(float value, float fallback)
		{
			if (float.IsNaN(value) || float.IsInfinity(value))
				return ClampWeight(fallback, Neutral);
			if (value < MinWeight)
				return MinWeight;
			return value > MaxWeight ? MaxWeight : value;
		}

		// Resolve the two config layers into one explicit
		// override, if any. A per-type Enabled is the one-type
		// exception over the all-types default, a per-type
		// Disabled opts just that type out of an all-types
		// value, and Inherit at both layers means no override.
		// Invalid settings resolve as Inherit.
		public static bool TryOverride(
			OverrideTriState all, float allWeight,
			OverrideTriState perType, float perTypeWeight,
			out float weight)
		{
			if (perType == OverrideTriState.Enabled)
			{
				weight = ClampWeight(perTypeWeight, Neutral);
				return true;
			}
			if (perType == OverrideTriState.Disabled)
			{
				weight = Neutral;
				return false;
			}
			if (all == OverrideTriState.Enabled)
			{
				weight = ClampWeight(allWeight, Neutral);
				return true;
			}
			weight = Neutral;
			return false;
		}

		// The exact effective approach weight. The ordinary
		// phase value is #132's when it lands; until then the
		// caller passes Neutral, so an event value replaces
		// neutral and Inherit is current behaviour.
		public static float Effective(bool enabled, bool eventActive,
			float ordinaryWeight, bool hasOverride, float overrideWeight)
		{
			float ordinary = ClampWeight(ordinaryWeight, Neutral);
			if (!enabled || !eventActive || !hasOverride)
				return ordinary;
			return ClampWeight(overrideWeight, ordinary);
		}

		// Apply the effective weight to one voluntary-approach
		// steer weight, bounded by the caller's steer cap.
		// Neutral returns the base weight unchanged (off-path
		// parity); 0 returns 0, and the caller issues no
		// voluntary steer at all rather than a zero-weight one.
		public static float Apply(float baseWeight,
			float effectiveWeight, float cap)
		{
			if (float.IsNaN(baseWeight) || float.IsInfinity(baseWeight)
				|| baseWeight <= 0f)
				return 0f;
			float boundedCap = float.IsNaN(cap)
				|| float.IsInfinity(cap) || cap < 0f ? 0f : cap;
			float scaled = baseWeight
				* ClampWeight(effectiveWeight, Neutral);
			return scaled > boundedCap ? boundedCap : scaled;
		}
	}
}
