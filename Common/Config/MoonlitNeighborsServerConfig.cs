using System;
using System.Collections.Generic;
using System.ComponentModel;
using Terraria.ModLoader.Config;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;

namespace MoonlitNeighbors.Common.Config
{
	// One sparse per-field numeric override for the native
	// settings path (#114). Unset (Inherit) means the field
	// falls through to the next layer; 0 is a real value.
	public class NumericTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		public NumericField Field;

		[DefaultValue(-1f)]
		public float Value = -1f;

		// Explicit unset marker: anything unset, non-finite, or
		// negative never compiles into an override (#114).
		public bool HasValue => Value >= 0f &&
			!float.IsNaN(Value) && !float.IsInfinity(Value);
	}

	// One sparse per-type AI rule for the native settings path
	// (#74). Resetting the setting to Inherit removes the type
	// from the effective policy without deleting the row.
	public class AiTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(HostileSetting.Inherit)]
		public HostileSetting Setting;
	}

	// World rules. The host sets these; clients inherit them.
	// Scope, tightened for testers: the core mod is enemy AI --
	// director, probes, raids, adaptation, faction memory -- and
	// that is all the first sections contain. Everything that is
	// not enemy AI (affinities, scent, mutual darkness, summon
	// sense, town/critter life, hollow hours, tribute, tower
	// defence, forecast) lives under Optional Experimental with
	// its own kill switch, so a tester who only wants the enemy
	// AI overhaul can turn the rest off in one pass and still
	// get the whole core game.
	// Defaults: experimental systems default ON (they are built
	// and rig-tested, just not the core promise), except tower
	// defence, which defaults OFF because it touches doors.
	// Preset knobs are real fields here, not hidden state
	// (issue #41): applying a preset writes them, manual tweaks
	// show in the menu and flip the preset name to Custom.
	public class MoonlitNeighborsServerConfig : ModConfig
	{
		public override ConfigScope Mode => ConfigScope.ServerSide;

		// ---- Core: enemy AI / director / ledger ----

		[Header("Director")]
		[DefaultValue(MoonlitNeighborsLevel.Stirring)]
		public MoonlitNeighborsLevel Level;

		[DefaultValue(true)]
		public bool ProbesEnabled;

		[Header("PresetKnobs")]
		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float RaidBudgetMultiplier;

		[Range(0f, 2.5f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float AdaptationSpeed;

		[Range(0f, 2.5f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float AttentionGainMultiplier;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float FleeChanceMultiplier;

		// ---- Optional experimental: not enemy AI ----
		// Each system has its own kill switch. Turning every
		// switch in this section off leaves the core director /
		// raid / adaptation / faction-memory game intact.

		[Header("TownReactions")]
		// Everyday cues, not experiments (#58). Default on.
		[DefaultValue(true)]
		public bool CritterWarningsEnabled;

		// Default on.
		[DefaultValue(true)]
		public bool ForecastEnabled;

		// Kill switch for friendly/town NPC steering (SPEC: every
		// system has one). Default on.
		[DefaultValue(true)]
		public bool FriendlyAIEnabled;

		[Header("OptionalExperimental")]
		// Combat/world experiments, individually reversible.
		// Kill switch for summon/minion sense (threat priority,
		// intercept lean, guard return). Steer-only, no stats.
		// Default on.
		[DefaultValue(true)]
		public bool SummonSenseEnabled;

		// Default on.
		[DefaultValue(true)]
		public bool HollowHoursEnabled;

		// Default on.
		[DefaultValue(true)]
		public bool TributeEnabled;

		// Default OFF: active defence touches doors, so it is
		// opt-in (the Hold the Town preset turns it on).
		[DefaultValue(false)]
		public bool TowerDefenceEnabled;

		// Default on.
		[DefaultValue(true)]
		public bool AffinitiesEnabled;

		// Default on.
		[DefaultValue(true)]
		public bool MutualDarknessEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float AffinityStrength;

		// Default on.
		[DefaultValue(true)]
		public bool ScentEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float ScentStrength;

		// Presence watchers (#55): rare ambient enemies that watch
		// and withdraw, and report a little if they get away.
		// Default on; frequency 0 is off in practice.
		[DefaultValue(true)]
		public bool PresenceEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float PresenceFrequency;

		// ---- Creature AI defaults (#74) ----
		// Installation defaults for the #73 policy layers. World
		// rules and session rules layer over these; presets never
		// touch this section and this section never rewrites a
		// preset. Summon sense stays its own switch above:
		// minions are projectiles, not NPCs, and are never mapped
		// through NPCDefinition.

		[Header("AiDefaults")]
		[DefaultValue(HostileSetting.Inherit)]
		public HostileSetting HostileAll;

		[DefaultValue(TownSetting.Inherit)]
		public TownSetting TownAll;

		[DefaultValue(CritterSetting.Inherit)]
		public CritterSetting CritterAll;

		// Sparse numeric overrides (#114). Off by default: with
		// it off every numeric resolve returns the built-in
		// default, exactly as before. -1 on each All field is
		// unset; 0 is a permitted value where the field allows.
		[DefaultValue(false)]
		public bool NumericRulesEnabled;

		[DefaultValue(-1f)]
		public float HungerRateAll = -1f;

		[DefaultValue(-1f)]
		public float PreyPreferenceWeightAll = -1f;

		[DefaultValue(-1f)]
		public float HomeRadiusAll = -1f;

		public List<NumericTypeRule> NumericTypeRules = new List<NumericTypeRule>();

		public List<AiTypeRule> TypeRules = new List<AiTypeRule>();

		// UI entry for presets: picking one applies its bundle.
		[Header("Preset")]
		[DefaultValue(MoonlitNeighborsPreset.Vanilla)]
		public MoonlitNeighborsPreset Preset;

		public override void OnChanged()
		{
			// Invalid enums from a hand-edited config file reset
			// to safe defaults instead of poisoning systems (#42).
			if (!Enum.IsDefined(typeof(MoonlitNeighborsLevel), Level))
				Level = MoonlitNeighborsLevel.Stirring;
			if (!Enum.IsDefined(typeof(MoonlitNeighborsPreset), Preset))
				Preset = MoonlitNeighborsPreset.Vanilla;
			if (!Enum.IsDefined(typeof(HostileSetting), HostileAll))
				HostileAll = HostileSetting.Inherit;
			if (!Enum.IsDefined(typeof(TownSetting), TownAll))
				TownAll = TownSetting.Inherit;
			if (!Enum.IsDefined(typeof(CritterSetting), CritterAll))
				CritterAll = CritterSetting.Inherit;
			// Hand-edited numeric defaults reset to unset, never
			// clamped into play as a mysterious 0 (#114).
			HungerRateAll = NumericDefaultOrUnset(HungerRateAll,
				NumericField.HungerRate);
			PreyPreferenceWeightAll = NumericDefaultOrUnset(
				PreyPreferenceWeightAll, NumericField.PreyPreferenceWeight);
			HomeRadiusAll = NumericDefaultOrUnset(HomeRadiusAll,
				NumericField.HomeRadiusTiles);

			// AI defaults refresh after validation (#74): every
			// early return below (client sync mirror, preset
			// apply) must still leave the resolver compiled from
			// the values that just landed, or clients and preset
			// swaps would run on a stale revision.
			AiSettingsSystem.RefreshServer();

			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				// Server-synced config landed: mirror knobs/name.
				Presets.SyncCurrentFromConfig(Presets.Detect());
				return;
			}
			if (Preset != Presets.CurrentPreset)
			{
				Presets.Apply(Preset);
				return;
			}
			// Manual tweak: name stops matching, knobs stay as
			// set (they are visible fields now), clients sync.
			Presets.SyncCurrentFromConfig(Presets.Detect());
			Preset = Presets.CurrentPreset;
			if (Main.netMode == NetmodeID.Server)
				PresetSystem.Broadcast();
		}

		private static float NumericDefaultOrUnset(float value,
			NumericField field) =>
			value >= 0f && AiNumeric.TryClamp(field, value, out float v)
				? v : -1f;
	}

	public enum MoonlitNeighborsLevel
	{
		Calm,
		Stirring,
		Frenzy,
		FullMoon
	}
}
