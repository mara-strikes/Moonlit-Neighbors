using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Systems
{
	// Probes are existing vanilla enemies doing a job: approach the town,
	// watch it for a few seconds, then run home with what they saw.
	// No new enemy types. Steering is velocity bias in PostAI only;
	// vanilla AI keeps driving, we never touch npc.ai[].
	public class ProbeSystem : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private bool isProbe;
		private EntryArc arc;
		private global::MoonlitNeighbors.Common.Ledger.Faction faction;
		private int observeTimer;
		private int probeTicks;
		private int fleeTimer;
		private bool fleeing;
		private bool outcomeRecorded;
		private bool completedObservation;

		private const float ObserveDistance = 40f * 16f;
		private const int ObserveTicks = 4 * 60;
		private const int MaxFleeTicks = 15 * 60; // chase cap, then it is gone

		// Slot reuse must never inherit probe identity (#37).
		// Marks are applied after NewNPC in SpawnProbe.
		private void ResetState()
		{
			isProbe = false;
			arc = EntryArc.West;
			faction = global::MoonlitNeighbors.Common.Ledger.Faction.Wilds;
			observeTimer = 0;
			probeTicks = 0;
			fleeTimer = 0;
			fleeing = false;
			outcomeRecorded = false;
			completedObservation = false;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		public static void SpawnProbe(EntryArc arc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;

			// Scout-flavoured vanilla types by era. Goblin Scout is the
			// obvious pre-hardmode pick; he already exists to watch you.
			int type = Main.hardMode ? NPCID.PirateDeckhand : NPCID.GoblinScout;
			// A type set to Vanilla is never recruited for a
			// special role that needs custom AI (#75): no probe
			// this time, the director simply skips the scout.
			var probeNpc = new NPC();
			probeNpc.SetDefaults(type);
			if (global::MoonlitNeighbors.Common.NPCs.AiPolicy.TypeSetToVanilla(probeNpc))
				return;
			Vector2 pos = global::MoonlitNeighbors.Common.Ledger.RaidSystem.FindOpenSpawn(TownAnchor.ArcSpawnPoint(arc));

			int index = NPC.NewNPC(new EntitySource_Misc("MoonlitNeighborsProbe"),
				(int)pos.X, (int)pos.Y, type);
			if (index >= Main.maxNPCs)
				return;

			NPC npc = Main.npc[index];
			var probe = npc.GetGlobalNPC<ProbeSystem>();
			probe.isProbe = true;
			// A probe is a marked scout for morale purposes (#51):
			// that is what licenses it to flee when mauled, where
			// an unmarked ambient enemy never would.
			global::MoonlitNeighbors.Common.NPCs.MoraleGlobalNPC.MarkScout(npc);
			probe.arc = arc;
			probe.faction = global::MoonlitNeighbors.Common.Features.ModCallApi.FactionFor(npc);
			// Vanilla Goblin Scout despawns eagerly; a probe that
			// despawns silently never records its outcome.
			npc.despawnEncouraged = false;
			npc.timeLeft = 60 * 60 * 10;
			npc.netUpdate = true;

			ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().Logger.Info(
				$"Probe spawned from {arc} at tile {(int)(pos.X / 16f)},{(int)(pos.Y / 16f)}");
		}

		// Never let vanilla despawn eat a probe: our own escape/kill
		// logic records the outcome and deactivates it.
		public override bool CheckActive(NPC npc)
		{
			if (!isProbe || outcomeRecorded)
				return true;
			npc.despawnEncouraged = false;
			npc.timeLeft = 60 * 60 * 10;
			return false;
		}

		public override void PostAI(NPC npc)
		{
			if (!isProbe || !npc.active)
				return;
			// Policy release mid-watch: a Vanilla rule (type,
			// group or all) landed after spawn. Settle exactly
			// once through the timeout-escape path instead of
			// steering a released scout; its own Steer bypasses
			// the central SteerGlobalNPC release gate.
			if (global::MoonlitNeighbors.Common.NPCs.AiPolicy.TypeSetToVanilla(npc))
			{
				RecordOutcome(escaped: true, npc);
				npc.active = false;
				npc.netUpdate = true;
				return;
			}
			// A scout stuck in rock or fallen off a sky base must not
			// hang around forever: after 90s it is gone, outcome escaped.
			if (++probeTicks > 60 * 90)
			{
				RecordOutcome(escaped: true, npc);
				npc.active = false;
				npc.netUpdate = true;
				return;
			}
			npc.despawnEncouraged = false;
			if (npc.timeLeft < 60 * 60)
				npc.timeLeft = 60 * 60 * 10;

			Vector2 anchor = TownAnchor.AnchorWorld;
			float distToTown = Vector2.Distance(npc.Center, anchor);

			// Hurt scouts run. That is the memory mechanic, and it only
			// applies to probes; ambient grind targets never flee.
			if (!fleeing && npc.life < npc.lifeMax * 0.6f)
				StartFleeing(npc);

			if (fleeing)
			{
				fleeTimer++;
				Vector2 away = npc.Center - anchor;
				if (away.LengthSquared() > 0f)
					away.Normalize();
				Steer(npc, away, 3.2f);

				// Escaped: far enough away, or the chase has gone on long
				// enough that continuing it would just be annoying.
				if (distToTown > 120f * 16f || fleeTimer > MaxFleeTicks)
				{
					RecordOutcome(escaped: true, npc);
					npc.active = false;
					npc.netUpdate = true;
				}
				return;
			}

			if (distToTown > ObserveDistance)
			{
				// Approach, but do not charge the town like a raid. This
				// is a scout, not a wave.
				Vector2 toward = anchor - npc.Center;
				toward.Normalize();
				Steer(npc, toward, 1.6f);
			}
			else
			{
				// In range: stop and watch. Damp movement so vanilla AI
				// does not wander it into someone's house.
				npc.velocity *= 0.9f;
				if (++observeTimer >= ObserveTicks)
				{
					completedObservation = true;
					StartFleeing(npc);
				}
			}
		}

		// One transition into fleeing, whether hurt or done
		// watching. Morale gets the retreat order too (#51) so
		// the marked-scout flee path is live code with its own
		// caps, not a dead API; the probe's own steering below
		// still bounds the escape either way.
		private void StartFleeing(NPC npc)
		{
			if (fleeing)
				return;
			fleeing = true;
			global::MoonlitNeighbors.Common.NPCs.MoraleGlobalNPC.OrderRetreat(
				npc, TownAnchor.AnchorWorld);
		}

		// Capped velocity bias. We nudge, vanilla drives. Speed stays near
		// the enemy's own cruise so nothing looks possessed.
		private static void Steer(NPC npc, Vector2 direction, float maxSpeed)
		{
			Vector2 desired = direction * maxSpeed;
			npc.velocity = Vector2.Lerp(npc.velocity, desired, 0.08f);
			if (npc.velocity.Length() > maxSpeed)
				npc.velocity = Vector2.Normalize(npc.velocity) * maxSpeed;
		}

		public override void OnKill(NPC npc)
		{
			if (isProbe)
				RecordOutcome(escaped: false, npc);
		}

		private void RecordOutcome(bool escaped, NPC npc)
		{
			if (outcomeRecorded)
				return;
			outcomeRecorded = true;
			DirectorSystem.RecordProbeOutcome(arc, escaped);
			// The ledger learns too: a wiped probe feeds faction fear
			// and arc memory (next raid avoids that arc); a scout let
			// go builds truce for players who were home to spare it.
			if (Main.netMode != NetmodeID.MultiplayerClient)
			{
				// Intercept reward from the marked kill itself (#60),
				// once under this outcome guard, town range retained.
				// Timeouts/escapes never reach here.
				if (!escaped && npc != null
					&& Vector2.Distance(npc.Center, TownAnchor.AnchorWorld) < 120f * 16f)
					ModContent.GetInstance<global::MoonlitNeighbors.Common.Features.FunSystem>()
						?.OnScoutIntercepted(npc, faction);
				var ledger = global::MoonlitNeighbors.Common.Ledger.ThreatLedger.Instance;
				ledger.RecordProbeOutcome(faction, wipedClean: !escaped, arc);
				if (escaped)
				{
					Vector2 anchor = TownAnchor.AnchorWorld;
					for (int i = 0; i < Main.maxPlayers; i++)
					{
						Player player = Main.player[i];
						if (player != null && player.active && !player.dead
							&& Vector2.DistanceSquared(player.Center, anchor) < 1600f * 1600f)
						{
							// Stable PlayerKey, not display name (#43):
							// same-named players are different people
							// and a rename must not reset standing.
							string key = player.GetModPlayer<global::MoonlitNeighbors.Common.Ledger.MoonlitNeighborsPlayer>().PlayerKey;
							bool wasTruce = ledger.Of(faction).IsAtTruce(key);
							// Clean: finished watching, unharmed. Hurt or
							// timed-out escapes are ambiguous (#61).
							bool clean = completedObservation && npc != null
								&& npc.life >= npc.lifeMax;
							ledger.RecordSparedScout(faction, key, clean);
							if (!wasTruce && ledger.Of(faction).IsAtTruce(key))
								Announcer.Announce(Loc.M("ScoutTruce"), Microsoft.Xna.Framework.Color.LightGreen);
						}
					}
				}
			}
			ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().Logger.Info(
				$"Probe from {arc} {(escaped ? "escaped" : "was killed")}");
		}
	}
}
