using System;

namespace MoonlitNeighbors.Common.NPCs
{
	// Idle light seeking (#149): a calm resident biases one
	// bounded idle step toward its affinity's preferred light
	// band, using only light samples already in the shared
	// cache. This is voluntary idle movement, distinct from
	// light avoidance during pursuit (Affinities taste steer):
	// it never samples, never runs on a client, and yields to
	// threat, orders/retreat, territorial return, Calm level,
	// Vanilla release, and both kill switches (its own, default
	// off, and Ecology). Pure and static so the rig fixture can
	// prove opposing profiles, equal light, missing samples and
	// sudden threat without a live scene.
	//
	// Preferred band: profile Light -1..1 maps to a band centre
	// 0.1..0.9 (haters rest dark, lovers rest bright, neutral
	// mid) with a fixed half-width, so a resident already in
	// its band takes no step instead of chasing ever-brighter
	// or ever-darker ground. A neighbour must beat the current
	// cell's distance-to-band by more than the noise floor;
	// equal light everywhere therefore means no step.
	public struct IdleLightSample
	{
		public bool Present; // a fresh cached cell was available
		public float Value;  // 0 dark .. ~1 bright, as cached

		public static IdleLightSample Missing =>
			new IdleLightSample { Present = false, Value = 0f };

		public static IdleLightSample Of(float value) =>
			new IdleLightSample { Present = true, Value = value };
	}

	public struct IdleLightInput
	{
		public bool Enabled;         // IdleLightSeekingEnabled
		public bool EcologyEnabled;  // ecology kill switch
		public bool CalmLevel;       // Level == Calm stands down
		public bool Server;          // server/singleplayer owns it
		public bool Eligible;        // existing trait eligibility
		public bool VanillaReleased; // per-type Vanilla release
		public bool Threatened;      // perceived / hit / player near
		public bool Orders;          // flee/leader/scout/raid/retreat
		public bool ReturningHome;   // territorial limit in force
		public float ProfileLight;   // affinity Light, -1..1 (#124)
		public float Bias;           // IdleLightBias, 0..1
		public int IntervalTicks;    // IdleLightInterval, 10..300
		// Fixed cached neighbour reads per sampled idle step:
		// centre plus four cardinal probes, nothing else.
		public IdleLightSample Center;
		public IdleLightSample East;
		public IdleLightSample West;
		public IdleLightSample North;
		public IdleLightSample South;
	}

	public struct IdleLightStep
	{
		public bool Active;
		public float DirX;           // unit cardinal direction
		public float DirY;
		public float Weight;         // steer weight, <= MaxWeight
		public float AnchorDistance; // px, fixed bound
		public int DurationTicks;    // bounded, <= MaxDurationTicks
		public float Preferred;      // band centre for the profile
		public float Current;        // cached centre light
	}

	public static class IdleLight
	{
		public const float MaxWeight = 0.04f;
		public const float AnchorDistancePx = 160f;
		public const int MaxDurationTicks = 45;
		public const float BandHalfWidth = 0.15f;
		// Neighbour must improve distance-to-band by more than
		// this; matches the taste gradient's noise floor.
		public const float MinImprovement = 0.04f;
		// Profiles this close to neutral have no band worth
		// walking to; vanilla idle stands.
		public const float MinProfile = 0.1f;

		public static float PreferredFor(float profileLight) =>
			0.5f + 0.4f * Clamp(profileLight, -1f, 1f);

		// Distance outside the preferred band; 0 inside it.
		public static float BandDistance(float light, float preferred)
		{
			float d = Math.Abs(light - preferred) - BandHalfWidth;
			return d > 0f ? d : 0f;
		}

		public static IdleLightStep Evaluate(IdleLightInput input)
		{
			var step = new IdleLightStep
			{
				Active = false,
				DirX = 0f,
				DirY = 0f,
				Weight = 0f,
				AnchorDistance = AnchorDistancePx,
				DurationTicks = DurationFor(input.IntervalTicks),
				Preferred = PreferredFor(Finite(input.ProfileLight)),
				Current = input.Center.Present
					? Finite(input.Center.Value) : 0f,
			};
			// Off path is exactly vanilla: no step, no weight.
			// Every yield is checked here, not just at the call
			// site, so a sudden threat or a flipped switch
			// cancels the next evaluation whole.
			if (!input.Enabled || !input.EcologyEnabled ||
				input.CalmLevel || !input.Server ||
				!input.Eligible || input.VanillaReleased ||
				input.Threatened || input.Orders ||
				input.ReturningHome)
				return step;
			float profile = Finite(input.ProfileLight);
			float bias = Clamp(Finite(input.Bias), 0f, 1f);
			if (Math.Abs(profile) <= MinProfile || bias <= 0f)
				return step;
			// Missing centre sample: no decision, and crucially
			// no new sampling to fill the gap (#149/#135 budget).
			if (!input.Center.Present ||
				!IsFinite(input.Center.Value))
				return step;
			float current = BandDistance(
				input.Center.Value, step.Preferred);
			if (current <= 0f)
				return step; // already resting in the band

			float bestImprovement = MinImprovement;
			Probe(input.East, 1f, 0f);
			Probe(input.West, -1f, 0f);
			Probe(input.North, 0f, -1f);
			Probe(input.South, 0f, 1f);
			if (!step.Active)
				return step;

			// Bounded: weight scales with bias, profile strength
			// and how much better the neighbour actually is, and
			// never exceeds the old idle bias cap.
			float gain = Clamp(bestImprovement / 0.3f, 0f, 1f);
			step.Weight = MaxWeight * bias *
				Math.Min(1f, Math.Abs(profile)) * gain;
			if (step.Weight <= 0f)
				step.Active = false;
			return step;

			void Probe(IdleLightSample sample, float dx, float dy)
			{
				if (!sample.Present || !IsFinite(sample.Value))
					return; // missing neighbour is skipped, not sampled
				float improvement = current -
					BandDistance(sample.Value, step.Preferred);
				// Strictly greater: ties (equal light) keep the
				// earlier direction only when it already beat the
				// noise floor, and equal-everywhere never steps.
				if (improvement > bestImprovement)
				{
					bestImprovement = improvement;
					step.Active = true;
					step.DirX = dx;
					step.DirY = dy;
				}
			}
		}

		// One idle step never outlives the re-evaluation
		// interval, and never runs longer than the cap even at
		// the slowest interval: steps are bounded, then the
		// resident re-decides from whatever is cached then.
		public static int DurationFor(int intervalTicks)
		{
			int interval = intervalTicks < 10 ? 10
				: intervalTicks > 300 ? 300 : intervalTicks;
			return Math.Min(interval, MaxDurationTicks);
		}

		public static int IntervalFor(int intervalTicks) =>
			intervalTicks < 10 ? 10
				: intervalTicks > 300 ? 300 : intervalTicks;

		private static bool IsFinite(float v) =>
			!float.IsNaN(v) && !float.IsInfinity(v);

		private static float Finite(float v) => IsFinite(v) ? v : 0f;

		private static float Clamp(float v, float lo, float hi) =>
			v < lo ? lo : v > hi ? hi : v;
	}
}
