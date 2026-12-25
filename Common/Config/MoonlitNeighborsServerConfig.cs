using System;
using System.Collections.Generic;
using System.ComponentModel;
using Terraria.ModLoader.Config;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.Ledger;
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

	public enum OverrideTriState
	{
		Inherit,
		Enabled,
		Disabled
	}

	// One sparse per-type pack alarm rule (#125).
	public class PackAlarmTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState Enabled;

		[DefaultValue(Intelligence.Inherit)]
		public Intelligence MinTier = Intelligence.Inherit;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}

	// One sparse per-type wound response rule (#157). Inherit
	// follows the all-types choice; Off suppresses the wound
	// reaction for this type while the experiment is enabled.
	public class WoundResponseTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(WoundResponseSetting.Inherit)]
		public WoundResponseSetting Setting;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}

	// One sparse per-type mining-noise rule (#147). Inherit follows
	// the all-types choice; Disabled means this type never
	// investigates completed mining (it still hears other noise);
	// Enabled is the one-type exception when all-types is Disabled.
	public class MiningNoiseTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState Setting;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}

	// One sparse per-type siege door choice rule (#134).
	// Inherit follows the all-types choice; Prefer and Avoid
	// are the one-type exception in either direction.
	public class DoorChoiceTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(DoorChoiceSetting.Inherit)]
		public DoorChoiceSetting Setting;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}

	// One sparse per-type Blood Moon event approach-weight
	// rule (#133). Inherit follows the all-types choice;
	// Enabled replaces the ordinary phase weight with Weight
	// while the event is active; Disabled opts just this type
	// out of an all-types value. Neutral weight is 1.
	public class EventWeightTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState Setting;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float Weight = 1f;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}


	// One sparse per-type doorstep watch rule (#169). Inherit
	// follows the all-types choice; Disabled opts this type
	// out; Enabled is the one-type exception under an
	// all-types Disabled.
	public class DoorstepWatchTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState Setting;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}

	// One sparse per-type rabbit graze rule (#165). Inherit
	// follows the all-types choice; Disabled opts this type
	// out; Enabled is the one-type exception under an
	// all-types Disabled.
	public class RabbitGrazeTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState Setting;

		public bool Matches(NPCDefinition other) =>
			Npc != null && other != null && !Npc.IsUnloaded &&
			!other.IsUnloaded && Npc.Type == other.Type;
	}

	// One sparse per-type pet outing rule (#163). Inherit
	// follows the all-types choice; Disabled opts this
	// pet type out; Enabled is the one-type exception
	// under an all-types Disabled.
	public class PetOutingTypeRule
	{
		public ProjectileDefinition Projectile =
			new ProjectileDefinition();

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState Setting;

		public bool Matches(ProjectileDefinition other) =>
			Projectile != null && other != null &&
			!Projectile.IsUnloaded && !other.IsUnloaded &&
			Projectile.Type == other.Type;
	}

	// One sparse per-type numeric AI rule. Only flagged fields apply.
	public class NumericAiTypeRule
	{
		public NPCDefinition Npc = new NPCDefinition();

		[DefaultValue(false)]
		public bool OverrideHungerRatePer60Ticks;
		[Range(0f, 10f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float HungerRatePer60Ticks = 1f;

		[DefaultValue(false)]
		public bool OverridePreyPreferenceWeight;
		[Range(0f, 5f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float PreyPreferenceWeight = 1f;

		[DefaultValue(false)]
		public bool OverrideHomeRadiusTiles;
		[Range(0f, 200f)]
		[Increment(1f)]
		[Slider]
		[DefaultValue(32f)]
		public float HomeRadiusTiles = 32f;

		[DefaultValue(false)]
		public bool OverridePursuitTicks;
		[Range(0f, 3600f)]
		[Increment(10f)]
		[Slider]
		// Must match the built-in default (Perception.LostTrackTicks,
		// surfaced by NumericAiSettings.BuiltInDefault): with the
		// override off, Affinities uses LostTrackTicks (360), so a
		// 240 default here silently cut pursuit by a third the
		// moment a player enabled the override.
		[DefaultValue(360f)]
		public float PursuitTicks = 360f;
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

		[DefaultValue(true)]
		public bool RaidsEnabled;

		// What Calm does to a raid already running. Off (the
		// default, current behaviour): the raid finishes on its
		// own terms -- Calm only stops new schedules. On:
		// switching the level (or applying a Calm preset such
		// as Cozy builder) to Calm winds the active raid down
		// through the same forced-retreat path dawn uses: no
		// further waves, survivors pull back and despawn, the
		// raid ends. Deliberately NOT in the preset bundle,
		// like RaidsEnabled: applying a preset must not flip
		// the host's choice here either way.
		[DefaultValue(false)]
		public bool CalmEndsActiveRaid;

		// The reward-and-narration layer around probes/raids, as
		// one switch: coin payouts (raid base, defence bonus,
		// payout top-up, scout intercept) and the probe/raid
		// chat lines (telegraph, leader, retreat, town-held,
		// scout, dawn, forecast) together. Off leaves probe and
		// raid mechanics themselves untouched -- scheduling,
		// combat, ledger memory and counterplay still run, they
		// just pay nothing and say nothing. Default on.
		[DefaultValue(true)]
		public bool ProbeRaidRewardsNarrationEnabled;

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

		// Quiet gaps (#170): shared optional cooldown for
		// cosmetic ambient vignettes in one locality. Ship
		// disabled for 0.1.0; off preserves existing behaviour
		// exactly. Per-family Inherit/Off/On below overrides
		// this switch: Off never paces, On always paces.
		[DefaultValue(false)]
		public bool AmbientPacingEnabled;

		[DefaultValue(AmbientPacingSetting.Inherit)]
		public AmbientPacingSetting CritterPacing;

		[DefaultValue(AmbientPacingSetting.Inherit)]
		public AmbientPacingSetting DawnPacing;

		[Header("OptionalExperimental")]
		// ============================================================
		// OPTIONAL EXPERIMENTAL SYSTEMS — NOT CORE ENEMY AI
		// ============================================================
		// These systems (affinities, scent, mutual darkness, summon
		// sense, hollow hours, tribute, tower defence, hearing, idle
		// light seeking, ecology, presence watchers) are fully
		// reversible. EVERY SYSTEM HERE HAS ITS OWN KILL SWITCH.
		// Turning ALL of them off leaves the core game (director,
		// probes, raids, adaptation, faction memory) completely
		// intact. You lose nothing essential by disabling them.
		// ============================================================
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

		// Passive defence rewards: the ambient defence rating
		// (walls/traps near town) shrinking raid budgets,
		// raising raid payout, and paying the defence bonus
		// coin. This runs on every preset, tower defence or
		// not, so it needs its own off path. Off removes
		// those rewards whole; active tower defence
		// (beacons, barricades, mid-raid tribute) and the
		// rating scan itself are unchanged. Default on.
		// Not in the preset bundle (like FriendlyAIEnabled):
		// applying a preset must not silently re-enable a
		// kill switch the host turned off.
		[DefaultValue(true)]
		public bool PassiveDefenceRewardsEnabled;

		// Siege door choice (#134): whether an eligible raid
		// attacker prefers or avoids an already barricaded
		// door as its objective. Independently optional and
		// OFF by default: off (and Inherit) is identical to
		// current behaviour. On, Prefer biases the attacker
		// toward a validated barricade's approach and Avoid
		// never selects one; no tile is edited either way
		// and protection is never overridden. Not in the
		// preset bundle, like the passive rewards switch
		// above: a preset must not re-enable a kill switch.
		[DefaultValue(false)]
		public bool DoorChoiceEnabled;

		[DefaultValue(DoorChoiceSetting.Inherit)]
		public DoorChoiceSetting DoorChoiceAll;

		public List<DoorChoiceTypeRule> DoorChoiceTypeRules =
			new List<DoorChoiceTypeRule>();

		// Effective door choice for one creature type. The
		// global switch is the kill switch; a per-type rule
		// is the one-type exception over the all-types choice.
		public DoorChoiceSetting DoorChoiceFor(int npcType)
		{
			DoorChoiceSetting perType = DoorChoiceSetting.Inherit;
			if (DoorChoiceTypeRules != null)
			{
				foreach (DoorChoiceTypeRule rule in DoorChoiceTypeRules)
				{
					if (rule?.Npc == null || rule.Npc.IsUnloaded ||
						rule.Npc.Type != npcType)
						continue;
					perType = rule.Setting;
					break;
				}
			}
			return DoorChoice.Resolve(DoorChoiceEnabled,
				DoorChoiceAll, perType);
		}

		// Blood Moon event approach weight (#133): opt
		// specific creature types into an event response for
		// the voluntary stalk approach. Independently
		// optional and OFF by default: off (and Inherit at
		// every layer) is identical to current behaviour.
		// On, an explicit event value replaces the ordinary
		// phase weight whole while Main.bloodMoon is active
		// -- never multiplied with it -- and the ordinary
		// value returns the think the event ends, on reload
		// or on disable, because no state is held. Neutral
		// is 1; 0 opts a type out of the voluntary approach
		// during the event, 2 is the strongest response.
		// Spawning, door eligibility and raid scheduling are
		// untouched, and raid attackers keep the ordinary
		// weight. Not in the preset bundle, like the door
		// choice switch above: a preset must not re-enable a
		// kill switch.
		[DefaultValue(false)]
		public bool EventWeightEnabled;

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState EventWeightAll;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float EventWeightAllWeight = 1f;

		public List<EventWeightTypeRule> EventWeightTypeRules =
			new List<EventWeightTypeRule>();

		// Exact effective approach weight for one creature
		// type. ordinaryWeight is the daily-rhythm phase
		// value (#132); until that lands callers pass
		// EventWeight.Neutral. A per-type rule is the
		// one-type exception over the all-types default.
		public float EventWeightFor(int npcType, bool eventActive,
			float ordinaryWeight)
		{
			OverrideTriState perType = OverrideTriState.Inherit;
			float perTypeWeight = EventWeight.Neutral;
			if (EventWeightTypeRules != null)
			{
				foreach (EventWeightTypeRule rule in EventWeightTypeRules)
				{
					if (rule?.Npc == null || rule.Npc.IsUnloaded ||
						rule.Npc.Type != npcType)
						continue;
					perType = rule.Setting;
					perTypeWeight = rule.Weight;
					break;
				}
			}
			bool hasOverride = EventWeight.TryOverride(
				EventWeightAll, EventWeightAllWeight,
				perType, perTypeWeight, out float overrideWeight);
			return EventWeight.Effective(EventWeightEnabled,
				eventActive, ordinaryWeight, hasOverride,
				overrideWeight);
		}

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

		[DefaultValue(true)]
		public bool HearingEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float HearingStrength;

		// Mining noise (#147): successfully completed, server-
		// observed mining as its own hearing stimulus, coalesced
		// per coarse cell. Independently optional and OFF by
		// default: off is identical to current behaviour (tool
		// swings raise generic noise as before). On, tool-swing
		// noise is replaced by completed-break noise only, so
		// failed swings and placement stay quiet; gunfire and
		// melee swings are unchanged. HearingStrength scales the
		// investigation weight, as for every other noise.
		[DefaultValue(false)]
		public bool MiningNoiseEnabled;

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState MiningNoiseAll;

		public List<MiningNoiseTypeRule> MiningNoiseTypeRules =
			new List<MiningNoiseTypeRule>();

		// Whether this creature type may investigate completed
		// mining. The global switch is the kill switch; a per-type
		// Disabled opts one type out, a per-type Enabled is the
		// one-type exception under an all-types Disabled, and
		// Inherit follows the all-types choice (Inherit/Enabled
		// both allow, once the experiment itself is on).
		public bool AllowsMiningNoise(int npcType)
		{
			OverrideTriState perType = OverrideTriState.Inherit;
			if (MiningNoiseTypeRules != null)
			{
				foreach (MiningNoiseTypeRule rule in MiningNoiseTypeRules)
				{
					if (rule?.Npc == null || rule.Npc.IsUnloaded ||
						rule.Npc.Type != npcType)
						continue;
					perType = rule.Setting;
					break;
				}
			}
			return MiningNoise.Allows(MiningNoiseEnabled,
				MiningNoiseAll, perType);
		}
		// Idle light seeking (#149): a calm resident biases a
		// bounded idle step toward its affinity's preferred
		// light band, cached samples only. Server-owned, yields
		// to threat/territory/retreat, Calm level stands down,
		// Ecology off disables it. Off by default.
		[DefaultValue(false)]
		public bool IdleLightSeekingEnabled;

		// Idle light bias (#149): scales the bounded idle step.
		// 0 = vanilla (no bias), 1 = full profile bias. Default
		// 1 so enabling the switch above is sufficient; saved
		// configs keep whatever value they already hold.
		[Range(0f, 1f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float IdleLightBias;

		// Idle light interval (#149): ticks between sampled idle
		// steps per resident (staggered). Lower = more frequent,
		// higher = less overhead. Each step itself is capped
		// shorter than this interval's upper range.
		[Range(10, 300)]
		[Increment(5)]
		[DefaultValue(60)]
		public int IdleLightInterval;




		// Doorstep watch (#169): one safe, idle, housed town
		// NPC briefly faces a nearby grazing or passing
		// critter, then returns to normal activity. Facing
		// only: no movement, no door operations, housing,
		// path, shop, conversation and schedules untouched.
		// Shelter, local danger and player interaction
		// preempt; ShelterOnly and Vanilla are skipped;
		// Calm stands down. One watcher town-wide, capped
		// critter lookup, server-owned. Off by default;
		// off (and Inherit at every level) is vanilla.
		[DefaultValue(false)]
		public bool DoorstepWatchEnabled;

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState DoorstepWatchAll;

		public List<DoorstepWatchTypeRule> DoorstepWatchTypeRules =
			new List<DoorstepWatchTypeRule>();

		// Whether this town NPC type may doorstep-watch. The
		// global switch is the kill switch; see
		// DoorstepWatch.Allows for the layering.
		public bool AllowsDoorstepWatch(int npcType)
		{
			OverrideTriState perType = OverrideTriState.Inherit;
			if (DoorstepWatchTypeRules != null)
			{
				foreach (DoorstepWatchTypeRule rule in DoorstepWatchTypeRules)
				{
					if (rule?.Npc == null || rule.Npc.IsUnloaded ||
						rule.Npc.Type != npcType)
						continue;
					perType = rule.Setting;
					break;
				}
			}
			return DoorstepWatch.Allows(DoorstepWatchEnabled,
				DoorstepWatchAll, perType);
		}

		// Rabbit grazing (#165): an ordinary wild bunny on a
		// safe grass tile pauses for a brief nibble; the
		// patch cools down in transient memory only. Never
		// removes grass, changes tiles, creates items or
		// consumes crops; catchability untouched. Threat
		// preempts immediately through the critter-warning
		// response. Calm, Vanilla and WarningsOnly stand it
		// down. Server-owned. Off by default; off (and
		// Inherit at every level) is vanilla.
		[DefaultValue(false)]
		public bool RabbitGrazeEnabled;

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState RabbitGrazeAll;

		public List<RabbitGrazeTypeRule> RabbitGrazeTypeRules =
			new List<RabbitGrazeTypeRule>();

		// Whether this critter type may graze. The global
		// switch is the kill switch; see RabbitGraze.Allows
		// for the layering.
		public bool AllowsRabbitGraze(int npcType)
		{
			OverrideTriState perType = OverrideTriState.Inherit;
			if (RabbitGrazeTypeRules != null)
			{
				foreach (RabbitGrazeTypeRule rule in RabbitGrazeTypeRules)
				{
					if (rule?.Npc == null || rule.Npc.IsUnloaded ||
						rule.Npc.Type != npcType)
						continue;
					perType = rule.Setting;
					break;
				}
			}
			return RabbitGraze.Allows(RabbitGrazeEnabled,
				RabbitGrazeAll, perType);
		}

		// Pet outing (#163): one supported vanilla ground
		// vanity pet may investigate a nearby reachable
		// spot while its owner remains still and safe,
		// pause, then return. Movement, combat, mounting,
		// recall or teleport ends it immediately. Minions,
		// sentries, light pets and modded projectiles are
		// excluded; buff, damage, pickup, collision and
		// projectile count are untouched. Calm and the
		// Vanilla preset stand it down. Owner-side
		// cosmetic presentation. Off by default; off (and
		// Inherit at every level) is vanilla.
		[DefaultValue(false)]
		public bool PetOutingEnabled;

		[DefaultValue(OverrideTriState.Inherit)]
		public OverrideTriState PetOutingAll;

		public List<PetOutingTypeRule> PetOutingTypeRules =
			new List<PetOutingTypeRule>();

		// Whether this pet projectile type may go on an
		// outing. The global switch is the kill switch;
		// see PetOuting.Allows for the layering.
		public bool AllowsPetOuting(int projectileType)
		{
			OverrideTriState perType = OverrideTriState.Inherit;
			if (PetOutingTypeRules != null)
			{
				foreach (PetOutingTypeRule rule in PetOutingTypeRules)
				{
					if (rule?.Projectile == null ||
						rule.Projectile.IsUnloaded ||
						rule.Projectile.Type != projectileType)
						continue;
					perType = rule.Setting;
					break;
				}
			}
			return PetOuting.Allows(PetOutingEnabled,
				PetOutingAll, perType);
		}

		// Ecology track (#136): hunger and satiation on a spawned
		// creature. Hunger rises while a creature is alive and
		// unfed, feeding drops it, and a hungry creature reads food
		// scent more strongly. Tracking only: no damage, health,
		// drops or spawn changes. Default on.
		[DefaultValue(true)]
		public bool EcologyEnabled;

		[Range(0f, 2f)]
		[Increment(0.05f)]
		[Slider]
		[DefaultValue(1f)]
		public float EcologyStrength;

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

		public List<AiTypeRule> TypeRules = new List<AiTypeRule>();

		// Per-creature affinity overrides (#124). Sparse: a row
		// only replaces the axes it flags, the rest of the
		// creature's profile still comes from the global table.
		public List<AffinityTypeRule> AffinityTypeRules = new List<AffinityTypeRule>();

		[Header("CreatureSystems")]
		[DefaultValue(true)]
		public bool CowerEnabled;

		// Visible combat restraint: missed-charge recovery,
		// skirmisher breakaway, wound brace/lunge/exhaustion.
		[DefaultValue(true)]
		public bool CombatRestraintEnabled;

		// Stillness ambush (#186): a cunning ground creature
		// pauses visible against cover in cached darkness,
		// cues with a slight turn/step, then pursues
		// ordinarily. Light or an early hit breaks the
		// pose. Ships disabled; off is exactly vanilla.
		[DefaultValue(false)]
		public bool StillnessAmbushEnabled;

		// Wound response experiment (#157/#188): per-type injury
		// choice (Inherit / Off / Hold ground / Flee / Berserk /
		// Last stand / Exhausted)
		// on a downward HP-threshold crossing. Ships disabled;
		// disabled (and Inherit) preserves the existing wound
		// brace and normal morale exactly.
		[DefaultValue(false)]
		public bool WoundResponseEnabled;

		[DefaultValue(WoundResponseSetting.Inherit)]
		public WoundResponseSetting WoundResponseAll;

		public List<WoundResponseTypeRule> WoundResponseTypeRules =
			new List<WoundResponseTypeRule>();

		[DefaultValue(true)]
		public bool TerritoryEnabled;

		[DefaultValue(true)]
		public bool AppetiteEnabled;

		[DefaultValue(true)]
		public bool PreyPreferencesEnabled;

		[DefaultValue(false)]
		public bool WatcherLookAwayEnabled;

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

		[Header("PackAlarm")]
		[DefaultValue(true)]
		public bool PackAlarmEnabled;

		[DefaultValue(Intelligence.Instinct)]
		public Intelligence PackAlarmMinTier;

		[Range(60, 3600)]
		[Increment(30)]
		[Slider]
		[DefaultValue(600)]
		public int PackAlarmDuration;

		[Range(160, 2400)]
		[Increment(40)]
		[Slider]
		[DefaultValue(800)]
		public int PackAlarmRadius;

		[Range(0, 16)]
		[Increment(1)]
		[Slider]
		[DefaultValue(4)]
		public int PackAlarmMaxResponders;

		public List<PackAlarmTypeRule> PackAlarmTypeRules =
			new List<PackAlarmTypeRule>();

		[Header("DamageBalance")]
		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(100)]
		public int OutgoingPvEDamage;

		[DefaultValue(true)]
		public bool AllowPersonalOutgoingPvEDamage;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(50)]
		public int PersonalOutgoingPvEDamageMin;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(150)]
		public int PersonalOutgoingPvEDamageMax;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(100)]
		public int IncomingPvEDamage;

		[DefaultValue(true)]
		public bool AllowPersonalIncomingPvEDamage;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(50)]
		public int PersonalIncomingPvEDamageMin;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(150)]
		public int PersonalIncomingPvEDamageMax;

		public List<PreyGroupRule> PreyGroups =
			new List<PreyGroupRule>();

		public List<NumericAiTypeRule> NumericTypeRules =
			new List<NumericAiTypeRule>();

		// Watcher look-away experiment gate. Per-type opt-in can
		// layer over this later; the global switch is the kill
		// switch and defaults off.
		public bool AllowsLookAway(int npcType) =>
			WatcherLookAwayEnabled;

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
			if (!Enum.IsDefined(typeof(AmbientPacingSetting), CritterPacing))
				CritterPacing = AmbientPacingSetting.Inherit;
			if (!Enum.IsDefined(typeof(AmbientPacingSetting), DawnPacing))
				DawnPacing = AmbientPacingSetting.Inherit;
			if (!Enum.IsDefined(typeof(WoundResponseSetting),
					WoundResponseAll))
				WoundResponseAll = WoundResponseSetting.Inherit;
			if (!Enum.IsDefined(typeof(OverrideTriState),
					MiningNoiseAll))
				MiningNoiseAll = OverrideTriState.Inherit;
			if (!Enum.IsDefined(typeof(DoorChoiceSetting),
					DoorChoiceAll))
				DoorChoiceAll = DoorChoiceSetting.Inherit;
			if (!Enum.IsDefined(typeof(OverrideTriState),
					EventWeightAll))
				EventWeightAll = OverrideTriState.Inherit;

			if (!Enum.IsDefined(typeof(OverrideTriState),
					DoorstepWatchAll))
				DoorstepWatchAll = OverrideTriState.Inherit;
			if (!Enum.IsDefined(typeof(OverrideTriState),
					RabbitGrazeAll))
				RabbitGrazeAll = OverrideTriState.Inherit;
			if (!Enum.IsDefined(typeof(OverrideTriState),
					PetOutingAll))
				PetOutingAll = OverrideTriState.Inherit;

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
