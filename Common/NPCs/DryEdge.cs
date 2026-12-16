using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.NPCs
{
	// Dry-edge hesitation choice (#146). Inherit follows the
	// global switch; Hesitate opts this creature (or every
	// creature, at the All level) in even when the global
	// switch is off; Off/Vanilla opts out even when the global
	// switch is on. Default everywhere is Inherit, and the
	// global switch defaults off, so a fresh world behaves
	// exactly as before this system existed.
	public enum DryEdgeSetting
	{
		Inherit,
		Off,
		Hesitate
	}

	// Effective dry-edge settings, layered exactly like the
	// friendly policy (#76): Session > World > Server, per-type
	// above All. The All-level values live here; per-type rules
	// resolve through compiled flat tables owned by
	// AiSettingsSystem. Reads are O(1) array indexing.
	public static class DryEdgePolicy
	{
		public static DryEdgeSetting ServerAll = DryEdgeSetting.Inherit;
		public static DryEdgeSetting WorldAll = DryEdgeSetting.Inherit;
		public static DryEdgeSetting SessionAll = DryEdgeSetting.Inherit;

		private static int[] serverTypes = new int[0];
		private static int[] worldTypes = new int[0];
		private static int[] sessionTypes = new int[0];

		private static int At(int[] table, int type)
		{
			int idx = type - PolicyLayerRules.MinType;
			return idx >= 0 && idx < table.Length ? table[idx] : 0;
		}

		private static int[] Build(int capacity, int[] typeIds, int[] settings)
		{
			var next = new int[Math.Max(capacity - PolicyLayerRules.MinType, 0)];
			if (typeIds != null && settings != null)
			{
				int n = Math.Min(typeIds.Length, settings.Length);
				for (int i = 0; i < n; i++)
				{
					int idx = typeIds[i] - PolicyLayerRules.MinType;
					if (idx >= 0 && idx < next.Length)
						next[idx] = settings[i];
				}
			}
			return next;
		}

		public static void Compile(int layer, int capacity,
			int[] typeIds, int[] settings)
		{
			int[] built = Build(capacity, typeIds, settings);
			if (layer == 0) serverTypes = built;
			else if (layer == 1) worldTypes = built;
			else sessionTypes = built;
		}

		public static DryEdgeSetting TypeRule(int layer, int type) =>
			(DryEdgeSetting)At(layer == 0 ? serverTypes
				: layer == 1 ? worldTypes : sessionTypes, type);

		// Winning per-type rule across layers, Inherit if none.
		public static DryEdgeSetting PerTypeFor(int type)
		{
			DryEdgeSetting per = TypeRule(2, type);
			if (per == DryEdgeSetting.Inherit)
				per = TypeRule(1, type);
			if (per == DryEdgeSetting.Inherit)
				per = TypeRule(0, type);
			return per;
		}

		public static DryEdgeSetting EffectiveFor(int type)
		{
			DryEdgeSetting per = PerTypeFor(type);
			if (per != DryEdgeSetting.Inherit)
				return per;
			if (SessionAll != DryEdgeSetting.Inherit)
				return SessionAll;
			if (WorldAll != DryEdgeSetting.Inherit)
				return WorldAll;
			if (ServerAll != DryEdgeSetting.Inherit)
				return ServerAll;
			return DryEdgeSetting.Inherit;
		}

		// Pure resolution from an already-resolved setting, so
		// fixtures can drive it without a config instance.
		public static bool IsEnabled(DryEdgeSetting effective,
			bool globalEnabled)
		{
			if (effective == DryEdgeSetting.Hesitate)
				return true;
			if (effective == DryEdgeSetting.Off)
				return false;
			return globalEnabled;
		}

		public static bool IsEnabledFor(int type)
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			return IsEnabled(EffectiveFor(type),
				config != null && config.DryEdgeEnabled);
		}

		public static void ClearSession()
		{
			SessionAll = DryEdgeSetting.Inherit;
			sessionTypes = new int[0];
		}

		public static void ClearWorld()
		{
			WorldAll = DryEdgeSetting.Inherit;
			worldTypes = new int[0];
		}
	}

	// What the next movement edge holds, classified from one
	// sampled column on a think tick. Nothing here searches
	// paths or scans areas: one column, a bounded depth count.
	public enum DryEdgeKind
	{
		Dry,
		Shallow,
		Deep,
		Honey,
		Lava,
		Other
	}

	// Pure decision core for #146. No NPC or tile references:
	// the live sampler gathers primitives, fixtures replay
	// the same calls with synthetic values.
	public static class DryEdgeLogic
	{
		// Bounded hesitation, ticks. The config slider writes
		// through ClampDuration, so a hand-edited config can
		// never produce an unbounded pause (#114-#116 numeric
		// knobs follow the same pattern elsewhere).
		public const int MinHesitationTicks = 10;
		public const int MaxHesitationTicks = 180;
		public const int DefaultHesitationTicks = 60;

		// A hit this recent, or a speed this high, reads as
		// forced knockback rather than ordinary pursuit: the
		// creature was pushed, it did not choose the edge.
		public const int KnockbackTicks = 30;
		public const float KnockbackSpeed = 8f;

		public static int ClampDuration(int ticks) =>
			Math.Min(MaxHesitationTicks,
				Math.Max(MinHesitationTicks, ticks));

		// liquidType is a Terraria.ID.LiquidID value (short
		// constants, as Tile.LiquidType returns int), amount
		// the tile liquid amount (0-255), depth the count of
		// consecutive liquid tiles at or below the feet tile.
		public static DryEdgeKind Classify(int liquidType,
			byte amount, int depthTiles)
		{
			if (amount == 0)
				return DryEdgeKind.Dry;
			if (liquidType == LiquidID.Lava)
				return DryEdgeKind.Lava;
			if (liquidType == LiquidID.Honey)
				return DryEdgeKind.Honey;
			if (liquidType != LiquidID.Water)
				return DryEdgeKind.Other;
			// Deep: at least two tiles of reasonably full
			// water. One tile, or a thin skim, is shallow
			// ground a walker crosses without comment.
			return depthTiles >= 2 && amount >= 128
				? DryEdgeKind.Deep : DryEdgeKind.Shallow;
		}

		public static bool RecentKnockback(int ticksSinceHit,
			float horizontalSpeed) =>
			ticksSinceHit < KnockbackTicks ||
			horizontalSpeed > KnockbackSpeed;

		// Grounded hostiles only. Aquatic, flying, burrowing
		// and unknown movement, bosses, friendlies, town
		// NPCs, critters, segments and event enemies are
		// bypassed before any tile is sampled.
		public static bool Eligible(EnemyTraits traits) =>
			traits.Movement == MovementFamily.Ground &&
			traits.Handling != Handling.Exempt &&
			traits.Attack != AttackStyle.Passive &&
			!traits.IsBoss && !traits.IsFriendly && !traits.IsTown &&
			!traits.IsCritter && !traits.IsSegment &&
			!traits.IsEventEnemy;

		// The whole gate in one pure call. enabled already
		// folds in the policy layers; released is the #73
		// Vanilla release, calm is the Calm level, immersed
		// is wet/honeyWet/lavaWet right now, knockback is
		// RecentKnockback's answer.
		public static bool ShouldHesitate(EnemyTraits traits,
			bool enabled, bool released, bool calm, bool immersed,
			bool knockback, DryEdgeKind edge)
		{
			if (!enabled || released || calm || immersed || knockback)
				return false;
			if (!Eligible(traits))
				return false;
			return edge == DryEdgeKind.Deep;
		}

		// Bounded lifecycle: active strictly before the
		// expiry tick, released at it. Release conditions
		// (immersed, knockback, disable, release) are checked
		// by the caller every tick and clear immediately.
		public static int ExpiryTick(int now, int durationTicks) =>
			now + ClampDuration(durationTicks);

		public static bool IsHesitating(int now, int expiryTick) =>
			expiryTick > 0 && now < expiryTick;
	}

	// Server-authoritative per-NPC hesitation state (#146).
	// Steer, don't drive: no AI replacement, no npc.ai[]
	// writes. On think ticks (staggered, 15 per NPC) it
	// samples only the next movement edge; while hesitating
	// it damps the horizontal component aimed at the water,
	// the same post-AI damp shape perception uses. The state
	// is owned here and cleared on disable, release,
	// immersion, knockback, slot reuse and world exit.
	public class DryEdgeGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private int hesitateUntilTick;
		private int hesitateDir;
		private int hesitateDurationTicks;
		private int hesitateCooldownUntilTick;
		private int lastHitTick = -100000;

		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??= ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		internal bool IsHesitating =>
			DryEdgeLogic.IsHesitating(
				(int)Main.GameUpdateCount, hesitateUntilTick);

		internal void BeginHesitation(int dir, int durationTicks)
		{
			hesitateDurationTicks =
				DryEdgeLogic.ClampDuration(durationTicks);
			hesitateDir = Math.Sign(dir);
			hesitateUntilTick = DryEdgeLogic.ExpiryTick(
				(int)Main.GameUpdateCount, durationTicks);
		}

		internal void ClearHesitation()
		{
			hesitateUntilTick = 0;
			hesitateDir = 0;
			hesitateDurationTicks = 0;
		}

		private void ResetState()
		{
			ClearHesitation();
			hesitateCooldownUntilTick = 0;
			lastHitTick = -100000;
		}

		// Slot reuse must never inherit hesitation state.
		public override void SetDefaults(NPC npc) => ResetState();
		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		public override void OnHitByItem(NPC npc, Player player, Item item,
			NPC.HitInfo hit, int damageDone)
		{
			if (damageDone > 0)
				lastHitTick = (int)Main.GameUpdateCount;
		}

		public override void OnHitByProjectile(NPC npc, Projectile projectile,
			NPC.HitInfo hit, int damageDone)
		{
			if (damageDone > 0)
				lastHitTick = (int)Main.GameUpdateCount;
		}

		private bool Immersed(NPC npc) =>
			npc.wet || npc.honeyWet || npc.lavaWet;

		private bool KnockedBack(NPC npc) =>
			DryEdgeLogic.RecentKnockback(
				(int)Main.GameUpdateCount - lastHitTick,
				Math.Abs(npc.velocity.X));

		// Policy + eligibility for this live NPC, or null when
		// dry edge must not touch it at all.
		private bool LiveEnabled(NPC npc, bool alreadyEnabled,
			out MoonlitNeighborsServerConfig config)
		{
			config = Config;
			if (config == null ||
				config.Level == MoonlitNeighborsLevel.Calm)
				return false;
			if (!alreadyEnabled &&
				!DryEdgePolicy.IsEnabledFor(npc.type))
				return false;
			return true;
		}

		public override void PostAI(NPC npc)
		{
			// Server owns decisions; clients see synced velocity.
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			bool immersed = Immersed(npc);
			bool knockedBack = KnockedBack(npc);

			// Natural expiry arms an equal-length cooldown:
			// without it a creature still facing deep water at
			// release would re-hesitate on the next think tick
			// forever and never cross. Early clears (immersion,
			// knockback, disable) deliberately do not arm it.
			if (hesitateUntilTick > 0 && now >= hesitateUntilTick)
			{
				hesitateCooldownUntilTick =
					hesitateUntilTick + hesitateDurationTicks;
				ClearHesitation();
			}

			if (IsHesitating)
			{
				// Bounded hesitation, checked every tick so
				// disable, release, immersion and knockback
				// release immediately to existing behaviour.
				bool stillEnabled = LiveEnabled(npc, true, out _) &&
					DryEdgePolicy.IsEnabledFor(npc.type) &&
					!AiPolicy.Resolve(npc,
						TraitClassifier.Classify(npc)).Released;
				if (immersed || knockedBack || !stillEnabled ||
					!npc.active)
				{
					ClearHesitation();
					return;
				}
				// Damp only the component aimed at the water;
				// gravity, jumps and our own steering stand.
				if (Math.Sign(npc.velocity.X) == hesitateDir &&
					Math.Abs(npc.velocity.X) > 0.15f)
					npc.velocity.X *= 0.6f;
				return;
			}

			// Think tick only: stagger the edge sample, never
			// per-frame. 15-tick cadence matches affinities.
			if ((now + npc.whoAmI * 7) % 15 != 0)
				return;
			if (!npc.active || npc.life <= 0 || immersed ||
				knockedBack)
				return;
			if (!npc.collideY)
				return; // not grounded right now
			if (!LiveEnabled(npc, false, out var config))
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (!DryEdgeLogic.Eligible(traits))
				return;
			if (AiPolicy.Resolve(npc, traits).Released)
				return; // Vanilla release wins over every layer
			// Existing orders own this NPC right now (raid,
			// flee, tactics via the steer lane): ordinary
			// pursuit is not what is moving it.
			if (npc.GetGlobalNPC<SteerGlobalNPC>().IsSteering)
				return;
			if (now < hesitateCooldownUntilTick)
				return;

			// Ordinary pursuit direction: current velocity,
			// falling back to facing when barely moving.
			int dir = 0;
			if (Math.Abs(npc.velocity.X) > 0.3f)
				dir = Math.Sign(npc.velocity.X);
			else if (npc.direction != 0)
				dir = npc.direction;
			if (dir == 0)
				return;

			DryEdgeKind edge = SampleEdge(npc, dir);
			if (DryEdgeLogic.ShouldHesitate(traits, true, false,
					false, immersed, knockedBack, edge))
				BeginHesitation(dir, config.DryEdgeHesitationTicks);
		}

		// The single next movement edge: the tile column just
		// ahead of the body, feet tile classified with a
		// bounded depth count below it. No area scan, no
		// path search, no liquid writes.
		private static DryEdgeKind SampleEdge(NPC npc, int dir)
		{
			int aheadX = (int)((npc.Center.X +
				dir * (npc.width / 2f + 8f)) / 16f);
			int feetY = (int)((npc.Center.Y + npc.height / 2f - 4f) / 16f);
			if (aheadX < 0 || aheadX >= Main.maxTilesX ||
				feetY < 0 || feetY >= Main.maxTilesY)
				return DryEdgeKind.Dry;
			int surfaceY = feetY;
			Tile feet = Main.tile[aheadX, surfaceY];
			if (feet == null || feet.LiquidAmount == 0)
			{
				// One-tile step down into a pool: the feet tile
				// is the air row above the water surface, so
				// sample the tile below it before calling dry.
				if (feetY + 1 >= Main.maxTilesY)
					return DryEdgeKind.Dry;
				surfaceY = feetY + 1;
				feet = Main.tile[aheadX, surfaceY];
				if (feet == null || feet.LiquidAmount == 0)
					return DryEdgeKind.Dry;
			}
			int type = feet.LiquidType;
			byte amount = feet.LiquidAmount;
			if (type != LiquidID.Water)
				return DryEdgeLogic.Classify(type, amount, 0);
			int depth = 0;
			for (int y = surfaceY; y < surfaceY + 3 &&
					y < Main.maxTilesY; y++)
			{
				Tile t = Main.tile[aheadX, y];
				if (t == null || t.LiquidType != LiquidID.Water ||
					t.LiquidAmount < 128)
					break;
				depth++;
			}
			return DryEdgeLogic.Classify(type, amount, depth);
		}
	}

	// World-exit clearing for the session layer (#146):
	// session rules die with the world, exactly like the
	// other policy layers. Per-NPC state dies with its slot
	// via SetDefaults/OnSpawn above.
	public class DryEdgeSystem : ModSystem
	{
		public override void ClearWorld()
		{
			DryEdgePolicy.ClearSession();
			DryEdgePolicy.ClearWorld();
		}

		public override void OnWorldLoad() => DryEdgePolicy.ClearSession();

		public override void OnWorldUnload() => DryEdgePolicy.ClearSession();
	}
}
