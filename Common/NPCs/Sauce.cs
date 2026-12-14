using System;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.Ledger;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	// The sauce, made explicit: two kinds of knowledge.
	//
	// DIRECTOR knowledge (DirectorSystem + ThreatLedger + RaidSystem):
	// attention, era, faction grudge/fear/truce, probe arcs, raid
	// composition, who farmed whom. Campaign-scale, remembered across
	// nights, never shown to an individual enemy.
	//
	// TROOP knowledge (this file, and Behaviour's per-NPC cache): a stale local snapshot. Where the player was when last
	// seen, which way they faced, roughly how far. No weapon class, no
	// potion timer, no ledger, no town anchor, no other players.
	// A watcher that loses sight keeps walking to where you *were*.
	// That asymmetry is the watcher feel in miniature: the
	// campaign knows you, the individual enemy only glimpsed you.
	//
	// #54 closed the known leak: Behaviour.AdaptToPlayer now reads
	// a per-NPC stale perception cache (observed swing / being hit /
	// witnessed drink, light-aware range), not a global player read.
	public struct TroopPerception
	{
		public Vector2 LastSeenCenter; // snapshot, goes stale
		public int LastSeenTick;
		public int PlayerFacing;       // -1 / 1 at snapshot time
		public float DistanceBand;     // rounded, not exact
		public bool HasSeen;

		public int AgeTicks(int now) => HasSeen ? now - LastSeenTick : int.MaxValue;
	}

	public enum SaucePhase
	{
		None,
		Watch,    // hold at screen edge, do not approach
		Orbit,    // instinct weirdness: circle a point near you
		Feint,    // tactician: short approach, then think better of it
		Withdraw  // leave; the report is the point, not the fight
	}

	// Rare ambient presence. Not a raid, not a scout with a job:
	// one enemy that stops at the edge of your light, watches, and
	// leaves. Capped at 2 world-wide, 1 per player, long cooldowns,
	// night-weighted. If it happened constantly it would stop being
	// vanilla+ and start being a gimmick, so it mostly doesn't.
	public class SauceGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private SaucePhase phase = SaucePhase.None;
		private int phaseUntilTick;
		private int cooldownUntilTick;
		private int targetPlayer = -1;
		private string targetKey = "";
		private float orbitSign = 1f;
		private TroopPerception perception;

		public SaucePhase Phase =>
			(int)Main.GameUpdateCount < phaseUntilTick ? phase : SaucePhase.None;
		public bool OnCooldown => (int)Main.GameUpdateCount < cooldownUntilTick;

		private void ResetState()
		{
			phase = SaucePhase.None;
			phaseUntilTick = 0;
			cooldownUntilTick = 0;
			targetPlayer = -1;
			targetKey = "";
			orbitSign = 1f;
			perception = default;
		}

		public override void SetDefaults(NPC npc) => ResetState();
		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		// Director-side assignment. The director chose this enemy;
		// the enemy itself only gets the perception snapshot below.
		public bool BeginWatch(NPC npc, Player player, Intelligence tier)
		{
			int now = (int)Main.GameUpdateCount;
			if (Phase != SaucePhase.None || OnCooldown)
				return false;
			targetPlayer = player.whoAmI;
			targetKey = player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			orbitSign = npc.whoAmI % 2 == 0 ? 1f : -1f;
			perception = Snapshot(npc, player, now);
			phase = tier switch
			{
				Intelligence.Instinct => SaucePhase.Orbit,
				Intelligence.Tactician => SaucePhase.Feint,
				_ => SaucePhase.Watch
			};
			// Watch long enough to be noticed, not long enough to farm.
			phaseUntilTick = now + (phase == SaucePhase.Feint
				? 60 * 2
				: 60 * Main.rand.Next(4, 8));
			cooldownUntilTick = phaseUntilTick + 60 * 90;
			return true;
		}

		private static TroopPerception Snapshot(NPC npc, Player player, int now)
		{
			float dist = Vector2.Distance(npc.Center, player.Center);
			return new TroopPerception
			{
				LastSeenCenter = player.Center,
				LastSeenTick = now,
				PlayerFacing = player.direction,
				DistanceBand = MathF.Round(dist / 200f) * 200f,
				HasSeen = true
			};
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			if ((now + npc.whoAmI) % 20 != 0)
				return;
			if (phase == SaucePhase.None)
				return;
			if (now >= phaseUntilTick)
			{
				// Watch/orbit/feint all end the same way: it leaves.
				// No reward, no punishment, just "it was there."
				if (phase != SaucePhase.Withdraw)
				{
					phase = SaucePhase.Withdraw;
					phaseUntilTick = now + 60 * 4;
				}
				else
				{
					phase = SaucePhase.None;
					targetPlayer = -1;
					SteerGlobalNPC.ClearSteer(npc, SteerOwner.Sauce);
					return;
				}
			}

			Player player = targetPlayer >= 0 && targetPlayer < Main.maxPlayers
				? Main.player[targetPlayer] : null;
			bool playerValid = player != null && player.active && !player.dead &&
				player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey == targetKey;
			if (!playerValid || !BehaviourSystem.Usable(npc) ||
				npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing)
			{
				phase = SaucePhase.None;
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.Sauce);
				return;
			}

			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null && config.Level == MoonlitNeighborsLevel.Calm)
			{
				phase = SaucePhase.None;
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.Sauce);
				return;
			}

			float dist = Vector2.Distance(npc.Center, player.Center);
			// Perception refresh is local, lossy, and gated by
			// mutual darkness: only inside the watch band AND
			// actually perceivable (lit player / close enough).
			// Go dark or sprint away and the snapshot stays
			// behind you; the watcher watches where you were.
			PerceptionVerdict verdict = Perception.Evaluate(npc, player);
			if (dist < 1400f &&
				(verdict.State == PerceptionState.Perceived ||
				 verdict.State == PerceptionState.Disabled))
				perception = Snapshot(npc, player, now);

			// Noticed: player turns toward it or closes in. Watchers
			// do not want the fight, they want the report.
			bool playerFacingIt =
				Math.Sign(npc.Center.X - player.Center.X) == player.direction;
			if (phase == SaucePhase.Watch &&
				(dist < 520f || (playerFacingIt && dist < 700f &&
					perception.AgeTicks(now) > 60)))
			{
				phase = SaucePhase.Withdraw;
				phaseUntilTick = now + 60 * 4;
			}

			switch (phase)
			{
				case SaucePhase.Watch:
					// Hold at the edge of the light, offset to one
					// side so it is not dead-centre in your path.
					Vector2 watchAnchor = perception.LastSeenCenter +
						new Vector2(orbitSign * 120f, -60f);
					SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
						watchAnchor, 0.24f, 25, 780f,
						SteerPriority.Normal, SteerOwner.Sauce);
					break;
				case SaucePhase.Orbit:
					// Instinct weirdness: circle a point near the
					// player instead of beelining. Beasts, not plans.
					float angle = now * 0.02f * orbitSign;
					Vector2 orbitAnchor = perception.LastSeenCenter +
						new Vector2(MathF.Cos(angle), MathF.Sin(angle) * 0.4f) * 420f;
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						orbitAnchor, 0.18f, 25, 0f,
						SteerPriority.Normal, SteerOwner.Sauce);
					break;
				case SaucePhase.Feint:
					// Approach on a flank, briefly. Phase expiry
					// turns this into Withdraw: it was testing you.
					Vector2 feintAnchor = perception.LastSeenCenter +
						new Vector2(orbitSign * 300f, -40f);
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						feintAnchor, 0.26f, 25, 0f,
						SteerPriority.Normal, SteerOwner.Sauce);
					break;
				case SaucePhase.Withdraw:
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
						perception.LastSeenCenter, 0.30f, 25, 0f,
						SteerPriority.High, SteerOwner.Sauce);
					break;
			}
		}
	}

	// Director-side picker. Throttled, capped, gated like every
	// other ambient system: Calm/idle/low-pressure/truce/event/raid
	// all excluded, builders at town left alone, dumb stays dumb
	// (a watching slime is just a slime).
	public class SauceSystem : ModSystem
	{
		private const int MaxWatchers = 2;
		private int timer = 137; // phase-offset, no scan alignment

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (++timer < 300) // consider a watcher every 5s at most
				return;
			timer = 0;

			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm)
				return;
			if (TraitClassifier.EventActive() || RaidSystem.IsRaidActive)
				return;
			// Night-weighted: daytime watchers are rare and only
			// tacticians, dusk/night is when presence reads.
			bool night = !Main.dayTime;
			if (!night && Main.rand.NextFloat() < 0.85f)
				return;

			int active = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC n = Main.npc[i];
				if (n != null && n.active &&
					n.GetGlobalNPC<SauceGlobalNPC>().Phase != SaucePhase.None)
					active++;
			}
			if (active >= MaxWatchers)
				return;

			for (int p = 0; p < Main.maxPlayers; p++)
			{
				Player player = Main.player[p];
				if (player == null || !player.active || player.dead)
					continue;
				if (MoraleSystem.IsPlayerIdle(p))
					continue; // builder/farmer: no audience required
				var hp = player.GetModPlayer<MoonlitNeighborsPlayer>();
				if (hp.TargetWeight < 0.3f)
					continue; // asked for quiet, gets quiet
				// At town, town life is the show. Watchers are for
				// explorers and fighters out in the world.
				if (Vector2.Distance(player.Center, RaidSystem.TownAnchor()) < 900f)
					continue;
				// Challenge players get noticed more; that is the deal.
				float chance = 0.10f * MathHelper.Clamp(hp.TargetWeight, 0.3f, 1.8f);
				if (Main.rand.NextFloat() > chance)
					continue;
				if (TryAssignWatcher(player, night))
					return; // one new watcher per consideration
			}
		}

		private static bool TryAssignWatcher(Player player, bool night)
		{
			ThreatLedger ledger = ThreatLedger.Instance;
			string key = player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (!BehaviourSystem.Usable(npc))
					continue;
				float dist = Vector2.Distance(npc.Center, player.Center);
				if (dist < 650f || dist > 1300f)
					continue; // already fighting you, or too far to read
				EnemyTraits traits = TraitClassifier.Classify(npc);
				if (traits.Handling != Handling.Steerable &&
					traits.Handling != Handling.MayFlee)
					continue;
				if (traits.IsSegment || traits.IsEventEnemy)
					continue;
				Intelligence tier = Behaviour.TierFor(npc, traits);
				if (tier == Intelligence.Dumb)
					continue;
				if (!night && tier != Intelligence.Tactician)
					continue;
				var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
				if (npc.GetGlobalNPC<RaidNPC>().IsRaid ||
					morale.IsLeader || morale.IsScout || morale.IsFleeing ||
					npc.GetGlobalNPC<BehaviourGlobalNPC>().Panic != PanicMode.None ||
					npc.GetGlobalNPC<SteerGlobalNPC>().IsSteering)
					continue;
				if (ledger != null &&
					ledger.Of(ModCallApi.FactionFor(npc)).IsAtTruce(key))
					continue;
				// A watcher must be able to see what it watches:
				// no assignment onto an unperceived player in
				// the dark. A lit player at the edge of light
				// is exactly the intended case.
				PerceptionVerdict pv = Perception.Evaluate(npc, player);
				if (pv.State == PerceptionState.Unperceived ||
					pv.State == PerceptionState.LostTrack)
					continue;
				if (npc.GetGlobalNPC<SauceGlobalNPC>().BeginWatch(npc, player, tier))
					return true;
			}
			return false;
		}
	}
}
