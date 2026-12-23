using System;
using MoonlitNeighbors.Common.Config;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace MoonlitNeighbors.Common.NPCs
{
	// Per-type injury response choice (#157/#188). Inherit keeps
	// the designed behaviour (normal morale plus the existing
	// wound brace); Off suppresses the wound reaction for the
	// type. LastStand and Exhausted are the explicit #188
	// choices replacing the normal wound response: a longer
	// visible brace into one committed lunge with a longer
	// recovery, or a shortened pursuit that gives ground.
	// Appended last so saved config values keep their meaning.
	public enum WoundResponseSetting
	{
		Inherit,
		Off,
		HoldGround,
		Flee,
		Berserk,
		LastStand,
		Exhausted
	}

	// What the wound crossing should do this tick. Inherit means
	// "run the pre-existing path unchanged" -- it is also the
	// answer while the experiment is disabled, so shipping
	// disabled preserves existing behaviour exactly.
	public enum WoundAction
	{
		None,
		Inherit,
		HoldGround,
		Flee,
		Berserk,
		LastStand,
		Exhausted
	}

	// Pure decision core for #157, built on the existing wound
	// threshold (the restraint brace depth) and morale HpBand
	// depths. No state lives here: the episode flag stays on the
	// per-NPC behaviour instance, so slot reuse and world exit
	// clean up with it and nothing tracks unseen players.
	public static class WoundResponse
	{
		// Downward crossing depth, matching the existing wound
		// brace in BehaviourGlobalNPC.UpdateRestraint.
		public const float Threshold = 0.30f;
		// Healing back above this re-arms one reaction for the
		// next wounding episode (hysteresis, as existing).
		public const float Rearm = 0.55f;
		public const int BraceTicks = 45;
		public const int CommitTicks = 35;
		public const int HoldTicks = 55;
		public const int CooldownTicks = 420;
		// #188 last stand: the brace is visibly longer than the
		// normal wound brace (the sidestep window), the lunge
		// is the same single committed pass, and the recovery
		// after it is longer (the punish window). No flat stat
		// growth anywhere: steer only, same weights.
		public const int LastStandBraceTicks = 75;
		public const int LastStandLungeTicks = 35;
		public const int LastStandRecoveryTicks = 90;
		// #188 exhausted: normal brace, then give ground for
		// longer than the inherited tired step back, so the
		// pursuit visibly shortens instead of lunging.
		public const int ExhaustedGiveGroundTicks = 90;

		// Phase plan per action, pure so the fixture can pin
		// the ordering without a live fight. Commit is the
		// lunge for Berserk/LastStand and the give-ground for
		// Exhausted; recovery is the post-lunge punish window
		// (0 where the commit itself is the recovery).
		public static int BraceTicksFor(WoundAction action) =>
			action == WoundAction.LastStand
				? LastStandBraceTicks : BraceTicks;
		public static int CommitTicksFor(WoundAction action) =>
			action == WoundAction.LastStand
				? LastStandLungeTicks
				: action == WoundAction.Exhausted
					? ExhaustedGiveGroundTicks : CommitTicks;
		public static int RecoveryTicksFor(WoundAction action) =>
			action == WoundAction.LastStand
				? LastStandRecoveryTicks : 60;
		public static bool IsLunge(WoundAction action) =>
			action == WoundAction.Berserk ||
			action == WoundAction.LastStand;

		// Per-type choice wins; Inherit (or an invalid value from
		// a hand-edited config) falls to the all-types choice,
		// which itself invalid-resets to Inherit.
		public static WoundResponseSetting Resolve(
			WoundResponseSetting perType, WoundResponseSetting all)
		{
			if (Enum.IsDefined(typeof(WoundResponseSetting), perType) &&
				perType != WoundResponseSetting.Inherit)
				return perType;
			return Enum.IsDefined(typeof(WoundResponseSetting), all)
				? all : WoundResponseSetting.Inherit;
		}

		// One downward crossing: at/above the threshold last
		// observation, below it now. A single huge hit and
		// repeated chip damage both arrive here exactly once;
		// healing around the threshold without crossing earns
		// nothing, and NaN never crosses.
		public static bool Crossed(float previousHpFrac, float hpFrac) =>
			!float.IsNaN(previousHpFrac) && !float.IsNaN(hpFrac) &&
			previousHpFrac >= Threshold && hpFrac < Threshold;

		public static bool Rearmed(float hpFrac) =>
			!float.IsNaN(hpFrac) && hpFrac > Rearm;

		// Decide the reaction for one observation.
		// - Disabled or Inherit: the existing path, unchanged.
		// - Mandatory retreat always wins: no wound action, and
		//   nothing here fakes or clears the retreat.
		// - A simultaneous leader death never converts the
		//   choice; leader/ally morale stays morale's business.
		// - Safety responses (panic / fleeing / Calm, judged by
		//   the caller) suppress the wound action.
		// - Flee, Berserk, LastStand and Exhausted need a
		//   perceived target point: an unseen player is never
		//   steered toward or away from. Hold ground needs no
		//   target. LastStand is grounded-only (#188: one
		//   grounded type); a flying/swimming/burrowing type
		//   with the choice consumes the episode quietly.
		// - One reaction per episode: episodeDone blocks repeats
		//   until healing re-arms (Rearmed).
		public static WoundAction Decide(bool enabled,
			WoundResponseSetting setting, float previousHpFrac,
			float hpFrac, bool episodeDone, bool mandatoryRetreat,
			bool leaderDied, bool perceivedTarget, bool safetyActive,
			bool grounded = true)
		{
			if (!enabled ||
				setting == WoundResponseSetting.Inherit ||
				!Enum.IsDefined(typeof(WoundResponseSetting), setting))
				return WoundAction.Inherit;
			if (episodeDone || !Crossed(previousHpFrac, hpFrac))
				return WoundAction.None;
			if (mandatoryRetreat || safetyActive)
				return WoundAction.None;
			// leaderDied is deliberately not consulted beyond
			// this note: it must not turn Hold into Flee, Flee
			// into Berserk, or either into a frenzy.
			_ = leaderDied;
			switch (setting)
			{
				case WoundResponseSetting.Off:
					return WoundAction.None;
				case WoundResponseSetting.HoldGround:
					return WoundAction.HoldGround;
				case WoundResponseSetting.Flee:
					return perceivedTarget
						? WoundAction.Flee : WoundAction.None;
				case WoundResponseSetting.Berserk:
					return perceivedTarget
						? WoundAction.Berserk : WoundAction.None;
				case WoundResponseSetting.LastStand:
					return perceivedTarget && grounded
						? WoundAction.LastStand : WoundAction.None;
				case WoundResponseSetting.Exhausted:
					return perceivedTarget
						? WoundAction.Exhausted : WoundAction.None;
				default:
					return WoundAction.Inherit;
			}
		}

		// Hold ground suppresses only wound-driven flight: the
		// ambient HP-depth flee roll at/below the deeper of the
		// wound threshold and the type's retreat depth (#122).
		// Ally-death, scout/leader and ordered-retreat flight
		// are not wound flight and are untouched.
		public static bool SuppressesWoundFlight(bool enabled,
			WoundResponseSetting setting, float hpFrac,
			float retreatHpFrac) =>
			enabled && setting == WoundResponseSetting.HoldGround &&
			!float.IsNaN(hpFrac) &&
			hpFrac < Math.Max(Threshold, retreatHpFrac);

		public static float WoundFleeChance(bool enabled,
			WoundResponseSetting setting, float hpFrac,
			float retreatHpFrac, float chance) =>
			SuppressesWoundFlight(enabled, setting, hpFrac, retreatHpFrac)
				? 0f : chance;

		// Live setting for a type: sparse per-type rows over the
		// all-types choice, first matching row wins (the pack
		// alarm rule convention). Unloaded rows compile to
		// nothing until their mod returns; negative vanilla ids
		// are loaded content and match.
		public static WoundResponseSetting SettingFor(int npcType)
		{
			var config =
				ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return WoundResponseSetting.Inherit;
			NPCDefinition def = new NPCDefinition(npcType);
			foreach (WoundResponseTypeRule rule in
				config.WoundResponseTypeRules)
			{
				if (rule != null && rule.Matches(def))
					return Resolve(rule.Setting,
						config.WoundResponseAll);
			}
			return Resolve(WoundResponseSetting.Inherit,
				config.WoundResponseAll);
		}

		public static bool Enabled =>
			ModContent.GetInstance<MoonlitNeighborsServerConfig>()
				?.WoundResponseEnabled ?? false;
	}
}
