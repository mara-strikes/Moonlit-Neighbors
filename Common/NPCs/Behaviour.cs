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
using Terraria.ModLoader.Config;

namespace MoonlitNeighbors.Common.NPCs
{
	// How much brain this enemy is allowed to have. Appropriateness is
	// the whole point: a slime that kites you is wrong, a caster that
	// walks into your sword is also wrong. Tiers come from observed
	// traits (TraitClassifier), never from a hardcoded type list, and
	// unknown modded enemies are capped low: we do not know what they
	// are, so we do not hand them tactics.
	public enum Intelligence
	{
		Inherit = -1, // rule sentinel: use the layer below
		Dumb = 0,      // slimes, passive things, unknowns: vanilla, suicidal
		Instinct,  // bats, eyes, beasts: scatter, swarm, no planning
		Cunning,   // fighters, archers: spacing, flanking, damage reaction
		Tactician  // casters, humanoid leaders: bait, press, coordinate
	}

	public enum PanicMode
	{
		None,
		Flee,   // break and run
		Frenzy  // leader is dead, charge anyway
	}

	public static class Behaviour
	{
		// The native, trait-derived tier: what this creature
		// gets when every policy layer inherits (#73). Kept as
		// the resolver's fallback so empty rules reproduce the
		// pre-#73 behaviour exactly.
		public static Intelligence NativeTierFor(NPC npc, EnemyTraits traits) =>
			NativeTierFor(npc.aiStyle, traits);

		// Pure core (aiStyle only): catalog previews and
		// fixtures resolve the same native tier without an
		// NPC instance to probe (#172).
		public static Intelligence NativeTierFor(int aiStyle,
			EnemyTraits traits)
		{
			if (traits.Handling == Handling.Exempt ||
				traits.Attack == AttackStyle.Passive)
				return Intelligence.Dumb;

			// Unknown or ambient-only (unregistered modded, event,
			// segment): at most animal instinct, usually nothing.
			if (traits.Handling == Handling.AmbientOnly)
				return traits.Movement == MovementFamily.Fly
					? Intelligence.Instinct
					: Intelligence.Dumb;

			// Slime-family and tiny low-threat bodies stay dumb even
			// though we understand them. They throw themselves at you.
			// That is their job and it is funny.
			if (aiStyle == 1 || traits.LifeMax < 40)
				return Intelligence.Dumb;

			if (traits.Attack == AttackStyle.Caster && traits.Humanoid)
				return Intelligence.Tactician;
			if (traits.Humanoid)
				return Intelligence.Cunning;
			if (traits.Attack == AttackStyle.Ranged ||
				traits.Attack == AttackStyle.Summoner)
				return Intelligence.Cunning;
			if (traits.Movement == MovementFamily.Fly ||
				traits.Movement == MovementFamily.Swim ||
				traits.Movement == MovementFamily.Burrow)
				return Intelligence.Instinct;
			// Big ground bodies with real stats get spacing sense.
			if (traits.LifeMax >= 300 && traits.Damage >= 30)
				return Intelligence.Cunning;
			return Intelligence.Instinct;
		}

		// What this faction does when its leader drops. Evil biomes
		// frenzy, organised ones break, wild things scatter. Trait
		// bends it per individual in the panic roll.
		public static PanicMode FactionPanic(Faction faction) => faction switch
		{
			Faction.Corruption => PanicMode.Frenzy,
			Faction.Crimson => PanicMode.Frenzy,
			Faction.Underworld => PanicMode.Frenzy,
			Faction.Hallow => PanicMode.Frenzy,
			Faction.Dungeon => PanicMode.Flee,
			Faction.Jungle => PanicMode.Flee,
			Faction.Snow => PanicMode.Flee,
			Faction.Desert => PanicMode.Flee,
			Faction.Ocean => PanicMode.Flee,
			_ => PanicMode.Flee
		};

		// Every tier read in the mod routes through the one
		// resolver (#73): direct callers here get the effective
		// policy tier, so a Vanilla rule or a player setting
		// applies to skirmishes, far pressure, affinities and
		// scent exactly as it does to the behaviour think.
		public static Intelligence TierFor(NPC npc, EnemyTraits traits) =>
			AiPolicy.Resolve(npc, traits).Tier;

		// Damage needed before an enemy repositions (#120): a
		// share of lifeMax taken inside one short window, not one
		// hit. The thresholds themselves are unchanged from the
		// old single-hit rule (Instinct 10%, Cunning/Tactician
		// 6%); what changed is that sustained fire now adds up
		// to them, so fast weak hits reposition an enemy the way
		// one slow heavy hit always did, while a lone glancing
		// hit still does not move it. Dumb never repositions.
		// The window is fixed from its first hit (tumbling, not
		// sliding): damage after it expires starts a fresh one.
		public const int DamageWindowTicks = 60; // 1s at 60 ticks/s

		public static float RepositionThreshold(Intelligence tier) => tier switch
		{
			Intelligence.Instinct => 0.10f,
			Intelligence.Cunning => 0.06f,
			Intelligence.Tactician => 0.06f,
			_ => float.MaxValue
		};

		public static bool DamageTriggersReposition(Intelligence tier,
			int lifeMax, int windowDamage) => lifeMax > 0 &&
			windowDamage / (float)lifeMax >= RepositionThreshold(tier);

		// Adds one hit to the rolling window. The window restarts
		// (only this hit counts) when it has expired, when the
		// attacker changes, or when no window is open; otherwise
		// damage accumulates. Non-positive damage adds nothing.
		public static int WindowDamage(int windowStartTick, int windowDamage,
			int windowAttacker, int now, int attacker, int damageDone)
		{
			if (damageDone <= 0)
				return windowDamage;
			if (windowAttacker != attacker || windowStartTick <= 0 ||
				now - windowStartTick > DamageWindowTicks)
				return damageDone;
			return windowDamage + damageDone;
		}

		// True when policy releases this NPC entirely (explicit
		// Vanilla rule or a final safety exclusion): no Moonlit
		// steering, panic, morale or perception may touch it.
		public static bool IsReleased(NPC npc, EnemyTraits traits) =>
			AiPolicy.Resolve(npc, traits).Released;
	}

	// Shared, throttled director-side scans: the leader list, ambient
	// faction skirmishes, and far-apart-player pressure. Weapon/potion
	// knowledge is NOT here (#54): that is troop knowledge, cached
	// per-NPC in BehaviourGlobalNPC from local perception only.
	// Nothing here runs per tick over all
	// NPCs: intervals are 15-90 ticks and candidate lists are capped,
	// because base game lags as is and we are not adding to it.
	public class BehaviourSystem : ModSystem
	{
		private const int MaxCandidates = 64;
		private const int MaxSkirmishPairs = 4;
		private const int MaxFarPressurePerPlayer = 2;
		private const int MaxFarPressureTotal = 8;

		private static readonly List<NPC> Leaders = new List<NPC>();
		private static readonly List<NPC> SkirmishCandidates =
			new List<NPC>(MaxCandidates);
		private static readonly List<Faction> SkirmishFactions =
			new List<Faction>(MaxCandidates);
		private static readonly HashSet<int> SkirmishBooked =
			new HashSet<int>();
		private static readonly List<int> LeaderTypes = new List<int>();
		// Far-pressure scratch (#71), reused like the skirmish
		// scratch above: candidate storage is cleared between
		// players and rounds, claim flags are a world-scoped
		// bool array cleared per round, and active boss indices
		// are precollected once per round instead of a full NPC
		// scan per player. References drop in OnWorldUnload.
		private static readonly List<NPC> FarCandidates =
			new List<NPC>(MaxCandidates);
		private static readonly List<int> FarBossIndices =
			new List<int>(16);
		private static bool[] FarClaimed = new bool[0];
		// First player slot scanned next round. Advances only
		// when a round saturates the shared cap, to the slot
		// after the player who filled it: under contention the
		// cap rotates instead of repeatedly excluding the
		// highest slots (#71).
		private static int farStartSlot;
		// Own-cost counters for FarApartPressure (#71; the #69
		// baseline instrumentation has not landed, so these are
		// the measured-thread counters the rig exercise reads).
		// Plain longs, incremented only inside the far scan:
		// no allocation, and nothing reads them per tick.
		public static long FarRounds { get; private set; }
		public static long FarNpcSlotsScanned { get; private set; }
		public static long FarBossSlotsScanned { get; private set; }
		public static long FarSteersAccepted { get; private set; }
		public static long FarSteersDenied { get; private set; }

		// Bounded local events: independent factions/regions do not overwrite
		// each other. Repeated local signals cannot refresh an event's budget.
		private const int MaxPackAlarmEvents = 4;
		private sealed class LocalPackAlarm
		{
			public int Tick;
			public Vector2 Position;
			public Faction Faction;
			public int Recruited;
			public string ThreatKey;
			public readonly HashSet<int> Seen = new HashSet<int>();
		}
		private static readonly List<LocalPackAlarm> PackAlarms = new List<LocalPackAlarm>(MaxPackAlarmEvents);
		private static readonly List<NPC> PackAlarmCandidates = new List<NPC>(64);

		public static void ResetFarCounters()
		{
			FarRounds = 0;
			FarNpcSlotsScanned = 0;
			FarBossSlotsScanned = 0;
			FarSteersAccepted = 0;
			FarSteersDenied = 0;
		}
		// Phase-offset starts (#50): zero-initialised timers
		// with intervals 15/30/60/90 all fired on the same
		// tick every 90, stacking every scan into one frame.
		// First fires land on ticks 30/7/41/11 instead.
		private int leaderTimer;
		private int skirmishTimer = 49;
		private int farTimer = 49;
		private int packAlarmTimer;

		public static IReadOnlyList<NPC> ActiveLeaders => Leaders;
		public static bool LeaderSlotValid(int i) =>
			i < Leaders.Count && i < LeaderTypes.Count &&
			Leaders[i] != null && Leaders[i].active &&
			Leaders[i].type == LeaderTypes[i] &&
			(Leaders[i].GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
			 Leaders[i].GetGlobalNPC<RaidNPC>().IsLeader);

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;

			if (++leaderTimer >= 30)
			{
				leaderTimer = 0;
				using (PerfProbe.Start(PerfProbe.Path.BehaviourLeaders))
					RefreshLeaders();
			}
			// Skirmish/far-pressure anchors are position snapshots,
			// so their refresh interval bounds anchor staleness:
			// 90 ticks for circling NPCs, 60 for a moving player.
			if (++skirmishTimer >= 90)
			{
				skirmishTimer = 0;
				using (PerfProbe.Start(PerfProbe.Path.BehaviourSkirmishes))
					AmbientSkirmishes();
			}
			if (++farTimer >= 60)
			{
				farTimer = 0;
				using (PerfProbe.Start(PerfProbe.Path.BehaviourFarPressure))
					FarApartPressure();
			}
			// Pack Alarm: runs every 60 ticks to steer responders toward the alarm position.
			if (++packAlarmTimer >= 60)
			{
				packAlarmTimer = 0;
				PackAlarm();
			}
		}

		public override void OnWorldUnload()
		{
			Leaders.Clear();
			LeaderTypes.Clear();
			FarCandidates.Clear();
			FarBossIndices.Clear();
			if (FarClaimed.Length > 0)
				Array.Clear(FarClaimed, 0, FarClaimed.Length);
			farStartSlot = 0;
			ResetPackAlarm();
			RushGap.Clear(); // #189 reservations die with the world
		}

		private static void ResetPackAlarm()
		{
			PackAlarms.Clear();
			PackAlarmCandidates.Clear();
		}

		private static void ExpirePackAlarms(int now, int duration)
		{
			for (int i = PackAlarms.Count - 1; i >= 0; i--)
				if (now - PackAlarms[i].Tick > duration)
					PackAlarms.RemoveAt(i);
		}

		// Both callers and responders obey the same live policy.
		// Preserve first matching enable rule and first explicit tier rule.
		private static bool PackAlarmEligible(NPC npc, MoonlitNeighborsServerConfig config)
		{
			if (!Usable(npc) || !config.PackAlarmEnabled)
				return false;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.IsSegment || traits.IsEventEnemy ||
				(traits.Handling != Handling.Steerable && traits.Handling != Handling.MayFlee))
				return false;
			var policy = AiPolicy.Resolve(npc, traits);
			if (policy.Released)
				return false;
			Intelligence minTier = config.PackAlarmMinTier;
			bool enableResolved = false;
			bool tierResolved = false;
			NPCDefinition def = new NPCDefinition(npc.type);
			foreach (var rule in config.PackAlarmTypeRules)
			{
				if (!rule.Matches(def))
					continue;
				if (!enableResolved)
				{
					enableResolved = true;
					if (rule.Enabled == OverrideTriState.Disabled)
						return false;
				}
				if (!tierResolved && rule.MinTier != Intelligence.Inherit)
				{
					minTier = rule.MinTier;
					tierResolved = true;
				}
				if (enableResolved && tierResolved)
					break;
			}
			if (policy.Tier < minTier || npc.GetGlobalNPC<RaidNPC>().IsRaid)
				return false;
			var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
			return !morale.IsLeader && !morale.IsScout && !morale.IsFleeing &&
				npc.GetGlobalNPC<BehaviourGlobalNPC>().Panic == PanicMode.None &&
				!npc.GetGlobalNPC<SteerGlobalNPC>().IsSteering;
		}

		// Signals within one faction and half a recruitment radius coalesce.
		// Keep the original anchor and expiry; saturation drops new events.
		public static bool TryRaisePackAlarm(NPC caller, Player threat)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return false;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.PackAlarmEnabled || config.Level == MoonlitNeighborsLevel.Calm)
				return false;
			if (!PackAlarmEligible(caller, config))
				return false;
			Faction faction = ModCallApi.FactionFor(caller);
			if (faction == Faction.None || threat == null || !threat.active || threat.dead)
				return false;
			string threatKey = threat.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			if (string.IsNullOrEmpty(threatKey))
				return false;
			ThreatLedger ledger = ThreatLedger.Instance;
			if (ledger != null && ledger.Of(faction).IsAtTruce(threatKey))
				return false;
			Vector2 position = threat.Center;
			int now = (int)Main.GameUpdateCount;
			ExpirePackAlarms(now, config.PackAlarmDuration);
			float mergeRadius = config.PackAlarmRadius * 0.5f;
			foreach (var alarm in PackAlarms)
			{
				if (alarm.Faction == faction && alarm.ThreatKey == threatKey &&
					Vector2.DistanceSquared(alarm.Position, position) <= mergeRadius * mergeRadius)
				{
					alarm.Seen.Add(caller.whoAmI);
					return true;
				}
			}
			if (PackAlarms.Count >= MaxPackAlarmEvents)
				return false;
			var created = new LocalPackAlarm { Tick = now, Position = position, Faction = faction, ThreatKey = threatKey };
			created.Seen.Add(caller.whoAmI);
			PackAlarms.Add(created);
			return true;
		}

		private static void PackAlarm()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.PackAlarmEnabled || config.Level == MoonlitNeighborsLevel.Calm)
			{
				ResetPackAlarm();
				return;
			}
			ExpirePackAlarms((int)Main.GameUpdateCount, config.PackAlarmDuration);
			foreach (var alarm in PackAlarms)
				RecruitPackAlarm(alarm, config);
		}

		private static void RecruitPackAlarm(LocalPackAlarm alarm, MoonlitNeighborsServerConfig config)
		{
			int remaining = config.PackAlarmMaxResponders - alarm.Recruited;
			if (remaining <= 0)
				return;
			// Recheck the reported threat's relationship, not unrelated players.
			ThreatLedger ledger = ThreatLedger.Instance;
			if (ledger != null && ledger.Of(alarm.Faction).IsAtTruce(alarm.ThreatKey))
				return;
			int radius = config.PackAlarmRadius;
			float radiusSq = radius * radius;
			PackAlarmCandidates.Clear();
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (!Usable(npc))
					continue;
				if (alarm.Seen.Contains(npc.whoAmI))
					continue; // already responded (includes caller)
				// Same faction check.
				if (npc.GetGlobalNPC<RaidNPC>().IsRaid)
					continue;
				Faction npcFaction = ModCallApi.FactionFor(npc);
				if (npcFaction != alarm.Faction)
					continue;
				// Distance check.
				if (Vector2.DistanceSquared(npc.Center, alarm.Position) > radiusSq)
					continue;
				if (!PackAlarmEligible(npc, config))
					continue;
				PackAlarmCandidates.Add(npc);
			}
			// Sort by distance, cap at MaxResponders.
			PackAlarmCandidates.Sort((a, b) =>
			{
				int distance = Vector2.DistanceSquared(a.Center, alarm.Position)
					.CompareTo(Vector2.DistanceSquared(b.Center, alarm.Position));
				return distance != 0 ? distance : a.whoAmI.CompareTo(b.whoAmI);
			});
			int maxResponders = remaining;
			for (int i = 0; i < PackAlarmCandidates.Count && maxResponders > 0; i++)
			{
				NPC npc = PackAlarmCandidates[i];
				// Only accepted steering consumes the lifetime budget.
				if (!SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
					alarm.Position, 0.22f, 65, 120f,
					SteerPriority.Normal, SteerOwner.Behaviour))
					continue;
				alarm.Seen.Add(npc.whoAmI);
				alarm.Recruited++;
				maxResponders--;
			}
		}

		private static void RefreshLeaders()
		{
			Leaders.Clear();
			LeaderTypes.Clear();
			for (int i = 0; i < Main.maxNPCs && Leaders.Count < 16; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null || !npc.active || npc.boss || npc.friendly)
					continue;
				if (npc.GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
					npc.GetGlobalNPC<RaidNPC>().IsLeader)
				{
					Leaders.Add(npc);
					LeaderTypes.Add(npc.type);
				}
			}
		}

		// Enemies stalking enemies. Two different factions that meet
		// away from any player circle each other instead of both
		// beelining for you. No damage is dealt by us: this is
		// theatre and positioning, never a farm or a grief. One
		// side gives up and drifts off after a while.
		private static void AmbientSkirmishes()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm)
				return;
			if (TraitClassifier.EventActive())
				return;

			// Reused scratch (#50): this runs every 90 ticks and
			// used to allocate a list + hash set per round, then
			// recompute both factions and a sqrt per pair.
			SkirmishCandidates.Clear();
			SkirmishFactions.Clear();
			var candidates = SkirmishCandidates;
			// Rotate the bounded scan so early NPC slots do not monopolize ecology.
			int start = (int)((Main.GameUpdateCount / 90UL) % (ulong)Main.maxNPCs);
			for (int i = 0; i < Main.maxNPCs && candidates.Count < MaxCandidates; i++)
			{
				NPC npc = Main.npc[(start + i) % Main.maxNPCs];
				if (!Usable(npc))
					continue;
				EnemyTraits traits = TraitClassifier.Classify(npc);
				if (traits.Handling != Handling.Steerable &&
					traits.Handling != Handling.MayFlee)
					continue;
				if (traits.IsSegment || traits.IsEventEnemy)
					continue;
				var policy = AiPolicy.Resolve(npc, traits);
				if (policy.Released || policy.Tier == Intelligence.Dumb)
					continue;
				// Theatre never diverts an enemy with an actual job:
				// raid members, leaders, scouts, and anything
				// fleeing or panicking are excluded, as is anything
				// already under a live steer from another system.
				var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
				if (npc.GetGlobalNPC<RaidNPC>().IsRaid ||
					morale.IsLeader || morale.IsScout || morale.IsFleeing ||
					npc.GetGlobalNPC<BehaviourGlobalNPC>().Panic != PanicMode.None ||
					npc.GetGlobalNPC<SteerGlobalNPC>().IsSteering)
					continue;
				// Leave a combat buffer but allow encounters near the edge
				// of ordinary player view. Ambient orders remain low priority.
				float observerDistance = NearestPlayerDistanceSquared(npc.Center);
				if (observerDistance < 480f * 480f)
					continue;
				int targetIndex = npc.target;
				if (targetIndex >= 0 && targetIndex < Main.maxPlayers)
				{
					Player target = Main.player[targetIndex];
					if (target.active && !target.dead &&
						Vector2.DistanceSquared(npc.Center, target.Center) < 700f * 700f &&
						Collision.CanHitLine(npc.position, npc.width, npc.height,
							target.position, target.width, target.height))
						continue;
				}
				candidates.Add(npc);
				// Faction once per candidate, not once per pair.
				SkirmishFactions.Add(ModCallApi.FactionFor(npc));
			}

			int pairs = 0;
			// One skirmish per enemy per round: without this the
			// same NPC could be paired repeatedly and each new
			// order silently replaced the last.
			SkirmishBooked.Clear();
			var booked = SkirmishBooked;
			for (int a = 0; a < candidates.Count && pairs < MaxSkirmishPairs; a++)
			{
				NPC x = candidates[a];
				if (booked.Contains(x.whoAmI))
					continue;
				for (int b = a + 1; b < candidates.Count && pairs < MaxSkirmishPairs; b++)
				{
					NPC y = candidates[b];
					if (booked.Contains(y.whoAmI))
						continue;
					if (SkirmishFactions[a] == Faction.None ||
						SkirmishFactions[b] == Faction.None ||
						SkirmishFactions[a] == SkirmishFactions[b])
						continue;
					float distSq = Vector2.DistanceSquared(x.Center, y.Center);
					if (distSq < 200f * 200f || distSq > 1100f * 1100f)
						continue;
					// Stalk: hold a ring around each other, offset so
					// it reads as circling, not a staring contest.
					// Duration ends just before the 90-tick refresh
					// scan, so the snapshot anchor never goes very
					// stale and candidates are not still steering
					// (and thus excluded) when re-pairing runs.
					Vector2 offset = new Vector2(0f, -60f);
					if (!SteerGlobalNPC.SetSteer(x, SteerMode.HoldRange,
						y.Center + offset, 0.18f, 85, 260f,
						SteerPriority.Ambient, SteerOwner.Skirmish))
						continue;
					if (!SteerGlobalNPC.SetSteer(y, SteerMode.HoldRange,
						x.Center - offset, 0.18f, 85, 260f,
						SteerPriority.Ambient, SteerOwner.Skirmish))
					{
						// No half-pairs: roll x back and keep looking.
						SteerGlobalNPC.ClearSteer(x, SteerOwner.Skirmish);
						continue;
					}
					booked.Add(x.whoAmI);
					booked.Add(y.whoAmI);
					pairs++;
					break;
				}
			}
		}

		// Async multiplayer fix. Raids are single-anchor (the town),
		// and raid target weights are distance-damped, so a player
		// across the map got no pressure at all while their friend
		// defended town. That stays true for the raid itself, on
		// purpose, but far-apart players now get local pressure:
		// existing ambient hostiles near them are steered in, capped
		// per player, no spawns, no raid budget spent. Idle/farming
		// and truce players are skipped, same as everywhere else.
		private static void FarApartPressure()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm)
				return;
			if (Main.dayTime && config.Level == MoonlitNeighborsLevel.Stirring)
				return; // daytime stirring stays gentle
			// Never stack on an event night: that player already
			// has a problem with a health bar. A boss only exempts
			// the player it is actually near/targeting, below; a
			// boss on the other side of the map must not switch
			// far pressure off for everyone.
			if (TraitClassifier.EventActive())
				return;

			Vector2 anchor = RaidSystem.TownAnchor();
			ThreatLedger ledger = ThreatLedger.Instance;
			FarRounds++;
			// One enemy, one far-pressure assignment per round, and
			// a total cap across players so a full server does not
			// turn this into a second raid. Scratch is reused
			// (#71): claim flags instead of a per-round HashSet,
			// candidate storage cleared between players instead
			// of a per-player List.
			if (FarClaimed.Length < Main.maxNPCs)
				FarClaimed = new bool[Main.maxNPCs];
			Array.Clear(FarClaimed, 0, Main.maxNPCs);
			var claimed = FarClaimed;
			// Boss indices precollected once per round (#71):
			// BossThreatens used to rescan every NPC slot for
			// every eligible player, so the boss question cost
			// players x NPCs slot checks per round. The threat
			// test itself (targeting this player, or within
			// 2000px) is unchanged, it just reads the short list.
			FarBossIndices.Clear();
			for (int n = 0; n < Main.maxNPCs; n++)
			{
				FarBossSlotsScanned++;
				NPC npc = Main.npc[n];
				if (npc == null || !npc.active || !npc.boss || npc.friendly)
					continue;
				FarBossIndices.Add(n);
			}
			int totalSteered = 0;
			// Rotated scan order (#71): start at farStartSlot and
			// wrap. When the shared cap fills, the next round
			// starts at the slot after the player who filled it,
			// so contention rotates the cap across the server
			// instead of the lowest slots winning every round.
			int startSlot = farStartSlot;
			bool saturated = false;
			int nextStartSlot = startSlot;

			for (int offset = 0; offset < Main.maxPlayers; offset++)
			{
				if (totalSteered >= MaxFarPressureTotal)
				{
					saturated = true;
					nextStartSlot = (startSlot + offset) % Main.maxPlayers;
					break;
				}
				int i = (startSlot + offset) % Main.maxPlayers;
				Player p = Main.player[i];
				if (p == null || !p.active || p.dead)
					continue;
				if (Vector2.Distance(p.Center, anchor) < 2500f)
					continue; // near town: the raid already covers them
				if (MoraleSystem.IsPlayerIdle(i))
					continue;
				var hp = p.GetModPlayer<MoonlitNeighborsPlayer>();
				if (hp.TargetWeight < 0.3f)
					continue; // low-pressure player asked for quiet
				if (BossThreatens(i, p.Center))
					continue; // this player already has a boss problem

				// First pass: how much pressure is already on this
				// player, and who could be steered in. Hostiles
				// already close count against the per-player cap;
				// counting them and then discarding the count (the
				// old behaviour) stacked steered enemies on top of
				// an already-busy fight.
				int nearbyClose = 0;
				FarCandidates.Clear();
				var candidates = FarCandidates;
				for (int n = 0; n < Main.maxNPCs; n++)
				{
					FarNpcSlotsScanned++;
					NPC npc = Main.npc[n];
					if (!Usable(npc))
						continue;
					// Squared, as in NearestPlayerDistanceSquared:
					// both gates are radii, the sqrt per slot was
					// never needed. Thresholds unchanged.
					float distSq = Vector2.DistanceSquared(npc.Center, p.Center);
					if (distSq > 1700f * 1700f)
						continue;
					if (distSq < 500f * 500f)
					{
						nearbyClose++; // already on them, vanilla handles it
						continue;
					}
					if (claimed[npc.whoAmI] ||
						npc.GetGlobalNPC<SteerGlobalNPC>().IsSteering)
						continue; // already assigned/steered this round
					EnemyTraits traits = TraitClassifier.Classify(npc);
					// Only understood, steerable, non-dumb ambient
					// hostiles. Never raid/scout/leader/segment/
					// event/dumb/fleeing/panicking diverted from
					// their actual job.
					if (traits.Handling != Handling.Steerable &&
						traits.Handling != Handling.MayFlee)
						continue;
					if (traits.IsSegment || traits.IsEventEnemy)
						continue;
					if (Behaviour.TierFor(npc, traits) == Intelligence.Dumb)
						continue;
					var morale = npc.GetGlobalNPC<MoraleGlobalNPC>();
					if (npc.GetGlobalNPC<RaidNPC>().IsRaid ||
						morale.IsScout || morale.IsLeader || morale.IsFleeing ||
						npc.GetGlobalNPC<BehaviourGlobalNPC>().Panic != PanicMode.None)
						continue;
					// Already engaged with someone else nearby:
					// do not steal another player's fight.
					if (npc.target >= 0 && npc.target < Main.maxPlayers &&
						npc.target != i)
					{
						Player other = Main.player[npc.target];
						if (other != null && other.active && !other.dead &&
							Vector2.Distance(npc.Center, other.Center) < 700f)
							continue;
					}
					Faction faction = ModCallApi.FactionFor(npc);
					if (ledger != null && ledger.Of(faction).IsAtTruce(hp.PlayerKey))
						continue;
					// Mutual darkness: far pressure is not a
					// director teleport order. An enemy that
					// cannot perceive this player (dark cave,
					// unlit player) is not steered onto their
					// exact position; a lit player is fair game.
					PerceptionVerdict pv = Perception.Evaluate(npc, p);
					if (pv.State == PerceptionState.Unperceived ||
						pv.State == PerceptionState.LostTrack)
						continue;
					candidates.Add(npc);
				}

				int budget = Math.Min(
					MaxFarPressurePerPlayer - nearbyClose,
					MaxFarPressureTotal - totalSteered);
				float w = 0.22f * MathHelper.Clamp(hp.TargetWeight, 0.3f, 1.5f);
				for (int c = 0; c < candidates.Count && budget > 0; c++)
				{
					NPC npc = candidates[c];
					// Anchor is a snapshot of a moving player, so
					// the steer ends just before the 60-tick refresh
					// re-anchors it; only accepted steers count
					// against either cap or claim the enemy.
					if (!SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						p.Center, w, 55, 0f, SteerPriority.Ambient,
						SteerOwner.FarPressure))
					{
						FarSteersDenied++;
						continue;
					}
					FarSteersAccepted++;
					claimed[npc.whoAmI] = true;
					budget--;
					totalSteered++;
				}
				// Drop this player's candidate references before
				// the next player's scan reuses the storage.
				FarCandidates.Clear();
				if (totalSteered >= MaxFarPressureTotal)
				{
					saturated = true;
					nextStartSlot = (i + 1) % Main.maxPlayers;
					break;
				}
			}
			if (saturated)
				farStartSlot = nextStartSlot;
			FarBossIndices.Clear();
		}

		// A boss exempts only the player it threatens: targeting
		// them, or close enough that it is their fight. Reads the
		// per-round precollected boss indices (#71); slots are
		// revalidated because a boss can die mid-round.
		private static bool BossThreatens(int playerIndex, Vector2 center)
		{
			for (int k = 0; k < FarBossIndices.Count; k++)
			{
				NPC npc = Main.npc[FarBossIndices[k]];
				if (npc == null || !npc.active || !npc.boss || npc.friendly)
					continue;
				if (npc.target == playerIndex ||
					Vector2.DistanceSquared(npc.Center, center) < 2000f * 2000f)
					return true;
			}
			return false;
		}

		internal static bool Usable(NPC npc)
		{
			if (npc == null || !npc.active || npc.boss || npc.friendly ||
				npc.townNPC || npc.life <= 0 || SteerGlobalNPC.IsYielded(npc))
				return false;
			var raid = npc.GetGlobalNPC<RaidNPC>();
			if (raid.IsRaid && raid.Retreating)
				return false;
			return true;
		}

		// Squared (#50): callers compare against a radius, so
		// the sqrt per player slot was never needed.
		internal static float NearestPlayerDistanceSquared(Vector2 center)
		{
			float best = float.MaxValue;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player p = Main.player[i];
				if (p == null || !p.active || p.dead)
					continue;
				float d = Vector2.DistanceSquared(center, p.Center);
				if (d < best)
					best = d;
			}
			return best;
		}
	}

	// Per-enemy behaviour. Decisions are staggered: each NPC thinks
	// every 20 ticks on its own offset, so a full screen of enemies
	// spreads its thinking across the second instead of spiking one
	// frame. All output is capped steering bias; npc.ai[] is never
	// written and vanilla/modded AI keeps the wheel.
	public class BehaviourGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private const int ThinkInterval = 20;
		private const float LeaderRadius = 950f;

		private Intelligence tier = Intelligence.Dumb;
		private bool tierKnown;
		private int tierType;
		private int tierRevision = -1;
		private bool released;
		private int repositionUntilTick;
		private int repositionCooldownUntilTick;
		// #120 damage window: hits from one attacker
		// inside DamageWindowTicks add up toward the tier
		// threshold instead of each being judged alone.
		private int damageWindowStartTick;
		private int damageWindowDamage;
		private int damageWindowAttacker = -1;
		private int panicUntilTick;
		private PanicMode panic = PanicMode.None;
		private int lastAttacker = -1;
		private string lastAttackerKey = "";
		private int lastAttackerTick;
		private int tierTick;
		private float flankSign = 1f;

		// #54 per-NPC perception cache: troop knowledge, stale and
		// local. Weapon class is learned only from an observed
		// swing in perception range or from being hit by it;
		// a drink is known only if sickness onset was witnessed
		// in range; hp is a snapshot, not a live read. Another
		// enemy across the map knowing none of this is the point.
		private int perceivedPlayer = -1;
		private string perceivedKey = "";
		private DamageClass perceivedWeapon;
		private int weaponSeenTick;
		private int potionSeenTick; // witnessed drink, 0 = never
		private bool perceivedSick;
		private float perceivedHpFrac = 1f;
		private int perceivedTick; // last in-range refresh
		private int nextPackAlarmTick;

		// Visible combat restraint (#184/#185/#157/#188).
		// One small state machine, steer-only: a missed charge
		// brakes and steps back, a landed hit breaks away, a
		// badly wounded enemy braces then lunges, holds, or
		// tires. Dumb and unknown-modded never enter it.
		private int restraintPhase; // 0 none 1 brace 2 lunge 3 recovery
		private int restraintUntilTick;
		private int restraintCooldownUntilTick;
		private Vector2 restraintAnchor;
		private bool woundEpisodeDone;
		private float lastHpFrac = 1f;
		// #157 wound-response phase markers: woundPhase means
		// the active restraint phase came from an explicit
		// per-type choice (live disable cleans it up); woundHold
		// means brace-then-hold, never the tired step back.
		// #188: woundLastStand lengthens brace and recovery
		// around the one lunge; woundExhausted gives ground
		// longer instead of lunging.
		private bool woundPhase;
		private bool woundHold;
		private bool woundLastStand;
		private bool woundExhausted;
		private int chargeArmedTick;
		private int chargeDir;
		private int chargeTarget = -1;
		// #184 recovery stage: 0 none 1 brake 2 retreat.
		private int chargeStage;
		private int contactTick;
		// Extra-rush reservation (#189): a lunge-bound brace
		// first reserves the target through RushGap. Held
		// from brace start to lunge end; pending while
		// queued (ordinary behaviour meanwhile, polled per
		// tick). rushTarget is the reserved player, kept
		// across a target swap so release always finds the
		// right slot; cleared on invalidation/slot reuse.
		private bool rushPending;
		private bool rushHeld;
		private int rushTarget = -1;
		private int rushPendingSince;
		private WoundAction rushAction;
		private bool rushWoundPhase;

		// Stillness ambush (#186): pose phase/cooldown for
		// the pure Stillness core. Per-NPC instance state,
		// cleared on slot reuse like everything above.
		private StillnessPhase stillnessPhase;
		private int stillnessUntilTick;
		private int stillnessCooldownUntilTick;
		private int stillnessStartTick;
		private int stillnessHitTick;
		private Vector2 stillnessAnchor;

		// Slot reuse must never inherit tier/panic/attacker (#37).
		private void ResetState()
		{
			tier = Intelligence.Dumb;
			tierKnown = false;
			tierType = 0;
			tierRevision = -1;
			released = false;
			repositionUntilTick = 0;
			repositionCooldownUntilTick = 0;
			damageWindowStartTick = 0;
			damageWindowDamage = 0;
			damageWindowAttacker = -1;
			panicUntilTick = 0;
			panic = PanicMode.None;
			lastAttacker = -1;
			lastAttackerKey = "";
			lastAttackerTick = 0;
			tierTick = 0;
			flankSign = 1f;
			perceivedPlayer = -1;
			perceivedKey = "";
			perceivedWeapon = null;
			weaponSeenTick = 0;
			potionSeenTick = 0;
			perceivedSick = false;
			perceivedHpFrac = 1f;
			perceivedTick = 0;
			nextPackAlarmTick = 0;
			restraintPhase = 0;
			restraintUntilTick = 0;
			restraintCooldownUntilTick = 0;
			restraintAnchor = Vector2.Zero;
			woundEpisodeDone = false;
			lastHpFrac = 1f;
			woundPhase = false;
			woundHold = false;
			woundLastStand = false;
			woundExhausted = false;
			chargeArmedTick = 0;
			chargeDir = 0;
			chargeTarget = -1;
			chargeStage = 0;
			contactTick = 0;
			rushPending = false;
			rushHeld = false;
			rushTarget = -1;
			rushPendingSince = 0;
			rushWoundPhase = false;
			stillnessPhase = StillnessPhase.None;
			stillnessUntilTick = 0;
			stillnessCooldownUntilTick = 0;
			stillnessStartTick = 0;
			stillnessHitTick = 0;
			stillnessAnchor = Vector2.Zero;
		}

		public override void SetDefaults(NPC npc)
		{
			ReleaseRush(npc, (int)Main.GameUpdateCount);
			ResetState();
		}

		public override void OnSpawn(NPC npc, IEntitySource source)
		{
			ReleaseRush(npc, (int)Main.GameUpdateCount);
			ResetState();
		}

		public Intelligence Tier => tier;
		public bool Released => released;
		public PanicMode Panic =>
			(int)Main.GameUpdateCount < panicUntilTick ? panic : PanicMode.None;

		// Discipline read for other systems (morale): near a living
		// leader, flee chance should be multiplied by this. 1 = no
		// leader, 0.35 = leader right there. Morale does not read
		// this yet; cohesion steering below is live regardless.
		public float DisciplineFactor(NPC npc)
		{
			NPC leader = NearestLeader(npc);
			if (leader == null)
				return 1f;
			float dist = Vector2.Distance(npc.Center, leader.Center);
			return MathHelper.Lerp(0.35f, 1f,
				MathHelper.Clamp(dist / LeaderRadius, 0f, 1f));
		}

		public override void OnHitByItem(NPC npc, Player player, Item item,
			NPC.HitInfo hit, int damageDone)
		{
			// Being hit by it is the most local perception there is.
			if (item != null && item.damage > 0)
				LearnWeapon(player, item.DamageType);
			ReactToDamage(npc, player.whoAmI, damageDone);
		}

		public override void OnHitByProjectile(NPC npc, Projectile projectile,
			NPC.HitInfo hit, int damageDone)
		{
			if (projectile.owner >= 0 && projectile.owner < Main.maxPlayers)
			{
				Player owner = Main.player[projectile.owner];
				if (owner != null && owner.active && projectile.damage > 0)
					LearnWeapon(owner, projectile.DamageType);
				ReactToDamage(npc, projectile.owner, damageDone);
			}
		}

		private void LearnWeapon(Player player, DamageClass weapon)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient || weapon == null)
				return;
			string key = player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			if (perceivedPlayer != player.whoAmI || perceivedKey != key)
			{
				perceivedPlayer = player.whoAmI;
				perceivedKey = key;
				potionSeenTick = 0;
				perceivedSick = false;
				perceivedHpFrac = 1f;
				perceivedTick = 0;
			}
			perceivedWeapon = weapon;
			weaponSeenTick = (int)Main.GameUpdateCount;
		}

		// Sight range for troop perception: mutual-darkness light
		// range when that system is on, plain sight otherwise.
		private float PerceptionRangeFor(NPC npc, Player target,
			EnemyTraits traits)
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null && config.MutualDarknessEnabled)
				return Math.Min(1200f, Affinities.PerceptionRange(
					npc, target, Affinities.ProfileFor(npc, traits)));
			return 1100f;
		}

		// Refresh this enemy's stale snapshot, only in range.
		// Out of range nothing updates: weapon memory ages out,
		// a drink nobody saw is a drink nobody knows about.
		private void ObserveLocally(NPC npc, Player target,
			EnemyTraits traits, float dist, int now)
		{
			if (tier < Intelligence.Cunning)
				return;
			string key = target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			if (perceivedPlayer != target.whoAmI || perceivedKey != key)
			{
				perceivedPlayer = target.whoAmI;
				perceivedKey = key;
				perceivedWeapon = null;
				weaponSeenTick = 0;
				potionSeenTick = 0;
				perceivedSick = false;
				perceivedHpFrac = 1f;
				perceivedTick = 0;
			}
			if (dist > PerceptionRangeFor(npc, target, traits))
				return;
			// Was this enemy already watching last think? Only a
			// witnessed onset counts as seeing the drink.
			bool wasWatching = perceivedTick != 0 &&
				now - perceivedTick <= ThinkInterval * 2 + 5;
			perceivedTick = now;
			perceivedHpFrac = target.statLifeMax2 > 0
				? target.statLife / (float)target.statLifeMax2
				: 1f;
			// Weapon only from a swing actually seen (#52 guard
			// on the inventory slot, same as the old global read).
			if (target.itemAnimation > 0)
			{
				Item held = target.inventory != null &&
					target.selectedItem >= 0 &&
					target.selectedItem < target.inventory.Length
					? target.inventory[target.selectedItem]
					: null;
				if (held != null && !held.IsAir && held.damage > 0)
				{
					perceivedWeapon = held.DamageType;
					weaponSeenTick = now;
				}
			}
			// Drink only on witnessed onset. Arriving to find
			// them already sick tells you they drank sometime,
			// not that the press window is open.
			bool sick = target.buffType != null &&
				target.HasBuff(BuffID.PotionSickness);
			if (sick && !perceivedSick && wasWatching)
				potionSeenTick = now;
			perceivedSick = sick;
		}

		// Dynamic behaviour on taking damage, by tier. Dumb: nothing,
		// it keeps walking into you. Instinct: a startled scatter.
		// Cunning/tactician: a burst of damage means reposition
		// sideways or out of the line, on a cooldown so it reads as
		// a decision, not jitter.
		private void ReactToDamage(NPC npc, int attacker, int damageDone)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			// #186 early discovery: any real hit stamps the
			// stillness pose broken at the next update,
			// whatever the gates below decide about the
			// wider damage reaction. Stamp only; no attacker
			// is recorded here.
			if (damageDone > 0 && stillnessPhase != StillnessPhase.None)
				stillnessHitTick = (int)Main.GameUpdateCount;
			// Same gates as the PostAI think, which this path used
			// to bypass entirely: Calm means no damage reaction,
			// and ambient enemies do not react against an idle
			// (farming) player or a player their faction is at
			// truce with. Raid enemies are exempt from the
			// idle/truce gates, exactly as in PostAI; Calm has
			// no exemptions. Gated hits are not recorded either,
			// so lifting Calm does not resurrect a stale attacker.
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null && config.Level == MoonlitNeighborsLevel.Calm)
				return;
			Player p = attacker >= 0 && attacker < Main.maxPlayers
				? Main.player[attacker]
				: null;
			if (p == null || !p.active)
				return;
			bool isRaid = npc.GetGlobalNPC<RaidNPC>().IsRaid;
			if (!isRaid && MoraleSystem.IsPlayerIdle(attacker))
				return;
			if (!isRaid)
			{
				ThreatLedger ledger = ThreatLedger.Instance;
				if (ledger != null &&
					ledger.Of(ModCallApi.FactionFor(npc))
						.IsAtTruce(p.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey))
					return;
			}
			lastAttacker = attacker;
			lastAttackerTick = (int)Main.GameUpdateCount;
			lastAttackerKey = p.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			// Pack Alarm: first confirmed hit raises the alarm for nearby allies
			TryReportPackAlarm(npc, p, (int)Main.GameUpdateCount);
			EnsureTier(npc);
			if (released)
				return; // policy release (#75): no damage reaction
			int now = (int)Main.GameUpdateCount;
			// Accumulate before the cooldown gate so sustained
			// fire keeps filling the window; it still cannot
			// trigger mid-cooldown, and the window expires long
			// before any cooldown does, so nothing stale fires
			// when the cooldown lifts.
			int windowDamage = Behaviour.WindowDamage(damageWindowStartTick,
				damageWindowDamage, damageWindowAttacker, now, attacker,
				damageDone);
			if (damageWindowAttacker != attacker ||
				damageWindowStartTick <= 0 ||
				now - damageWindowStartTick > Behaviour.DamageWindowTicks)
				damageWindowStartTick = now;
			// After a trigger below the window is cleared, so
			// this guard must not resurrect a cleared window's
			// start tick for the next hit.
			if (damageWindowDamage == 0 && windowDamage == damageDone &&
				damageDone > 0)
				damageWindowStartTick = now;
			damageWindowDamage = windowDamage;
			damageWindowAttacker = attacker;
			if (now < repositionCooldownUntilTick || Panic != PanicMode.None)
				return;
			if (npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing)
				return;

			switch (tier)
			{
				case Intelligence.Dumb:
					return;
				case Intelligence.Instinct:
					if (!Behaviour.DamageTriggersReposition(tier, npc.lifeMax, windowDamage))
						return;
					damageWindowDamage = 0;
					damageWindowStartTick = 0;
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
						p.Center, 0.20f, 25, 0f, SteerPriority.High,
						SteerOwner.Behaviour);
					repositionCooldownUntilTick = now + 90;
					break;
				default: // Cunning, Tactician
					if (!Behaviour.DamageTriggersReposition(tier, npc.lifeMax, windowDamage))
						return;
					damageWindowDamage = 0;
					damageWindowStartTick = 0;
					// Step off the line: perpendicular anchor, side
					// chosen per individual so a squad spreads
					// instead of shuffling in unison.
					Vector2 away = npc.Center - p.Center;
					if (away.LengthSquared() < 1f)
						away = new Vector2(npc.direction, 0f);
					away.Normalize();
					Vector2 side = new Vector2(-away.Y, away.X) * flankSign;
					Vector2 anchor = npc.Center + side * 220f + away * 90f;
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						anchor, SteerGlobalNPC.MaxWeight, 35, 0f, SteerPriority.High,
						SteerOwner.Behaviour);
					repositionUntilTick = now + 35;
					repositionCooldownUntilTick = now + (tier == Intelligence.Tactician ? 100 : 140);
					break;
			}
		}

		// Leader death panic. One capped scan around the corpse;
		// same-faction or same-raid survivors roll flee vs frenzy.
		// Dumb things frenzy (nothing to lose, no plan), tacticians
		// break in order, everyone else follows faction nature with
		// randomness. Leaders themselves never panic.
		public override void OnKill(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			// A charging actor despawning frees its rush
			// reservation (gap still applies, #189).
			ReleaseRush(npc, (int)Main.GameUpdateCount);
			bool wasLeader = npc.GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
				npc.GetGlobalNPC<RaidNPC>().IsLeader;
			if (!wasLeader)
				return;

			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config != null && config.Level == MoonlitNeighborsLevel.Calm)
				return;

			Faction faction = npc.GetGlobalNPC<RaidNPC>().IsRaid
				? npc.GetGlobalNPC<RaidNPC>().Faction
				: ModCallApi.FactionFor(npc);
			PanicMode factionMode = Behaviour.FactionPanic(faction);
			int now = (int)Main.GameUpdateCount;
			int affected = 0;

			for (int i = 0; i < Main.maxNPCs && affected < 24; i++)
			{
				NPC other = Main.npc[i];
				if (!BehaviourSystem.Usable(other) || other.whoAmI == npc.whoAmI)
					continue;
				if (Vector2.DistanceSquared(other.Center, npc.Center) >
					1000f * 1000f)
					continue;
				var otherRaid = other.GetGlobalNPC<RaidNPC>();
				bool sameSide = otherRaid.IsRaid
					? otherRaid.Faction == faction
					: !npc.GetGlobalNPC<RaidNPC>().IsRaid &&
					  ModCallApi.FactionFor(other) == faction;
				if (!sameSide)
					continue;
				if (other.GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
					otherRaid.IsLeader)
					continue;
				EnemyTraits otherTraits = TraitClassifier.Classify(other);
				if (otherTraits.Handling == Handling.Exempt ||
					otherTraits.Handling == Handling.AmbientOnly ||
					otherTraits.IsSegment || otherTraits.IsEventEnemy)
					continue;
				ThreatLedger ledger = ThreatLedger.Instance;
				if (ledger != null && other.target >= 0 &&
					other.target < Main.maxPlayers)
				{
					Player tp = Main.player[other.target];
					if (tp != null && tp.active &&
						ledger.Of(faction).IsAtTruce(
							tp.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey))
						continue;
				}

				var behaviour = other.GetGlobalNPC<BehaviourGlobalNPC>();
				behaviour.EnsureTier(other);
				PanicMode mode = factionMode;
				if (behaviour.tier == Intelligence.Dumb)
					mode = PanicMode.Frenzy;
				else if (behaviour.tier == Intelligence.Tactician)
					mode = PanicMode.Flee;
				else if (Main.rand.NextFloat() < 0.30f)
					mode = mode == PanicMode.Flee ? PanicMode.Frenzy : PanicMode.Flee;

				behaviour.panic = mode;
				behaviour.panicUntilTick = now + 60 * (mode == PanicMode.Flee ? 6 : 8);
				affected++;
			}
		}


		// #185: a confirmed contact hit is the skirmisher cue.
		// Cunning ground melee breaks diagonally away instead
		// of face-trading; instinct/dumb keep swarming.
		public override void OnHitPlayer(NPC npc, Player target,
			Player.HurtInfo hurtInfo)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			contactTick = now;
			chargeArmedTick = 0;
			chargeTarget = -1;
			if (!RestraintEligible(npc, out EnemyTraits traits))
				return;
			// Probe each opening before choosing (#185): the
			// anchor must not be solid, must have ground
			// support within a short drop (no platform-edge
			// leap), and must not land on a second player.
			// Event-only probes, bounded player scan.
			bool Clear(Vector2 anchor)
			{
				int tx = (int)(anchor.X / 16f);
				int ty = (int)((anchor.Y + npc.height / 2f) / 16f);
				if (tx < 1 || ty < 1 || tx >= Main.maxTilesX - 1 ||
					ty >= Main.maxTilesY - 6)
					return false;
				Tile at = Main.tile[tx, ty];
				if (at != null && at.HasTile &&
					Main.tileSolid[at.TileType])
					return false;
				bool support = false;
				for (int dy = 1; dy <= 4 && !support; dy++)
				{
					Tile below = Main.tile[tx, ty + dy];
					support = below != null && below.HasTile &&
						(Main.tileSolid[below.TileType] ||
						Main.tileSolidTop[below.TileType]);
				}
				if (!support)
					return false;
				for (int i = 0; i < Main.maxPlayers; i++)
				{
					Player other = Main.player[i];
					if (other != null && other.active &&
						other.whoAmI != target.whoAmI &&
						Vector2.DistanceSquared(other.Center,
							anchor) < 140f * 140f)
						return false;
				}
				return true;
			}
			bool pilot = tier >= Intelligence.Cunning &&
				traits.Movement == MovementFamily.Ground &&
				traits.Attack == AttackStyle.Contact &&
				restraintPhase == 0 &&
				now >= restraintCooldownUntilTick;
			StrikeExitChoice choice = StrikeExit.Decide(true,
				tier,
				traits.Movement == MovementFamily.Ground,
				traits.Attack == AttackStyle.Contact,
				restraintPhase, now, restraintCooldownUntilTick,
				pilot && Clear(StrikeExit.Anchor(npc.Center,
					target.Center, npc.direction, flankSign,
					StrikeExitChoice.Preferred)),
				pilot && Clear(StrikeExit.Anchor(npc.Center,
					target.Center, npc.direction, flankSign,
					StrikeExitChoice.Flipped)),
				pilot && Clear(StrikeExit.Anchor(npc.Center,
					target.Center, npc.direction, flankSign,
					StrikeExitChoice.Straight)));
			if (choice == StrikeExitChoice.None)
				return; // cornered: stays vulnerable, no cooldown spent
			restraintAnchor = StrikeExit.Anchor(npc.Center,
				target.Center, npc.direction, flankSign, choice);
			restraintPhase = 3;
			restraintUntilTick = now + StrikeExit.ExitTicks;
			restraintCooldownUntilTick =
				StrikeExit.NextLegalApproach(now);
			SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
				restraintAnchor, SteerGlobalNPC.MaxWeight,
				StrikeExit.ExitTicks, 0f,
				SteerPriority.High, SteerOwner.Behaviour);
			npc.netUpdate = true;
		}

		private bool RestraintEligible(NPC npc, out EnemyTraits traits)
		{
			traits = TraitClassifier.Classify(npc);
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.CombatRestraintEnabled ||
				config.Level == MoonlitNeighborsLevel.Calm)
				return false;
			if (!BehaviourSystem.Usable(npc) || released ||
				traits.Handling == Handling.Exempt ||
				traits.Handling == Handling.AmbientOnly ||
				traits.IsSegment || traits.IsEventEnemy ||
				traits.IsBoss || traits.IsCritter ||
				traits.Attack == AttackStyle.Passive)
				return false;
			EnsureTier(npc);
			if (released || tier == Intelligence.Dumb)
				return false; // dumb stays dumb
			if (Panic != PanicMode.None ||
				npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing)
				return false;
			return true;
		}

		// Extra-rush reservation (#189). Only the voluntary
		// brace-then-lunge is gated: native attacks run
		// untouched, bosses never pass RestraintEligible,
		// and panic/flee/Calm return before any request,
		// so escape is never delayed. A queued enemy keeps
		// ordinary behaviour and polls; the brace (and its
		// frozen anchor) starts only on grant, so waiting
		// never stale-dates the sidestep window and grants
		// cannot burst -- RushGap serializes holder + gap.
		private void ReleaseRush(NPC npc, int now)
		{
			if (rushTarget >= 0 && (rushPending || rushHeld))
				RushGap.Release(rushTarget, npc.whoAmI, now);
			rushPending = false;
			rushHeld = false;
			rushTarget = -1;
		}

		private static int RushReserveTicks(WoundAction action,
			bool woundPhase) =>
			(woundPhase ? WoundResponse.BraceTicksFor(action)
				: 45) + WoundResponse.CommitTicksFor(action);

		// Brace start for a granted rush: same steer,
		// weights and timing as the pre-#189 sites.
		private void StartRushBrace(NPC npc, Player target,
			int now, WoundAction action, bool wound)
		{
			woundPhase = wound;
			woundHold = false;
			woundLastStand =
				action == WoundAction.LastStand;
			woundExhausted = false;
			restraintAnchor = target.Center;
			int braceTicks = wound
				? WoundResponse.BraceTicksFor(action) : 45;
			restraintPhase = 1;
			restraintUntilTick = now + braceTicks;
			if (!wound)
				restraintCooldownUntilTick = now + 420;
			float dist = Vector2.Distance(
				npc.Center, target.Center);
			SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
				target.Center, SteerGlobalNPC.MaxWeight,
				braceTicks, Math.Max(dist, 90f),
				SteerPriority.High, SteerOwner.Behaviour);
			rushPending = false;
			rushHeld = true;
			rushTarget = target.whoAmI;
			npc.netUpdate = true;
		}

		// True when the brace started this tick. Queued
		// records the pending rush for the per-tick poll;
		// denied consumes the episode (ordinary behaviour).
		private bool RequestRush(NPC npc, Player target,
			int now, WoundAction action, bool wound)
		{
			RushVerdict verdict = RushGap.TryRequest(
				target.whoAmI, npc.whoAmI, now,
				RushReserveTicks(action, wound));
			if (verdict == RushVerdict.Granted)
			{
				StartRushBrace(npc, target, now, action, wound);
				return true;
			}
			if (verdict == RushVerdict.Queued)
			{
				// Re-polls keep the original wait start:
				// expiry bounds the whole wait, not each poll.
				if (!rushPending || rushTarget != target.whoAmI)
					rushPendingSince = now;
				rushPending = true;
				rushHeld = false;
				rushTarget = target.whoAmI;
				rushAction = action;
				rushWoundPhase = wound;
			}
			else
			{
				// Denied (queue full): no pending rush.
				rushPending = false;
				rushHeld = false;
				rushTarget = -1;
			}
			return false;
		}

		// Per-tick but field-cheap: velocity/hp reads only,
		// steer orders on phase changes. Runs before the
		// 20-tick think so a charge pass is actually seen.
		private void ClearWoundPhase(NPC npc, int now)
		{
			ReleaseRush(npc, now);
			woundPhase = false;
			woundHold = false;
			woundLastStand = false;
			woundExhausted = false;
		}

		// Native target bookkeeping is not proof of current knowledge.
		// A surviving creature may report a later encounter, but never
		// broadcast continuously. Rejected reports also back off.
		private void TryReportPackAlarm(NPC npc, Player target, int now)
		{
			if (now < nextPackAlarmTick)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || !config.PackAlarmEnabled)
				return;
			bool accepted = BehaviourSystem.TryRaisePackAlarm(npc, target);
			nextPackAlarmTick = now + (accepted
				? Math.Max(600, config.PackAlarmDuration)
				: 60);
		}

		private static bool HasCurrentTargetKnowledge(NPC npc, Player target)
		{
			if (target == null || !target.active || target.dead)
				return false;
			var state = Perception.Evaluate(npc, target).State;
			return state == PerceptionState.Perceived || state == PerceptionState.Disabled;
		}

		private void UpdateRestraint(NPC npc, int now)
		{
			float hpFrac = npc.lifeMax > 0
				? npc.life / (float)npc.lifeMax : 1f;
			if (!RestraintEligible(npc, out EnemyTraits traits))
			{
				// Crossing while Calm / fleeing / panicking /
				// excluded is consumed, not queued: lifting the
				// gate below the threshold must not fire a stale
				// wound reaction (#157).
				restraintPhase = 0;
				chargeArmedTick = 0;
				chargeTarget = -1;
				chargeStage = 0;
				ClearWoundPhase(npc, now);
				lastHpFrac = hpFrac;
				return;
			}
			// Live disable of the #157 experiment cleans up a
			// choice-driven phase mid-flight; the inherited
			// restraint phases are existing behaviour and finish.
			if ((woundPhase || (rushPending && rushWoundPhase)) &&
				!WoundResponse.Enabled)
			{
				restraintPhase = 0;
				ClearWoundPhase(npc, now);
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.Behaviour);
				lastHpFrac = hpFrac;
				return;
			}
			Player target = TargetPlayer(npc);
			if (WoundResponse.Rearmed(hpFrac))
				woundEpisodeDone = false;

			// Queued rush poll (#189): ordinary behaviour
			// ran meanwhile; grant starts the brace now.
			// Target swap, a vanished target, or a wait past
			// expiry invalidates the pending rush instead of
			// firing it stale. Denied after expiry is the
			// same consumption. Falling through on Queued
			// keeps native AI and charge-miss reads live.
			if (rushPending && restraintPhase == 0)
			{
				if (target == null ||
					target.whoAmI != rushTarget ||
					now - rushPendingSince >=
						RushGapGate.WaitExpiryTicks)
				{
					ReleaseRush(npc, now);
				}
				else if (!HasCurrentTargetKnowledge(npc, target))
				{
					// A queued attack has not committed yet. Losing
					// contact cancels it rather than granting a fresh
					// lunge toward a hidden player's current position.
					ReleaseRush(npc, now);
				}
				else if (RequestRush(npc, target, now,
					rushAction, rushWoundPhase))
				{
					lastHpFrac = hpFrac;
					return;
				}
				else if (!rushPending)
				{
					// Denied: episode consumed.
					rushTarget = -1;
				}
			}

			// A reserved rush belongs to its original target. Do not
			// commit or recover against a newly selected player.
			if (rushHeld && restraintPhase != 0 &&
				(target == null || target.whoAmI != rushTarget))
			{
				restraintPhase = 0;
				chargeStage = 0;
				ClearWoundPhase(npc, now);
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.Behaviour);
				restraintCooldownUntilTick = Math.Max(restraintCooldownUntilTick, now + 180);
				lastHpFrac = hpFrac;
				npc.netUpdate = true;
				return;
			}

			// Phase progression (#157/#188): brace, then the
			// committed lunge or the tired step back. One
			// episode per wounding; healing re-arms it.
			if (restraintPhase != 0)
			{
				if (now < restraintUntilTick)
					return;
				if (restraintPhase == 3 && chargeStage == 1 &&
					target != null)
				{
					// Brake spent (#184): one retreat step,
					// then ordinary AI resumes. The counter
					// window is brake + retreat together.
					chargeStage = 2;
					restraintUntilTick = now +
						ChargeMiss.RetreatTicks;
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
						target.Center, SteerGlobalNPC.MaxWeight,
						ChargeMiss.RetreatTicks, 0f,
						SteerPriority.High, SteerOwner.Behaviour);
					npc.netUpdate = true;
					return;
				}
				if (restraintPhase == 1 && woundHold && target != null)
				{
					// Brace over, hold ground (#157): keep the
					// range, no tired step back, then resume.
					restraintPhase = 3;
					restraintUntilTick = now + WoundResponse.HoldTicks;
					float holdDist = Vector2.Distance(
						npc.Center, target.Center);
					SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
						target.Center, SteerGlobalNPC.MaxWeight,
						WoundResponse.HoldTicks,
						Math.Max(holdDist, 90f), SteerPriority.High,
						SteerOwner.Behaviour);
					npc.netUpdate = true;
					return;
				}
				if (restraintPhase == 1 && target != null)
				{
					// Brace over: lunge at the last seen point
					// (anchor frozen at brace start, so a
					// sidestep during the brace works), or,
					// for the exhausted, give ground instead
					// for longer (#188 shortened pursuit).
					bool lunge = restraintAnchor != Vector2.Zero;
					int commitTicks = lunge
						? WoundResponse.CommitTicksFor(woundLastStand
							? WoundAction.LastStand
							: WoundAction.Berserk)
						: woundExhausted
							? WoundResponse.ExhaustedGiveGroundTicks
							: 55;
					restraintPhase = lunge ? 2 : 3;
					restraintUntilTick = now + commitTicks;
					if (lunge)
						SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
							restraintAnchor, SteerGlobalNPC.MaxWeight,
							commitTicks, 0f, SteerPriority.High,
							SteerOwner.Behaviour);
					else
						SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
							target.Center, 0.30f, commitTicks, 0f,
							SteerPriority.High, SteerOwner.Behaviour);
					npc.netUpdate = true;
					return;
				}
				// Lunge spent: recovery is the punish window,
				// longest after a last-stand lunge (#188).
				if (restraintPhase == 2 && target != null)
				{
					int recoveryTicks = WoundResponse.RecoveryTicksFor(
						woundLastStand
							? WoundAction.LastStand
							: WoundAction.Berserk);
					restraintPhase = 3;
					// Rush spent: release starts the #189 gap
					// before the next grant around this player.
					ReleaseRush(npc, now);
					restraintUntilTick = now + recoveryTicks;
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
						target.Center, 0.28f, recoveryTicks, 0f,
						SteerPriority.High, SteerOwner.Behaviour);
					npc.netUpdate = true;
					return;
				}
				restraintPhase = 0;
				chargeStage = 0;
				ClearWoundPhase(npc, now);
				restraintCooldownUntilTick =
					Math.Max(restraintCooldownUntilTick, now + 180);
			}

			// Wound crossing (#157): an explicit per-type choice
			// (experiment enabled) decides first; Inherit and
			// disabled fall through to the existing brace below
			// unchanged. Mandatory retreat and panic already
			// returned via RestraintEligible, so they win here
			// by construction; leader death is not consulted.
			if (!woundEpisodeDone &&
				WoundResponse.Crossed(lastHpFrac, hpFrac) &&
				now >= restraintCooldownUntilTick)
			{
				bool targetKnown = HasCurrentTargetKnowledge(npc, target);
				WoundAction action = WoundResponse.Decide(
					WoundResponse.Enabled,
					WoundResponse.SettingFor(npc.type),
					lastHpFrac, hpFrac, woundEpisodeDone,
					mandatoryRetreat: false, leaderDied: false,
					perceivedTarget: targetKnown,
					safetyActive: false,
					grounded: traits.Movement ==
						MovementFamily.Ground);
				if (action == WoundAction.None)
				{
					// Off, or Flee/Berserk with no perceived
					// target: consume the episode. No hidden
					// tracking fires it later.
					woundEpisodeDone = true;
					lastHpFrac = hpFrac;
					return;
				}
				if (action == WoundAction.Flee && traits.NeverFlees)
				{
					// Never-flee classes stay never-flee even
					// under an explicit Flee choice.
					woundEpisodeDone = true;
					lastHpFrac = hpFrac;
					return;
				}
				if (action != WoundAction.Inherit)
				{
					woundEpisodeDone = true;
					restraintCooldownUntilTick =
						now + WoundResponse.CooldownTicks;
					if (action == WoundAction.Flee)
					{
						// Existing panic steering path, anchored
						// on the perceived target point. No
						// leader death is faked and no damage,
						// defense or attack timer changes.
						panic = PanicMode.Flee;
						panicUntilTick = now + 60 * 6;
						SteerGlobalNPC.SetSteer(npc,
							SteerMode.BiasAway, target.Center,
							SteerGlobalNPC.MaxWeight, ThinkInterval + 5,
							0f, SteerPriority.Critical,
							SteerOwner.Behaviour);
					}
					else
					{
						// Berserk / LastStand brace, then commit
						// toward the perceived point frozen at
						// brace start (sidestepping the brace
						// works), gated by the #189 rush
						// reservation: queued enemies keep
						// ordinary behaviour until granted.
						// Hold braces, then holds range;
						// Exhausted braces with no anchor,
						// then gives ground -- neither is a
						// rush, so neither reserves. LastStand's
						// brace is longer.
						if (WoundResponse.IsLunge(action) &&
							target != null)
						{
							RequestRush(npc, target, now,
								action, wound: true);
						}
						else
						{
						woundPhase = true;
						woundHold =
							action == WoundAction.HoldGround;
						woundLastStand =
							action == WoundAction.LastStand;
						woundExhausted =
							action == WoundAction.Exhausted;
						restraintAnchor = woundHold || woundExhausted
							? Vector2.Zero : target.Center;
						int braceTicks =
							WoundResponse.BraceTicksFor(action);
						restraintPhase = 1;
						restraintUntilTick = now + braceTicks;
						float braceDist = target != null
							? Vector2.Distance(npc.Center, target.Center)
							: 90f;
						if (target != null)
							SteerGlobalNPC.SetSteer(npc,
								SteerMode.HoldRange, target.Center,
								SteerGlobalNPC.MaxWeight,
								braceTicks,
								Math.Max(braceDist, 90f),
								SteerPriority.High,
								SteerOwner.Behaviour);
						}
					}
					npc.netUpdate = true;
					lastHpFrac = hpFrac;
					return;
				}
			}

			// Inherited wound crossing: brace visibly first.
			// Frenzy factions and instinct beasts lunge after;
			// cunning/tactician hold ground, then tire.
			if (!woundEpisodeDone && lastHpFrac >= 0.30f &&
				hpFrac < 0.30f && HasCurrentTargetKnowledge(npc, target) &&
				now >= restraintCooldownUntilTick)
			{
				woundEpisodeDone = true;
				Faction faction = npc.GetGlobalNPC<RaidNPC>().IsRaid
					? npc.GetGlobalNPC<RaidNPC>().Faction
					: ModCallApi.FactionFor(npc);
				bool berserk = Behaviour.FactionPanic(faction) ==
						PanicMode.Frenzy ||
					(tier == Intelligence.Instinct &&
					 Main.rand.NextFloat() < 0.5f);
				// Lunge-bound inherited brace reserves the
				// target first (#189); the hold-ground brace
				// is not a rush and stays ungated.
				if (berserk)
				{
					RequestRush(npc, target, now,
						WoundAction.Berserk, wound: false);
					npc.netUpdate = true;
					lastHpFrac = hpFrac;
					return;
				}
				restraintAnchor = Vector2.Zero;
				restraintPhase = 1;
				restraintUntilTick = now + 45;
				restraintCooldownUntilTick = now + 420;
				float dist = Vector2.Distance(npc.Center, target.Center);
				SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
					target.Center, SteerGlobalNPC.MaxWeight, 45,
					Math.Max(dist, 90f), SteerPriority.High,
					SteerOwner.Behaviour);
				npc.netUpdate = true;
				lastHpFrac = hpFrac;
				return;
			}
			lastHpFrac = hpFrac;

			// Missed charge (#184): pure ChargeMiss core arms
			// on a fast committed ground pass and resolves
			// hit / knockback / two-target / wall / clean
			// miss. Recovery is a visible brake (hold the
			// missed range, desired velocity ~0) then one
			// retreat step; native momentum already finished
			// and no timer, defense or attack changes.
			if (target == null)
			{
				chargeArmedTick = 0;
				chargeTarget = -1;
				return;
			}
			float dx = target.Center.X - npc.Center.X;
			float dy = npc.Center.Y - target.Center.Y;
			if (chargeArmedTick == 0)
			{
				if (ChargeMiss.ShouldArm(
					traits.Movement == MovementFamily.Ground,
					traits.Attack == AttackStyle.Contact,
					dx, dy, npc.velocity.X, now,
					restraintCooldownUntilTick) && HasCurrentTargetKnowledge(npc, target))
				{
					chargeArmedTick = now;
					chargeDir = Math.Sign(dx);
					chargeTarget = target.whoAmI;
				}
				return;
			}
			ChargeMissOutcome outcome = ChargeMiss.Evaluate(
				chargeArmedTick, chargeDir, chargeTarget,
				target.whoAmI, now, dx, dy, npc.velocity.X,
				contactTick, lastAttackerTick);
			if (outcome == ChargeMissOutcome.Tracking)
				return;
			chargeArmedTick = 0;
			chargeTarget = -1;
			if (outcome != ChargeMissOutcome.Recover || !HasCurrentTargetKnowledge(npc, target))
				return;
			restraintPhase = 3;
			chargeStage = 1;
			restraintUntilTick = now + ChargeMiss.BrakeTicks;
			restraintCooldownUntilTick =
				ChargeMiss.NextLegalCharge(now);
			float brakeDist = Vector2.Distance(
				npc.Center, target.Center);
			SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
				target.Center, SteerGlobalNPC.MaxWeight,
				ChargeMiss.BrakeTicks, Math.Max(brakeDist, 30f),
				SteerPriority.High, SteerOwner.Behaviour);
			npc.netUpdate = true;
		}

		// Local terrain patch for #186: a solid tile
		// against either side of the body (the cover it
		// pauses against) with ground support below.
		// Bounded tile reads at the NPC's own cell only;
		// no scan, no light sampling.
		private static bool StillnessCoverAdjacent(NPC npc)
		{
			int tx = (int)(npc.Center.X / 16f);
			int ty = (int)(npc.Center.Y / 16f);
			if (tx < 2 || ty < 1 || tx >= Main.maxTilesX - 2 ||
				ty >= Main.maxTilesY - 3)
				return false;
			bool Solid(int x, int y)
			{
				Tile t = Main.tile[x, y];
				return t != null && t.HasTile &&
					Main.tileSolid[t.TileType];
			}
			bool side = Solid(tx - 1, ty) || Solid(tx + 1, ty) ||
				Solid(tx - 2, ty) || Solid(tx + 2, ty);
			if (!side)
				return false;
			int feet = (int)((npc.Center.Y + npc.height / 2f) / 16f);
			for (int dy = 0; dy <= 2; dy++)
			{
				Tile below = Main.tile[tx, feet + dy];
				if (below != null && below.HasTile &&
					(Main.tileSolid[below.TileType] ||
					Main.tileSolidTop[below.TileType]))
					return true;
			}
			return false;
		}

		// Stillness ambush (#186): think-tick starts, then
		// per-tick break checks while posed. Default off:
		// with the switch off and no live pose this returns
		// before any classification or probing. The pose
		// is steer-only (HoldRange on its own anchor); the
		// sprite is never hidden, faded or made
		// untargetable, and pursuit after the cue is
		// ordinary vanilla AI with no bonus of any kind.
		private void UpdateStillness(NPC npc, int now)
		{
			if (stillnessPhase == StillnessPhase.None &&
				(now + npc.whoAmI) % ThinkInterval != 0)
				return;
			var config =
				ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			bool enabled = config != null &&
				config.StillnessAmbushEnabled;
			if (stillnessPhase == StillnessPhase.None && !enabled)
				return;
			EnsureTier(npc);
			EnemyTraits traits = TraitClassifier.Classify(npc);
			Player target = TargetPlayer(npc);
			bool isRaid = npc.GetGlobalNPC<RaidNPC>().IsRaid;
			bool eligible = BehaviourSystem.Usable(npc) &&
				!released && tier >= Intelligence.Cunning &&
				traits.Movement == MovementFamily.Ground &&
				traits.Attack == AttackStyle.Contact &&
				traits.Handling != Handling.Exempt &&
				traits.Handling != Handling.AmbientOnly &&
				!traits.IsSegment && !traits.IsEventEnemy &&
				!traits.IsBoss && !traits.IsCritter &&
				Panic == PanicMode.None &&
				!npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing &&
				restraintPhase == 0 &&
				(target == null || isRaid ||
					(!MoraleSystem.IsPlayerIdle(target.whoAmI) &&
					target.GetModPlayer<MoonlitNeighborsPlayer>()
						.TargetWeight >= 0.3f));
			bool targetKnown = eligible && HasCurrentTargetKnowledge(npc, target);
			bool lightPresent = Affinities.TryCachedLightAt(
				npc.Center, out float light);
			StillnessStep step = Stillness.Evaluate(
				new StillnessInput
				{
					Enabled = enabled,
					CalmLevel = config != null &&
						config.Level == MoonlitNeighborsLevel.Calm,
					Server = Main.netMode !=
						NetmodeID.MultiplayerClient,
					Eligible = eligible,
					VanillaReleased = released,
					HasTarget = targetKnown,
					TargetDistance = !targetKnown ? 0f :
						Vector2.Distance(npc.Center, target.Center),
					CoverAdjacent = StillnessCoverAdjacent(npc),
					LightPresent = lightPresent,
					LightValue = light,
					HitSinceStart =
						stillnessPhase != StillnessPhase.None &&
						stillnessHitTick != 0 &&
						stillnessHitTick >= stillnessStartTick,
					Phase = stillnessPhase,
					PhaseUntilTick = stillnessUntilTick,
					Now = now,
					CooldownUntilTick = stillnessCooldownUntilTick,
				});
			stillnessPhase = step.Phase;
			stillnessUntilTick = step.PhaseUntilTick;
			stillnessCooldownUntilTick = step.CooldownUntilTick;
			switch (step.Action)
			{
				case StillnessAction.StartHold:
					stillnessAnchor = npc.Center;
					stillnessStartTick = now;
					stillnessHitTick = 0;
					if (!SteerGlobalNPC.SetSteer(npc,
						SteerMode.HoldRange, stillnessAnchor,
						SteerGlobalNPC.MaxWeight,
						Stillness.HoldTicks, 0f,
						SteerPriority.High, SteerOwner.Behaviour))
					{
						// Steer refused (perception/policy):
						// no pose without the hold.
						stillnessPhase = StillnessPhase.None;
						stillnessUntilTick = 0;
						stillnessCooldownUntilTick = now + 60;
					}
					else
						npc.netUpdate = true;
					break;
				case StillnessAction.StartCue:
					// Slight native turn + one short step
					// toward the target: the readable cue
					// before ordinary pursuit.
					if (targetKnown)
					{
						float dx = target.Center.X - npc.Center.X;
						if (dx != 0f)
							npc.direction = Math.Sign(dx);
						SteerGlobalNPC.SetSteer(npc,
							SteerMode.BiasToward,
							npc.Center + new Vector2(
								Math.Sign(dx) * 48f, 0f),
							0.18f, Stillness.CueTicks, 0f,
							SteerPriority.High,
							SteerOwner.Behaviour);
					}
					npc.netUpdate = true;
					break;
				case StillnessAction.Break:
				case StillnessAction.Pursue:
					SteerGlobalNPC.ClearSteer(npc,
						SteerOwner.Behaviour);
					stillnessAnchor = Vector2.Zero;
					npc.netUpdate = true;
					break;
			}
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			UpdateRestraint(npc, now);
			UpdateStillness(npc, now);
			if ((now + npc.whoAmI) % ThinkInterval != 0)
				return;
			if (!BehaviourSystem.Usable(npc))
				return;

			// Calm stops in-flight panic steering too, not just
			// new tactics: the panic timer runs out on its own,
			// but nothing steers while Calm is set.
			var serverConfig = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (serverConfig != null && serverConfig.Level == MoonlitNeighborsLevel.Calm)
				return;
			EnsureTier(npc);
			if (released)
				return; // policy release (#73): vanilla drives, untouched
			if (tier == Intelligence.Dumb && Panic == PanicMode.None)
				return; // dumb stays dumb, vanilla drives

			Player target = TargetPlayer(npc);
			if (target == null)
				return;
			if (MoraleSystem.IsPlayerIdle(target.whoAmI) &&
				!npc.GetGlobalNPC<RaidNPC>().IsRaid)
				return; // farm-friendly, same rule as morale
			// Personal pressure is real ambiently too: a low-pressure
			// player does not get stalked/adapted against.
			if (!npc.GetGlobalNPC<RaidNPC>().IsRaid &&
				target.GetModPlayer<MoonlitNeighborsPlayer>().TargetWeight < 0.3f)
				return;

			EnemyTraits traits = TraitClassifier.Classify(npc);

			// Central perception gate: tactics, adaptation
			// (weapon/potion reads), and stalking require
			// actually perceiving
			// the target. Unperceived: no orders against the
			// player at all (vanilla homing is damped in
			// SteerGlobalNPC.PostAI). LostTrack: only the
			// stale last-seen point is actionable, at Normal
			// priority, same order Affinities issues.
			PerceptionVerdict verdict = Perception.Evaluate(npc, target);
			var raidState = npc.GetGlobalNPC<RaidNPC>();
			ThreatLedger ledger = ThreatLedger.Instance;
			Faction faction = raidState.IsRaid ? raidState.Faction : ModCallApi.FactionFor(npc);
			bool atTruce = ledger != null && !raidState.IsRaid &&
				ledger.Of(faction).IsAtTruce(
					target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey);
			// A truce must also stop ordinary last-known-position pursuit.
			// Preserve existing panic and raid exceptions.
			if (atTruce && Panic == PanicMode.None)
			{
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.Behaviour);
				return;
			}
			// Pack Alarm: first confirmed perception raises the alarm for nearby allies
			if (verdict.State == PerceptionState.Perceived ||
				verdict.State == PerceptionState.Disabled)
				TryReportPackAlarm(npc, target, now);
			// No actionable observation: even panic must not steer toward
			// or away from an unknown (potentially default) anchor.
			if (verdict.State == PerceptionState.Unperceived)
				return;
			if (verdict.State == PerceptionState.LostTrack &&
				Panic == PanicMode.None)
			{
				if (!npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing)
					SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
						verdict.LastSeenCenter, 0.22f,
						Math.Min(ThinkInterval + 5, verdict.PursuitRemaining), 120f,
						SteerPriority.Normal, SteerOwner.Behaviour, target);
				return;
			}
			// Panic anchors are last-seen, never exact position,
			// when the target is not currently perceived.
			Vector2 panicAnchor =
				verdict.State == PerceptionState.Perceived ||
				verdict.State == PerceptionState.Disabled
					? target.Center
					: verdict.LastSeenCenter;

			// Morale flee wins over panic: both steer at Critical,
			// and panic frenzy (toward) issuing against a flee
			// (away) is the flip-flop. The fleeing enemy is
			// already being steered by morale; issue nothing.
			if (npc.GetGlobalNPC<MoraleGlobalNPC>().IsFleeing)
				return;

			// Panic overrides tactics.
			if (Panic == PanicMode.Flee)
			{
				if (!traits.NeverFlees)
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
						panicAnchor, SteerGlobalNPC.MaxWeight, ThinkInterval + 5,
						0f, SteerPriority.Critical, SteerOwner.Behaviour);
				return;
			}
			if (Panic == PanicMode.Frenzy)
			{
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
					panicAnchor, SteerGlobalNPC.MaxWeight, ThinkInterval + 5,
					0f, SteerPriority.Critical, SteerOwner.Behaviour);
				return;
			}

			if (now < repositionUntilTick || restraintPhase != 0)
				return; // mid-reposition/restraint, let it finish

			float dist = Vector2.Distance(npc.Center, target.Center);
			if (dist > 1500f)
				return; // not engaged, do not spend thought
			ObserveLocally(npc, target, traits, dist, now);

			// Ordinary tactics use the same truce decision as lost-track search.
			if (atTruce)
				return;

			// Leader discipline: fall into line. Cohesion toward a
			// slot near the leader, and focus the leader's target.
			NPC leader = NearestLeader(npc);
			bool disciplined = leader != null && leader.whoAmI != npc.whoAmI;
			if (disciplined)
			{
				if (leader.target >= 0 && leader.target < Main.maxPlayers)
				{
					Player leaderTarget = Main.player[leader.target];
					// Adopting the leader's target must pass the
					// same ambient gates as our own target did:
					// cohesion used to retarget onto idle/farming,
					// low-pressure, and truce players unchecked,
					// dragging the squad onto someone every other
					// system was leaving alone. Raid enemies keep
					// their exemption, as above. Failing a gate
					// keeps our current target, it does not clear it.
					bool isRaid = npc.GetGlobalNPC<RaidNPC>().IsRaid;
					// #54: adopting the leader's target needs the
					// troop to perceive that player itself, or be
					// within shout range of the leader. A leader
					// across the map does not telepathically
					// retarget the squad.
					bool canPerceiveLeaderTarget = leaderTarget != null &&
						(Vector2.Distance(npc.Center, leaderTarget.Center) <=
							PerceptionRangeFor(npc, leaderTarget, traits) ||
						 Vector2.Distance(npc.Center, leader.Center) <= 420f);
					if (leaderTarget != null && leaderTarget.active &&
						!leaderTarget.dead && canPerceiveLeaderTarget &&
						(isRaid || !MoraleSystem.IsPlayerIdle(leader.target)) &&
						(isRaid || leaderTarget.GetModPlayer<MoonlitNeighborsPlayer>()
							.TargetWeight >= 0.3f) &&
						(isRaid || ledger == null ||
						 !ledger.Of(faction).IsAtTruce(
							leaderTarget.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey)))
						npc.target = leader.target;
				}
				float leaderDist = Vector2.Distance(npc.Center, leader.Center);
				if (leaderDist > 420f && dist > 500f)
				{
					// Regroup before engaging. Offset slot per
					// individual so the squad does not stack.
					Vector2 slot = leader.Center +
						new Vector2(flankSign * 90f, 0f);
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						slot, 0.24f, ThinkInterval + 5, 0f, SteerPriority.High,
						SteerOwner.Behaviour);
					return;
				}
			}

			// Weapon/potion adaptation, smart tiers only. Ledger
			// composition knobs already adapt raid makeup between
			// nights; this is the in-fight read.
			if (tier >= Intelligence.Cunning)
			{
				if (AdaptToPlayer(npc, target, traits, dist, disciplined))
					return;
			}

			// Baseline spacing by attack style.
			if (traits.Attack == AttackStyle.Ranged ||
				traits.Attack == AttackStyle.Caster)
			{
				// Keep distance: spitters and casters do not hug.
				SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
					target.Center, 0.26f, ThinkInterval + 5,
					tier == Intelligence.Tactician ? 520f : 430f,
					SteerPriority.Normal, SteerOwner.Behaviour);
			}
			else if (tier >= Intelligence.Cunning && dist > 620f)
			{
				// Stalk: approach on a flank arc instead of the
				// straight line, tighter if the player is looking
				// the other way.
				bool playerFacingAway =
					Math.Sign(target.Center.X - npc.Center.X) != target.direction;
				Vector2 flank = target.Center +
					new Vector2(flankSign * (playerFacingAway ? 160f : 340f), -40f);
				// Blood Moon event approach weight (#133), this
				// one voluntary-approach decision only. Server
				// reads the authoritative Main.bloodMoon flag
				// each think and holds no state, so event end,
				// reload, late join and disable all restore the
				// ordinary weight next think; Calm and Vanilla
				// release already returned above, and raid
				// attackers keep the ordinary weight so raid
				// scheduling and door eligibility are untouched.
				// Ordinary is neutral until the daily-rhythm
				// phase weight (#132) lands, when it is passed
				// here instead and an event value replaces it.
				// Off/Inherit resolves neutral, so the steer
				// weight below is exactly the pre-#133 value.
				float ordinaryWeight = EventWeight.Neutral;
				float effectiveWeight = serverConfig == null
					|| npc.GetGlobalNPC<RaidNPC>().IsRaid
					? ordinaryWeight
					: serverConfig.EventWeightFor(npc.type,
						Main.bloodMoon, ordinaryWeight);
				float stalkWeight = EventWeight.Apply(
					playerFacingAway ? 0.28f : 0.20f,
					effectiveWeight, SteerGlobalNPC.MaxWeight);
				// An explicit 0 opts this type out of the
				// voluntary approach during the event: issue
				// no steer rather than a zero-weight order
				// that would block other systems' steers.
				if (stalkWeight > 0f)
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						flank, stalkWeight,
						ThinkInterval + 5, 0f,
						SteerPriority.Normal, SteerOwner.Behaviour);
			}
			else if (tier == Intelligence.Instinct && dist < 260f &&
				Main.rand.NextFloat() < 0.25f)
			{
				// Beasts dart in and out. Not planning, just nerves.
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasAway,
					target.Center, 0.16f, ThinkInterval + 5, 0f,
					SteerPriority.Normal, SteerOwner.Behaviour);
			}
		}

		// Returns true if it issued steering. Reads: what weapon
		// class the player is actually using, whether they just
		// drank (press, they cannot heal again), whether they are
		// low and have not drunk (tacticians bait the drink by
		// holding range, then press when it happens).
		private bool AdaptToPlayer(NPC npc, Player target,
			EnemyTraits traits, float dist, bool disciplined)
		{
			// #54: stale per-NPC cache only. Weapon memory ages
			// out after 20s unobserved; potion timing exists
			// only for a witnessed drink; hp is the snapshot.
			int now = (int)Main.GameUpdateCount;
			bool knowsTarget = perceivedPlayer == target.whoAmI &&
				perceivedKey ==
					target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			DamageClass weapon = knowsTarget &&
				now - weaponSeenTick < 60 * 20
				? perceivedWeapon
				: null;
			int sincePotion = knowsTarget && potionSeenTick != 0
				? now - potionSeenTick
				: int.MaxValue;
			float hpFrac = knowsTarget ? perceivedHpFrac : 1f;
			bool snapshotFresh = knowsTarget &&
				now - perceivedTick < 60 * 5;

			// They just drank: potion sickness means the next heal
			// is a minute away. Press now.
			if (sincePotion < 60 * 8 && dist > 180f)
			{
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
					target.Center, 0.30f, ThinkInterval + 5, 0f,
					SteerPriority.Normal, SteerOwner.Behaviour);
				return true;
			}

			// Low, has not drunk, tactician: hold off and bait it.
			// Cunning does not think this far ahead.
			if (tier == Intelligence.Tactician && snapshotFresh &&
				hpFrac < 0.35f && !perceivedSick &&
				sincePotion > 60 * 60 && dist < 700f) // sickness is 60s
			{
				SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
					target.Center, 0.22f, ThinkInterval + 5, 560f,
					SteerPriority.Normal, SteerOwner.Behaviour);
				return true;
			}

			if (weapon == null)
				return false;

			if (weapon.CountsAsClass(DamageClass.Melee))
			{
				// Melee player: do not feed the sword. Ranged and
				// caster hold further out; melee enemies circle at
				// the edge instead of trading face-first, unless a
				// leader is holding them in line.
				if (traits.Attack == AttackStyle.Ranged ||
					traits.Attack == AttackStyle.Caster)
				{
					SteerGlobalNPC.SetSteer(npc, SteerMode.HoldRange,
						target.Center, 0.28f, ThinkInterval + 5, 600f,
						SteerPriority.Normal, SteerOwner.Behaviour);
					return true;
				}
				if (!disciplined && dist < 300f)
				{
					Vector2 circle = target.Center +
						new Vector2(flankSign * 330f, -30f);
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						circle, 0.22f, ThinkInterval + 5, 0f,
						SteerPriority.Normal, SteerOwner.Behaviour);
					return true;
				}
				return false;
			}

			if (weapon.CountsAsClass(DamageClass.Ranged) || weapon.CountsAsClass(DamageClass.Magic))
			{
				// Shooter/caster player: straight lines die. Close
				// on a zigzag flank, side flips occasionally so the
				// pattern cannot be memorised in one fight.
				if (Main.rand.NextFloat() < 0.08f)
					flankSign = -flankSign;
				if (dist > 240f)
				{
					Vector2 approach = target.Center +
						new Vector2(flankSign * Math.Min(dist * 0.45f, 380f), -60f);
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						approach, 0.28f, ThinkInterval + 5, 0f,
						SteerPriority.Normal, SteerOwner.Behaviour);
					return true;
				}
				return false;
			}

			if (weapon.CountsAsClass(DamageClass.Summon))
			{
				// Summoner: minions are not the problem, the player
				// is. Ignore the swarm, go for the source.
				if (dist > 200f)
				{
					SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward,
						target.Center, 0.26f, ThinkInterval + 5, 0f,
						SteerPriority.Normal, SteerOwner.Behaviour);
					return true;
				}
			}
			return false;
		}

		private void EnsureTier(NPC npc)
		{
			int now = (int)Main.GameUpdateCount;
			// Re-evaluate periodically: promotion, registration, and
			// instance flag flips must not freeze at first sight.
			// A policy revision (an accepted live rule change)
			// invalidates immediately instead of waiting out the
			// window, so the new tier applies at the next update.
			// The cache is also keyed by NPC type (#73): a
			// transformation that changes type without going
			// through SetDefaults/OnSpawn (slot reuse) must not
			// inherit the previous form's tier or release state.
			if (tierKnown && tierType == npc.type &&
				now - tierTick < 300 &&
				tierRevision == AiPolicy.Revision)
				return;
			tierKnown = true;
			tierType = npc.type;
			tierTick = now;
			tierRevision = AiPolicy.Revision;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			flankSign = (npc.whoAmI % 2 == 0) ? 1f : -1f;
			// Leader floor lives in the resolver now (#73): it is
			// resolved before any player cap and clamped by the
			// same capability rules as a deliberate promotion, so
			// a slime or unknown promoted to leader gains no
			// tactics here either.
			bool leader = npc.GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
				npc.GetGlobalNPC<RaidNPC>().IsLeader;
			EffectivePolicy policy = AiPolicy.Resolve(npc, traits, leader,
				HostileSetting.Inherit);
			tier = policy.Tier;
			released = policy.Released;
		}

		private NPC NearestLeader(NPC npc)
		{
			NPC best = null;
			float bestDist = LeaderRadius * LeaderRadius;
			IReadOnlyList<NPC> leaders = BehaviourSystem.ActiveLeaders;
			Faction myFaction = npc.GetGlobalNPC<RaidNPC>().IsRaid
				? npc.GetGlobalNPC<RaidNPC>().Faction
				: ThreatLedger.FactionForNPC(npc);
			for (int i = 0; i < leaders.Count; i++)
			{
				if (!BehaviourSystem.LeaderSlotValid(i))
					continue; // stale / slot-reused leader
				NPC leader = leaders[i];
				if (leader.whoAmI == npc.whoAmI)
					continue;
				Faction leaderFaction = leader.GetGlobalNPC<RaidNPC>().IsRaid
					? leader.GetGlobalNPC<RaidNPC>().Faction
					: ThreatLedger.FactionForNPC(leader);
				if (leaderFaction != myFaction)
					continue; // no cross-faction cohesion
				float d = Vector2.DistanceSquared(npc.Center, leader.Center);
				if (d < bestDist)
				{
					bestDist = d;
					best = leader;
				}
			}
			return best;
		}

		private Player TargetPlayer(NPC npc)
		{
			if (lastAttacker >= 0 && lastAttacker < Main.maxPlayers &&
				(int)Main.GameUpdateCount - lastAttackerTick < 60 * 10)
			{
				Player attacker = Main.player[lastAttacker];
				if (attacker != null && attacker.active && !attacker.dead &&
					attacker.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey ==
					lastAttackerKey &&
					Vector2.Distance(npc.Center, attacker.Center) < 1600f)
					return attacker;
			}
			if (npc.target >= 0 && npc.target < Main.maxPlayers)
			{
				Player p = Main.player[npc.target];
				if (p != null && p.active && !p.dead)
					return p;
			}
			return null;
		}
	}
}
