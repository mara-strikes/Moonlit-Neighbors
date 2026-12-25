using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Ambient
{
	// What the single sampled feet tile is (#165). The
	// caller classifies exactly one tile -- the tile the
	// bunny stands on -- and nothing around it, so the
	// check is bounded to that tile by construction.
	public enum GrazeSurface
	{
		None,
		Grass,        // ordinary grass only
		BareStone,
		PlayerGarden, // planter / pot / herb tile
		Platform,
		Other
	}

	// Rabbit grazing (#165): an ordinary wild bunny on a
	// safe grass tile pauses for a brief nibble, then
	// lifts its head and carries on. The pause is the
	// whole behaviour: velocity is damped and facing is
	// held in CritterWarnings, and nothing else is
	// written. No grass is removed, no tile changes, no
	// item is created, no crop is consumed, and
	// catchability is untouched -- those are proof fields
	// on the decision, always zero, not promises.
	//
	// The grazed patch cools down in transient memory
	// only (below): a bounded in-memory map from patch
	// tile to expiry tick, never saved, cleared on world
	// exit. A cooled patch is skipped, so a meadow does
	// not turn into one bunny nibbling one tile forever.
	//
	// Ships disabled (RabbitGrazeEnabled, default off)
	// with per-type Inherit / Enabled / Disabled rules:
	// Inherit follows the all-types choice, Disabled opts
	// one type out, Enabled is the one-type exception
	// under an all-types Disabled. The global switch is
	// the kill switch. Calm level, Vanilla and
	// WarningsOnly critter settings, statue-spawned or
	// penned bunnies, and any active safety response all
	// stand it down. Threat preempts immediately, at the
	// first bite and at the last: CritterWarnings samples
	// the cached threat every tick while a graze runs
	// (not on the 15-tick stagger) and falls through to
	// the existing freeze/panic response the same tick,
	// so there is no delayed scatter. Server-owned; no
	// new population scan -- the only new read is the one
	// sampled feet tile.
	//
	// Pure and static so the GrazeFixture can prove the
	// grass, bare stone, player garden, platform edge
	// and nearby-danger cases without a live scene.
	public struct RabbitGrazeInput
	{
		public bool Enabled;        // config allows this type
		public bool Server;         // server/singleplayer owns it
		public bool CalmLevel;      // Level == Calm stands down
		public bool CritterReleased; // Vanilla or WarningsOnly
		public bool OrdinaryBunny;  // vanilla Bunny, no variants
		public bool Wild;           // not statue-spawned, not penned
		public bool Grounded;       // standing, not hopping/falling
		public bool Idle;           // barely moving
		public bool ThreatPresent;  // cached threat sample hits
		public bool SafetyActive;   // freeze/panic already running
		public GrazeSurface Surface; // the sampled feet tile
		public bool PatchCoolingDown; // transient patch memory
		public int BiteElapsedTicks; // 0 = first bite
		public int ChecksUsed;      // tiles sampled (must be 1)
	}

	public struct RabbitGrazeDecision
	{
		public bool Active;
		public int DurationTicks;   // bounded, <= MaxDurationTicks
		public int PatchCooldownTicks;
		// Proof fields: a graze writes nothing to the world.
		public int TileWrites;      // always 0
		public int ItemsCreated;    // always 0
		public int CropsConsumed;   // always 0
		public int CatchabilityDelta; // always 0
		public int ScatterDelayTicks; // always 0 on preempt
		public int ChecksUsed;      // echoed, <= MaxChecks
	}

	public static class RabbitGraze
	{
		// Brief: a brief nibble, about a second and a half
		// at most. The caller picks 60..MaxDurationTicks.
		public const int MaxDurationTicks = 90;
		// One tile: the sampled feet tile, nothing around it.
		public const int MaxChecks = 1;
		// A grazed patch rests this long (transient memory
		// only) before any bunny may nibble it again.
		public const int PatchCooldownTicks = 60 * 20;
		// Bound on remembered patches; expired entries are
		// pruned first, then the oldest expiry goes.
		public const int MaxRememberedPatches = 256;

		// Per-type resolution, same shape as doorstep watch
		// (#169): the global switch is the kill switch; a
		// per-type Disabled opts one type out; a per-type
		// Enabled is the one-type exception under an
		// all-types Disabled; Inherit follows the all-types
		// choice (Inherit/Enabled both allow, once the
		// experiment itself is on).
		public static bool Allows(bool enabled,
			OverrideTriState all, OverrideTriState perType)
		{
			if (!enabled)
				return false;
			if (perType == OverrideTriState.Disabled)
				return false;
			if (perType == OverrideTriState.Enabled)
				return true;
			return all != OverrideTriState.Disabled;
		}

		public static RabbitGrazeDecision Evaluate(
			RabbitGrazeInput input)
		{
			var decision = new RabbitGrazeDecision
			{
				Active = false,
				DurationTicks = MaxDurationTicks,
				PatchCooldownTicks = PatchCooldownTicks,
				TileWrites = 0,
				ItemsCreated = 0,
				CropsConsumed = 0,
				CatchabilityDelta = 0,
				ScatterDelayTicks = 0,
				ChecksUsed = input.ChecksUsed < 0
					? 0 : Math.Min(input.ChecksUsed, MaxChecks),
			};
			// Off path is exactly vanilla. Every yield is
			// checked here: threat and an active safety
			// response preempt at any bite, Calm stands
			// down, Vanilla/WarningsOnly are released, and
			// only an ordinary wild bunny, grounded and
			// idle, may start.
			if (!input.Enabled || !input.Server ||
				input.CalmLevel || input.CritterReleased ||
				!input.OrdinaryBunny || !input.Wild ||
				!input.Grounded || !input.Idle ||
				input.ThreatPresent || input.SafetyActive)
				return decision;
			// Safe grass only: bare stone, a player garden,
			// a platform edge and everything else refuse,
			// as does a patch still cooling down and any
			// sample that read more than the feet tile.
			if (input.Surface != GrazeSurface.Grass ||
				input.PatchCoolingDown ||
				input.ChecksUsed != MaxChecks)
				return decision;
			if (input.BiteElapsedTicks < 0 ||
				input.BiteElapsedTicks >= MaxDurationTicks)
				return decision;
			decision.Active = true;
			return decision;
		}

		// ---- transient patch cooldown memory ----
		// Patch tile -> expiry tick. In memory only: never
		// written to the world or a save, cleared on world
		// exit (ThreatCache.OnWorldUnload) and by Reset.
		private static readonly Dictionary<long, long>
			_PatchUntilTick = new Dictionary<long, long>();

		public static int RememberedPatches => _PatchUntilTick.Count;

		private static long PatchKey(int tileX, int tileY) =>
			((long)tileX << 32) | (uint)tileY;

		public static bool IsPatchCoolingDown(
			int tileX, int tileY, long nowTick)
		{
			if (!_PatchUntilTick.TryGetValue(
					PatchKey(tileX, tileY), out long until))
				return false;
			if (nowTick < until)
				return true;
			_PatchUntilTick.Remove(PatchKey(tileX, tileY));
			return false;
		}

		// Cool a patch after a graze starts on it. Returns
		// false when the patch was already cooling (the
		// caller must not graze it), true when this call
		// recorded the cooldown.
		public static bool CoolPatch(
			int tileX, int tileY, long nowTick)
		{
			if (IsPatchCoolingDown(tileX, tileY, nowTick))
				return false;
			if (_PatchUntilTick.Count >= MaxRememberedPatches)
				PrunePatches(nowTick);
			_PatchUntilTick[PatchKey(tileX, tileY)] =
				nowTick + PatchCooldownTicks;
			return true;
		}

		private static void PrunePatches(long nowTick)
		{
			// Bounded map (<= MaxRememberedPatches), so a
			// full pass on insert-when-full is capped work,
			// never a population scan. Expired first; if
			// still full, drop the soonest expiry.
			var expired = new List<long>();
			long soonestKey = 0;
			long soonestUntil = long.MaxValue;
			foreach (var pair in _PatchUntilTick)
			{
				if (pair.Value <= nowTick)
					expired.Add(pair.Key);
				else if (pair.Value < soonestUntil)
				{
					soonestUntil = pair.Value;
					soonestKey = pair.Key;
				}
			}
			foreach (long key in expired)
				_PatchUntilTick.Remove(key);
			if (_PatchUntilTick.Count >= MaxRememberedPatches)
				_PatchUntilTick.Remove(soonestKey);
		}

		public static void Reset() => _PatchUntilTick.Clear();
	}
}
