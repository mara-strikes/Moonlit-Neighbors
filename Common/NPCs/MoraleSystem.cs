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
	// Morale and fleeing. Context decides everything:
	// - Bosses, event enemies, ambient grind, segments, critters, and
	//   unknown modded enemies NEVER flee. That is most of what a player
	//   kills in a night, and grind stays grind.
	// - Humanoid-ish known hostiles may panic when mauled; scouts and
	//   leaders (marked by the director) flee on purpose. That is the
	//   memory mechanic, and the chase is capped so it stays a moment,
	//   not a commute.
	// - AFK farms: a stationary/idle player suppresses ambient morale
	//   entirely. Farm-friendly is the default, not a setting to find.
	public class MoraleSystem : ModSystem
	{
		// Per-player idle tracking for farm detection.
		private static readonly Vector2[] LastPlayerPos = new Vector2[Main.maxPlayers];
		private static readonly int[] StillTicks = new int[Main.maxPlayers];
		private const int IdleThresholdTicks = 60 * 8; // 8 seconds still

		// Snapshot of present players, rebuilt once per tick in
		// PostUpdateEverything (#50). NearestPlayerIdle used to
		// scan all 255 slots, and SteerGlobalNPC called it per
		// ambient NPC per tick: O(NPCs x 255) for a question
		// whose answer is usually one player. The snapshot is
		// one tick stale at worst, against an 8-second idle
		// threshold, so nothing observable changes.
		private static readonly Vector2[] PresentPos = new Vector2[Main.maxPlayers];
		private static readonly bool[] PresentIdle = new bool[Main.maxPlayers];
		private static int presentCount;

		public override void PostUpdateEverything()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			presentCount = 0;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player p = Main.player[i];
				if (p == null || !p.active || p.dead)
				{
					StillTicks[i] = 0;
					continue;
				}
				// Moving, swinging, or grappling all count as present.
				bool active = Vector2.DistanceSquared(p.Center, LastPlayerPos[i]) > 4f
					|| p.itemAnimation > 0 || p.grappling[0] >= 0;
				StillTicks[i] = active ? 0 : StillTicks[i] + 1;
				LastPlayerPos[i] = p.Center;
				PresentPos[presentCount] = p.Center;
				PresentIdle[presentCount] =
					StillTicks[i] >= IdleThresholdTicks;
				presentCount++;
			}
		}

		public override void OnWorldUnload() => presentCount = 0;

		public static bool IsPlayerIdle(int playerIndex)
		{
			return playerIndex >= 0 && playerIndex < Main.maxPlayers &&
				StillTicks[playerIndex] >= IdleThresholdTicks;
		}

		public static bool NearestPlayerIdle(Vector2 center)
		{
			int best = -1;
			float bestDist = float.MaxValue;
			for (int i = 0; i < presentCount; i++)
			{
				float d = Vector2.DistanceSquared(PresentPos[i], center);
				if (d < bestDist)
				{
					bestDist = d;
					best = i;
				}
			}
			return best >= 0 && PresentIdle[best];
		}

		// Era + level scaling for flee chance. Calm means calm: no fleeing
		// is snuck back in.
		public static float FleeChanceMultiplier()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			float level = config.Level switch
			{
				MoonlitNeighborsLevel.Calm => 0f,
				MoonlitNeighborsLevel.Stirring => 0.7f,
				MoonlitNeighborsLevel.Frenzy => 1.0f,
				MoonlitNeighborsLevel.FullMoon => 1.4f,
				_ => 0.7f
			};
			float era = !Main.hardMode ? 0.5f
				: NPC.downedMoonlord ? 1.25f
				: 1.0f;
			return level * era * Presets.Current.FleeChanceMultiplier;
		}
	}

	public class MoraleGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private const int ChaseCapTicks = 60 * 15; // fleeing ends after ~15s
		private const int FleeCooldownTicks = 60 * 20;

		private int recentDamage;       // damage taken in the last window
		private int recentDamageTick;   // when the window started
		private int allyDeathsNearby;   // may-flee allies killed near us
		private int allyDeathTick;
		private int fleeUntilTick;
		private int fleeCooldownUntilTick;
		private int lastAttacker = -1;  // player index, for flee direction
		private string lastAttackerKey = "";
		private int lastAttackerTick;
		// High-water marks for the one-roll-per-episode rule
		// (#51). A fresh roll is earned only by a strictly worse
		// episode than any already rolled on: more ally deaths
		// than the previous peak, or a deeper wound band.
		// Decay back down and re-climbing to the same level
		// earns nothing, which is what stops ally-death decay
		// re-arming flee rolls every few seconds.
		private int rolledAllyMax;
		private int rolledHpBand;

		// Director marks. Scouts/leaders are existing enemies given a job;
		// marking one is the only way an ambient-class enemy may flee.
		public bool IsScout { get; private set; }
		public bool IsLeader { get; private set; }
		public bool IsFleeing => (int)Main.GameUpdateCount < fleeUntilTick;

		// Slot reuse must never inherit marks/flee state (#37).
		private void ResetState()
		{
			recentDamage = 0;
			recentDamageTick = 0;
			allyDeathsNearby = 0;
			allyDeathTick = 0;
			fleeUntilTick = 0;
			fleeCooldownUntilTick = 0;
			lastAttacker = -1;
			lastAttackerKey = "";
			lastAttackerTick = 0;
			rolledAllyMax = 0;
			rolledHpBand = 0;
			IsScout = false;
			IsLeader = false;
		}

		// Genuine recovery (or a served flee + cooldown) is the
		// only way the episode marks reset. Decay alone is not
		// recovery: the squad that broke once does not get a
		// fresh coin flip for breaking the same way again.
		private void ResetEpisode()
		{
			rolledAllyMax = 0;
			rolledHpBand = 0;
		}

		// Wound severity bands, deepest last. The scout (0.60)
		// and leader (0.35) trigger depths are bands of their
		// own, so a marked NPC that fails its first flip earns
		// another only by being hurt worse, not by waiting.
		private static int HpBand(float hpFrac) =>
			hpFrac < 0.15f ? 5
			: hpFrac < 0.25f ? 4
			: hpFrac < 0.35f ? 3
			: hpFrac < 0.45f ? 2
			: hpFrac < 0.60f ? 1
			: 0;

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		// Marking is guarded (#51): the never-flee classes stay
		// never-flee even if a caller wires a mark onto the
		// wrong NPC. Returns whether the mark landed.
		private static bool Markable(NPC npc)
		{
			if (npc == null || !npc.active || npc.life <= 0 ||
				npc.boss || npc.friendly || npc.townNPC)
				return false;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			return traits.Handling != Handling.Exempt &&
				!traits.IsSegment && !traits.IsEventEnemy &&
				!traits.IsBoss && !traits.IsCritter;
		}

		public static bool MarkScout(NPC npc)
		{
			if (!Markable(npc))
				return false;
			npc.GetGlobalNPC<MoraleGlobalNPC>().IsScout = true;
			return true;
		}

		public static bool MarkLeader(NPC npc)
		{
			if (!Markable(npc))
				return false;
			npc.GetGlobalNPC<MoraleGlobalNPC>().IsLeader = true;
			return true;
		}

		// Director-ordered retreat (scout done watching, leader mauled).
		// Still respects the never-flee classes unless explicitly marked.
		public static void OrderRetreat(NPC npc, Vector2 awayFrom)
		{
			if (npc == null || !npc.active || npc.life <= 0)
				return;
			if (float.IsNaN(awayFrom.X) || float.IsNaN(awayFrom.Y) ||
				float.IsInfinity(awayFrom.X) || float.IsInfinity(awayFrom.Y))
				return;
			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			// Already fleeing: an order refresh must not extend
			// the chase cap, and a served cooldown is served.
			int now = (int)Main.GameUpdateCount;
			if (morale.IsFleeing || now < morale.fleeCooldownUntilTick)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			bool marked = morale.IsScout || morale.IsLeader;
			if ((traits.Handling != Handling.MayFlee && !marked) ||
				traits.Handling == Handling.Exempt ||
				traits.IsSegment || traits.IsEventEnemy || traits.IsBoss ||
				traits.IsCritter)
				return;
			if (MoraleSystem.FleeChanceMultiplier() <= 0f)
				return; // Calm means calm, marked or not
			morale.StartFleeing(npc, awayFrom);
		}

		public override void OnHitByItem(NPC npc, Player player, Item item,
			NPC.HitInfo hit, int damageDone)
		{
			RecordDamage(npc, player.whoAmI, damageDone);
		}

		public override void OnHitByProjectile(NPC npc, Projectile projectile,
			NPC.HitInfo hit, int damageDone)
		{
			if (projectile.owner >= 0 && projectile.owner < Main.maxPlayers)
				RecordDamage(npc, projectile.owner, damageDone);
		}

		private void RecordDamage(NPC npc, int attacker, int damageDone)
		{
			int now = (int)Main.GameUpdateCount;
			if (now - recentDamageTick > 60 * 6)
			{
				recentDamage = 0;
				recentDamageTick = now;
			}
			recentDamage += damageDone;
			lastAttacker = attacker;
			lastAttackerTick = now;
			// Stable PlayerKey, not display name (#43): the slot
			// check in ThreatPosition must tell a same-named
			// replacement occupant from the actual attacker,
			// and a rename must not orphan the threat.
			Player p = attacker >= 0 && attacker < Main.maxPlayers
				? Main.player[attacker] : null;
			lastAttackerKey = p != null
				? p.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey : "";
		}

		public override void OnKill(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling != Handling.MayFlee)
				return;
			// Squad mauling: nearby may-flee survivors notice.
			int now = (int)Main.GameUpdateCount;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (!other.active || other.whoAmI == npc.whoAmI)
					continue;
				if (Vector2.DistanceSquared(other.Center, npc.Center) > 800f * 800f)
					continue;
				EnemyTraits otherTraits = TraitClassifier.Classify(other);
				var morale = other.GetGlobalNPC<MoraleGlobalNPC>();
				if (otherTraits.Handling != Handling.MayFlee &&
					!morale.IsScout && !morale.IsLeader)
					continue;
				if (ThreatLedger.FactionForNPC(other) !=
					ThreatLedger.FactionForNPC(npc))
					continue;
				if (now - morale.allyDeathTick > 60 * 8)
					morale.allyDeathsNearby = 0;
				// Sliding window (#51): every ally death refreshes
				// the tick. Anchoring decay to the first death
				// wiped the count mid-mauling, 8s after it started
				// however many had died since.
				morale.allyDeathTick = now;
				morale.allyDeathsNearby++;
			}
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;

			int now = (int)Main.GameUpdateCount;

			// Expiry first: IsFleeing is already false at the cap, so
			// checking it first made cooldown unreachable and flee
			// could re-trigger forever.
			if (fleeUntilTick != 0 && now >= fleeUntilTick)
			{
				fleeUntilTick = 0;
				SteerGlobalNPC.ClearSteer(npc);
				fleeCooldownUntilTick = now + FleeCooldownTicks;
				allyDeathsNearby = 0;
				recentDamage = 0;
				// Served flee + cooldown is a new episode (#51);
				// without this the high-water marks would make
				// fleeing once-per-lifetime at a given depth.
				ResetEpisode();
				return;
			}
			// Calm stops a flee already in flight, not just new
			// rolls: switching to Calm mid-chase ends the chase
			// (steer cleared, normal flee cooldown applies so
			// leaving Calm again does not instantly re-trigger).
			// FleeChanceMultiplier is 0 exactly on Calm.
			if (IsFleeing && MoraleSystem.FleeChanceMultiplier() <= 0f)
			{
				fleeUntilTick = 0;
				SteerGlobalNPC.ClearSteer(npc);
				fleeCooldownUntilTick = now + FleeCooldownTicks;
				allyDeathsNearby = 0;
				recentDamage = 0;
				// Served flee + cooldown is a new episode (#51);
				// without this the high-water marks would make
				// fleeing once-per-lifetime at a given depth.
				ResetEpisode();
				return;
			}
			if (IsFleeing)
			{
				Vector2 threat = ThreatPosition(npc);
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway, threat,
					SteerGlobalNPC.MaxWeight, 30, 0f, SteerPriority.Critical);
				return;
			}

			// Staggered morale checks: cheap, invisible.
			if ((now + npc.whoAmI) % 30 != 0)
				return;

			// Ally deaths and burst damage decay; neither is a
			// permanent flee licence.
			if (now - allyDeathTick > 60 * 8)
				allyDeathsNearby = 0;
			if (now - recentDamageTick > 60 * 6)
				recentDamage = 0;

			EnemyTraits traits = TraitClassifier.Classify(npc);
			bool marked = IsScout || IsLeader;
			// Steerable is not MayFlee: slimes/bats/eyes never flee.
			if ((traits.Handling != Handling.MayFlee && !marked) ||
				traits.IsSegment || traits.IsEventEnemy || traits.IsBoss)
				return;
			if (now < fleeCooldownUntilTick)
				return;

			float mult = MoraleSystem.FleeChanceMultiplier();
			if (mult <= 0f)
				return; // Calm: no marked bypass

			// AFK farm friendly: ambient morale is suppressed near an
			// idle player. Marked scouts/leaders are raid context, not
			// farm context, and the director does not send them to farms.
			if (!marked && MoraleSystem.NearestPlayerIdle(npc.Center))
				return;

			// Event backstop: during invasions/blood moon/eclipse,
			// unmarked enemies never flee even if classification missed.
			if (Main.invasionType > 0 || Main.bloodMoon || Main.eclipse ||
				Main.pumpkinMoon || Main.snowMoon)
				return;

			float hpFrac = npc.lifeMax > 0 ? (float)npc.life / npc.lifeMax : 1f;

			// Wounded tiers: hobbled, still fighting. Speed is nudged
			// via steering authority, not by rewriting stats.
			// Recovered means above every trigger depth (scout
			// 0.60 included, with hysteresis) and no fresh ally
			// deaths. Anything less is decay, not recovery, and
			// decay must not re-arm rolls (#51).
			if (hpFrac > 0.65f && allyDeathsNearby == 0)
				ResetEpisode();
			// Per-type ambient retreat depth (#122): only the unmarked
			// roll reads RetreatHpFrac (skeleton archers 0.45, default
			// 0.25). Marked scouts/leaders keep their own depths below.
			float retreatFrac = marked ? 0.25f
				: traits.RetreatHpFrac > 0f ? traits.RetreatHpFrac
				: TraitClassifier.DefaultRetreatHpFrac;
			if (hpFrac > retreatFrac && allyDeathsNearby < 3 &&
				!(IsScout && hpFrac < 0.60f) && !(IsLeader && hpFrac < 0.35f))
				return;

			float chance = 0f;
			if (hpFrac < retreatFrac)
				chance = 0.20f;
			if (allyDeathsNearby >= 3)
				chance += 0.25f; // squad breaks
			else if (allyDeathsNearby == 2)
				chance += 0.10f;
			if (IsLeader && hpFrac < 0.35f)
				chance += 0.35f; // leaders live to hold grudges
			if (IsScout && hpFrac < 0.60f)
				chance += 0.50f; // scouts run; that is the job

			if (npc.lifeMax > 0 && recentDamage > npc.lifeMax * 0.25f)
				chance += 0.15f; // just got mauled, not just wounded
			chance *= mult;
			if (chance <= 0f)
				return;

			// One roll per episode, not every 30 ticks compounding
			// to certainty, and monotonic (#51): only a strictly
			// worse episode than any already rolled on earns a
			// fresh flip. Ally count decaying and re-climbing to
			// the same peak, or HP bobbing across a band edge,
			// earns nothing. A scout hurt from 0.59 to 0.44 does
			// earn one: deeper band, worse episode.
			int hpBand = HpBand(hpFrac);
			if (allyDeathsNearby <= rolledAllyMax &&
				hpBand <= rolledHpBand)
				return;
			rolledAllyMax = Math.Max(rolledAllyMax, allyDeathsNearby);
			rolledHpBand = Math.Max(rolledHpBand, hpBand);
			if (Main.rand.NextFloat() < Math.Min(chance, 0.85f))
				StartFleeing(npc, ThreatPosition(npc));
		}

		private Vector2 ThreatPosition(NPC npc)
		{
			if (lastAttacker >= 0 && lastAttacker < Main.maxPlayers &&
				(int)Main.GameUpdateCount - lastAttackerTick < 60 * 10)
			{
				Player p = Main.player[lastAttacker];
				if (p != null && p.active && !p.dead && p.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey == lastAttackerKey)
					return p.Center;
			}
			int target = npc.target;
			if (target >= 0 && target < Main.maxPlayers)
			{
				Player p = Main.player[target];
				if (p != null && p.active)
					return p.Center;
			}
			return npc.Center + new Vector2(-npc.direction * 200f, 0f);
		}

		private void StartFleeing(NPC npc, Vector2 awayFrom)
		{
			int now = (int)Main.GameUpdateCount;
			fleeUntilTick = now + ChaseCapTicks;
			SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway, awayFrom,
				SteerGlobalNPC.MaxWeight, ChaseCapTicks, 0f, SteerPriority.Critical);
			npc.netUpdate = true;
		}
	}
}
