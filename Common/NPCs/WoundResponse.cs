using System;
using MoonlitNeighbors.Common.Config;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace MoonlitNeighbors.Common.NPCs
{
	// Per-type injury response choice (#157). Inherit keeps the
	// designed behaviour (normal morale plus the existing wound
	// brace); Off suppresses the wound reaction for the type.
	public enum WoundResponseSetting
	{
		Inherit,
		Off,
		HoldGround,
		Flee,
		Berserk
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
		Berserk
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
		// - Flee and Berserk need a perceived target point: an
		//   unseen player is never steered toward or away from.
		//   Hold ground needs no target.
		// - One reaction per episode: episodeDone blocks repeats
		//   until healing re-arms (Rearmed).
		public static WoundAction Decide(bool enabled,
			WoundResponseSetting setting, float previousHpFrac,
			float hpFrac, bool episodeDone, bool mandatoryRetreat,
			bool leaderDied, bool perceivedTarget, bool safetyActive)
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
