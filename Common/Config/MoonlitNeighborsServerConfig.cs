using System;
using System.Collections.Generic;
using Terraria.ModLoader.Config;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;

namespace MoonlitNeighbors.Common.Config
{
	// One sparse per-type AI rule for the native settings path
	// (#74). Resetting the setting to Inherit removes the type
	// from the effective policy without deleting the row.
	public class AiTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(HostileSetting.Inherit)]
		public HostileSetting Setting;
	}

	// One sparse per-type affinity override (#124): only the axes
	// whose Override flag is set replace the faction/trait profile
	// for this creature type. Clearing every flag (or removing
	// the row) returns the creature to the global table.
	public class AffinityTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(false)]
		public bool OverrideLight;
		[Range(-1f, 1f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(0f)]
		public float Light;

		[DefaultValue(false)]
		public bool OverrideWater;
		[Range(-1f, 1f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(0f)]
		public float Water;

		[DefaultValue(false)]
		public bool OverrideLava;
		[Range(-1f, 1f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(0f)]
		public float Lava;

		[DefaultValue(false)]
		public bool OverrideHoney;
		[Range(-1f, 1f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(0f)]
		public float Honey;
	}

	public class NumericAiTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(false)]
		public bool OverrideHungerRatePer60Ticks;
		[Range(0f, 10f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float HungerRatePer60Ticks;

		[DefaultValue(false)]
		public bool OverridePreyPreferenceWeight;
		[Range(0f, 5f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float PreyPreferenceWeight;

		[DefaultValue(false)]
		public bool OverrideHomeRadiusTiles;
		[Range(0f, 200f)]
		[Increment(1f)]
		[Slider]
		[DefaultValue(32f)]
		public float HomeRadiusTiles;

		[DefaultValue(false)]
		public bool OverridePursuitTicks;
		[Range(0, 3600)]
		[DefaultValue(360)]
		public int PursuitTicks = 360;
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

		// ---- Optional experimental: not experiments (#58). Default on.
		// Each system has its own kill switch. Turning every
		// switch in this section off leaves the core director /
		// raid / adaptation / faction-memory game intact.

		[Header("TownReactions")]
		// Everyday cues, not experiments (#58). Default on.
		[DefaultValue(true)]
		public bool CritterWarningsEnabled;

		// Territorial predators (#129): wild predators claim a home
		// range and stop a chase at its edge. Default on.
		[DefaultValue(true)]
		public bool TerritoryEnabled;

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

		// Issue #127: light taste, tuned on its two uses
		// independently. Both default to 1, which is exactly the
		// old single-taste behaviour. Detection strength scales
		// only the profile bend on perception range (mutual
		// darkness base sight still applies at 0); avoidance
		// strength scales only the light steering in
		// affinities (other tastes still apply at 0).
		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float LightDetectionStrength;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float LightAvoidanceStrength;

		// #[149] Let idle residents seek preferred light using only cached samples.
		// When enabled, calm NPCs with a light affinity bias their idle step
		// toward their preferred light band using only already-cached LightAt
		// samples — no new light sampling is performed. Server-owned; disabled
		// by default to preserve exact vanilla behavior.
		[DefaultValue(false)]
		public bool IdleLightSeekingEnabled;

		// #[149] light taste bias for idle stepping. Scales how strongly an
		// NPC's affinity profile moves it toward/away from its preferred light
		// band when idle. 0 = vanilla (no bias), 1 = full profile bias.
		[Range(0f, 1f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(0f)]
		public float IdleLightBias;

		// #[149] idle light step interval. How often (in ticks) an idle NPC
		// may re-evaluate its preferred light bias. Lower = more frequent
		// bias checks, higher = less overhead.
		[Range(10, 300)]
		[Increment(5)]
		[DefaultValue(60)]
		public int IdleLightInterval;

		// Default on.
		[DefaultValue(true)]
		public bool ScentEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float ScentStrength;

		// Hearing (#130): nearby loud actions draw a coarse
		// investigation. An enemy that has not perceived the
		// player walks to the neighbourhood of the noise and stops;
		// it learns nothing exact. Default on.
		[DefaultValue(true)]
		public bool HearingEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float HearingStrength;

		// Presence watchers (#55): rare ambient enemies that watch
		// and withdraw, and report a little if they get away.
		// Default on; frequency 0 is off in practice.
		[DefaultValue(true)]
		public bool PresenceEnabled;

		[DefaultValue(false)]
		public bool LookAwayEnabled;

		public List<NPCDefinition> LookAwayOff = new List<NPCDefinition>();

		// Issue #157: wound response.
		// Master toggle: when false, all creatures use Inherit (normal morale).
		// When true, per-type WoundResponse choices apply.
		[DefaultValue(false)]
		public bool WoundResponseEnabled;

		// Per-type wound response choices. When a type is not listed,
		// Inherit is used (preserving existing behaviour).
		public List<WoundResponseTypeRule> TypeWoundResponseRules = new List<WoundResponseTypeRule>();

		internal bool AllowsLookAway(int type)
		{
			if (!LookAwayEnabled) return false;
			if (LookAwayOff != null)
				foreach (var excluded in LookAwayOff)
					if (excluded != null && excluded.Type == type) return false;
			return true;
		}

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float PresenceFrequency;

		// Brief, witnessed squad-loss reaction; opt-in and steer-only.
		[DefaultValue(false)]
		public bool CowerEnabled;

		[DefaultValue(false)]
		public bool AppetiteEnabled;

		[DefaultValue(false)]
		public bool PreyPreferencesEnabled;

		public List<PreyGroupRule> PreyGroups = new List<PreyGroupRule>();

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

		public List<AiTypeRule> TypeRules = new List<AiTypeRule>();

		// Per-creature affinity overrides (#124). Sparse: a row
		// only replaces the axes it flags, the rest of the
		// creature's profile still comes from the global table.
		public List<AffinityTypeRule> AffinityTypeRules = new List<AffinityTypeRule>();

		// Sparse numeric per-type defaults. Individual fields
		// inherit independently; zero is a valid explicit value.
		public List<NumericAiTypeRule> NumericTypeRules = new List<NumericAiTypeRule>();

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

			// AI defaults refresh after validation (#74): every
			// early return below (client sync mirror, preset
			// apply) must still leave the resolver compiled from
			// the values that just landed, or clients and preset
			// swaps would run on a stale revision.
			AiSettingsSystem.RefreshServer();
			// Per-creature affinity overrides (#124) compile on
			// the same pass, including the client-sync return
			// below: a synced table must never run stale.
			Affinities.RefreshOverrides();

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
	}

	public enum MoonlitNeighborsLevel
	{
		Calm,
		Stirring,
		Frenzy,
		FullMoon
	}
}
