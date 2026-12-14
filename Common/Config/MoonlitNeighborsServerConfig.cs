using System;
using System.ComponentModel;
using Terraria.ModLoader.Config;
using MoonlitNeighbors.Common.Features;
using Terraria;
using Terraria.ID;

namespace MoonlitNeighbors.Common.Config
{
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
