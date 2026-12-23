using System;
using Terraria;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	// Player-facing hostile tactic choice (#73). Inherit means
	// "whatever the layer below says, ultimately the native
	// trait-derived tier". Vanilla is stronger than the lowest
	// tier: it bypasses every Moonlit addition for the type
	// (steering, panic, morale, perception), not just tactics.
	public enum HostileSetting
	{
		Inherit,
		Vanilla,
		Instinct,
		Cunning,
		Tactician
	}

	// Which rule layer supplied the winning rule. Session is a
	// per-player, per-world-visit overlay (#74/#77); it never
	// persists and never reaches other players' pressure.
	public enum PolicyLayer
	{
		None,
		Server,
		World,
		Session
	}

	public enum PolicySourceKind
	{
		Inherited,
		All,
		Group,
		Type
	}

	public enum PolicyClamp
	{
		None,
		Exempt,        // boss / friendly / town / critter: hands off
		Passive,       // passive attack style: nothing to steer
		AmbientOnlyCap, // unknown / unsupported: at most Instinct
		SlimeFamily,   // slime aiStyle or tiny body: at most Instinct
		CapabilityCap, // deliberate promotion beyond compatible traits
		PlayerCap,     // explicit player cap, applied after leader floor
		Protected      // segment / event / boss instance: no promotion
	}

	// Coarse creature group for group-level rules. Derived from
	// traits at read time (enum math only), never stored per
	// instance and never cached by type: instance eligibility
	// (segments, event flags) is not type-intrinsic (#73).
	public enum AiGroup
	{
		None,
		Flyer,
		Swimmer,
		Burrower,
		Ground,
		Humanoid,
		Caster,
		Ranged,
		Summoner
	}

	public struct EffectivePolicy
	{
		public Intelligence Tier;
		// True when Moonlit must not touch this NPC at all:
		// an explicit Vanilla rule, or a final safety exclusion.
		public bool Released;
		public HostileSetting Requested;
		public PolicyLayer Layer;
		public PolicySourceKind SourceKind;
		public PolicyClamp Clamp;
	}

	// One rule layer. Group settings are a fixed-size array
	// indexed by (int)AiGroup; type settings are a flat array
	// indexed by NPC type, rebuilt whole on Compile. Reads are
	// O(1) array indexing: no dictionaries, no LINQ, no strings,
	// no heap churn on the per-tick path.
	public sealed class PolicyLayerRules
	{
		// Vanilla NPC types can be negative in tModLoader
		// (NPCID.GreenSlime is -3): the table is indexed by
		// type - MinType so negative vanilla ids and positive
		// modded ids share one flat array, and no caller ever
		// indexes with a raw type.
		public const int MinType = -1024;

		public HostileSetting All = HostileSetting.Inherit;
		public readonly HostileSetting[] Groups =
			new HostileSetting[Enum.GetValues(typeof(AiGroup)).Length];
		private HostileSetting[] types = new HostileSetting[0];

		public int TypeCount => types.Length;
		// Exclusive upper bound of real type ids in the table.
		public int MaxTypeExclusive => types.Length + MinType;

		// Rebuild the type table. typeIds/settings are parallel
		// sparse lists from config or world data (#74); ids
		// outside the loaded content range are skipped, never
		// indexed blindly, so an orphaned rule for unloaded
		// content is simply inactive until it returns.
		public void Compile(int typeCapacity, int[] typeIds,
			HostileSetting[] settings)
		{
			var next = new HostileSetting[
				Math.Max(typeCapacity - MinType, 0)];
			if (typeIds != null && settings != null)
			{
				int n = Math.Min(typeIds.Length, settings.Length);
				for (int i = 0; i < n; i++)
				{
					int idx = typeIds[i] - MinType;
					if (idx < 0 || idx >= next.Length)
						continue;
					if (!Enum.IsDefined(typeof(HostileSetting), settings[i]))
						continue;
					next[idx] = settings[i];
				}
			}
			types = next;
		}

		public HostileSetting ForType(int type)
		{
			int idx = type - MinType;
			return idx >= 0 && idx < types.Length
				? types[idx] : HostileSetting.Inherit;
		}

		public void Clear()
		{
			All = HostileSetting.Inherit;
			Array.Clear(Groups, 0, Groups.Length);
			types = new HostileSetting[0];
		}
	}

	// The single resolver every hostile-tier consumer routes
	// through (#73). Precedence, highest first:
	//   final safety exclusions (exempt / passive)
	//   > Session layer > World layer > Server layer
	//   > within a layer: type > group > all > inherited (native)
	// Capability caps clamp deliberate promotions; the leader
	// floor is resolved before an explicit player cap, so the
	// cap is what wins but the floor is what is reported as the
	// pre-cap value's reason. Empty rules reproduce the native
	// behaviour exactly: TierFor with no rules set anywhere is
	// the pre-#73 result for every input.
	public static class AiPolicy
	{
		public static readonly PolicyLayerRules Server = new PolicyLayerRules();
		public static readonly PolicyLayerRules World = new PolicyLayerRules();
		public static readonly PolicyLayerRules Session = new PolicyLayerRules();

		// Bumped on every layer compile/clear. Per-NPC tier
		// caches compare against this instead of waiting out a
		// fixed tick window, so an accepted live change applies
		// at the next AI update (#73/#75).
		public static int Revision { get; private set; }

		// Atomic batches (#80) publish exactly one revision:
		// setters inside a batch only mark it dirty, and the
		// batch end bumps once on commit, or not at all when
		// the batch rolled back to its starting state.
		private static int revisionBatchDepth;
		private static bool revisionBatchDirty;

		public static void BumpRevision()
		{
			if (revisionBatchDepth > 0)
				revisionBatchDirty = true;
			else
				Revision++;
		}

		public static void BeginRevisionBatch() =>
			revisionBatchDepth++;

		public static void EndRevisionBatch(bool commit)
		{
			if (revisionBatchDepth > 0)
				revisionBatchDepth--;
			if (revisionBatchDepth == 0 && revisionBatchDirty)
			{
				revisionBatchDirty = false;
				if (commit)
					Revision++;
			}
		}

		public static AiGroup GroupFor(EnemyTraits traits)
		{
			if (traits.Attack == AttackStyle.Caster)
				return AiGroup.Caster;
			if (traits.Attack == AttackStyle.Summoner)
				return AiGroup.Summoner;
			if (traits.Attack == AttackStyle.Ranged)
				return AiGroup.Ranged;
			if (traits.Humanoid)
				return AiGroup.Humanoid;
			switch (traits.Movement)
			{
				case MovementFamily.Fly: return AiGroup.Flyer;
				case MovementFamily.Swim: return AiGroup.Swimmer;
				case MovementFamily.Burrow: return AiGroup.Burrower;
				case MovementFamily.Ground: return AiGroup.Ground;
				default: return AiGroup.None;
			}
		}

		public static Intelligence TierOfSetting(HostileSetting setting) =>
			setting switch
			{
				HostileSetting.Instinct => Intelligence.Instinct,
				HostileSetting.Cunning => Intelligence.Cunning,
				HostileSetting.Tactician => Intelligence.Tactician,
				_ => Intelligence.Dumb
			};

		// Highest tier a deliberate rule may promote this
		// creature to, given its observed traits. Native tiers
		// are never lowered by this cap; it only clamps rules.
		public static Intelligence CapabilityCap(NPC npc, EnemyTraits traits) =>
			CapabilityCap(npc.aiStyle, traits);

		public static Intelligence CapabilityCap(int aiStyle, EnemyTraits traits)
		{
			if (traits.Handling == Handling.AmbientOnly)
				return Intelligence.Instinct;
			if (aiStyle == 1 || traits.LifeMax < 40)
				return Intelligence.Instinct;
			return Intelligence.Tactician;
		}

		private static PolicyClamp CapReason(int aiStyle, EnemyTraits traits)
		{
			if (traits.Handling == Handling.AmbientOnly)
				return PolicyClamp.AmbientOnlyCap;
			if (aiStyle == 1 || traits.LifeMax < 40)
				return PolicyClamp.SlimeFamily;
			return PolicyClamp.CapabilityCap;
		}

		// Pure core: no NPC reference, so fixtures can drive it
		// with synthetic traits. nativeTier is the trait-derived
		// tier (Behaviour.NativeTierFor) computed by the caller.
		public static EffectivePolicy Resolve(int npcType, int aiStyle,
			EnemyTraits traits, Intelligence nativeTier, bool isLeader,
			HostileSetting playerCap)
		{
			var result = new EffectivePolicy
			{
				Tier = nativeTier,
				Requested = HostileSetting.Inherit,
				Layer = PolicyLayer.None,
				SourceKind = PolicySourceKind.Inherited,
				Clamp = PolicyClamp.None
			};

			// Final safety exclusions always win, over every
			// layer and over the leader floor.
			if (traits.Handling == Handling.Exempt)
			{
				result.Tier = Intelligence.Dumb;
				result.Released = true;
				result.Clamp = PolicyClamp.Exempt;
				return result;
			}
			if (traits.Attack == AttackStyle.Passive)
			{
				result.Tier = Intelligence.Dumb;
				result.Released = true;
				result.Clamp = PolicyClamp.Passive;
				return result;
			}

			// Layer walk: Session > World > Server; within a
			// layer, type > group > all.
			AiGroup group = GroupFor(traits);
			HostileSetting winning = HostileSetting.Inherit;
			PolicyLayer winLayer = PolicyLayer.None;
			PolicySourceKind winKind = PolicySourceKind.Inherited;
			if (!TryLayer(Session, PolicyLayer.Session, npcType, group,
					ref winning, ref winLayer, ref winKind) &&
				!TryLayer(World, PolicyLayer.World, npcType, group,
					ref winning, ref winLayer, ref winKind))
				TryLayer(Server, PolicyLayer.Server, npcType, group,
					ref winning, ref winLayer, ref winKind);

			result.Requested = winning;
			result.Layer = winLayer;
			result.SourceKind = winKind;

			if (winning == HostileSetting.Vanilla)
			{
				result.Tier = Intelligence.Dumb;
				result.Released = true;
				return result;
			}

			bool deliberate = winning != HostileSetting.Inherit;
			if (deliberate)
				result.Tier = TierOfSetting(winning);

			// Leader floor, before the player cap: same
			// eligibility the old EnsureTier floor used.
			if (isLeader && result.Tier < Intelligence.Cunning &&
				(traits.Handling == Handling.MayFlee ||
				 traits.Handling == Handling.Steerable) &&
				!traits.IsSegment && !traits.IsEventEnemy &&
				aiStyle != 1 && traits.LifeMax >= 40)
				result.Tier = Intelligence.Cunning;

			// Segment, event and boss instances are protected
			// (#73): a deliberate rule may demote or release
			// them, but never promote them above their native
			// tier. The AmbientOnly capability cap alone would
			// still lift a native-Dumb segment to Instinct, and
			// steering a worm segment or event prop fights the
			// encounter script. Instance flags are read from
			// traits per call, never cached by type.
			if ((traits.IsSegment || traits.IsEventEnemy ||
					traits.IsBoss) && result.Tier > nativeTier)
			{
				result.Tier = nativeTier;
				result.Clamp = PolicyClamp.Protected;
			}

			// Capability cap clamps deliberate promotions (and
			// a floor that would exceed what the body supports).
			Intelligence cap = CapabilityCap(aiStyle, traits);
			if (result.Tier > cap && (deliberate || isLeader))
			{
				result.Tier = cap;
				result.Clamp = CapReason(aiStyle, traits);
			}

			// Explicit player cap last: it is the final word
			// after the floor, per the #73 ordering.
			if (playerCap != HostileSetting.Inherit &&
				playerCap != HostileSetting.Vanilla)
			{
				Intelligence capTier = TierOfSetting(playerCap);
				if (result.Tier > capTier)
				{
					result.Tier = capTier;
					result.Clamp = PolicyClamp.PlayerCap;
				}
			}
			else if (playerCap == HostileSetting.Vanilla)
			{
				result.Tier = Intelligence.Dumb;
				result.Released = true;
				result.Clamp = PolicyClamp.PlayerCap;
			}
			return result;
		}

		private static bool TryLayer(PolicyLayerRules rules, PolicyLayer layer,
			int npcType, AiGroup group, ref HostileSetting winning,
			ref PolicyLayer winLayer, ref PolicySourceKind winKind)
		{
			HostileSetting byType = rules.ForType(npcType);
			if (byType != HostileSetting.Inherit)
			{
				winning = byType; winLayer = layer;
				winKind = PolicySourceKind.Type;
				return true;
			}
			HostileSetting byGroup = rules.Groups[(int)group];
			if (byGroup != HostileSetting.Inherit)
			{
				winning = byGroup; winLayer = layer;
				winKind = PolicySourceKind.Group;
				return true;
			}
			if (rules.All != HostileSetting.Inherit)
			{
				winning = rules.All; winLayer = layer;
				winKind = PolicySourceKind.All;
				return true;
			}
			return false;
		}

		public static EffectivePolicy Resolve(NPC npc, EnemyTraits traits,
			bool isLeader, HostileSetting playerCap) =>
			Resolve(npc.type, npc.aiStyle, traits,
				Behaviour.NativeTierFor(npc, traits), isLeader, playerCap);

		// Convenience for the existing direct TierFor call sites
		// (affinities, scent, sauce, skirmishes, far pressure):
		// same policy, no leader context, no player cap.
		public static EffectivePolicy Resolve(NPC npc, EnemyTraits traits) =>
			Resolve(npc, traits, false, HostileSetting.Inherit);

		// Type-level Vanilla check for recruitment pools (#75),
		// where no NPC instance exists yet to classify: true
		// when the winning type rule, or the winning All rule in
		// the highest layer that sets either, is Vanilla. Group
		// rules need traits and are deliberately not guessed
		// here; a group-Vanilla type is still released the
		// moment it spawns, it is just not pre-filtered.
		public static bool TypeSetToVanilla(int npcType)
		{
			if (LayerDecides(Session, npcType))
				return LayerVanillaValue(Session, npcType);
			if (LayerDecides(World, npcType))
				return LayerVanillaValue(World, npcType);
			if (LayerDecides(Server, npcType))
				return LayerVanillaValue(Server, npcType);
			return false;
		}

		private static bool LayerDecides(PolicyLayerRules rules, int npcType) =>
			rules.ForType(npcType) != HostileSetting.Inherit ||
			rules.All != HostileSetting.Inherit;

		private static bool LayerVanillaValue(PolicyLayerRules rules, int npcType)
		{
			HostileSetting byType = rules.ForType(npcType);
			if (byType != HostileSetting.Inherit)
				return byType == HostileSetting.Vanilla;
			return rules.All == HostileSetting.Vanilla;
		}
	}
}
