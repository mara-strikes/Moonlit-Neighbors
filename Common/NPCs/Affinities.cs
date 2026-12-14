using System;
using System.Collections.Generic;
using Hysteria.Common.Config;
using Hysteria.Common.Features;
using Hysteria.Common.Ledger;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Hysteria.Common.NPCs
{
	// World reactivity: phobias and philias.
	//
	// Every enemy has tastes, derived from faction + observed traits,
	// never a per-type list: hallow things love light, dungeon things
	// hate it, ocean things want water, underworld things are fine in
	// lava, jungle things like honey-wet green places, snow things
	// wilt in lava and love ice underfoot. Dumb things get almost
	// none of this (a slime with opinions is still a slime); unknown
	// modded enemies get only the gentlest environmental drift, same
	// safe-fallback rule as everywhere else.
	//
	// MUTUAL DARKNESS is the headline: vanilla enemies are omniscient
	// in pitch black for no reason. Here perception range is a
	// function of light at BOTH ends. Dark where the enemy stands
	// and dark where you stand means it genuinely cannot see you:
	// it drifts to where you were, hesitates, loses the thread.
	// Light is a weapon both ways: a torch reveals you to things
	// that love light and repels things that hate it. Neither of
	// you can see in the dark. That is fair, and it is fun.
	//
	// Perf contract (water candle + battle potion + late dungeon
	// full of taxing modded enemies): think staggered every 30
	// ticks per NPC, light sampled through a shared 4-tile cell
	// cache with 30-tick TTL, neighbour probes reuse the cache,
	// no allocations in the hot path, Ambient steer priority so
	// tactics/flee/raid orders always win. This layer is weather,
	// not orders.
	public struct AffinityProfile
	{
		// -1 phobia .. +1 philia. 0 = does not care.
		public float Light;
		public float Water;
		public float Lava;
		public float Honey;
		public float HomeBlocks; // comfort on faction-home ground
		public float ForeignBlocks; // unease on opposed ground
	}

	public static class Affinities
	{
		// ---- profile derivation: faction first, traits bend it ----
		public static AffinityProfile ProfileFor(NPC npc, EnemyTraits traits)
		{
			Faction faction = ModCallApi.FactionFor(npc);
			AffinityProfile p = faction switch
			{
				Faction.Hallow => new AffinityProfile
					{ Light = 0.9f, Water = 0.1f, Lava = -0.7f, Honey = 0.2f,
					  HomeBlocks = 0.5f, ForeignBlocks = -0.5f },
				Faction.Dungeon => new AffinityProfile
					{ Light = -0.8f, Water = -0.2f, Lava = -0.4f, Honey = -0.3f,
					  HomeBlocks = 0.5f, ForeignBlocks = -0.2f },
				Faction.Underworld => new AffinityProfile
					{ Light = 0.3f, Water = -0.9f, Lava = 0.9f, Honey = -0.5f,
					  HomeBlocks = 0.6f, ForeignBlocks = -0.3f },
				Faction.Ocean => new AffinityProfile
					{ Light = 0.2f, Water = 0.95f, Lava = -0.95f, Honey = -0.2f,
					  HomeBlocks = 0.4f, ForeignBlocks = -0.4f },
				Faction.Jungle => new AffinityProfile
					{ Light = -0.2f, Water = 0.5f, Lava = -0.8f, Honey = 0.7f,
					  HomeBlocks = 0.5f, ForeignBlocks = -0.3f },
				Faction.Snow => new AffinityProfile
					{ Light = 0.3f, Water = -0.3f, Lava = -0.95f, Honey = -0.2f,
					  HomeBlocks = 0.6f, ForeignBlocks = -0.4f },
				Faction.Desert => new AffinityProfile
					{ Light = 0.6f, Water = -0.6f, Lava = -0.3f, Honey = -0.4f,
					  HomeBlocks = 0.5f, ForeignBlocks = -0.3f },
				Faction.Corruption => new AffinityProfile
					{ Light = -0.5f, Water = -0.1f, Lava = -0.3f, Honey = -0.4f,
					  HomeBlocks = 0.5f, ForeignBlocks = -0.5f },
				Faction.Crimson => new AffinityProfile
					{ Light = -0.4f, Water = 0.2f, Lava = -0.4f, Honey = -0.2f,
					  HomeBlocks = 0.5f, ForeignBlocks = -0.5f },
				_ => new AffinityProfile // Wilds: mild, animal tastes
					{ Light = -0.15f, Water = 0.1f, Lava = -0.8f, Honey = 0.3f,
					  HomeBlocks = 0.2f, ForeignBlocks = -0.1f },
			};

			// Traits bend faction taste toward the actual body.
			if (traits.Movement == MovementFamily.Swim)
				p.Water = Math.Max(p.Water, 0.9f);
			if (traits.Movement == MovementFamily.Fly && npc.aiStyle == 13)
				p.Light = Math.Min(p.Light, -0.6f); // bats hate light
			if (traits.Attack == AttackStyle.Caster)
				p.Light -= 0.2f; // casters work from shadow
			if (npc.lavaImmune)
				p.Lava = Math.Max(p.Lava, 0.7f);
			if (npc.noTileCollide)
				p.HomeBlocks *= 0.3f; // ghosts do not care about floors

			// Appropriateness scale: dumb gets a whisper, tacticians
			// get full opinions, unknown modded gets weather only.
			float scale = Behaviour.TierFor(npc, traits) switch
			{
				Intelligence.Dumb => 0.25f,
				Intelligence.Instinct => 0.7f,
				Intelligence.Cunning => 1f,
				_ => 1.1f,
			};
			if (traits.Handling == Handling.AmbientOnly)
				scale = Math.Min(scale, 0.35f);
			p.Light = Clamp11(p.Light * scale);
			p.Water = Clamp11(p.Water * scale);
			p.Lava = Clamp11(p.Lava * scale);
			p.Honey = Clamp11(p.Honey * scale);
			p.HomeBlocks = Clamp11(p.HomeBlocks * scale);
			p.ForeignBlocks = Clamp11(p.ForeignBlocks * scale);
			return p;
		}

		private static float Clamp11(float v) =>
			MathHelper.Clamp(v, -1f, 1f);

		// ---- cached light sampling --------------------------------
		// Shared 4x4-tile cells, 30-tick TTL, hard cap. A screen of
		// enemies standing together costs one sample, not fifty.
		private struct LightCell { public float Value; public int Tick; }
		private static readonly Dictionary<long, LightCell> LightCache =
			new Dictionary<long, LightCell>(512);
		private const int LightTtl = 30;
		private const int LightCacheCap = 4096;

		public static float LightAt(Vector2 worldPos)
		{
			int tx = (int)(worldPos.X / 16f);
			int ty = (int)(worldPos.Y / 16f);
			if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
				return 0.5f;
			long key = ((long)(tx >> 2) << 32) | (uint)(ty >> 2);
			int now = (int)Main.GameUpdateCount;
			if (LightCache.TryGetValue(key, out LightCell cell) &&
				now - cell.Tick < LightTtl)
				return cell.Value;

			float v = SampleLight(tx, ty);
			if (LightCache.Count >= LightCacheCap)
				LightCache.Clear(); // stale cells, start over; rare
			LightCache[key] = new LightCell { Value = v, Tick = now };
			return v;
		}

		private static float SampleLight(int tx, int ty)
		{
			// Lighting.Brightness is the engine's own answer where
			// it runs. Dedicated servers may report near-zero for
			// unlit-by-engine tiles, so blend with a physical
			// fallback: sky exposure by day, depth darkness below,
			// liquid glow. The fallback never overrides a strong
			// engine reading, it only rescues a dead one.
			float engine = 0f;
			try { engine = Lighting.Brightness(tx, ty); }
			catch { engine = 0f; }
			engine = MathHelper.Clamp(engine, 0f, 1.2f);

			float fallback;
			if (ty < Main.worldSurface)
				fallback = Main.dayTime
					? 0.55f + 0.45f * (float)Math.Sin(
						MathHelper.Clamp((float)(Main.time / Main.dayLength), 0f, 1f)
						* MathHelper.Pi)
					: 0.12f; // night surface: moonlight, not nothing
			else if (ty > Main.maxTilesY - 200)
				fallback = 0.25f; // underworld ambient glow
			else
				fallback = 0.03f; // underground is dark. that is the point
			Tile tile = Main.tile[tx, ty];
			if (tile != null && tile.LiquidAmount > 0 &&
				tile.LiquidType == LiquidID.Lava)
				fallback = Math.Max(fallback, 0.8f);
			return Math.Max(engine, fallback * 0.9f);
		}

		public static void ClearLightCache() => LightCache.Clear();

		// ---- mutual darkness perception ---------------------------
		// Range in pixels at which this enemy can actually perceive
		// that player right now. Bright at both ends: full range.
		// Dark at both ends: near-blind, same as you. A lit player
		// in a dark cave is a beacon; a dark player beside a lit
		// enemy is a ghost. Light-lovers see further in light,
		// light-haters see further in dark. Nobody is omniscient.
		public static float PerceptionRange(NPC npc, Player player,
			AffinityProfile profile)
		{
			float lightNpc = LightAt(npc.Center);
			float lightPlayer = LightAt(player.Center);
			float visibility = Math.Max(lightNpc, lightPlayer);
			// Adaptation: eyes tuned to their element.
			float adaptation = profile.Light >= 0f
				? 0.75f + 0.5f * visibility * profile.Light
				: 1.15f - 0.55f * visibility * -profile.Light;
			float range = MathHelper.Lerp(140f, 1500f,
				MathHelper.Clamp(visibility, 0f, 1f)) * adaptation;
			return MathHelper.Clamp(range, 90f, 1800f);
		}

		public static bool CanPerceive(NPC npc, Player player,
			AffinityProfile profile) =>
			Vector2.DistanceSquared(npc.Center, player.Center) <=
			PerceptionRange(npc, player, profile) *
			PerceptionRange(npc, player, profile);

		// Ground taste: home vs foreign blocks underfoot.
		// Returns -1 foreign .. +1 home, 0 neutral/unknown/modded.
		public static float GroundTaste(NPC npc, Faction faction)
		{
			int tx = (int)(npc.Center.X / 16f);
			int ty = (int)((npc.position.Y + npc.height + 8f) / 16f);
			if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
				return 0f;
			Tile tile = Main.tile[tx, ty];
			if (tile == null || !tile.HasTile)
				return 0f;
			int t = tile.TileType;
			bool ice = t == TileID.IceBlock || t == TileID.SnowBlock ||
				t == TileID.BreakableIce;
			bool sand = t == TileID.Sand || t == TileID.HardenedSand ||
				t == TileID.Sandstone;
			bool jungle = t == TileID.JungleGrass || t == TileID.Mud;
			bool dungeon = t == TileID.BlueDungeonBrick ||
				t == TileID.GreenDungeonBrick || t == TileID.PinkDungeonBrick;
			bool hell = t == TileID.Ash || t == TileID.Hellstone ||
				t == TileID.HellstoneBrick;
			bool hallow = t == TileID.Pearlstone || t == TileID.Pearlsand ||
				t == TileID.HallowedGrass;
			bool corrupt = t == TileID.Ebonstone || t == TileID.Ebonsand ||
				t == TileID.CorruptGrass;
			bool crimson = t == TileID.Crimstone || t == TileID.Crimsand ||
				t == TileID.CrimsonGrass;
			return faction switch
			{
				Faction.Snow => ice ? 1f : hell || sand ? -1f : 0f,
				Faction.Desert => sand ? 1f : ice || jungle ? -1f : 0f,
				Faction.Jungle => jungle ? 1f : ice || sand ? -1f : 0f,
				Faction.Dungeon => dungeon ? 1f : hallow ? -1f : 0f,
				Faction.Underworld => hell ? 1f : ice ? -1f : 0f,
				Faction.Hallow => hallow ? 1f : corrupt || crimson ? -1f : 0f,
				Faction.Corruption => corrupt ? 1f : hallow ? -1f : 0f,
				Faction.Crimson => crimson ? 1f : hallow ? -1f : 0f,
				Faction.Ocean => sand ? 0.6f : hell ? -1f : 0f,
				_ => 0f,
			};
		}
	}

	public class AffinitiesGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		// Damage-type aversion memory: what hurt recently, how much.
		// Repeated same-class damage teaches spacing, not immunity.
		private DamageClass lastDamageClass;
		private float aversion; // 0..1
		private int aversionTick;
		private Vector2 lastSeenPlayer;
		private int lastSeenTick;
		private int lastTarget = -1;

		private void ResetState()
		{
			lastDamageClass = null;
			aversion = 0f;
			aversionTick = 0;
			lastSeenPlayer = Vector2.Zero;
			lastSeenTick = 0;
			lastTarget = -1;
		}

		public override void SetDefaults(NPC npc) => ResetState();
		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		public override void OnHitByItem(NPC npc, Player player, Item item,
			NPC.HitInfo hit, int damageDone) =>
			LearnAversion(item?.DamageType, damageDone, npc.lifeMax);

		public override void OnHitByProjectile(NPC npc, Projectile projectile,
			NPC.HitInfo hit, int damageDone) =>
			LearnAversion(projectile?.DamageType, damageDone, npc.lifeMax);

		private void LearnAversion(DamageClass dc, int damageDone, int lifeMax)
		{
			if (dc == null || damageDone <= 0)
				return;
			int now = (int)Main.GameUpdateCount;
			// Decay first: old pain is a rumour, fresh pain is a lesson.
			aversion *= MathF.Pow(0.5f, Math.Max(0, now - aversionTick) / 1800f);
			if (lastDamageClass != null && dc.CountsAsClass(lastDamageClass))
				aversion = Math.Min(1f, aversion + 0.25f +
					Math.Min(0.35f, damageDone / (float)Math.Max(1, lifeMax)));
			else
				aversion = Math.Max(aversion * 0.5f, 0.15f);
			lastDamageClass = dc;
			aversionTick = now;
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			// Stagger: one think per NPC per 30 ticks, spread by slot.
			if ((now + npc.whoAmI * 7) % 30 != 0)
				return;
			var config = ModContent.GetInstance<HysteriaServerConfig>();
			if (config == null || !config.AffinitiesEnabled ||
				config.Level == HysteriaLevel.Calm)
				return;
			if (!npc.active || npc.life <= 0)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling == Handling.Exempt || traits.IsSegment ||
				traits.IsEventEnemy || traits.IsBoss)
				return;
			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			if (morale.IsFleeing || morale.IsLeader || morale.IsScout)
				return; // orders and panic outrank taste
			if (npc.GetGlobalNPC<RaidNPC>().IsRaid)
				return; // raiders have a job; weather applies after
			if (MoraleSystem.NearestPlayerIdle(npc.Center))
				return; // AFK farm friendly, same as everywhere

			float strength = MathHelper.Clamp(config.AffinityStrength, 0f, 2f);
			if (strength <= 0f)
				return;
			AffinityProfile profile = Affinities.ProfileFor(npc, traits);
			Intelligence tier = Behaviour.TierFor(npc, traits);

			// Nearest living player, cheap single pass, no alloc.
			Player target = null;
			float bestSq = float.MaxValue;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player p = Main.player[i];
				if (p == null || !p.active || p.dead)
					continue;
				float dSq = Vector2.DistanceSquared(npc.Center, p.Center);
				if (dSq < bestSq) { bestSq = dSq; target = p; }
			}

			// --- mutual darkness: perception before taste ---
			if (config.MutualDarknessEnabled && target != null &&
				tier != Intelligence.Dumb)
			{
				float dist = MathF.Sqrt(bestSq);
				float range = Affinities.PerceptionRange(npc, target, profile);
				if (dist <= range)
				{
					lastSeenPlayer = target.Center;
					lastSeenTick = now;
					lastTarget = target.whoAmI;
				}
				else if (lastTarget == target.whoAmI &&
					now - lastSeenTick < 60 * 6 && dist < 1600f)
				{
					// Lost you in the dark. Walks to where you WERE,
					// hesitates there, gives up. Same blindness you have.
					float age = (now - lastSeenTick) / 360f;
					SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
						lastSeenPlayer, 0.20f * strength * (1f - age),
						35, 120f, SteerPriority.Ambient, SteerOwner.Affinity);
					return;
				}
				else if (dist > range && dist < 1200f &&
					Affinities.LightAt(npc.Center) < 0.15f)
				{
					// Pitch black, never saw you: no homing. Vanilla
					// AI still walks, but our bias refuses to help it
					// find a player it cannot perceive. Hesitation.
					npc.velocity.X *= 0.92f;
					return;
				}
			}

			// --- environmental taste: strongest stimulus wins ---
			float light = Affinities.LightAt(npc.Center);
			float discomfort = 0f;
			Vector2 stimulus = npc.Center;
			bool seek = false; // true: drift toward stimulus (philia)

			// Light: haters in bright light want out; lovers in
			// darkness drift toward glow. Direction from cached
			// neighbour probes, no new sampling cost class.
			float lightPain = profile.Light < 0f
				? -profile.Light * MathHelper.Clamp((light - 0.45f) / 0.55f, 0f, 1f)
				: profile.Light * MathHelper.Clamp((0.25f - light) / 0.25f, 0f, 1f);
			if (lightPain > discomfort)
			{
				Vector2 dir = LightGradient(npc.Center,
					profile.Light < 0f ? -1f : 1f);
				if (dir != Vector2.Zero)
				{
					discomfort = lightPain;
					stimulus = npc.Center + dir * 320f;
					seek = true; // toward comfort either way
				}
			}

			// Liquids: in a hated liquid, get out; near a loved
			// one and not fighting, drift in. Honey slows everyone
			// in vanilla already; taste decides who minds.
			float liquidPain = 0f;
			if (npc.lavaWet) liquidPain = Math.Max(0f, -profile.Lava);
			else if (npc.honeyWet) liquidPain = Math.Max(0f, -profile.Honey);
			else if (npc.wet) liquidPain = Math.Max(0f, -profile.Water);
			if (liquidPain > discomfort && target != null)
			{
				// Escape toward the player side is wrong; escape
				// up-and-away from liquid centre approx: away from
				// own centre downward bias reads as climbing out.
				discomfort = liquidPain;
				stimulus = npc.Center + new Vector2(
					npc.direction * 200f, 160f);
				seek = false;
			}

			// Ground: foreign ground is a slow unease, home ground
			// is where it would rather stand and fight.
			float ground = Affinities.GroundTaste(npc,
				ModCallApi.FactionFor(npc));
			float groundPain = ground < 0f
				? -ground * Math.Abs(profile.ForeignBlocks) * 0.6f : 0f;
			if (groundPain > discomfort && target != null)
			{
				discomfort = groundPain;
				stimulus = target.Center;
				seek = false; // back off foreign ground, toward edge
			}

			// --- player-shaped taste: armor, weapon, damage class ---
			if (target != null && tier >= Intelligence.Cunning)
			{
				float dist = MathF.Sqrt(bestSq);
				// Heavy armor reads as "that one is a wall": spacing.
				// Light armor / robes read as prey: confidence.
				int defense = 0;
				for (int i = 0; i < 3 && i < target.armor.Length; i++)
					if (target.armor[i] != null && !target.armor[i].IsAir)
						defense += target.armor[i].defense;
				float armorPain = defense >= 40 ? 0.45f
					: defense >= 25 ? 0.25f : 0f;
				// Held weapon class vs learned aversion: the thing
				// that hurt it before, visibly in your hand again.
				Item held = target.selectedItem >= 0 &&
					target.selectedItem < target.inventory.Length
					? target.inventory[target.selectedItem] : null;
				float weaponPain = 0f;
				if (held != null && !held.IsAir && held.damage > 0 &&
					lastDamageClass != null &&
					held.DamageType.CountsAsClass(lastDamageClass))
					weaponPain = aversion * 0.8f;
				float playerPain = Math.Max(armorPain, weaponPain);
				if (playerPain > discomfort && dist < 900f)
				{
					discomfort = playerPain;
					stimulus = target.Center;
					seek = false;
				}
			}

			if (discomfort < 0.18f)
				return; // content enough; vanilla behaviour stands
			float weight = MathHelper.Clamp(
				0.08f + discomfort * 0.16f, 0f, 0.24f) * strength;
			SteerGlobalNPC.SetSteer(npc,
				seek ? SteerMode.BiasToward : SteerMode.BiasAway,
				stimulus, weight, 35, 0f,
				SteerPriority.Ambient, SteerOwner.Affinity);
		}

		// Direction of increasing (sign=+1) or decreasing light,
		// from four cached neighbour cells. Zero if flat.
		private static Vector2 LightGradient(Vector2 center, float sign)
		{
			float here = Affinities.LightAt(center);
			Vector2 best = Vector2.Zero;
			float bestScore = 0.04f; // ignore noise
			Probe(center + new Vector2(160f, 0f), new Vector2(1f, 0f));
			Probe(center + new Vector2(-160f, 0f), new Vector2(-1f, 0f));
			Probe(center + new Vector2(0f, -160f), new Vector2(0f, -1f));
			Probe(center + new Vector2(0f, 160f), new Vector2(0f, 1f));
			return best;

			void Probe(Vector2 pos, Vector2 dir)
			{
				float score = (Affinities.LightAt(pos) - here) * sign;
				if (score > bestScore) { bestScore = score; best = dir; }
			}
		}
	}

	public class AffinitiesSystem : ModSystem
	{
		public override void ClearWorld() => Affinities.ClearLightCache();
		public override void OnWorldLoad() => Affinities.ClearLightCache();
		public override void OnWorldUnload() => Affinities.ClearLightCache();
	}
}
