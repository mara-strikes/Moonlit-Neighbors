using System;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	// Hearing (#130): investigate a nearby noise without revealing the player.
	//
	// Loud player actions (swings, shots, pick work) leave a coarse noise
	// event here. A nearby enemy that has NOT perceived the player may
	// drift to the neighbourhood of that noise and stop there, unsure.
	// Hearing never calls Perception.NoteSeen/Evaluate for the noise, never
	// writes npc.target, and never updates last-seen: the enemy learns
	// that something loud happened, and roughly where, nothing more.
	// If it then sees the player, ordinary perception takes over.
	//
	// Coarse on purpose: events snap to a 128px grid. Walls muffle (solid
	// tiles on the line to the noise cut the range), rain muffles, and
	// dumb enemies ignore noise entirely (a slime has no curiosity).
	// Steer-only, Ambient-adjacent Normal priority under its own owner:
	// tactics, flee, raid orders and scent all outrank or preempt it.
	// Cost: a 26-tick staggered think per NPC, reading a 32-event ring.

	public struct NoiseEvent
	{
		public Vector2 CoarsePos; // snapped, never the exact player spot
		public float Loudness;   // 0..~1.6 (swing < pick work < gunfire)
		public int PlayerIndex;
		public int Tick;
	}

	public static class Hearing
	{
		public const int NoiseTicks = 60 * 10; // an echo lasts 10 seconds
		private const int RingSize = 32;
		private const float CoarseCell = 128f;
		private static readonly NoiseEvent[] Ring = new NoiseEvent[RingSize];
		private static int ringNext;
		private static int ringCount;

		public static void Clear()
		{
			Array.Clear(Ring, 0, Ring.Length);
			ringNext = 0;
			ringCount = 0;
		}

		// Snap to the centre of a coarse cell: the enemy investigates a
		// neighbourhood, not a person standing in it.
		public static Vector2 Coarsen(Vector2 pos) => new Vector2(
			(float)(Math.Floor(pos.X / CoarseCell) * CoarseCell + CoarseCell * 0.5),
			(float)(Math.Floor(pos.Y / CoarseCell) * CoarseCell + CoarseCell * 0.5));

		public static void Raise(Vector2 pos, float loudness, int playerIndex)
		{
			if (float.IsNaN(pos.X) || float.IsNaN(pos.Y) || loudness <= 0f) return;
			Ring[ringNext] = new NoiseEvent {
				CoarsePos = Coarsen(pos),
				Loudness = MathHelper.Clamp(loudness, 0.05f, 1.6f),
				PlayerIndex = playerIndex,
				Tick = (int)Main.GameUpdateCount,
			};
			ringNext = (ringNext + 1) % RingSize;
			ringCount = Math.Min(RingSize, ringCount + 1);
		}

		public static int Count => ringCount;

		// How far this noise carries to this listener: loudness x tier ear,
		// cut by rain and by solid tiles between listener and noise.
		public static float EffectiveRange(float loudness, float tierEar,
			bool raining, int wallHits)
		{
			float range = loudness * 700f * tierEar;
			if (raining) range *= 0.55f;
			range *= MathF.Pow(0.62f, Math.Min(wallHits, 4));
			return MathHelper.Clamp(range, 0f, 1600f);
		}

		public static float TierEar(Intelligence tier) => tier switch
		{
			Intelligence.Instinct => 0.7f,
			Intelligence.Cunning => 1f,
			Intelligence.Tactician => 1.15f,
			_ => 0f, // Dumb hears nothing worth investigating
		};

		// Solid-tile hits along the line to the noise, sampled every 32px.
		// Ghosts (noTileCollide) hear through walls at full strength.
		public static int WallsBetween(NPC npc, Vector2 pos)
		{
			if (npc.noTileCollide) return 0;
			Vector2 delta = pos - npc.Center;
			float dist = delta.Length();
			int hits = 0;
			int steps = (int)(dist / 32f);
			for (int i = 1; i < steps; i++)
			{
				Vector2 at = npc.Center + delta * (i / (float)steps);
				int tx = (int)(at.X / 16f);
				int ty = (int)(at.Y / 16f);
				if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
				continue;
				Tile tile = Main.tile[tx, ty];
				if (tile != null && tile.HasTile && Main.tileSolid[tile.TileType])
					hits++;
			}
			return hits;
		}

		// Loudest fresh noise this listener can actually hear, or null.
		// Pure selection only: no perception state is touched here.
		public static bool TryGetHeardNoise(NPC npc, float tierEar, int now,
			out NoiseEvent noise)
		{
		noise = default;
		bool raining = Main.raining;
		float bestScore = 0f;
		bool found = false;
		for (int i = 0; i < ringCount; i++)
		{
			NoiseEvent e = Ring[i];
			if (now - e.Tick < 0 || now - e.Tick > NoiseTicks) continue;
			float dist = Vector2.Distance(npc.Center, e.CoarsePos);
			float range = EffectiveRange(e.Loudness, tierEar, raining,
				WallsBetween(npc, e.CoarsePos));
			if (dist > range) continue;
			float score = e.Loudness * (1f - dist / Math.Max(1f, range));
			if (score > bestScore) { bestScore = score; noise = e; found = true; }
		}
		return found;
	}
}

	public class HearingGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private static bool Enabled
		{
			get
			{
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				return config != null && config.HearingEnabled &&
					config.Level != MoonlitNeighborsLevel.Calm;
			}
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient) return;
			int now = (int)Main.GameUpdateCount;
			// 26-tick think, phase offset from scent (30) and affinities (15).
			if ((now + npc.whoAmI * 17) % 26 != 0) return;
			Think(npc, now);
		}

		private void Think(NPC npc, int now)
		{
			if (!Enabled || !npc.active || npc.life <= 0 || Hearing.Count == 0)
				return;
		var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
		float strength = MathHelper.Clamp(config.HearingStrength, 0f, 2f);
		if (strength <= 0f || PerfSystem.Degraded) return;
		EnemyTraits traits = TraitClassifier.Classify(npc);
		if (traits.Handling == Handling.Exempt || traits.IsSegment ||
			traits.IsEventEnemy || traits.IsBoss || traits.IsFriendly ||
			traits.IsTown || traits.IsCritter ||
			traits.Attack == AttackStyle.Passive)
			return;
		Intelligence tier = Behaviour.TierFor(npc, traits);
		float ear = Hearing.TierEar(tier);
		if (ear <= 0f) return; // Dumb stays dumb
		var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
		if (morale.IsFleeing || morale.IsLeader || morale.IsScout ||
			npc.GetGlobalNPC<RaidNPC>().IsRaid)
			return; // orders outrank curiosity
		if (MoraleSystem.NearestPlayerIdle(npc.Center)) return;
		// Already fighting someone it can perceive: tactics own this
		// enemy. Hearing is only for the unperceived, and checking the
		// cached verdict cannot reveal anyone (it is read, not written).
		PerceptionVerdict verdict = Perception.Cached(npc);
		if (verdict.State == PerceptionState.Perceived &&
			Perception.CachedFresh(verdict))
			return;
		if (!Hearing.TryGetHeardNoise(npc, ear, now, out NoiseEvent noise))
			return;
		float dist = Vector2.Distance(npc.Center, noise.CoarsePos);
		if (dist < 160f)
		{
			// Reached the neighbourhood and found nothing precise.
			// Stop here: close enough to look, not close enough to know.
			SteerGlobalNPC.ClearSteer(npc, SteerOwner.Hearing);
			return;
		}
		float tierCap = tier switch
		{
			Intelligence.Instinct => 0.16f,
			Intelligence.Cunning => 0.2f,
			_ => 0.22f,
		};
		float weight = MathHelper.Clamp(
			(0.06f + noise.Loudness * 0.09f) * ear, 0f, tierCap) * strength;
		if (weight < 0.01f) return;
		SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
			noise.CoarsePos, weight, 40, 0f,
			SteerPriority.Normal, SteerOwner.Hearing);
	}
	}

	// Noise is world state: without this the ring leaked into
	// the next world and enemies investigated a loud action
	// from a different save (tick ages are session-relative).
	public class HearingSystem : ModSystem
	{
		public override void ClearWorld() => Hearing.Clear();
		public override void OnWorldUnload() => Hearing.Clear();
	}
}
