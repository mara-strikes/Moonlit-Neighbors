using System;
using System.Diagnostics;
using Terraria;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Systems
{
	// Frame-budget guard. Base game + 100 mods already lag; this mod
	// must be the first thing to get out of the way, not the last.
	// Ambient scans (town life, critter threat refresh) are shed when
	// recent frames run long; gameplay systems (steer, morale, raids)
	// are never shed, they are cheap and load-bearing.
	public class PerfSystem : ModSystem
	{
		private static readonly Stopwatch Watch = Stopwatch.StartNew();
		private static long lastMs;
		private static float frameMsEma = 16.7f;

		/// True when frames are running long: skip ambient scans.
		public static bool Degraded => frameMsEma > 22f;

		public static float FrameMsEma => frameMsEma;

		public override void PostUpdateEverything()
		{
			long now = Watch.ElapsedMilliseconds;
			long delta = now - lastMs;
			lastMs = now;
			if (delta > 0 && delta < 1000)
				frameMsEma = frameMsEma * 0.95f + delta * 0.05f;
		}

		/// Ambient work gate: run at most every interval ticks, and
		/// half as often again while degraded. Callers pass a
		/// distinct phase (#50): with phase 0 everywhere, every
		/// ambient system fired on the same tick (interval 30 and
		/// 60 align every 60), stacking the scans the guard was
		/// supposed to spread out. Phase survives degradation:
		/// the effective interval doubles, the offset does not
		/// collapse back onto the shared tick.
		public static bool AmbientDue(int interval, int phase = 0)
		{
			int effective = Degraded ? interval * 2 : interval;
			long tick = (long)Main.GameUpdateCount + phase;
			return tick % effective == 0;
		}
	}

	// Bounded-work scheduler for ecology scans (issue #135).
	//
	// The ecology layer (critters, town life, scent emitters, and
	// any future predator behaviour) is the part of this mod that
	// scales with how much of the world is awake: every scan over
	// Main.maxNPCs slots costs the same frame no matter how many
	// of those slots are empty. Work here is therefore budgeted
	// per tick instead of per scan: a scan advances by at most
	// SlotBudget slots per tick, on consecutive ticks, and only
	// publishes its result when a chunk completes the scan.
	// Readers inside a scan keep seeing the previous result, so a
	// half-built threat list or town average is never observable.
	//
	// Contract for a lane user:
	//  - Call Step once per tick. It returns the slot range for
	//    this tick, and true exactly when that range ends the scan.
	//  - Accumulate into lane-private pending state across ticks.
	//    The lane owns that state: a scan that never completes
	//    (world unload) must Reset its lane and drop its pending
	//    state, which must never publish late.
	//  - Start scans on the PerfSystem.AmbientDue cadence, but
	//    never gate a continuation chunk on that cadence: an
	//    in-progress scan continues every tick until it completes.
	//  - Server/singleplayer only, like everything that mutates
	//    or publishes ecology state. Clients never step a lane.
	//
	// New ecology behaviour lands on a lane here before it lands
	// in game: a predator that scans NPC slots per tick without a
	// budget would reintroduce exactly the cost this scheduler
	// exists to bound. See docs/ecology-schedule-135.md.
	public static class EcologyScheduler
	{
		public const int LaneTown = 0;
		public const int LaneThreat = 1;
		public const int LaneAppetite = 2;
		public const int LaneCount = 3;

		// Slots one lane may touch per tick. 64 NPC slots is a
		// handful of distance checks; a 256-slot scan then lands
		// in 4 ticks, inside any AmbientDue interval we use, so
		// chunking spreads the spike without delaying the result.
		private const int SlotBudget = 64;
		// Degraded frames halve the budget like every other
		// ambient cadence: the ecology layer sheds first.
		private const int DegradedSlotBudget = 32;

		private static readonly int[] _cursor = new int[LaneCount];
		private static readonly bool[] _active = new bool[LaneCount];

		public static int Budget =>
			PerfSystem.Degraded ? DegradedSlotBudget : SlotBudget;

		public static bool InProgress(int lane) => _active[lane];

		public static void Reset(int lane)
		{
			_cursor[lane] = 0;
			_active[lane] = false;
		}

		public static void ResetAll()
		{
			for (int i = 0; i < LaneCount; i++)
				Reset(i);
		}

		// Jump the cursor (for example past a player who is not
		// active, whose slice of a flattened scan is pure waste).
		// Never moves backwards, and is a no-op outside a scan.
		public static void SkipTo(int lane, int index)
		{
			if (_active[lane] && index > _cursor[lane])
				_cursor[lane] = index;
		}

		// This tick's chunk for a lane. completed is true on the
		// chunk that reaches total: the caller publishes its
		// pending state then, and the lane goes idle. A total of
		// zero completes immediately with an empty range.
		public static bool Step(int lane, int total,
			out int start, out int end)
		{
			if (total <= 0)
			{
				Reset(lane);
				start = 0;
				end = 0;
				return true;
			}
			start = _active[lane] ? _cursor[lane] : 0;
			if (start > total)
				start = total;
			end = Math.Min(total, start + Budget);
			bool completed = end >= total;
			if (completed)
				Reset(lane);
			else
			{
				_cursor[lane] = end;
				_active[lane] = true;
			}
			return completed;
		}
	}
}
