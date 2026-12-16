using System;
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

	// Watch facing dwell (#153): separate from the perception
	// snapshot tick above, which refreshes on every perceived
	// PostAI and so reset the old AgeTicks > 60 facing test to
	// ~0 forever for a continuously visible player, while a
	// stale snapshot could react to live facing through cover.
	// Dwell here is how long the player has been continuously
	// observable; facing only counts when observable right now
	// (perceived verdict, clear line), never from a stale
	// snapshot. Callers pass in the verdict they already
	// computed: no new light sampling in here.
	public static class WatchFacing
	{
		public const int DwellTicks = 60;
		public const float CloseDistance = 520f;
		public const float FacingDistance = 700f;

		public static bool ObservableFor(PerceptionState state, bool lineBlocked) =>
			(state == PerceptionState.Perceived ||
				state == PerceptionState.Disabled) && !lineBlocked;

		// dwellSinceTick < 0 means no current dwell. Observability
		// lapsing (darkness, lost track, facing seen through a
		// wall) resets the dwell; snapshot refreshes never touch it.
		public static int AdvanceDwell(int dwellSinceTick, bool observable, int now) =>
			!observable ? -1 :
			dwellSinceTick >= 0 ? dwellSinceTick : now;

		public static bool ShouldWithdraw(bool watching, float dist,
			bool observable, bool playerFacingIt, int now, int dwellSinceTick)
		{
			if (!watching)
				return false;
			if (dist < CloseDistance)
				return true;
			return dist < FacingDistance && observable && playerFacingIt &&
				dwellSinceTick >= 0 && now - dwellSinceTick > DwellTicks;
		}

		// Solid-tile check along a segment, endpoints excluded
		// (centres sit inside bodies / on feet). The caller passes
		// the tile predicate so this stays pure and testable.
		public static bool LineBlocked(Vector2 a, Vector2 b,
			Func<int, int, bool> isSolid)
		{
			float dist = Vector2.Distance(a, b);
			int steps = Math.Max(1, (int)(dist / 8f));
			for (int i = 1; i < steps; i++)
			{
				Vector2 p = Vector2.Lerp(a, b, i / (float)steps);
				if (isSolid((int)(p.X / 16f), (int)(p.Y / 16f)))
					return true;
			}
			return false;
		}

		public static bool SolidTileAt(int tx, int ty)
		{
			if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
				return false;
			Tile t = Main.tile[tx, ty];
			return t != null && t.HasTile && Main.tileSolid[t.TileType];
		}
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
		// #153: continuously-observable dwell for the facing test,
		// independent of perception's snapshot tick (which
		// refreshes whenever the player is seen). -1 = no dwell.
		private int watchDwellSinceTick = -1;
		// Report bookkeeping (#55): where it came from, whose it
		// was, and whether the report already landed. Killing the
		// watcher before Withdraw completes means no report:
		// that is the counterplay, same as killing a scout.
		private Faction reportFaction = Faction.Wilds;
		private EntryArc reportArc = EntryArc.West;
		private bool reported = true;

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
			watchDwellSinceTick = -1;
			reportFaction = Faction.Wilds;
			reportArc = EntryArc.West;
			reported = true;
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
			watchDwellSinceTick = -1;
			reportFaction = ModCallApi.FactionFor(npc);
			reportArc = ArcFrom(npc.Center - player.Center);
			reported = false;
			// Era-scaled weirdness (#55): pre-hardmode is curious
			// (orbit/watch only, no feints even from tacticians),
			// hardmode tests you, post-Plantera may come paired
			// (picker-side). Boldness grows with the world.
			bool boldEra = ThreatLedger.CurrentEra() >= Era.Hardmode;
			phase = tier switch
			{
				Intelligence.Instinct => SaucePhase.Orbit,
				Intelligence.Tactician when boldEra => SaucePhase.Feint,
				_ => SaucePhase.Watch
			};
			// Watch long enough to be noticed, not long enough to farm.
			phaseUntilTick = now + (phase == SaucePhase.Feint
				? 60 * 2
				: 60 * Main.rand.Next(4, 8));
			cooldownUntilTick = phaseUntilTick + 60 * 90;
			return true;
		}

		private static EntryArc ArcFrom(Vector2 offset)
		{
			if (Math.Abs(offset.Y) > Math.Abs(offset.X))
				return offset.Y < 0f ? EntryArc.Above : EntryArc.Below;
			return offset.X < 0f ? EntryArc.West : EntryArc.East;
		}

		// The report (#55): small on purpose. A watcher is not a
		// scout; escape nudges attention by era (0.4 pre-boss to
		// 1.0 post-Plantera, against probe threshold 10) and
		// makes its faction slightly favour the arc it came
		// from next raid (PreferredArc reads least ArcDeaths,
		// floored so watchers can never outvote real deaths).
		private void ReportEscape()
		{
			if (reported)
				return;
			reported = true;
			float attention = ThreatLedger.CurrentEra() switch
			{
				Era.PreBoss => 0.4f,
				Era.Probing => 0.6f,
				Era.Hardmode => 0.8f,
				_ => 1.0f
			};
			DirectorSystem.AddAttention(attention);
			ThreatLedger ledger = ThreatLedger.Instance;
			if (ledger != null)
			{
				FactionMemory mem = ledger.Of(reportFaction);
				int arc = (int)reportArc;
				if (arc >= 0 && arc < mem.ArcDeaths.Length)
					mem.ArcDeaths[arc] = Math.Max(-2f, mem.ArcDeaths[arc] - 0.5f);
			}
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
					// Withdraw completed alive: it got away and
					// the report lands. Death mid-phase never
					// reaches here, so killing it is counterplay.
					ReportEscape();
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
			if (config != null && (config.Level == MoonlitNeighborsLevel.Calm ||
				!config.PresenceEnabled))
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
			// do not want the fight, they want the report. The
			// facing branch needs the player observably faced
			// (perceived verdict + clear line, this tick) for the
			// full dwell; the old perception.AgeTicks test reset
			// to ~0 on every refresh, so a continuously visible
			// player at 600px could never trigger it, yet a stale
			// snapshot let live facing through cover trigger it.
			bool playerFacingIt =
				Math.Sign(npc.Center.X - player.Center.X) == player.direction;
			// Gate the line sample on the verdict first: as a
			// method argument it would be evaluated (eagerly)
			// even for Unperceived/LostTrack, where ObservableFor
			// discards the result anyway.
			bool perceivable =
				verdict.State == PerceptionState.Perceived ||
				verdict.State == PerceptionState.Disabled;
			bool lineBlocked = phase == SaucePhase.Watch && perceivable &&
				WatchFacing.LineBlocked(npc.Center, player.Center,
					WatchFacing.SolidTileAt);
			bool observable = phase == SaucePhase.Watch &&
				WatchFacing.ObservableFor(verdict.State, lineBlocked);
			watchDwellSinceTick = WatchFacing.AdvanceDwell(
				watchDwellSinceTick, observable, now);
			if (WatchFacing.ShouldWithdraw(phase == SaucePhase.Watch,
				dist, observable, playerFacingIt, now,
				watchDwellSinceTick))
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
		private int timer = 137; // phase-offset, no scan alignment

		// Era caps (#55): one curious watcher early, two from
		// hardmode, paired assignment only post-Plantera.
		private static int MaxWatchers =>
			ThreatLedger.CurrentEra() >= Era.Hardmode ? 2 : 1;

		private static float EraChanceScale => ThreatLedger.CurrentEra() switch
		{
			Era.PreBoss => 0.6f,
			Era.Probing => 0.8f,
			Era.Hardmode => 1.0f,
			_ => 1.15f
		};

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (++timer < 300) // consider a watcher every 5s at most
				return;
			timer = 0;

			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm ||
				!config.PresenceEnabled || config.PresenceFrequency <= 0f)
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
				// Config frequency and era scale the base rarity;
				// even at frequency 2 this stays occasional.
				float chance = 0.10f * MathHelper.Clamp(hp.TargetWeight, 0.3f, 1.8f)
					* MathHelper.Clamp(config.PresenceFrequency, 0f, 2f)
					* EraChanceScale;
				if (Main.rand.NextFloat() > chance)
					continue;
				if (TryAssignWatcher(player, night))
				{
					// Post-Plantera paired watchers (#55): a
					// second one, sometimes, never a third
					// (era cap is 2 world-wide).
					if (ThreatLedger.CurrentEra() >= Era.PostPlantera &&
						active == 0 && Main.rand.NextFloat() < 0.35f)
						TryAssignWatcher(player, night);
					return; // one consideration, at most a pair
				}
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
