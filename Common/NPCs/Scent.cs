using System;
using System.Collections.Generic;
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
	// Pheromone / scent trails: the world remembers where things
	// happened, in smell.
	//
	// A coarse sparse grid over the world carries four channels:
	// death (things died here), danger (fighting happened here,
	// a dangerous thing walked through), food (prey, critters,
	// dropped meals), and town (people live here, cooking,
	// lamps, livestock). Deposits decay with channel half-lives,
	// so a killing field smells wrong for minutes, a town smells
	// like town for as long as it stands, and yesterday's fight
	// is a rumour.
	//
	// Every wild creature reads it, in varying degrees. The evils
	// read it strongest and with the sign flipped: corruption and
	// crimson are attracted to death and danger, they come to
	// killing fields. Dungeon and hallow read it at medium
	// strength, dungeon drawn to death, hallow repelled by it.
	// Wilds things barely read it at all, mostly food and fear.
	// Intelligence decides HOW it is read: dumb things follow
	// attractive scent on instinct and ignore danger entirely
	// (a slime following a food trail into your sword is correct),
	// instinct reads the full profile, cunning reads danger as a
	// warning and gives killing fields room, tacticians treat
	// danger as information and town scent as a destination.
	//
	// Scent is smell, not sight: it works in the dark, which is
	// the point, but it is coarse (16-tile cells), slow (think
	// every 30 ticks), and only ever an Ambient steer bias toward
	// a gradient, never toward a player's exact position. It
	// cannot defeat mutual darkness; it can only make a cave
	// where you have been farming feel haunted. Tactics, fleeing,
	// raids, and orders always outrank it.
	//
	// Perf contract: sparse dictionary of touched cells only,
	// lazy decay on access (no grid sweep per tick), deposits
	// throttled per source, readers staggered, gradient is five
	// cell samples. A water-candle dungeon costs dictionary
	// lookups, not scans.
	public enum ScentKind
	{
		Death,
		Danger,
		Food,
		Town,
		// Trail: a recent path through a area, fading quickly; used
		// by creatures to follow routes or avoid freshly-traversed ground.
		Trail,
		// Territory: a claimed ground marker, lingers while a creature
		// holds the ground; used to coordinate territory ownership and
		// enforce local recruitment bounds.
		Territory
	}

	public struct ScentSample
	{
		public float Death;
		public float Danger;
		public float Food;
		public float Town;
		public float Trail;
		public float Territory;
	}

	// Signed taste per channel: -1 repelled, +1 attracted, times
	// Sensitivity (how much of the world this faction reads).
	public struct ScentProfile
	{
		public float Sensitivity;
		public float Death;
		public float Danger;
		public float Food;
		public float Town;
		public float Trail;
		public float Territory;
	}

	public static class Scent
	{
		// 16 tiles per cell. Coarse on purpose: smell does not
		// have pixel precision and neither do we.
		public const float CellPixels = 256f;
		// Hard cap on live cells. Saturation behaviour (#83): at
		// the cap, a deposit still refreshes every cell of its
		// splat that already exists; cells that would be new are
		// dropped, that deposit only. The grid is never cleared
		// wholesale, and no maintenance runs in the deposit path:
		// the periodic Prune (ScentSystem, every 600 ticks) is
		// the one bounded pass that frees decayed cells, after
		// which new cells are accepted again. Worst case at
		// saturation is a dropped trail segment, never lost towns.
		private const int CellCap = 8192;
		private const float CellValueCap = 8f;

		// Half-lives in ticks. Danger fades fast (a fight is
		// news, then it is history), town lingers (people live
		// there), death and food sit between. Trail is quick
		// fading like danger; territory persists like town.
		private static readonly float[] HalfLife =
		{
			60f * 180f, // Death: 3 minutes
			60f * 45f,  // Danger: 45 seconds
			60f * 120f, // Food: 2 minutes
			60f * 600f, // Town: 10 minutes
			60f * 30f,  // Trail: 30 seconds (quick fading)
			60f * 900f, // Territory: 15 minutes (persistent claim)
		};

		private struct Cell
		{
			public float Death;
			public float Danger;
			public float Food;
			public float Town;
			public float Trail;
			public float Territory;
			public int Tick;
		}

		private static readonly Dictionary<long, Cell> Grid =
			new Dictionary<long, Cell>(1024);
		private static readonly List<long> PruneScratch = new List<long>();

		public static int CellCount => Grid.Count;

		public static void Clear() => Grid.Clear();

		private static long Key(int cx, int cy) =>
			((long)cx << 32) | (uint)cy;

		private static void CellCoords(Vector2 pos, out int cx, out int cy)
		{
			cx = (int)Math.Floor(pos.X / CellPixels);
			cy = (int)Math.Floor(pos.Y / CellPixels);
		}

		// Decay a cell in place to now. Lazy: cells nobody
		// touches cost nothing, however long they sit.
		private static void Decay(ref Cell cell, int now)
		{
			int dt = now - cell.Tick;
			if (dt <= 0)
				return;
			cell.Death *= MathF.Pow(0.5f, dt / HalfLife[0]);
			cell.Danger *= MathF.Pow(0.5f, dt / HalfLife[1]);
			cell.Food *= MathF.Pow(0.5f, dt / HalfLife[2]);
			cell.Town *= MathF.Pow(0.5f, dt / HalfLife[3]);
			cell.Trail *= MathF.Pow(0.5f, dt / HalfLife[4]);
			cell.Territory *= MathF.Pow(0.5f, dt / HalfLife[5]);
			cell.Tick = now;
		}

		// Deposit with a small splat: centre full, orthogonal
		// neighbours 40%, diagonals 20%. Smell spreads; a
		// single-cell spike would read as a wall, not a trail.
		public static void Deposit(Vector2 pos, ScentKind kind, float amount)
		{
			if (amount <= 0f || float.IsNaN(amount) ||
				float.IsInfinity(amount) ||
				float.IsNaN(pos.X) || float.IsNaN(pos.Y))
				return;
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			CellCoords(pos, out int cx, out int cy);
			int now = (int)Main.GameUpdateCount;
			for (int dx = -1; dx <= 1; dx++)
			for (int dy = -1; dy <= 1; dy++)
			{
				float falloff = dx == 0 && dy == 0 ? 1f
					: dx == 0 || dy == 0 ? 0.4f : 0.2f;
				long key = Key(cx + dx, cy + dy);
				if (!Grid.TryGetValue(key, out Cell cell))
				{
					// Saturated: drop this new cell only and
					// keep going. Returning here would skip
					// refreshing the splat's later cells, and
					// which cells lost their update would
					// depend on splat order (#83).
					if (Grid.Count >= CellCap)
						continue;
					cell = new Cell { Tick = now };
				}
				Decay(ref cell, now);
				float add = amount * falloff;
				switch (kind)
				{
					case ScentKind.Death:
						cell.Death = Math.Min(CellValueCap, cell.Death + add);
						break;
					case ScentKind.Danger:
						cell.Danger = Math.Min(CellValueCap, cell.Danger + add);
						break;
					case ScentKind.Food:
						cell.Food = Math.Min(CellValueCap, cell.Food + add);
						break;
					case ScentKind.Town:
						cell.Town = Math.Min(CellValueCap, cell.Town + add);
						break;
					case ScentKind.Trail:
						cell.Trail = Math.Min(CellValueCap, cell.Trail + add);
						break;
					case ScentKind.Territory:
						cell.Territory = Math.Min(CellValueCap, cell.Territory + add);
						break;
					default:
						// Future ScentKind values: silently ignored to avoid
						// breaking existing deposits; await deliberate
						// addition of new channels.
						break;
				}
				Grid[key] = cell;
			}

		}

		// Deposit a trail marker at a recent path position. Quick-fading
		// channel: creatures passing through leave trace traffic behind.
		// Returns false if the channel is disabled.
		public static bool DepositTrail(Vector2 pos, float amount)
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.ScentEnabled || !config.ScentTrailEnabled ||
				config.Level == MoonlitNeighborsLevel.Calm)
				return false;
			Deposit(pos, ScentKind.Trail, amount);
			return true;
		}

		// Deposit a territory claim marker at a creature's home position.
		// Slow-fading channel: marks ground a creature holds.
		// Returns false if the channel is disabled.
		public static bool DepositTerritory(Vector2 pos, float amount)
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.ScentEnabled || !config.ScentTerritoryEnabled ||
				config.Level == MoonlitNeighborsLevel.Calm)
				return false;
			Deposit(pos, ScentKind.Territory, amount);
			return true;
		}

		// Raw decayed channel values at a position. Missing
		// cell is clean air: all zeros, no allocation.
		public static ScentSample Sample(Vector2 pos)
		{
			CellCoords(pos, out int cx, out int cy);
			if (!Grid.TryGetValue(Key(cx, cy), out Cell cell))
				return default;
			int now = (int)Main.GameUpdateCount;
			Decay(ref cell, now);
			Grid[Key(cx, cy)] = cell;
			return new ScentSample
			{
				Death = cell.Death,
				Danger = cell.Danger,
				Food = cell.Food,
				Town = cell.Town,
				Trail = cell.Trail,
				Territory = cell.Territory,
			};
		}

		// How good this spot smells to this profile. Log-compressed
		// so a massacre is worse than a death but not fifty times
		// worse; smell saturates. Trail signals recent path traffic;
		// territory signals claimed ground.
		public static float Score(Vector2 pos, ScentProfile profile)
		{
			ScentSample s = Sample(pos);
			return profile.Sensitivity * (
				profile.Death * MathF.Log(1f + s.Death) +
				profile.Danger * MathF.Log(1f + s.Danger) +
				profile.Food * MathF.Log(1f + s.Food) +
				profile.Town * MathF.Log(1f + s.Town) +
				profile.Trail * MathF.Log(1f + s.Trail) +
				profile.Territory * MathF.Log(1f + s.Territory));
		}

		// Hunger-weighted score (#136): the Food term is scaled by
		// the creature's current hunger response, so a starving
		// beast chases food scent harder and a satiated one barely
		// reads it. With ecology off, or for an exempt creature,
		// this is exactly Score: hunger never invents a pull that
		// scent alone would not have made.
		public static float ScoreHungry(Vector2 pos, ScentProfile profile,
			float foodMultiplier)
		{
			if (foodMultiplier == 1f)
				return Score(pos, profile);
			ScentSample s = Sample(pos);
			return profile.Sensitivity * (
				profile.Death * MathF.Log(1f + s.Death) +
				profile.Danger * MathF.Log(1f + s.Danger) +
				profile.Food * foodMultiplier * MathF.Log(1f + s.Food) +
				profile.Town * MathF.Log(1f + s.Town) +
				profile.Trail * MathF.Log(1f + s.Trail) +
				profile.Territory * MathF.Log(1f + s.Territory));
		}

		// Food response for a creature right now: 1 when ecology is
		// off or the creature is exempt, otherwise the hunger curve
		// for its tracked level (HungerGlobalNPC, spawn value until
		// its first think lands).
		public static float FoodMultiplierFor(NPC npc, EnemyTraits traits)
		{
			if (!Hunger.Enabled || !Hunger.Eligible(traits))
				return 1f;
			float level = npc.GetGlobalNPC<HungerGlobalNPC>().HungerLevel;
			return Hunger.ResponseFor(npc, traits, level);
		}

		// Faction reading strength and sign. Evils strongest and
		// attracted to death/danger; dungeon/hallow medium, signs
		// opposed; wilds weak, food and fear only. The rest sit
		// between, each with a readable character.
		public static ScentProfile ProfileFor(Faction faction) =>
			faction switch
			{
				Faction.Corruption => new ScentProfile
					{ Sensitivity = 1f, Death = 0.8f, Danger = 0.5f,
					  Food = 0.4f, Town = 0.9f, Trail = 0.6f, Territory = 0.7f },
				Faction.Crimson => new ScentProfile
					{ Sensitivity = 1f, Death = 1f, Danger = 0.4f,
					  Food = 0.7f, Town = 0.9f, Trail = 0.6f, Territory = 0.7f },
				Faction.Dungeon => new ScentProfile
					{ Sensitivity = 0.65f, Death = 0.6f, Danger = -0.3f,
					  Food = 0.1f, Town = 0.5f, Trail = -0.2f, Territory = -0.3f },
				Faction.Hallow => new ScentProfile
					{ Sensitivity = 0.65f, Death = -0.8f, Danger = -0.5f,
					  Food = 0.3f, Town = 0.4f, Trail = -0.2f, Territory = -0.3f },
				Faction.Underworld => new ScentProfile
					{ Sensitivity = 0.55f, Death = 0.5f, Danger = 0.2f,
					  Food = 0f, Town = 0.6f, Trail = 0.4f, Territory = 0.5f },
				Faction.Jungle => new ScentProfile
					{ Sensitivity = 0.5f, Death = 0.3f, Danger = -0.6f,
					  Food = 0.8f, Town = 0.3f, Trail = 0.4f, Territory = 0.5f },
				Faction.Ocean => new ScentProfile
					{ Sensitivity = 0.45f, Death = 0.2f, Danger = -0.5f,
					  Food = 0.7f, Town = 0.2f, Trail = 0.3f, Territory = 0.4f },
				Faction.Snow => new ScentProfile
					{ Sensitivity = 0.4f, Death = 0.1f, Danger = -0.7f,
					  Food = 0.6f, Town = 0.3f, Trail = 0.3f, Territory = 0.4f },
				Faction.Desert => new ScentProfile
					{ Sensitivity = 0.4f, Death = 0f, Danger = -0.6f,
					  Food = 0.5f, Town = 0.4f, Trail = 0.3f, Territory = 0.4f },
				_ => new ScentProfile // Wilds: weak, animal reading
					{ Sensitivity = 0.3f, Death = -0.2f, Danger = -0.8f,
					  Food = 0.9f, Town = 0.2f, Trail = 0.5f, Territory = 0.3f },
			};

		// Intelligence bends the faction profile. Dumb follows
		// attractive scent and ignores every warning. Cunning
		// amplifies warnings and discounts lures. Tactician
		// amplifies warnings further but keeps town scent at
		// full value: that one is a destination, not a lure.
		// Unknown modded enemies read at weather strength, same
		// safe-fallback rule as affinities.
		public static ScentProfile ProfileFor(NPC npc, EnemyTraits traits)
		{
			ScentProfile p = ProfileFor(ModCallApi.FactionFor(npc));
			switch (Behaviour.TierFor(npc, traits))
			{
				case Intelligence.Dumb:
					p.Death = Math.Max(0f, p.Death);
					p.Danger = Math.Max(0f, p.Danger);
					p.Food = Math.Max(0f, p.Food);
					p.Town = Math.Max(0f, p.Town);
					p.Trail = Math.Max(0f, p.Trail);
					p.Territory = Math.Max(0f, p.Territory);
					p.Sensitivity *= 0.8f;
					break;
				case Intelligence.Cunning:
					p.Death = p.Death < 0f ? p.Death * 1.4f : p.Death * 0.6f;
					p.Danger = p.Danger < 0f ? p.Danger * 1.4f : p.Danger * 0.6f;
					p.Food *= 0.6f;
					p.Town *= 0.8f;
					p.Trail *= 0.6f;
					p.Territory *= 0.6f;
					break;
				case Intelligence.Tactician:
					p.Death = p.Death < 0f ? p.Death * 1.6f : p.Death * 0.5f;
					p.Danger = p.Danger < 0f ? p.Danger * 1.6f : p.Danger * 0.5f;
					p.Food *= 0.4f;
					p.Trail *= 0.5f;
					p.Territory *= 0.5f;
					// Town stays full: deliberate.
					break;
			}
			if (traits.Handling == Handling.AmbientOnly)
				p.Sensitivity = Math.Min(p.Sensitivity, 0.35f);
			// Disabled channels must not leak through a previously
			// deposited marker: zero the profile term when the kill
			// switch is off, so disabled signals score zero instead
			// of their lingering value.
			var cfg = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (cfg == null || !cfg.ScentTrailEnabled)
				p.Trail = 0f;
			if (cfg == null || !cfg.ScentTerritoryEnabled)
				p.Territory = 0f;
			return p;
		}

		internal static void Prune(int now, bool aggressive = false)
		{
			float floor = aggressive ? 0.05f : 0.01f;
			PruneScratch.Clear();
			foreach (KeyValuePair<long, Cell> kv in Grid)
			{
				Cell cell = kv.Value;
				Decay(ref cell, now);
				if (cell.Death < floor && cell.Danger < floor &&
					cell.Food < floor && cell.Town < floor &&
					cell.Trail < floor && cell.Territory < floor)
					PruneScratch.Add(kv.Key);
				else if (cell.Tick != kv.Value.Tick)
					Grid[kv.Key] = cell;
			}
			for (int i = 0; i < PruneScratch.Count; i++)
				Grid.Remove(PruneScratch[i]);
			// Still at the cap after pruning: the world is
			// saturated with fresh scent. Stay full (#83): new
			// cells are dropped by Deposit until a later prune
			// frees decayed ones. Never clear the whole grid;
			// that erased every trail in the world, towns
			// included, for one deposit.
		}
	}

	// Deposits from creature events, reads on a staggered think.
	public class ScentGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private int lastDangerDepositTick = -100000;
		// Trail deposit throttle state (#336): last deposit tick and
		// position, so we only lay down a new trail segment when the
		// creature has moved far enough.
		private int lastTrailDepositTick = -100000;
		private Vector2 lastTrailPosition = Vector2.Zero;

		private void ResetState()
		{
			lastDangerDepositTick = -100000;
			lastTrailDepositTick = -100000;
			lastTrailPosition = Vector2.Zero;
		}

		public override void SetDefaults(NPC npc) => ResetState();
		public override void OnSpawn(NPC npc, IEntitySource source) =>
			ResetState();

		private static bool Enabled
		{
			get
			{
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				return config != null && config.ScentEnabled &&
					config.Level != MoonlitNeighborsLevel.Calm;
			}
		}

		// Trail channel kill switch (#336): quick-fading path traffic.
		private static bool TrailEnabled
		{
			get
			{
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				return config != null && config.ScentEnabled &&
					config.ScentTrailEnabled &&
					config.Level != MoonlitNeighborsLevel.Calm;
			}
		}

		public override void OnKill(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient || !Enabled)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.IsSegment)
				return; // one death, not twelve
			if (traits.IsCritter)
			{
				// Prey died here. Food first, death second:
				// this is what draws the next predator in. Nearby
				// hungry creatures that could eat it feed on the
				// spot (#136): their hunger drops now, and the
				// scent food term above is what draws the rest in.
				Scent.Deposit(npc.Center, ScentKind.Food, 0.8f);
				Scent.Deposit(npc.Center, ScentKind.Death, 0.3f);
				NotifyNearbyFed(npc.Center);
				return;
			}
			if (traits.IsTown)
			{
				Scent.Deposit(npc.Center, ScentKind.Death, 2f);
				Scent.Deposit(npc.Center, ScentKind.Danger, 1f);
				return;
			}
			if (traits.IsFriendly)
				return;
			float amount = traits.IsBoss
				? 4f
				: MathHelper.Clamp(
					0.6f + 0.3f * MathF.Log10(Math.Max(10, npc.lifeMax)),
					0.6f, 2f);
			Scent.Deposit(npc.Center, ScentKind.Death, amount);
		}

		// Creatures in eating range of fresh prey feed on the spot
		// (#136): drop their hunger. Bounded scan (the same class
		// as the town-life neighbour passes), only on kills, never
		// in the per-tick path. Orders and engaged creatures do not
		// stop to eat: a fleeing or raiding creature leaves the kill
		// for the hungry ones behind it.
		private static void NotifyNearbyFed(Vector2 center)
		{
			if (!Hunger.Enabled)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.EcologyStrength <= 0f)
				return;
			const float eatRangeSq = 320f * 320f;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (other == null || !other.active || other.life <= 0)
					continue;
				if (Vector2.DistanceSquared(other.Center, center) >
					eatRangeSq)
					continue;
				EnemyTraits t = TraitClassifier.Classify(other);
				if (!Hunger.Eligible(t))
					continue;
				var morale = other.GetGlobalNPC<MoraleGlobalNPC>();
				if (morale.IsFleeing || morale.IsLeader || morale.IsScout ||
					other.GetGlobalNPC<RaidNPC>().IsRaid)
					continue;
				other.GetGlobalNPC<HungerGlobalNPC>().NoteFed(Hunger.FeedDrop);
			}
		}

		public override void OnHitByItem(NPC npc, Player player, Item item,
			NPC.HitInfo hit, int damageDone) =>
			NoteFight(npc, damageDone);

		public override void OnHitByProjectile(NPC npc, Projectile projectile,
			NPC.HitInfo hit, int damageDone)
		{
			// Only player-side violence smells like danger.
			// Enemy-on-enemy theatre is their own business.
			if (projectile.owner < 0 || projectile.owner >= Main.maxPlayers)
				return;
			NoteFight(npc, damageDone);
		}

		private void NoteFight(NPC npc, int damageDone)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient ||
				damageDone <= 0)
				return;
			int now = (int)Main.GameUpdateCount;
			if (now - lastDangerDepositTick < 45)
				return;
			lastDangerDepositTick = now;
			if (!Enabled)
				return;
			float amount = MathHelper.Clamp(
				0.15f + damageDone / (float)Math.Max(1, npc.lifeMax),
				0.15f, 0.6f);
			Scent.Deposit(npc.Center, ScentKind.Danger, amount);
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			// Probe scope is inside the think gate (#69): timing
			// every PostAI call would bury the think cost in the
			// 29 gated-out calls per cycle, same trap as timing
			// RaidSystem's gated-out ticks.
			if ((now + npc.whoAmI * 11) % 30 != 0)
				return;
			using (PerfProbe.Start(PerfProbe.Path.ScentThink))
				Think(npc, now);
		}

		private void Think(NPC npc, int now)
		{
			// 30-tick think, phase offset from affinities (15-tick,
			// *7) so the two ambient layers do not stack frames.
			if (!Enabled || !npc.active || npc.life <= 0)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			float strength = MathHelper.Clamp(config.ScentStrength, 0f, 2f);
			if (strength <= 0f)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);

			// Emitters: critters smell like food, town NPCs smell
			// like town. Slow stagger, tiny deposits; the trail
			// is the accumulation, not any single deposit.
			if (traits.IsCritter)
			{
				if ((now + npc.whoAmI * 13) % 600 < 30)
					Scent.Deposit(npc.Center, ScentKind.Food, 0.15f);
				return;
			}
			if (traits.IsTown)
			{
				if ((now + npc.whoAmI * 13) % 900 < 30)
					Scent.Deposit(npc.Center, ScentKind.Town, 0.2f);
				return;
			}
			if (traits.Handling == Handling.Exempt || traits.IsSegment ||
				traits.IsEventEnemy || traits.IsBoss || traits.IsFriendly)
				return;
			// Trail deposit (#336): a moving creature leaves trace traffic
			// behind it. Throttled per-source: only deposit when the creature
			// has moved far enough to make a new trail segment. One deposit
			// per think tick at most.
			if (TrailEnabled && traits.Handling != Handling.AmbientOnly)
			{
				if (now - lastTrailDepositTick >= 60 &&
					(npc.Center - lastTrailPosition).LengthSquared() > 160f * 160f)
				{
					Scent.DepositTrail(npc.Center, 0.25f);
					lastTrailDepositTick = now;
					lastTrailPosition = npc.Center;
				}
			}

			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			if (morale.IsFleeing || morale.IsLeader || morale.IsScout ||
				npc.GetGlobalNPC<RaidNPC>().IsRaid)
				return; // orders outrank smell
			if (PerfSystem.Degraded)
				return; // ambient layer sheds first
			if (MoraleSystem.NearestPlayerIdle(npc.Center))
				return; // AFK farm friendly, same as everywhere

			Intelligence tier = Behaviour.TierFor(npc, traits);
			// Already fighting someone it can see: tactics own
			// this enemy, scent waits. Dumb is exempt from
			// perception and from this: following a food trail
			// mid-fight is exactly its character.
			if (tier != Intelligence.Dumb)
			{
				PerceptionVerdict verdict = Perception.Cached(npc);
				if (verdict.State == PerceptionState.Perceived &&
					Perception.CachedFresh(verdict))
					return;
			}

			ScentProfile profile = Scent.ProfileFor(npc, traits);
			if (profile.Sensitivity <= 0.01f)
				return;

			// Hunger bends the food term only (#136): a starving
			// creature follows food scent harder, a fed one mostly
			// ignores it. Ecology off or exempt reads at 1x, exactly
			// the plain Score path below.
			float foodMult = Scent.FoodMultiplierFor(npc, traits);

			// Gradient ascent on smell: five samples, move toward
			// the best-smelling neighbour if it beats here by
			// enough to matter. The same rule walks a wilds beast
			// out of a killing field (least-bad neighbour) and
			// walks an evil into one (best neighbour).
			float here = Scent.ScoreHungry(npc.Center, profile, foodMult);
			Vector2 bestDir = Vector2.Zero;
			float bestScore = here;
			const float probe = 192f;
			Probe(new Vector2(probe, 0f));
			Probe(new Vector2(-probe, 0f));
			Probe(new Vector2(0f, probe));
			Probe(new Vector2(0f, -probe));
			void Probe(Vector2 offset)
			{
				float s = Scent.ScoreHungry(npc.Center + offset, profile, foodMult);
				if (s > bestScore) { bestScore = s; bestDir = offset; }
			}

			float improvement = bestScore - here;
			if (bestDir == Vector2.Zero || improvement < 0.04f)
				return; // content, or clean air: vanilla stands

			float tierCap = tier switch
			{
				Intelligence.Dumb => 0.14f,
				Intelligence.Instinct => 0.16f,
				Intelligence.Cunning => 0.18f,
				_ => 0.2f,
			};
			float weight = MathHelper.Clamp(
				(0.05f + improvement * 0.12f) * profile.Sensitivity,
				0f, tierCap) * strength;
			if (weight < 0.01f)
				return;
			SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
				npc.Center + bestDir * 1.5f, weight, 40, 0f,
				SteerPriority.Ambient, SteerOwner.Scent);
		}
	}

	// World-side deposits: town anchor, player trail and death,
	// dropped food. Plus pruning and world lifecycle.
	public class ScentSystem : ModSystem
	{
		private int timer;
		private readonly bool[] playerWasDead = new bool[Main.maxPlayers];

		// World change resets all of this system's state, not
		// just the grid (#83): a stale timer shifts every
		// deposit phase in the new world, and a stale
		// playerWasDead suppresses (or fakes) the death deposit
		// for a player who died in the previous world.
		private void ResetWorldState()
		{
			Scent.Clear();
			timer = 0;
			Array.Clear(playerWasDead, 0, playerWasDead.Length);
		}

		public override void ClearWorld() => ResetWorldState();
		public override void OnWorldLoad() => ResetWorldState();
		public override void OnWorldUnload() => ResetWorldState();

		public override void PostUpdateWorld()
		{
			using (PerfProbe.Start(PerfProbe.Path.ScentSystem))
				PostUpdateWorldInner();
		}

		private void PostUpdateWorldInner()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.ScentEnabled ||
				config.Level == MoonlitNeighborsLevel.Calm)
				return;
			timer++;
			int now = (int)Main.GameUpdateCount;

			// Player trail + death: a dangerous thing walked
			// through here. Faint, fast-decaying; cunning things
			// read it as a warning, evils read it as an invitation.
			if (timer % 60 == 0)
			{
				for (int i = 0; i < Main.maxPlayers; i++)
				{
					Player p = Main.player[i];
					if (p == null || !p.active)
					{
						playerWasDead[i] = false;
						continue;
					}
					if (p.dead && !playerWasDead[i])
					{
						Scent.Deposit(p.Center, ScentKind.Death, 2f);
						Scent.Deposit(p.Center, ScentKind.Danger, 1.5f);
					}
					playerWasDead[i] = p.dead;
					if (!p.dead && p.velocity.LengthSquared() > 1f)
						Scent.Deposit(p.Center, ScentKind.Danger, 0.12f);
				}
			}

			// Town anchor: the standing smell of people living
			// somewhere. Scales with housed population, capped.
			if (timer % 300 == 0 && TownAnchor.HasTown)
			{
				float amount = MathHelper.Clamp(
					0.5f + 0.15f * TownAnchor.HousedNpcCount, 0.5f, 2f);
				Scent.Deposit(TownAnchor.AnchorWorld,
					ScentKind.Town, amount);
			}

			// Dropped food smells like food. Item scan is small
			// and slow; shed it entirely when frames run long.
			if (timer % 300 == 150 && !PerfSystem.Degraded)
			{
				for (int i = 0; i < Main.maxItems; i++)
				{
					Item item = Main.item[i];
					if (item == null || !item.active || item.IsAir)
						continue;
					if (item.consumable && item.healLife > 0)
						Scent.Deposit(item.Center, ScentKind.Food, 0.3f);
				}
			}

			if (timer % 600 == 0)
				Scent.Prune(now);
		}
	}
}
