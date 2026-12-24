using System;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Ambient
{
	// Doorstep watch (#169): one safe, idle, housed town NPC
	// briefly faces a nearby grazing or passing critter, then
	// returns to normal activity. Facing only: this decision
	// never moves the NPC, never touches a door, and never
	// writes housing, path, shop, conversation or schedule
	// state, so all of those stay exactly vanilla's.
	//
	// Ships disabled (DoorstepWatchEnabled, default off) with
	// per-type Inherit / Enabled / Disabled rules: Inherit
	// follows the all-types choice, Disabled opts one type
	// out, Enabled is the one-type exception under an
	// all-types Disabled. The global switch is the kill
	// switch. ShelterOnly and Vanilla town settings, Calm
	// level, shelter/alert, local danger and player
	// interaction all preempt, checked here as well as at
	// the call site so a flipped switch or a sudden alert
	// cancels the next evaluation whole. Server-owned.
	//
	// Pure and static so the DoorstepFixture can prove the
	// passing-critter, shop, alert, shut-door and crowded
	// town cases without a live scene. The critter lookup
	// itself lives in FriendlyAI and is capped
	// (MaxChecks slots per think, rotating start), never a
	// full-population scan.
	public struct DoorstepWatchInput
	{
		public bool Enabled;          // config allows this type
		public bool Server;           // server/singleplayer owns it
		public bool CalmLevel;        // Level == Calm stands down
		public bool TownReleased;     // Vanilla or ShelterOnly
		public bool Housed;           // housed town NPC, not homeless
		public bool Idle;             // grounded, barely moving
		public bool Alert;            // town alert / shelter wanted
		public bool LocalDanger;      // hostile near this NPC
		public bool PlayerInteracting;// player at the NPC (shop/chat)
		public bool CritterPresent;   // capped lookup found one
		public float CritterDx;       // px, critter centre - NPC centre
		public float CritterDy;       // px
		public int ChecksUsed;        // slots examined by the lookup
	}

	public struct DoorstepWatchDecision
	{
		public bool Active;
		public int FaceDirection;     // -1 or 1 when Active, else 0
		public int DurationTicks;     // bounded, <= MaxDurationTicks
		// Proof fields: a watch is facing only, by construction.
		public int DoorOperations;    // always 0
		public float PositionDeltaPx; // always 0
		public int ChecksUsed;        // echoed, <= MaxChecks
	}

	public static class DoorstepWatch
	{
		// Brief: about a second and a half of looking.
		public const int MaxDurationTicks = 90;
		// Capped lookup budget per think (FriendlyAI honours
		// it; Evaluate refuses an over-budget sample whole
		// rather than trusting a scan that broke the cap).
		public const int MaxChecks = 48;
		// Nearby means the same doorstep, not across town:
		// 10 tiles across, 4 tiles up or down.
		public const float MaxDxPx = 10f * 16f;
		public const float MaxDyPx = 4f * 16f;
		// Dead zone: a critter underfoot has no side to face.
		public const float MinDxPx = 12f;
		// After a watch ends, nobody watches again for this
		// long: no metronome, no synchronized crowd turn.
		public const int CooldownTicks = 600;

		// Per-type resolution, same shape as mining noise
		// (#147): the global switch is the kill switch; a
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

		public static DoorstepWatchDecision Evaluate(
			DoorstepWatchInput input)
		{
			var decision = new DoorstepWatchDecision
			{
				Active = false,
				FaceDirection = 0,
				DurationTicks = MaxDurationTicks,
				DoorOperations = 0,
				PositionDeltaPx = 0f,
				ChecksUsed = input.ChecksUsed < 0
					? 0 : Math.Min(input.ChecksUsed, MaxChecks),
			};
			// Off path is exactly vanilla. Every yield is
			// checked here: shelter, local danger and player
			// interaction preempt immediately, ShelterOnly
			// and Vanilla are skipped, Calm stands down.
			if (!input.Enabled || !input.Server ||
				input.CalmLevel || input.TownReleased ||
				!input.Housed || !input.Idle ||
				input.Alert || input.LocalDanger ||
				input.PlayerInteracting)
				return decision;
			if (!input.CritterPresent ||
				input.ChecksUsed < 0 ||
				input.ChecksUsed > MaxChecks)
				return decision;
			float dx = input.CritterDx;
			float dy = input.CritterDy;
			if (float.IsNaN(dx) || float.IsInfinity(dx) ||
				float.IsNaN(dy) || float.IsInfinity(dy))
				return decision;
			if (Math.Abs(dx) < MinDxPx ||
				Math.Abs(dx) > MaxDxPx ||
				Math.Abs(dy) > MaxDyPx)
				return decision;
			decision.Active = true;
			decision.FaceDirection = dx > 0f ? 1 : -1;
			return decision;
		}

		// ---- one-watcher gate ----
		// At most one town NPC watches at a time, town-wide,
		// so a crowded town never turns in sync. Holder
		// identity is (whoAmI, type): a reused slot with a
		// different type inherits nothing, and FriendlyAI
		// releases on spawn/defaults reset and live disable.
		// World exit resets via TownLifeSystem.OnWorldUnload.
		private static int _holderWhoAmI = -1;
		private static int _holderType;
		private static long _holderUntilTick;
		private static long _cooldownUntilTick;

		public static bool TryBegin(int whoAmI, int type,
			long nowTick, int durationTicks)
		{
			if (whoAmI < 0 || durationTicks <= 0 ||
				durationTicks > MaxDurationTicks)
				return false;
			if (IsHolder(whoAmI, type, nowTick))
				return true; // already watching: keep deadline
			if (_holderWhoAmI >= 0 && nowTick < _holderUntilTick)
				return false; // someone else is watching
			if (nowTick < _cooldownUntilTick)
				return false;
			_holderWhoAmI = whoAmI;
			_holderType = type;
			_holderUntilTick = nowTick + durationTicks;
			return true;
		}

		public static bool IsHolder(int whoAmI, int type,
			long nowTick) =>
			_holderWhoAmI == whoAmI && _holderType == type &&
			nowTick < _holderUntilTick;

		// End a watch (expiry, preempt or disable). Only the
		// holder can end it; ending starts the cooldown so
		// the next watcher is never the same breath. A
		// non-holder release is a no-op, so slot-reuse
		// cleanup can call it unconditionally.
		public static void Release(int whoAmI, int type,
			long nowTick)
		{
			if (_holderWhoAmI != whoAmI || _holderType != type)
				return;
			_holderWhoAmI = -1;
			_holderUntilTick = 0;
			_cooldownUntilTick = Math.Max(_cooldownUntilTick,
				nowTick + CooldownTicks);
		}

		public static void Reset()
		{
			_holderWhoAmI = -1;
			_holderType = 0;
			_holderUntilTick = 0;
			_cooldownUntilTick = 0;
		}
	}
}
