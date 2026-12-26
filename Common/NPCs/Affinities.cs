using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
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
	// CENTRAL GATING: perception is not an Ambient steer opinion
	// that tactics or vanilla homing can outvote. The verdict
	// (Perception.Evaluate) is computed once, cached per NPC, and
	// enforced at every consumer: Behaviour tactics/adaptation,
	// Sauce watcher assignment + snapshot refresh, far-apart
	// pressure, raid player targeting, steer arbitration
	// (SetSteer rejects orders anchored on an unperceived player),
	// and a post-AI damp on the velocity component vanilla AI
	// aims at a player it cannot perceive. Director knowledge
	// (town anchor, raid advance) is exempt: the campaign knows
	// where the town is, the individual troop does not know
	// where you are in the dark. Damage contact and a 6-second
	// lost-track memory of last-seen are the only exceptions.
	//
	// Perf contract (water candle + battle potion + late dungeon
	// full of taxing modded enemies): think staggered every 30
	// ticks per NPC, light sampled through a shared 4-tile cell
	// cache with 30-tick TTL, neighbour probes reuse the cache,
	// no allocations in the hot path, Ambient steer priority so
	// tactics/flee/raid orders always win. This layer is weather,
	// not orders.
	// One per-creature override row (#124), compiled from the
	// server config into a flat table keyed by live NPC type id.
	// A null axis means inherit: the global faction/trait value
	// stands. Non-null replaces that axis only.
	public struct AffinityOverride
	{
		public float? Light;
		public float? Water;
		public float? Lava;
		public float? Honey;
	}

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
		// ---- per-creature override table (#124) ----
		// Compiled from the server config on load and whenever
		// the config changes (MoonlitNeighborsServerConfig.
		// OnChanged calls RefreshOverrides). Keyed by live type
		// id, like the AI policy layers: a rule for unloaded
		// content compiles to nothing until it returns.
		private static Dictionary<int, AffinityOverride> overrides =
			new Dictionary<int, AffinityOverride>();

		public static int OverrideCount => overrides.Count;

		public static bool HasOverride(int npcType) =>
			overrides.ContainsKey(npcType);

		// Compile (or clear, with null/empty) the override table
		// from config rows. NaN/Infinity axis values are dropped
		// per axis; the rest clamps to -1..1. A row flagging no
		// axis is skipped, so an all-inherit row stays inert.
		public static void CompileOverrides(
			IEnumerable<AffinityTypeRule> rules)
		{
			var next = new Dictionary<int, AffinityOverride>();
			if (rules != null)
			{
				foreach (AffinityTypeRule rule in rules)
				{
					// Unloaded content compiles to nothing until it
					// returns; negative vanilla ids (slime variants)
					// are loaded content and must compile (#74).
					if (rule == null || rule.Npc == null || rule.Npc.IsUnloaded)
						continue;
					var o = new AffinityOverride {
						Light = Axis(rule.OverrideLight, rule.Light),
						Water = Axis(rule.OverrideWater, rule.Water),
						Lava = Axis(rule.OverrideLava, rule.Lava),
						Honey = Axis(rule.OverrideHoney, rule.Honey),
					};
					if (o.Light == null && o.Water == null &&
						o.Lava == null && o.Honey == null)
						continue;
					next[rule.Npc.Type] = o;
				}
			}
			overrides = next;
		}

		private static float? Axis(bool flagged, float value) =>
			flagged && !float.IsNaN(value) && !float.IsInfinity(value)
				? MathHelper.Clamp(value, -1f, 1f) : (float?)null;

		// Refresh from the live server config. Called from
		// config OnChanged and at profile derivation time is NOT
		// needed: OnChanged fires on every synced edit.
		public static void RefreshOverrides()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			CompileOverrides(config?.AffinityTypeRules);
		}

		public static void ClearOverrides() =>
			overrides = new Dictionary<int, AffinityOverride>();

		// Apply a rule's flagged axes over a derived profile.
		// Pure and static so rig fixtures can prove precedence
		// without an NPC instance.
		public static AffinityProfile ApplyOverride(
			AffinityProfile profile, AffinityOverride rule)
		{
			if (rule.Light != null) profile.Light = rule.Light.Value;
			if (rule.Water != null) profile.Water = rule.Water.Value;
			if (rule.Lava != null) profile.Lava = rule.Lava.Value;
			if (rule.Honey != null) profile.Honey = rule.Honey.Value;
			return profile;
		}

		public static bool TryGetOverride(int npcType,
			out AffinityOverride rule) =>
			overrides.TryGetValue(npcType, out rule);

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

			// Per-creature override (#124): the player's explicit
			// rule for this exact type beats faction and trait bends
			// on the axes it flags. Applied before the scale below,
			// so dumb and unknown creatures still only whisper even
			// when overridden.
			if (TryGetOverride(npc.type, out AffinityOverride rule))
				p = ApplyOverride(p, rule);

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
		private static readonly Queue<long> LightEvictionQueue =
			new Queue<long>(LightCacheCap);
		private const int LightTtl = 30;
		private const int LightCacheCap = 4096;
		public static int LightCacheCount => LightCache.Count;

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
			if (!LightCache.ContainsKey(key) && LightCache.Count >= LightCacheCap)
			{
				while (LightEvictionQueue.Count > 0)
				{
					long evictKey = LightEvictionQueue.Dequeue();
					if (LightCache.Remove(evictKey))
						break;
				}
			}
			if (!LightCache.ContainsKey(key))
			{
				LightEvictionQueue.Enqueue(key);
			}
			LightCache[key] = new LightCell { Value = v, Tick = now };
			return v;
		}

		// Cached-only peek (#149): a fresh cell if one is already
		// available, otherwise missing. Never samples, never
		// touches the eviction queue, so idle light seeking adds
		// zero sampling cost and shares the existing budget
		// (#135) instead of creating its own.
		public static bool TryCachedLightAt(Vector2 worldPos,
			out float value)
		{
			value = 0f;
			int tx = (int)(worldPos.X / 16f);
			int ty = (int)(worldPos.Y / 16f);
			if (tx < 0 || ty < 0 || tx >= Main.maxTilesX ||
				ty >= Main.maxTilesY)
				return false;
			long key = ((long)(tx >> 2) << 32) | (uint)(ty >> 2);
			int now = (int)Main.GameUpdateCount;
			if (LightCache.TryGetValue(key, out LightCell cell) &&
				now - cell.Tick < LightTtl)
			{
				value = cell.Value;
				return true;
			}
			return false;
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
			if (!Main.dedServ &&
				tx >= 0 && ty >= 0 && tx < Main.maxTilesX && ty < Main.maxTilesY)
			{
				try { engine = Lighting.Brightness(tx, ty); }
				catch { engine = 0f; }
			}
			if (!float.IsFinite(engine)) engine = 0f;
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
			// Placed light sources must count on a dedicated
			// server, where the lighting engine may report
			// near-zero: a torch beside the player makes them a
			// beacon, a torch beside only the enemy does not.
			// Cached cells make this scan amortised, not hot.
			fallback = Math.Max(fallback, PlacedLight(tx, ty));
			return Math.Max(engine, fallback * 0.9f);
		}

		public static void ClearLightCache()
		{
			LightCache.Clear();
			LightEvictionQueue.Clear();
		}

		// Strongest placed light source within 12 tiles, linear
		// falloff. Only runs on a light-cache miss (4-tile cell,
		// 30-tick TTL), so a screen of enemies shares the scan.
		private static float PlacedLight(int tx, int ty)
		{
			float best = 0f;
			const int radius = 12;
			for (int x = Math.Max(0, tx - radius);
				x <= Math.Min(Main.maxTilesX - 1, tx + radius); x++)
			for (int y = Math.Max(0, ty - radius);
				y <= Math.Min(Main.maxTilesY - 1, ty + radius); y++)
			{
				Tile t = Main.tile[x, y];
				if (t == null || !t.HasTile)
					continue;
				float emission = t.TileType switch
				{
					TileID.Torches => 0.95f,
					TileID.Campfire => 1f,
					TileID.HangingLanterns => 0.9f,
					TileID.ChineseLanterns => 0.9f,
					TileID.Lamps => 0.9f,
					TileID.Candles => 0.7f,
					_ => 0f,
				};
				if (emission <= 0f)
					continue;
				float d = MathF.Sqrt((x - tx) * (x - tx) + (y - ty) * (y - ty));
				float v = emission * MathHelper.Clamp(1f - d / (radius + 1f), 0f, 1f);
				if (v > best)
					best = v;
			}
			return best;
		}

		// ---- mutual darkness perception ---------------------------
		// Range in pixels at which this enemy can actually perceive
		// that player right now. Bright at both ends: full range.
		// Dark at both ends: near-blind, same as you. A lit player
		// in a dark cave is a beacon; a dark player beside a lit
		// enemy is a ghost. Light-lovers see further in light,
		// light-haters see further in dark. Nobody is omniscient.
		// Dedicated servers do not run the held-item lighting engine.
		// Use the loader's torch sets rather than a vanilla item list.
		internal static float PlayerLightAt(Player player)
		{
			float ambient = LightAt(player.Center);
			if (!Main.dedServ)
				return ambient;
			Item held = player.HeldItem;
			int type = held?.type ?? 0;
			if (type <= 0 || held.IsAir || type >= ItemID.Sets.Torches.Length || !ItemID.Sets.Torches[type])
				return ambient;
			if (player.wet && (type >= ItemID.Sets.WaterTorches.Length || !ItemID.Sets.WaterTorches[type]))
				return ambient;
			// Approximate held torch: the nearby placed-torch fallback
			// gives the same order of visibility, and stronger light wins.
			return Math.Max(ambient, 0.65f);
		}

		public static float PerceptionRange(NPC npc, Player player,
			AffinityProfile profile)
		{
			float lightNpc = LightAt(npc.Center);
			float lightPlayer = PlayerLightAt(player);
			return PerceptionRange(lightNpc, lightPlayer, profile);
		}

		// Seeing is about light ON THE TARGET, not light at
		// either end. The old max(lightNpc, lightPlayer) made a
		// lit enemy perceive a dark player across a cave: wrong
		// physics, wrong game. Now: a lit player is a beacon
		// even to a dark-adapted enemy; a dark player beside a
		// lit enemy is a ghost, and the enemy's own bright
		// surroundings actively hurt (eyes adapted to glare).
		// Profile bends it: light-lovers see further in light,
		// light-haters further in dark. Nobody is omniscient.
		public static float PerceptionRange(float lightNpc,
			float lightPlayer, AffinityProfile profile)
		{
			// Detection tuning (#127) reads the live config so
			// every consumer agrees: Perception.Evaluate,
			// Behaviour sight range, and CanPerceive all funnel
			// through here. Null config (early load) means 1.
			return PerceptionRange(lightNpc, lightPlayer, profile,
				LightDetectionStrength());
		}

		// Pure form, testable without a loaded config: scales
		// ONLY the taste bend on range. At 0 the bend is flat
		// (light-lovers and light-haters see equally far) but
		// base mutual-darkness sight still applies, so a dark
		// player stays hard to spot however this is tuned.
		public static float PerceptionRange(float lightNpc,
			float lightPlayer, AffinityProfile profile,
			float detectionStrength)
		{
			float vis = MathHelper.Clamp(lightPlayer, 0f, 1f);
			float range = MathHelper.Lerp(130f, 1500f, vis);
			// Observer adaptation: dark-adapted eyes pick a lit
			// target out further; glare-adapted eyes lose a dark
			// one sooner. This is seeing, not taste, so the
			// detection knob (#127) does not scale it.
			float glare = MathHelper.Clamp(lightNpc - lightPlayer, 0f, 1f);
			float beacon = MathHelper.Clamp(lightPlayer - lightNpc, 0f, 1f);
			range *= 1f - 0.35f * glare + 0.15f * beacon;
			// Element adaptation from taste, scaled by the
			// separate detection knob (#127): 0 flattens the
			// bend to a neutral 1x, 1 is the old behaviour.
			// Rebasing the old factors as 1 + bend keeps strength
			// 1 exact and makes strength 0 a true neutral 1x:
			// lovers 0.85 + 0.35*vis*Light, haters 1.25 -
			// 0.45*vis*-Light.
			float bend = profile.Light >= 0f
				? -0.15f + 0.35f * vis * profile.Light
				: 0.25f - 0.45f * vis * -profile.Light;
			range *= 1f + bend * MathHelper.Clamp(detectionStrength, 0f, 2f);
			return MathHelper.Clamp(range, 90f, 1800f);
		}

		internal static float LightDetectionStrength()
		{
			var config = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>();
			return config == null ? 1f
				: MathHelper.Clamp(config.LightDetectionStrength, 0f, 2f);
		}

		internal static float LightAvoidanceStrength()
		{
			var config = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>();
			return config == null ? 1f
				: MathHelper.Clamp(config.LightAvoidanceStrength, 0f, 2f);
		}

		public static bool CanPerceive(NPC npc, Player player,
			AffinityProfile profile)
		{
			float range = PerceptionRange(npc, player, profile);
			return Vector2.DistanceSquared(npc.Center, player.Center) <=
				range * range;
		}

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


	// ---- central perception gate --------------------------------
	// One verdict per NPC, cached, enforced everywhere (see the
	// file header). Disabled means mutual darkness is off, Calm,
	// or this enemy is exempt/dumb: consumers proceed as vanilla.
	// Perceived: act on the player. LostTrack: act only on the
	// stale last-seen point. Unperceived: do not act on the
	// player at all, and vanilla homing gets damped.
	public enum PerceptionState
	{
		Disabled,
		Perceived,
		LostTrack,
		Unperceived
	}

	public struct PerceptionVerdict
	{
		public PerceptionState State;
		public int PlayerIndex;
		public float Range;
		public float Distance;
		public float LightNpc;
		public float LightPlayer;
		public Vector2 LastSeenCenter;
		public int LastSeenTick;
		public int PursuitDuration;
		public int PursuitRemaining;
		public int VerdictTick;
		public bool Eligible;
	}

	public static class Perception
	{
		public const int LostTrackTicks = 60 * 6;
		internal static int Remaining(int now, int seen, int duration)
		{
			int elapsed = unchecked(now - seen);
			return elapsed >= 0 && elapsed < duration ? duration - elapsed : 0;
		}
		public const int ContactTicks = 60 * 2;
		private const int VerdictFreshTicks = 45;

		public static bool Enabled
		{
			get
			{
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				return config != null && config.MutualDarknessEnabled &&
					config.Level != MoonlitNeighborsLevel.Calm;
			}
		}

		// Who darkness applies to. Dumb stays dumb (it never
		// could see; vanilla charge is its job), exempt/segment/
		// event/boss are never gated. Unknown modded flyers at
		// Instinct are gated gently via the same verdict.
		public static bool Eligible(NPC npc, EnemyTraits traits) =>
			traits.Handling != Handling.Exempt && !traits.IsSegment &&
			!traits.IsEventEnemy && !traits.IsBoss &&
			Behaviour.TierFor(npc, traits) != Intelligence.Dumb;

		// Compute (and cache on the NPC) the verdict for this
		// player. Perceived refreshes last-seen; damage contact
		// counts as perceived briefly, you know where a hit
		// came from even in the dark.
		public static PerceptionVerdict Evaluate(NPC npc, Player player)
		{
			var aff = npc.GetGlobalNPC<AffinitiesGlobalNPC>();
			if (!Enabled || player == null || !player.active || player.dead)
				return aff.StoreVerdict(PerceptionState.Disabled,
					player?.whoAmI ?? -1, 0f, 0f, 0f, 0f, false);
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (!Eligible(npc, traits))
				return aff.StoreVerdict(PerceptionState.Disabled,
					player.whoAmI, 0f, 0f, 0f, 0f, false);
			AffinityProfile profile = Affinities.ProfileFor(npc, traits);
			float lightNpc = Affinities.LightAt(npc.Center);
			float lightPlayer = Affinities.PlayerLightAt(player);
			float range = Affinities.PerceptionRange(
				lightNpc, lightPlayer, profile);
			float dist = Vector2.Distance(npc.Center, player.Center);
			int now = (int)Main.GameUpdateCount;
			AiSettingsSystem.TryResolveNumericValue(npc.type, NumericAiField.PursuitTicks, out var rule);
			bool inherited = rule.Source == NumericAiSource.BuiltIn;
			// Preserve vanilla Moonlit contact grace for inherited rules. A
			// configured window only refreshes on sight or the hit itself.
			bool seen = dist <= range && Collision.CanHitLine(
				npc.position, npc.width, npc.height, player.position, player.width, player.height);
			if (seen)
			{
				aff.NoteSeen(player, now);
				return aff.StoreVerdict(PerceptionState.Perceived,
					player.whoAmI, range, dist, lightNpc, lightPlayer, true);
			}
			int duration = inherited ? LostTrackTicks : (int)rule.Value;
			int remaining = Remaining(now, aff.LastSeenTickValue, duration);
			if (aff.LastSeenPlayerIndex == player.whoAmI && remaining > 0 &&
				aff.SamePlayer(player))
				return aff.StoreVerdict(PerceptionState.LostTrack,
					player.whoAmI, range, dist, lightNpc, lightPlayer, true, duration, remaining);
			return aff.StoreVerdict(PerceptionState.Unperceived,
				player.whoAmI, range, dist, lightNpc, lightPlayer, true);
		}

		public static PerceptionVerdict Cached(NPC npc) =>
			npc.GetGlobalNPC<AffinitiesGlobalNPC>().CachedVerdict;

		public static bool CachedFresh(PerceptionVerdict v) =>
			(int)Main.GameUpdateCount - v.VerdictTick < VerdictFreshTicks;

		// Vanilla-homing damp, called from SteerGlobalNPC.PostAI
		// after any steer bias, every tick, only on a fresh
		// Unperceived/LostTrack verdict. Removes most of the
		// velocity component aimed at the exact player position:
		// the enemy can still wander, turn, jump, flee, and walk
		// to last-seen, it just cannot home on someone it cannot
		// see. Raid/scout/leader are exempt (director orders,
		// town advance); their player targeting is gated at
		// PickTarget/tactics instead.
		internal static void DampVanillaHoming(NPC npc)
		{
			// A live config toggle takes precedence over any cached verdict.
			if (!Enabled)
				return;
			PerceptionVerdict v = Cached(npc);
			if (!v.Eligible || !CachedFresh(v))
				return;
			if (v.State != PerceptionState.Unperceived &&
				v.State != PerceptionState.LostTrack)
				return;
			if (npc.GetGlobalNPC<RaidNPC>().IsRaid)
				return;
			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			if (morale.IsScout || morale.IsLeader || morale.IsFleeing)
				return;
			if (v.PlayerIndex < 0 || v.PlayerIndex >= Main.maxPlayers)
				return;
			Player player = Main.player[v.PlayerIndex];
			if (player == null || !player.active || player.dead)
				return;
			// Lost track: walking to last-seen is legitimate.
			// Only damp when the player is no longer near that
			// point, i.e. vanilla is homing on exact position,
			// not on memory.
			if (v.State == PerceptionState.LostTrack &&
				Vector2.DistanceSquared(player.Center, v.LastSeenCenter) <
				200f * 200f)
				return;
			Vector2 toPlayer = player.Center - npc.Center;
			float dist = toPlayer.Length();
			if (dist < 1f || dist > 1700f)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Movement == MovementFamily.Ground)
			{
				// Horizontal homing only; gravity/jumps untouched.
				if (Math.Sign(npc.velocity.X) == Math.Sign(toPlayer.X) &&
					Math.Abs(toPlayer.X) > 24f)
					npc.velocity.X *= 0.12f;
			}
			else
			{
				Vector2 dir = toPlayer / dist;
				float toward = Vector2.Dot(npc.velocity, dir);
				if (toward > 0f)
					npc.velocity -= dir * toward * 0.88f;
			}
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
		private string lastTargetKey;
		internal bool SamePlayer(Player player) =>
			lastTargetKey == player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
		private int contactPlayer = -1;
		private int contactTick = -100000;
		private PerceptionVerdict cachedVerdict;
		// Idle light seeking (#149) owned state: whether the live
		// steer is ours to clear, and when the next sampled idle
		// step may be evaluated. Reset on slot reuse (ResetState)
		// and cleared on disable/threat below; world exit drops
		// the entity and ClearLightCache drops the samples.
		private bool idleLightActive;
		private int nextIdleLightTick;

		internal int LastSeenPlayerIndex => lastTarget;
		internal int LastSeenTickValue => lastSeenTick;
		internal PerceptionVerdict CachedVerdict => cachedVerdict;

		internal bool HasFreshContact(int playerIndex, int now) =>
			contactPlayer == playerIndex &&
			now - contactTick < Perception.ContactTicks;

		internal void NoteSeen(Player player, int now)
		{
			lastSeenPlayer = player.Center;
			lastSeenTick = now;
			lastTarget = player.whoAmI;
			lastTargetKey = player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
		}

		internal PerceptionVerdict StoreVerdict(PerceptionState state,
			int playerIndex, float range, float dist,
			float lightNpc, float lightPlayer, bool eligible, int duration = 0, int remaining = 0)
		{
			cachedVerdict = new PerceptionVerdict
			{
				State = state,
				PlayerIndex = playerIndex,
				Range = range,
				Distance = dist,
				LightNpc = lightNpc,
				LightPlayer = lightPlayer,
				LastSeenCenter = lastSeenPlayer,
				LastSeenTick = lastSeenTick,
				PursuitDuration = duration,
				PursuitRemaining = remaining,
				VerdictTick = (int)Main.GameUpdateCount,
				Eligible = eligible,
			};
			return cachedVerdict;
		}

		private void ResetState()
		{
			lastDamageClass = null;
			aversion = 0f;
			aversionTick = 0;
			lastSeenPlayer = Vector2.Zero;
			lastSeenTick = 0;
			lastTarget = -1;
			lastTargetKey = null;
			contactPlayer = -1;
			contactTick = -100000;
			cachedVerdict = default;
			idleLightActive = false;
			nextIdleLightTick = 0;
		}

		public override void SetDefaults(NPC npc) => ResetState();
		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		public override void OnHitByItem(NPC npc, Player player, Item item,
			NPC.HitInfo hit, int damageDone)
		{
			NoteContact(player.whoAmI);
			LearnAversion(item?.DamageType, damageDone, npc.lifeMax);
		}

		public override void OnHitByProjectile(NPC npc, Projectile projectile,
			NPC.HitInfo hit, int damageDone)
		{
			if (!projectile.IsMinionOrSentryRelated && projectile.owner >= 0 && projectile.owner < Main.maxPlayers)
				NoteContact(projectile.owner);
			LearnAversion(projectile?.DamageType, damageDone, npc.lifeMax);
		}

		// Being hit is perception: brief, local, earned.
		private void NoteContact(int playerIndex)
		{
			contactPlayer = playerIndex;
			contactTick = (int)Main.GameUpdateCount;
			if (playerIndex >= 0 && playerIndex < Main.maxPlayers)
			{
				Player p = Main.player[playerIndex];
				if (p != null && p.active)
					NoteSeen(p, contactTick);
			}
		}

		// NOTE: no PreAI target clearing. Vanilla despawns
		// no-target enemies, so clearing npc.target in the dark
		// deleted enemies instead of blinding them (rig-proven:
		// archer/zombie gone in ~5 ticks). The post-AI homing
		// damp + consumer gates are the enforcement; npc.target
		// stays as vanilla's bookkeeping, not as knowledge.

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
			// Scripted-phase yield (#174): no new perception
			// verdict, taste or idle-light decision while the
			// source mod owns this instance. The cached verdict
			// goes stale during the pause, so resume re-checks
			// fresh eligibility instead of acting on a sighting
			// recorded mid-phase.
			if (SteerGlobalNPC.IsYielded(npc))
				return;
			int now = (int)Main.GameUpdateCount;
			// Perception think every 15 ticks (verdict freshness
			// for the every-tick homing damp); taste below runs
			// on the same think but is Ambient weather.
			if ((now + npc.whoAmI * 7) % 15 != 0)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm ||
				(!config.AffinitiesEnabled && !config.MutualDarknessEnabled &&
				 !config.IdleLightSeekingEnabled))
			{
				// Calm / fully disabled: clear any owned idle step
				// (#149) instead of letting it run out its duration.
				ClearIdleLight(npc);
				return;
			}
			if (!npc.active || npc.life <= 0)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling == Handling.Exempt || traits.IsSegment ||
				traits.IsEventEnemy || traits.IsBoss)
				return;
			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			bool orders = morale.IsFleeing || morale.IsLeader ||
				morale.IsScout || npc.GetGlobalNPC<RaidNPC>().IsRaid;

			float strength = MathHelper.Clamp(config.AffinityStrength, 0f, 2f);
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

			// --- mutual darkness: central verdict, before taste ---
			// Evaluated even for raid/scout/leader so Behaviour and
			// raid targeting read a fresh verdict; only the
			// lost-track steer and taste are order-exempt below.
			PerceptionVerdict verdict = target != null
				? Perception.Evaluate(npc, target)
				: default;
			if (verdict.State == PerceptionState.LostTrack && !orders &&
				verdict.Distance < 1600f)
			{
				// Lost you in the dark. Walks to where you WERE,
				// hesitates there, gives up. Normal priority now:
				// this is the perception order, not weather, and
				// Behaviour yields to the same verdict.
				float fraction = verdict.PursuitRemaining / (float)verdict.PursuitDuration;
				SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
					verdict.LastSeenCenter,
					0.22f * Math.Max(strength, 0.5f) * fraction,
					Math.Min(20, verdict.PursuitRemaining), 120f, SteerPriority.Normal, SteerOwner.Affinity, target);
				return;
			}
			if (orders)
			{
				ClearIdleLight(npc); // retreat/orders outrank idle
				return; // orders and panic outrank taste
			}
			if (MoraleSystem.NearestPlayerIdle(npc.Center))
			{
				ClearIdleLight(npc);
				return; // AFK farm friendly, same as everywhere
			}

			// --- idle light seeking (#149) ---
			// A calm (unthreatened, unordered) resident biases one
			// bounded idle step toward its preferred light band,
			// from cached samples only. The old block here was
			// unreachable three ways: it required Level == Calm
			// below the Calm early-return, an Unperceived verdict
			// Calm never produces, and a player-idle gate; and its
			// LightGradient sampled on cache miss. Now: Calm level
			// stands down like every other system, resident-calm
			// is the gate, and probes are TryCachedLightAt peeks.
			if (config.IdleLightSeekingEnabled || idleLightActive)
			{
				bool threatened = npc.justHit ||
					verdict.State == PerceptionState.Perceived ||
					verdict.State == PerceptionState.LostTrack ||
					(target != null && bestSq < 700f * 700f &&
					 verdict.State != PerceptionState.Unperceived);
				bool returningHome = npc
					.GetGlobalNPC<TerritoryGlobalNPC>().IsReturningHome;
				bool released = AiPolicy.Resolve(npc, traits).Released;
				bool gateOpen = config.IdleLightSeekingEnabled &&
					config.EcologyEnabled && !threatened &&
					!returningHome && !released;
				if (!gateOpen)
				{
					// Sudden threat / disable / release / territory:
					// cancel the owned step this think, not at expiry.
					ClearIdleLight(npc);
				}
				else if (now >= nextIdleLightTick)
				{
					int interval = IdleLight.IntervalFor(
						config.IdleLightInterval);
					// Stagger across NPCs so ~1,200 residents do
					// not all read neighbours on the same tick.
					nextIdleLightTick = now + interval +
						npc.whoAmI % 15;
					IdleLightStep step = IdleLight.Evaluate(
						new IdleLightInput
						{
							Enabled = true,
							EcologyEnabled = true,
							CalmLevel = false,
							Server = true,
							Eligible = true,
							VanillaReleased = false,
							Threatened = false,
							Orders = false,
							ReturningHome = false,
							ProfileLight = profile.Light,
							Bias = config.IdleLightBias,
							IntervalTicks = interval,
							Center = CachedSample(npc.Center),
							East = CachedSample(npc.Center +
								new Vector2(IdleLight.AnchorDistancePx, 0f)),
							West = CachedSample(npc.Center -
								new Vector2(IdleLight.AnchorDistancePx, 0f)),
							North = CachedSample(npc.Center -
								new Vector2(0f, IdleLight.AnchorDistancePx)),
							South = CachedSample(npc.Center +
								new Vector2(0f, IdleLight.AnchorDistancePx)),
						});
					if (step.Active)
					{
						idleLightActive = SteerGlobalNPC.SetSteer(npc,
							SteerMode.BiasToward,
							npc.Center + new Vector2(step.DirX, step.DirY) *
								step.AnchorDistance,
							step.Weight, step.DurationTicks, 0f,
							SteerPriority.Ambient, SteerOwner.IdleLight);
						if (idleLightActive)
							return; // one opinion per think
					}
					else
					{
						ClearIdleLight(npc);
					}
				}
			}
			if (!config.AffinitiesEnabled || strength <= 0f)
				return;

			// --- environmental taste: strongest stimulus wins ---
			float light = Affinities.LightAt(npc.Center);
			float discomfort = 0f;
			Vector2 stimulus = npc.Center;
			bool seek = false; // true: drift toward stimulus (philia)

			// Light: haters in bright light want out; lovers in
			// darkness drift toward glow. Direction from cached
			// neighbour probes, no new sampling cost class.
			// Avoidance has its own knob (#127), independent of
			// the detection bend in PerceptionRange: 0 removes
			// light steering while leaving aquifer, ground,
			// armor, and weapon tastes, and all sight, intact.
			// 1 is the old behaviour; the shared AffinityStrength
			// still applies on the final steer weight below.
			float lightPain = (profile.Light < 0f
				? -profile.Light * MathHelper.Clamp((light - 0.45f) / 0.55f, 0f, 1f)
				: profile.Light * MathHelper.Clamp((0.25f - light) / 0.25f, 0f, 1f))
				* Affinities.LightAvoidanceStrength();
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
			if (target != null && tier >= Intelligence.Cunning &&
				verdict.State != PerceptionState.Unperceived &&
				verdict.State != PerceptionState.LostTrack)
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

		private static IdleLightSample CachedSample(Vector2 pos) =>
			Affinities.TryCachedLightAt(pos, out float value)
				? IdleLightSample.Of(value)
				: IdleLightSample.Missing;

		// Cancel only our own idle steer (#149): the dedicated
		// SteerOwner means taste/flee/territory orders are never
		// cleared by idle bookkeeping.
		private void ClearIdleLight(NPC npc)
		{
			if (!idleLightActive)
				return;
			idleLightActive = false;
			SteerGlobalNPC.ClearSteer(npc, SteerOwner.IdleLight);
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
		// Overrides are config-scoped, not world-scoped, so they
		// survive a world change. Recompile on load anyway: a
		// fresh world must never run on a table compiled against
		// another world's loaded content (#124).
		public override void ClearWorld()
		{
			Affinities.ClearLightCache();
			Affinities.ClearOverrides();
		}
		public override void OnWorldLoad()
		{
			Affinities.ClearLightCache();
			Affinities.RefreshOverrides();
		}
		public override void OnWorldUnload() => Affinities.ClearLightCache();
	}
}
