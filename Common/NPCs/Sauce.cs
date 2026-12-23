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
	// leaves. Era-capped (1 pre-hardmode, 2 from hardmode, paired
	// only post-Plantera), long cooldowns, night-weighted; constant
	// presence would be a gimmick, so it mostly doesn't happen.
	internal struct LookAwayStep
	{
		private bool facing;
		private bool spent;
		private int until;
		private Vector2 start;
		internal bool Active { get; private set; }

		internal bool Observe(int now, bool visible, bool watched, Vector2 position)
		{
			if (!visible || watched)
				Active = false;
			else if (facing && !spent)
			{
				spent = Active = true;
				start = position;
				until = now + 18;
			}
			facing = visible && watched;
			if (Active && (now >= until || Vector2.DistanceSquared(start, position) >= 48f * 48f))
				Active = false;
			return Active;
		}
	}

	// Expiry revalidation (#154): the escape report is credited
	// only if every eligibility condition still holds on the
	// final scheduled update, not merely when Withdraw began.
	// Pure so WatchExpiryFixture can flip each condition just
	// before expiry. Cancel clears the encounter with no
	// credit; Credit is the one uninterrupted completion.
	internal enum WatchExpiryOutcome { Continue, Cancel, Credit }

	internal static class WatchExpiry
	{
		internal static WatchExpiryOutcome Evaluate(
			bool completingWithdrawal, bool alreadyReported,
			bool samePlayer, bool npcActiveAndUsable,
			bool fleeing, bool calm, bool presenceEnabled,
			bool vanillaReleased, bool exempt)
		{
			if (!samePlayer || !npcActiveAndUsable || fleeing ||
				calm || !presenceEnabled || vanillaReleased || exempt)
				return WatchExpiryOutcome.Cancel;
			if (!completingWithdrawal)
				return WatchExpiryOutcome.Continue;
			return alreadyReported
				? WatchExpiryOutcome.Cancel
				: WatchExpiryOutcome.Credit;
		}
	}

	// Noticed-facing gate (#153): a separate watch dwell clock,
	// never the perception snapshot age. PostAI refreshes the
	// snapshot whenever the player is perceived, so an
	// AgeTicks test could never fire for a continuously visible
	// player and could fire through cover on a stale snapshot.
	// The dwell starts at BeginWatch; withdrawal needs an
	// observable facing cue (the caller passes the existing
	// Perception verdict: Perceived already requires light
	// range and line of sight, so wall, darkness and lost
	// track are not observable; Disabled is mutual darkness
	// off, i.e. vanilla). No new light sampling here. The
	// close-distance exit is preserved exactly as before:
	// inside 520 px withdraws regardless of facing or cue.
	// Pure so WatchFacingFixture can step tick by tick.
	internal struct WatchFacing
	{
		internal const int DwellTicks = 60;
		internal const float CloseExitPx = 520f;
		internal const float FacingBandPx = 700f;

		private int dwellUntilTick;
		private bool withdrawn;

		internal static WatchFacing Begin(int now) =>
			new WatchFacing { dwellUntilTick = now + DwellTicks };

		// One think. True exactly once: the tick Watch flips
		// to Withdraw. Unobservable facing changes nothing.
		internal bool Observe(int now, float dist,
			bool playerFacing, bool cueObservable)
		{
			if (withdrawn)
				return false;
			if (dist < CloseExitPx)
			{
				withdrawn = true;
				return true;
			}
			if (!cueObservable || !playerFacing ||
				now < dwellUntilTick || dist >= FacingBandPx)
				return false;
			withdrawn = true;
			return true;
		}
	}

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
		private WatchFacing watchFacing;
		private LookAwayStep step;
		private int observedFacing;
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
			watchFacing = default;
			step = default;
			reportFaction = Faction.Wilds;
			reportArc = EntryArc.West;
			reported = true;
		}

		// End an encounter (cancel or credited completion):
		// clear only watcher-owned steering and pending report
		// state. Cooldown survives so the picker cannot
		// immediately reassign this NPC; other systems' steers
		// are untouched (ClearSteer is owner-scoped).
		private void EndEncounter(NPC npc)
		{
			phase = SaucePhase.None;
			reported = true;
			targetPlayer = -1;
			targetKey = "";
			perception = default;
			watchFacing = default;
			step = default;
			observedFacing = 0;
			reportFaction = Faction.Wilds;
			reportArc = EntryArc.West;
			SteerGlobalNPC.ClearSteer(npc, SteerOwner.Sauce);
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
			reportFaction = ModCallApi.FactionFor(npc);
			reportArc = ArcFrom(npc.Center - player.Center);
			reported = false;
			watchFacing = WatchFacing.Begin(now);
			step = default;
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

		private static bool PlayerFacingWatcher(NPC npc, Player player) =>
			Math.Sign(npc.Center.X - player.Center.X) == player.direction;

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			if (!step.Active && (now + npc.whoAmI) % 20 != 0)
				return;
			if (phase == SaucePhase.None)
			{
				step = default;
				return;
			}
			bool completingWithdrawal = false;
			if (now >= phaseUntilTick)
			{
				// Watch/orbit/feint all end in Withdraw; completing it
				// alive credits ReportEscape (attention + arc favour).
				if (phase != SaucePhase.Withdraw)
				{
					phase = SaucePhase.Withdraw;
					phaseUntilTick = now + 60 * 4;
				}
				else
				{
					completingWithdrawal = true;
				}
			}

			Player player = targetPlayer >= 0 && targetPlayer < Main.maxPlayers
				? Main.player[targetPlayer] : null;
			// Identity, not slot: a reused player slot with a
			// different key (or an empty recorded key) is a
			// different target and cancels with no credit.
			bool samePlayer = player != null && player.active &&
				!player.dead && targetKey.Length > 0 &&
				player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey == targetKey;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			// Missing config cannot revalidate Calm/Presence, so
			// it fails closed (treated as Calm) rather than
			// crediting on unverified eligibility.
			WatchExpiryOutcome outcome = WatchExpiry.Evaluate(
				completingWithdrawal, reported, samePlayer,
				BehaviourSystem.Usable(npc),
				npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing,
				config == null ||
					config.Level == MoonlitNeighborsLevel.Calm,
				config != null && config.PresenceEnabled,
				AiPolicy.TypeSetToVanilla(npc.type),
				TraitClassifier.Classify(npc).Handling == Handling.Exempt);
			if (outcome == WatchExpiryOutcome.Cancel)
			{
				EndEncounter(npc);
				return;
			}
			if (outcome == WatchExpiryOutcome.Credit)
			{
				// Withdraw completed alive and eligibility was
				// revalidated above on this final update.
				ReportEscape();
				EndEncounter(npc);
				return;
			}

			float dist = Vector2.Distance(npc.Center, player.Center);
			// Perception refresh is local, lossy, and gated by
			// mutual darkness: only inside the watch band AND
			// actually perceivable (lit player / close enough).
			// Go dark or sprint away and the snapshot stays
			// behind you; the watcher watches where you were.
			PerceptionVerdict verdict = Perception.Evaluate(npc, player);
			bool experiment = phase == SaucePhase.Watch && config != null &&
				config.AllowsLookAway(npc.type);
			bool clear = !experiment || (dist < 1400f &&
				Collision.CanHitLine(npc.position, npc.width, npc.height,
					player.position, player.width, player.height));
			if (clear && dist < 1400f &&
				(verdict.State == PerceptionState.Perceived ||
				 verdict.State == PerceptionState.Disabled))
				perception = Snapshot(npc, player, now);

			// Noticed: player turns toward it or closes in. Watchers
			// do not want the fight, they want the report. The
			// facing cue must be observable (#153): Perceived
			// already requires light range and line of sight, so
			// a wall, darkness or a lost track cannot trigger it;
			// Disabled is mutual darkness off (vanilla). The
			// dwell clock is separate from the snapshot above,
			// which this same think may have just refreshed.
			bool playerFacingIt = PlayerFacingWatcher(npc, player);
			bool facingCueObservable =
				verdict.State == PerceptionState.Perceived ||
				verdict.State == PerceptionState.Disabled;
			if (phase == SaucePhase.Watch &&
				watchFacing.Observe(now, dist, playerFacingIt,
					facingCueObservable))
			{
				phase = SaucePhase.Withdraw;
				phaseUntilTick = now + 60 * 4;
			}

			if (phase == SaucePhase.Watch && experiment)
			{
				bool visible = clear && facingCueObservable;
				// Crossing the watcher without turning is not a facing cue.
				if (!step.Active && !playerFacingIt && player.direction == observedFacing)
					visible = false;
				observedFacing = visible ? player.direction : 0;
				if (step.Observe(now, visible, playerFacingIt, npc.Center))
				{
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						perception.LastSeenCenter, 0.24f, 2, 0f,
						SteerPriority.Normal, SteerOwner.Sauce);
					return;
				}
			}
			else
				step.Observe(now, false, false, npc.Center);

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
