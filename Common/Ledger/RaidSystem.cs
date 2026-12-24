using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.NPCs;
using Microsoft.Xna.Framework;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.Chat;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Ledger
{
	// Raids: one director, server-side. Composition, entry arc, and
	// timing adapt from the ThreatLedger, capped and telegraphed the
	// night before they bite. No griefing, ever: this system never
	// touches a tile. Raids threaten players and town NPCs, not
	// storage, wiring, or builds.
	public class RaidSystem : ModSystem
	{
		private int tickTimer;
		private int lastRaidDay = -100;
		private int telegraphedDay = -100;
		private Faction? scheduledFaction;
		private EntryArc scheduledArc;

		// References, not indices: NPC slots get reused after death,
		// and an index-based leader check reads a fresh spawn as the
		// leader still being alive.
		private readonly List<NPC> squad = new List<NPC>();
		private NPC leaderNpc;
		private Faction activeFaction;
		private Vector2 anchor;
		private int squadSpawned;
		private int squadKilled;
		private int wavesLeft;
		private int waveTimer;
		private bool raidActive;
		private bool retreating;
		private bool leaderEscapedPending;
		private bool wasDayTime = true;
		private bool boughtOff;
		private int raidStartTick;
		private int forceEndTick;
		private bool forcedRetreat;
		private double lastTime;
		// Snapshots taken at StartRaid (#48): waves spend from this
		// budget along this arc, and payout reads this mark. Nothing
		// recomputed mid-raid can overshoot the budget, change the
		// telegraphed arc, or toggle a mark on at the last second.
		private int raidBudgetRemaining;
		private EntryArc raidArc;
		private bool markedAtStart;
		// A faction this scared does not raid, whatever the grudge.
		private const float FearVeto = 70f;

		// Authoritative raid lifecycle for observer systems. Polling
		// for zero raid NPCs false-fires in wave gaps and buy-off
		// despawn windows; raid id + active flag do not.
		public static bool IsRaidActive { get; private set; }
		public static int RaidId { get; private set; }
		public static int LastSpawned { get; private set; }
		public static int LastKilled { get; private set; }
		public static bool LastBoughtOff { get; private set; }
		// Challenge-mark snapshot for the current/last raid, taken at
		// StartRaid from marked players actually near town (#48).
		public static bool RaidChallengeMarked { get; private set; }
		// Shared night ownership with probes (issue #35).
		public static bool ScheduledTonight { get; private set; }
		// Night number (DirectorSystem.NightCount scale) of the
		// last raid: lastRaidDay is a DayCount, raid night = day+1.
		public static int LastRaidNight { get; private set; }

		private static readonly string[] LeaderNames = {
			"Ghorza", "Marn", "Skell", "Vess", "Torga", "Hask",
			"Rill", "Odma", "Fenwick", "Sarka", "Bramm", "Ysolde"
		};

		// Vanilla seed pools by faction and role. The classifier chunk
		// generalises this to modded enemies; until then raids use
		// enemies we understand, ambient modded enemies are left alone.
		private static readonly Dictionary<Faction, (short[] melee, short[] ranged, short[] flyer)> Pools =
			new Dictionary<Faction, (short[], short[], short[])>
		{
			[Faction.Wilds] = (
				new[] { NPCID.Zombie, NPCID.Skeleton, NPCID.GoblinPeon, NPCID.GoblinWarrior },
				new[] { NPCID.SkeletonArcher, NPCID.GoblinArcher },
				new[] { NPCID.DemonEye, NPCID.CaveBat }),
			[Faction.Corruption] = (
				new[] { NPCID.CorruptSlime, NPCID.Slimer },
				new[] { NPCID.Corruptor },
				new[] { NPCID.EaterofSouls }),
			[Faction.Crimson] = (
				new[] { NPCID.FaceMonster, NPCID.BloodCrawler, NPCID.Crimslime },
				new[] { NPCID.BloodJelly },
				new[] { NPCID.Crimera }),
			[Faction.Jungle] = (
				new[] { NPCID.ManEater, NPCID.Derpling },
				new[] { NPCID.Hornet },
				new[] { NPCID.JungleBat, NPCID.Hornet }),
			[Faction.Snow] = (
				new[] { NPCID.IceSlime, NPCID.SnowFlinx, NPCID.UndeadViking },
				new[] { NPCID.SpikedIceSlime },
				new[] { NPCID.IceBat }),
			[Faction.Desert] = (
				new[] { NPCID.SandSlime, NPCID.Antlion },
				new[] { NPCID.Antlion },
				new[] { NPCID.Vulture }),
			[Faction.Ocean] = (
				new[] { NPCID.Crab },
				new[] { NPCID.Squid },
				new[] { NPCID.Shark }),
			[Faction.Underworld] = (
				new[] { NPCID.LavaSlime },
				new[] { NPCID.FireImp },
				new[] { NPCID.Hellbat, NPCID.Demon }),
			[Faction.Hallow] = (
				new[] { NPCID.Unicorn, NPCID.IlluminantSlime },
				new[] { NPCID.Gastropod },
				new[] { NPCID.Pixie, NPCID.IlluminantBat }),
			[Faction.Dungeon] = (
				new[] { NPCID.AngryBones, NPCID.DungeonSlime },
				new[] { NPCID.DarkCaster },
				new[] { NPCID.CursedSkull })
		};

		// Transient raid state must not leak between worlds: a raid
		// or forecast from world A is meaningless in world B, and a
		// stale lastRaidDay against B's younger DayCount would
		// suppress raids there for days.
		public override void ClearWorld()
		{
			ResetTransient();
			lastRaidDay = -100;
			ResetLastRaidRecord();
		}

		public override void OnWorldUnload()
		{
			ResetTransient();
			lastRaidDay = -100;
			ResetLastRaidRecord();
		}

		// The per-world "last raid" record restored by LoadWorldData.
		// Cleared with the world so world A's record can never leak
		// into world B (ClearWorld runs before LoadWorldData).
		private static void ResetLastRaidRecord()
		{
			RaidId = 0;
			LastRaidNight = 0;
			LastSpawned = 0;
			LastKilled = 0;
			LastBoughtOff = false;
			RaidChallengeMarked = false;
		}

		private void ResetTransient()
		{
			tickTimer = 0;
			telegraphedDay = -100;
			scheduledFaction = null;
			squad.Clear();
			leaderNpc = null;
			anchor = Vector2.Zero;
			squadSpawned = 0;
			squadKilled = 0;
			wavesLeft = 0;
			waveTimer = 0;
			raidActive = false;
			retreating = false;
			leaderEscapedPending = false;
			boughtOff = false;
			forcedRetreat = false;
			forceEndTick = 0;
			raidBudgetRemaining = 0;
			markedAtStart = false;
			RaidChallengeMarked = false;
			IsRaidActive = false;
			ScheduledTonight = false;
		}

		// LoadWorldData has already restored the ledger by now, so
		// the global cooldown resumes from this world's own history:
		// the most recent faction raid day. Reloading a world during
		// cooldown keeps the cooldown; a fresh world starts clear.
		public override void OnWorldLoad()
		{
			ResetTransient();
			lastRaidDay = -100;
			ThreatLedger ledger = ThreatLedger.Instance;
			if (ledger?.Factions != null)
			{
				foreach (FactionMemory mem in ledger.Factions.Values)
					lastRaidDay = Math.Max(lastRaidDay, mem.LastRaidDay);
			}
			// The saved record (LoadWorldData, which runs first) wins
			// when it is newer; the ledger derivation above is the
			// fallback for saves written before it existed.
			LastRaidNight = Math.Max(LastRaidNight,
				lastRaidDay >= 0 ? lastRaidDay + 1 : 0);
			wasDayTime = Main.dayTime;
			lastTime = Main.time;
		}

		// Per-world persistence of the last-raid record, following
		// DirectorSystem's SaveWorldData/LoadWorldData pattern.
		// IsRaidActive and ScheduledTonight are deliberately NOT
		// saved: the squad and the dusk schedule do not survive a
		// reload, so restoring either flag would resurrect a raid
		// with no squad or a stale schedule for a night that has
		// already passed. Both start false via ResetTransient.
		// No NetSend/NetReceive either: every non-test reader of
		// these statics (DefenceSystem, Fun, DirectorSystem, Sauce)
		// returns early on MultiplayerClient, and no UI reads them,
		// so there is no client-side consumer to sync to.
		public override void SaveWorldData(TagCompound tag)
		{
			tag["raidId"] = RaidId;
			tag["lastRaidNight"] = LastRaidNight;
			tag["raidLastSpawned"] = LastSpawned;
			tag["raidLastKilled"] = LastKilled;
			tag["raidLastBoughtOff"] = LastBoughtOff;
			tag["raidChallengeMarked"] = RaidChallengeMarked;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			RaidId = Math.Max(0, tag.GetInt("raidId"));
			LastRaidNight = Math.Max(0, tag.GetInt("lastRaidNight"));
			LastSpawned = Math.Max(0, tag.GetInt("raidLastSpawned"));
			LastKilled = Math.Max(0, tag.GetInt("raidLastKilled"));
			LastBoughtOff = tag.GetBool("raidLastBoughtOff");
			RaidChallengeMarked = tag.GetBool("raidChallengeMarked");
		}

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (++tickTimer < 30)
				return;
			tickTimer = 0;
			// Probe samples are per poll (one per 30 ticks), not
			// per tick: the gate above is the system's real
			// cadence, and timing the 29 gated-out calls would
			// bury the poll cost in gate checks (#69).
			using (PerfProbe.Start(PerfProbe.Path.RaidSystem))
				PostUpdateWorldPolled();
		}

		private void PostUpdateWorldPolled()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			ThreatLedger ledger = ThreatLedger.Instance;
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm)
			{
				// A schedule made before Calm must not launch stale
				// when the level is raised again later. An active
				// raid still updates and ends: Calm must not freeze
				// a squad (and its barricades) forever (issue #36).
				scheduledFaction = null;
				ScheduledTonight = false;
				wasDayTime = Main.dayTime;
				lastTime = Main.time;
				if (raidActive)
				{
					// CalmEndsActiveRaid: Calm is a real off path
					// for a raid already running, not just for
					// the next schedule. Wind down through the
					// dawn forced-retreat path -- waves stop,
					// survivors pull back, 20s later they
					// despawn and EndRaid settles the ledger
					// exactly as a dawn ending does. Toggle
					// off keeps the old behaviour whole: the
					// raid finishes on its own terms.
					if (config != null && ShouldWindDownOnCalm(
							calm: true,
							calmEndsActiveRaid: config.CalmEndsActiveRaid,
							raidActive, forcedRetreat))
						BeginForcedRetreat("RaidCalmRetreat");
					UpdateRaid(ledger);
				}
				return;
			}

			// Dawn, or a time jump that wrapped a whole phase: any
			// unlaunched schedule is stale (its night is over, or
			// was skipped entirely). Truce gifts are
			// TributeBeaconSystem's dawn path.
			bool wrapped = Main.dayTime == wasDayTime
				&& Main.time < lastTime - 1000;
			if ((Main.dayTime && !wasDayTime) || wrapped)
			{
				scheduledFaction = null;
				ScheduledTonight = false;
			}
			wasDayTime = Main.dayTime;
			lastTime = Main.time;

			// Late afternoon: decide tonight, telegraph it plainly.
			// One night, one owner: blood moons, eclipses,
			// invasions, and bosses already own their nights.
			// A null decision is NOT one-shot (#47): a boss active
			// at 47000 that dies by dusk, or attention crossing
			// the gate late, re-decides on the next poll. Only an
			// actual schedule consumes the day's telegraph, so the
			// line is never announced twice. DecideTonight's score
			// is deterministic per day+faction, so retrying cannot
			// re-roll its way past the fear veto.
			if (config.RaidsEnabled && Main.dayTime && Main.time > 47000
				&& !scheduledFaction.HasValue
				&& telegraphedDay != ledger.DayCount)
			{
				scheduledFaction = DecideTonight(config, ledger);
				ScheduledTonight = scheduledFaction.HasValue;
				if (scheduledFaction.HasValue)
				{
					telegraphedDay = ledger.DayCount;
					scheduledArc = ledger.PreferredArc(scheduledFaction.Value);
					Announce(TelegraphLine(scheduledFaction.Value, scheduledArc, ledger));
				}
			}

			// Nightfall: the scheduled raid arrives, or the schedule
			// dies. The telegraph is revalidated whole (#47), not
			// just the event/gap checks: town gone, faction at
			// truce or over the fear veto, attention collapsed, a
			// probe owning the night, nobody present. Cancel
			// without consuming cooldown (lastRaidDay is only set
			// in StartRaid) and without rewards. The launch window
			// runs to mid-night so a time jump into the evening
			// does not silently eat a telegraphed raid; dawn/wrap
			// clearing above is what stops a night-late launch.
			if (config.RaidsEnabled && scheduledFaction.HasValue && !Main.dayTime)
			{
				if (Main.time >= 16200 || raidActive
					|| !ValidateScheduled(config, ledger, scheduledFaction.Value))
					scheduledFaction = null;
				else
				{
					StartRaid(config, ledger, scheduledFaction.Value, scheduledArc);
					scheduledFaction = null;
				}
				ScheduledTonight = false;
			}

			if (raidActive)
				UpdateRaid(ledger);
		}

		private static int MinGap(MoonlitNeighborsServerConfig config) => config.Level switch {
			MoonlitNeighborsLevel.Stirring => 4,
			MoonlitNeighborsLevel.Frenzy => 3,
			_ => 2
		};

		private Faction? DecideTonight(MoonlitNeighborsServerConfig config, ThreatLedger ledger)
		{
			if (!GlobalRaidGate(config, ledger, attentionScale: 1f))
				return null;

			// The faction with the biggest grudge against anyone present
			// comes calling. Era gates who is organised enough to raid.
			Faction? best = null;
			float bestScore = 0f;
			foreach (Faction faction in Enum.GetValues(typeof(Faction)))
			{
				if (!FactionCanRaid(config, ledger, faction, out float score))
					continue;
				if (score > bestScore)
				{
					bestScore = score;
					best = faction;
				}
			}
			return best;
		}

		// Launch-time revalidation of a telegraphed schedule (#47).
		// Same gates as the decision, with attention hysteresis so a
		// fractional decay dip between telegraph and nightfall does
		// not silently eat a raid the player was warned about.
		private bool ValidateScheduled(MoonlitNeighborsServerConfig config,
			ThreatLedger ledger, Faction faction)
		{
			return GlobalRaidGate(config, ledger, attentionScale: 0.85f)
				&& FactionCanRaid(config, ledger, faction, out float score)
				&& score > 0f;
		}

		private bool GlobalRaidGate(MoonlitNeighborsServerConfig config,
			ThreatLedger ledger, float attentionScale)
		{
			if (NightExcluded())
				return false;

			// No town, no raid (#48): probes already gate on a housed
			// town, raids used to hit world spawn in the early game
			// before anyone had moved in.
			global::MoonlitNeighbors.Common.Systems.TownAnchor.Refresh();
			if (!global::MoonlitNeighbors.Common.Systems.TownAnchor.HasTown)
				return false;

			// Rest nights are guaranteed. Frequency scales with level,
			// never below one clear night between raids.
			if (ledger.DayCount - lastRaidDay < MinGap(config))
				return false;

			// Shared night ownership (issue #35): no raid the night
			// after a probe, and never pile onto a probe night.
			// Probe night N is followed by DayCount N at dawn, so
			// DayCount - LastProbeNight < 1 means last night.
			if (DirectorSystem.ProbeTonight || DirectorSystem.ProbePlannedTonight
				|| ledger.DayCount - DirectorSystem.LastProbeNight < 1)
				return false;

			// Attention gates raids on the simulated economy scale
			// (DirectorSystem, issue #34): probe 10/7/5, raid
			// 16/11/8, so scouts precede raids and a normal early
			// day actually gets there.
			float threshold = config.Level switch {
				MoonlitNeighborsLevel.Stirring => 16f,
				MoonlitNeighborsLevel.Frenzy => 11f,
				_ => 8f
			};
			return ledger.Attention >= threshold * attentionScale;
		}

		private bool FactionCanRaid(MoonlitNeighborsServerConfig config,
			ThreatLedger ledger, Faction faction, out float score)
		{
			score = 0f;
			if (!FactionAvailable(faction))
				return false;
			// No eligible recruits, no raid decision (#105): if every
			// type in this faction pool is set to Vanilla, SpawnWave
			// spawns nothing. Deciding anyway telegraphs a raid that
			// never arrives, then StartRaid spends the global and
			// per-faction cooldowns on an empty squad. Veto here so
			// neither the telegraph nor the cooldown is consumed, and
			// nightfall revalidation cancels the same way.
			if (!PoolHasEligible(faction) || RaidBudget(config, ledger, faction) <= 0)
				return false;
			FactionMemory mem = ledger.Of(faction);
			if (ledger.DayCount - mem.LastRaidDay < MinGap(config))
				return false;
			// Fear veto (#48): past this the faction is too scared to
			// come, whatever the grudge or the roll. Fear still
			// shrinks score and budget below the veto.
			if (mem.Fear >= FearVeto)
				return false;

			// Deterministic per day+faction (#47): re-deciding after
			// a null, or revalidating at nightfall, must reach the
			// same answer unless the inputs actually changed. A
			// fresh random roll per retry erodes every soft gate.
			uint hash = (uint)(ledger.DayCount + 100) * 2654435761u
				^ (uint)((int)faction + 1) * 40503u;
			hash ^= hash >> 13;
			float roll = (hash % 1500) / 100f; // 0..14.99
			score = 10f + roll - mem.Fear * 0.3f;

			bool everyoneAtTruce = true;
			bool anyonePresent = false;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				anyonePresent = true;
				var hp = player.GetModPlayer<MoonlitNeighborsPlayer>();
				score += mem.GrudgeFor(hp.PlayerKey) * hp.TargetWeight;
				if (!mem.IsAtTruce(hp.PlayerKey))
					everyoneAtTruce = false;
			}
			if (!anyonePresent)
				return false;
			if (everyoneAtTruce)
			{
				MaybeLeaveGift(faction);
				return false;
			}
			return true;
		}

		private static bool FactionAvailable(Faction faction)
		{
			Era era = ThreatLedger.CurrentEra();
			switch (faction)
			{
				case Faction.Hallow:
				case Faction.Underworld:
					return Main.hardMode;
				case Faction.Dungeon:
					return NPC.downedBoss3;
				case Faction.Corruption:
					return WorldGen.crimson == false;
				case Faction.Crimson:
					return WorldGen.crimson;
				default:
					return era >= Era.PreBoss;
			}
		}

		// One night, one owner. Shared by dusk scheduling and
		// nightfall launch so the two can never disagree.
		private static bool NightExcluded()
		{
			return Main.bloodMoon || Main.eclipse
				|| Main.invasionType > 0 || AnyBossActive();
		}

		private static bool AnyBossActive()
		{
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active && npc.boss)
					return true;
			}
			return false;
		}

		// Town anchor: the largest housed cluster, via TownAnchor
		// (#46). This used to average every home in the world, so a
		// two-town world raided the empty midpoint. Home tiles, not
		// current positions: sky-base NPCs fall, underground NPCs
		// wander, the town is where they live. No town: world spawn.
		public static Vector2 TownAnchor()
		{
			global::MoonlitNeighbors.Common.Systems.TownAnchor.Refresh();
			return global::MoonlitNeighbors.Common.Systems.TownAnchor.AnchorWorld;
		}

		// Era-capped budget in composition points. Capability and
		// per-player weights shift it inside the band; fear shrinks it.
		private int RaidBudget(MoonlitNeighborsServerConfig config, ThreatLedger ledger, Faction faction)
		{
			// Zero explicitly disables new raids; positive budgets retain the minimum.
			if (Features.Presets.Current.RaidBudgetMultiplier <= 0f)
				return 0;
			int eraBase = ThreatLedger.CurrentEra() switch {
				Era.PreBoss => 8,
				Era.Probing => 14,
				Era.Hardmode => 24,
				Era.PostPlantera => 34,
				_ => 44
			};
			float levelMult = config.Level switch {
				MoonlitNeighborsLevel.Stirring => 0.8f,
				MoonlitNeighborsLevel.Frenzy => 1.15f,
				_ => 1.4f
			};

			float playerShare = 0f;
			float capability = 0f;
			int present = 0;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				var hp = player.GetModPlayer<MoonlitNeighborsPlayer>();
				playerShare += hp.TargetWeight;
				capability += hp.Capability;
				present++;
			}
			if (present == 0)
				return 0;
			capability /= present;
			// Extra players add share, with diminishing returns, and a
			// low-pressure player adds almost nothing. That is the point.
			float shareMult = 0.6f + 0.4f * (float)Math.Sqrt(Math.Max(0.1f, playerShare));

			FactionMemory mem = ledger.Of(faction);
			float fearMult = 1f - Math.Min(0.4f, mem.Fear / 250f);

			int budget = (int)(eraBase * levelMult * shareMult * capability * fearMult * Features.DefenceSystem.BudgetMultiplier * Features.Presets.Current.RaidBudgetMultiplier);
			return Math.Clamp(budget, 4, 90);
		}

		// True when at least one type in the faction pool is not
		// released to Vanilla (#105). Internal so the release fixtures
		// can prove the empty-pool veto without a live raid.
		internal static bool PoolHasEligible(Faction faction)
		{
			var pool = EligiblePool(faction);
			return pool.melee.Length > 0 || pool.ranged.Length > 0
				|| pool.flyer.Length > 0;
		}

		private void StartRaid(MoonlitNeighborsServerConfig config, ThreatLedger ledger, Faction faction, EntryArc arc)
		{
			// Re-check at launch (#105): a policy change between the
			// dusk telegraph and nightfall can empty the pool. Bail
			// before RaidId, cooldowns, or any raid state is spent;
			// the caller clears the schedule either way.
			if (!PoolHasEligible(faction))
				return;
			int budget = RaidBudget(config, ledger, faction);
			if (budget <= 0)
				return;

			// Snapshot the stamps below so an empty first wave can
			// roll them back whole (#105): a raid nobody spawned
			// for is unstarted, however it emptied.
			int priorLastRaidDay = lastRaidDay;
			int priorFactionLastRaidDay = ledger.Of(faction).LastRaidDay;
			int priorRaidId = RaidId;
			int priorLastRaidNight = LastRaidNight;
			bool priorChallengeMarked = RaidChallengeMarked;
			anchor = TownAnchor();
			activeFaction = faction;
			raidArc = arc;
			raidBudgetRemaining = budget;
			// Mark snapshot (#48): marked players near town at raid
			// start only. Scanning anywhere at raid end let a mark
			// toggled on across the map in the last seconds pay out.
			markedAtStart = false;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player != null && player.active && !player.dead
					&& Vector2.Distance(player.Center, anchor) <= 150f * 16f
					&& player.GetModPlayer<MoonlitNeighborsPlayer>().ChallengeMark)
					markedAtStart = true;
			}
			RaidChallengeMarked = markedAtStart;
			squad.Clear();
			leaderNpc = null;
			squadSpawned = 0;
			squadKilled = 0;
			retreating = false;
			leaderEscapedPending = false;
			boughtOff = false;
			raidActive = true;
			IsRaidActive = true;
			RaidId++;
			raidStartTick = (int)Main.GameUpdateCount;
			forcedRetreat = false;
			forceEndTick = 0;
			lastRaidDay = ledger.DayCount;
			LastRaidNight = ledger.DayCount + 1;
			ledger.Of(faction).LastRaidDay = ledger.DayCount;

			// Two or three waves, so the night has a shape instead of
			// one blob. Leader arrives with the first wave. Waves
			// spend from the snapshotted budget (#48): recomputing
			// RaidBudget per wave let a mid-raid capability/mark/
			// player change overshoot the raid that was telegraphed.
			wavesLeft = budget > 26 ? 3 : 2;
			waveTimer = 25; // ~12.5s before wave two, same as later waves
			SpawnWave(ledger, faction, raidArc, AllocateWave(), withLeader: true);
			wavesLeft--;
			// Empty first wave (#105): every spawn failed after the
			// eligibility check above (NPC cap full, say). That raid
			// never started, so roll the stamps back instead of
			// EndRaid: ending would spend 65% of attention and keep
			// the cooldowns, raid ID, and last-raid night for a squad
			// that never existed. No payout, leader mutation, or door
			// change either -- nothing spawned, and the active flag
			// never outlived this call for other systems to observe.
			if (squadSpawned == 0)
				AbortUnstartedRaid(ledger, faction, priorLastRaidDay,
					priorFactionLastRaidDay, priorRaidId, priorLastRaidNight,
					priorChallengeMarked);
		}

		// Roll an unstarted raid back to its pre-launch stamps
		// (#105). Deliberately not EndRaid: no attention spend, no
		// payout, no leader settlement, no last-raid record update.
		private void AbortUnstartedRaid(ThreatLedger ledger, Faction faction,
			int priorLastRaidDay, int priorFactionLastRaidDay, int priorRaidId,
			int priorLastRaidNight, bool priorChallengeMarked)
		{
			raidActive = false;
			IsRaidActive = false;
			wavesLeft = 0;
			waveTimer = 0;
			squad.Clear();
			leaderNpc = null;
			retreating = false;
			boughtOff = false;
			forcedRetreat = false;
			forceEndTick = 0;
			raidBudgetRemaining = 0;
			markedAtStart = false;
			RaidChallengeMarked = priorChallengeMarked;
			lastRaidDay = priorLastRaidDay;
			ledger.Of(faction).LastRaidDay = priorFactionLastRaidDay;
			RaidId = priorRaidId;
			LastRaidNight = priorLastRaidNight;
		}

		// This wave's share of the remaining snapshotted budget.
		// wavesLeft includes the wave being spawned.
		private int AllocateWave()
		{
			int points = raidBudgetRemaining / Math.Max(1, wavesLeft);
			points = Math.Clamp(points, 0, raidBudgetRemaining);
			raidBudgetRemaining -= points;
			return points;
		}

		// Recruitment filter (#75): pool types set to Vanilla are
		// removed once per policy revision, not per spawn. A
		// category that filters to empty contributes no weight;
		// if every category is empty the wave simply does not
		// spawn instead of falling back to a released type.
		private static int filteredRevision = -1;
		private static readonly Dictionary<Faction, (short[] melee, short[] ranged, short[] flyer)>
			FilteredPools = new Dictionary<Faction, (short[], short[], short[])>();

		private static short[] FilterPool(short[] source)
		{
			int n = 0;
			for (int i = 0; i < source.Length; i++)
				if (!AiPolicy.TypeSetToVanilla(source[i]))
					n++;
			if (n == source.Length)
				return source;
			var result = new short[n];
			int j = 0;
			for (int i = 0; i < source.Length; i++)
				if (!AiPolicy.TypeSetToVanilla(source[i]))
					result[j++] = source[i];
			return result;
		}

		private static (short[] melee, short[] ranged, short[] flyer) EligiblePool(Faction faction)
		{
			if (filteredRevision != AiPolicy.Revision)
			{
				filteredRevision = AiPolicy.Revision;
				FilteredPools.Clear();
				foreach (var kv in Pools)
					FilteredPools[kv.Key] = (FilterPool(kv.Value.melee),
						FilterPool(kv.Value.ranged), FilterPool(kv.Value.flyer));
			}
			if (!FilteredPools.TryGetValue(faction, out var pool))
				pool = FilteredPools[Faction.Wilds];
			return pool;
		}

		private void SpawnWave(ThreatLedger ledger, Faction faction, EntryArc arc, int points, bool withLeader)
		{
			var pool = EligiblePool(faction);
			if (pool.melee.Length == 0 && pool.ranged.Length == 0 &&
				pool.flyer.Length == 0)
				return; // every recruitable type is released: no wave
			var (meleeKnob, rangedKnob, flyerKnob) = ledger.CompositionKnobs(faction);

			// Base mix, shifted by the capped knobs. Melee 2pts,
			// ranged 3pts, flyer 3pts, leader 6pts.
			float meleeWeight = pool.melee.Length > 0 ? 0.5f * meleeKnob : 0f;
			float rangedWeight = pool.ranged.Length > 0 ? 0.3f * rangedKnob : 0f;
			float flyerWeight = pool.flyer.Length > 0 ? 0.2f * flyerKnob : 0f;
			// Sky town: ground squads fall to the surface and never
			// arrive. Factions are not stupid; they send wings.
			if (anchor.Y < Main.worldSurface * 16f - 60f * 16f)
				flyerWeight *= 4f;
			float totalWeight = meleeWeight + rangedWeight + flyerWeight;

			if (withLeader)
			{
				// Leader comes from the first non-empty category:
				// a filtered-out melee pool must not index blindly.
				short[] leaderPool = pool.melee.Length > 0 ? pool.melee
					: pool.ranged.Length > 0 ? pool.ranged : pool.flyer;
				int leaderType = leaderPool[Main.rand.Next(leaderPool.Length)];
				SpawnRaidNPC(ledger, faction, arc, leaderType, isLeader: true);
				points -= 6;
			}

			int guard = 0;
			while (points > 0 && guard++ < 60)
			{
				float roll = Main.rand.NextFloat() * totalWeight;
				int type;
				int cost;
				if (roll < meleeWeight) { type = pool.melee[Main.rand.Next(pool.melee.Length)]; cost = 2; }
				else if (roll < meleeWeight + rangedWeight) { type = pool.ranged[Main.rand.Next(pool.ranged.Length)]; cost = 3; }
				else { type = pool.flyer[Main.rand.Next(pool.flyer.Length)]; cost = 3; }
				if (cost > points && points < 3)
					break;
				SpawnRaidNPC(ledger, faction, arc, type, isLeader: false);
				points -= cost;
			}
		}

		private int SpawnRaidNPC(ThreatLedger ledger, Faction faction, EntryArc arc, int type, bool isLeader)
		{
			Vector2 pos = anchor + arc switch {
				EntryArc.West => new Vector2(-950f, -120f),
				EntryArc.East => new Vector2(950f, -120f),
				EntryArc.Above => new Vector2(Main.rand.Next(-300, 300), -750f),
				_ => new Vector2(Main.rand.Next(-300, 300), 750f)
			};
			pos.X += Main.rand.Next(-80, 80);
			pos.Y += Main.rand.Next(-60, 60);
			// Edge-of-world towns must not spawn squads off-map (#46).
			pos = FindOpenSpawn(
				global::MoonlitNeighbors.Common.Systems.TownAnchor.ClampToWorld(pos));

			int index = NPC.NewNPC(new EntitySource_SpawnNPC(), (int)pos.X, (int)pos.Y, type);
			if (index < 0 || index >= Main.maxNPCs)
				return -1;
			NPC npc = Main.npc[index];
			var raid = npc.GetGlobalNPC<RaidNPC>();
			raid.IsRaid = true;
			raid.IsLeader = isLeader;
			raid.Faction = faction;
			raid.Anchor = anchor;
			// Raid squads spawn far from town; vanilla despawn would
			// eat them before they arrive.
			npc.despawnEncouraged = false;
			npc.timeLeft = 60 * 60 * 10;
			squad.Add(npc);
			if (isLeader)
				leaderNpc = npc;
			squadSpawned++;

			if (isLeader)
				TagLeader(ledger, faction, npc);
			npc.netUpdate = true;
			return index;
		}

		// Underground towns and below-arcs spawn inside solid ground
		// otherwise, and a squad stuck in rock is not a raid. Scan
		// upward, then in widening rings, for open space.
		internal static Vector2 FindOpenSpawn(Vector2 pos)
		{
			pos = global::MoonlitNeighbors.Common.Systems.TownAnchor.ClampToWorld(pos);
			bool Solid(Vector2 p)
			{
				int x = (int)(p.X / 16f), y = (int)(p.Y / 16f);
				if (x < 1 || y < 1 || x >= Main.maxTilesX - 1 || y >= Main.maxTilesY - 1)
					return true;
				Tile t = Main.tile[x, y];
				return t != null && t.HasTile && Main.tileSolid[t.TileType];
			}
			if (!Solid(pos))
				return pos;
			for (int r = 1; r <= 40; r++)
			{
				for (int dx = -r; dx <= r; dx += Math.Max(1, r / 2))
				{
					var up = pos + new Vector2(dx * 16f, -r * 16f);
					if (!Solid(up)) return up;
					var side = pos + new Vector2(dx * 16f, 0f);
					if (!Solid(side)) return side;
				}
			}
			return pos;
		}

		// Nemesis-lite tagging: a returning name if the faction has one,
		// a fresh name if not. Slightly bigger, tougher, same damage.
		// The fantasy is recognition, not a stat wall.
		private void TagLeader(ThreatLedger ledger, Faction faction, NPC npc)
		{
			LeaderRecord leader = ledger.Of(faction).Leader;
			if (!leader.Alive || string.IsNullOrEmpty(leader.Name))
			{
				leader.Name = LeaderNames[Main.rand.Next(LeaderNames.Length)];
				leader.Scars = 0;
				leader.RaidsSurvived = 0;
				leader.Alive = true;
			}
			npc.GivenName = leader.Scars > 0
				? Loc.T("LeaderScarred", leader.Name)
				: leader.Name;
			npc.scale *= 1.15f;
			npc.lifeMax = (int)(npc.lifeMax * 1.5f);
			npc.life = npc.lifeMax;
			npc.knockBackResist = Math.Max(npc.knockBackResist, 0.5f);
			// Marked leader for morale (#51): a mauled leader
			// may break and run, which is how leaders survive
			// to hold the grudge below. Guarded inside.
			global::MoonlitNeighbors.Common.NPCs.MoraleGlobalNPC.MarkLeader(npc);

			if (!string.IsNullOrEmpty(leader.GrudgePlayerKey))
			{
				// GrudgePlayerKey is a stable GUID now (#43),
				// never print it raw. Resolve to the display
				// name of whoever is actually here; a legacy
				// name-keyed grudge from an old save still
				// reads as itself, and an absent player's
				// grudge gets no name at all.
				string display = DisplayNameForKey(leader.GrudgePlayerKey);
				Announce(display != null
					? Loc.M("LeaderBackRemembers", leader.Name, display)
					: Loc.M("LeaderBack", leader.Name));
			}
		}

		// PlayerKey -> current display name, or null when that
		// player is not here and the key is not a legacy name.
		internal static string DisplayNameForKey(string playerKey)
		{
			if (string.IsNullOrEmpty(playerKey))
				return null;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player != null && player.active &&
					player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey == playerKey)
					return player.name;
			}
			// Pre-#43 saves keyed standing by display name; that
			// string is a name, not an identity, and is safe to
			// show. A GUID with nobody home is not.
			return Guid.TryParseExact(playerKey, "N", out _)
				? null : playerKey;
		}

		// Pure gate for the Calm wind-down, fixture-provable
		// without a live world: every condition is required,
		// and an already-forced retreat never re-triggers
		// (its despawn deadline already stands).
		internal static bool ShouldWindDownOnCalm(bool calm,
			bool calmEndsActiveRaid, bool raidActive,
			bool forcedRetreat) =>
			calm && calmEndsActiveRaid && raidActive
			&& !forcedRetreat;

		// The one forced-retreat path, shared by the dawn /
		// hard-deadline ending and the Calm wind-down: waves
		// die, the squad pulls back, and UpdateRaid despawns
		// survivors and ends the raid 20s later.
		private void BeginForcedRetreat(string announceKey)
		{
			forcedRetreat = true;
			retreating = true;
			wavesLeft = 0;
			forceEndTick = (int)Main.GameUpdateCount + 60 * 20;
			foreach (NPC npc in squad)
			{
				if (npc != null && npc.active && npc.GetGlobalNPC<RaidNPC>().IsRaid)
					npc.GetGlobalNPC<RaidNPC>().Retreating = true;
			}
			Announce(Loc.M(announceKey));
		}

		private void UpdateRaid(ThreatLedger ledger)
		{
			int now = (int)Main.GameUpdateCount;
			// Hard deadline (issue #36): dawn or 4 minutes, whichever
			// first, forces retreat; 20s later survivors despawn
			// and the raid ends. A stuck small squad must never
			// block raids, barricade restore, or the night forever.
			if (!forcedRetreat && (Main.dayTime
				|| now - raidStartTick > 60 * 60 * 4))
				BeginForcedRetreat("RaidDawnRetreat");
			if (forcedRetreat && now >= forceEndTick)
			{
				foreach (NPC npc in squad)
				{
					if (npc != null && npc.active && npc.GetGlobalNPC<RaidNPC>().IsRaid)
					{
						if (npc == leaderNpc)
							NoteLeaderEscaped();
						npc.active = false;
					}
				}
				EndRaid(ledger);
				return;
			}

			int alive = 0;
			bool leaderAlive = false;
			foreach (NPC npc in squad)
			{
				if (npc != null && npc.active && npc.life > 0
					&& npc.GetGlobalNPC<RaidNPC>().IsRaid)
				{
					alive++;
					if (npc == leaderNpc)
						leaderAlive = true;
				}
			}

			// Morale resolves BEFORE a due wave dispatches (#62):
			// killing the leader (or mauling the squad past the
			// threshold) on the reinforcement tick must stop the
			// next wave, not reward the kill with a fresh squad.
			// Leader dead or squad mauled, the rest break and run.
			// Fleeing is information: the fight is won, and what
			// escapes carries the memory home.
			// No minimum squad size: a 2-3 NPC squad whose leader
			// dies must still break (issue #36).
			if (!retreating && squadSpawned > 0
				&& (!leaderAlive || alive <= squadSpawned * 0.35f))
			{
				retreating = true;
				wavesLeft = 0; // queued waves die with the break
				foreach (NPC npc in squad)
				{
					if (npc != null && npc.active && npc.GetGlobalNPC<RaidNPC>().IsRaid)
						npc.GetGlobalNPC<RaidNPC>().Retreating = true;
				}
				Announce(Loc.M("RaidBreakingOff"));
			}
			else if (!retreating && wavesLeft > 0 && --waveTimer <= 0)
			{
				waveTimer = 25; // UpdateRaid runs every 30 ticks: ~12.5s between waves
				// Snapshotted budget and arc (#48): the telegraph
				// named a direction and a size; later waves honour
				// both instead of re-rolling either.
				SpawnWave(ledger, activeFaction, raidArc,
					AllocateWave(), withLeader: false);
				wavesLeft--;
				return;
			}

			if (alive == 0 && wavesLeft <= 0)
				EndRaid(ledger);
		}

		private void EndRaid(ThreatLedger ledger)
		{
			raidActive = false;
			IsRaidActive = false;
			LastSpawned = squadSpawned;
			LastKilled = squadKilled;
			LastBoughtOff = boughtOff;
			FactionMemory mem = ledger.Of(activeFaction);
			// Escape is recorded explicitly at retreat despawn
			// (NoteLeaderEscaped) because EndRaid only runs once
			// no squad member is live, by which time an escaped
			// leader is long inactive. Consumed exactly once.
			bool leaderEscaped = leaderEscapedPending
				|| (leaderNpc != null && leaderNpc.active
					&& leaderNpc.GetGlobalNPC<RaidNPC>().IsLeader);
			leaderEscapedPending = false;

			if (leaderEscaped)
			{
				// The leader lives, scarred, holding a grudge against
				// whoever mauled the squad hardest.
				mem.Leader.Alive = true;
				mem.Leader.Scars++;
				mem.Leader.RaidsSurvived++;
				string worst = null;
				float worstGrudge = 0f;
				foreach (var pair in mem.Grudge)
				{
					if (!string.IsNullOrEmpty(pair.Key) && pair.Value > worstGrudge)
					{
						worstGrudge = pair.Value;
						worst = pair.Key;
					}
				}
				if (worst != null)
					mem.Leader.GrudgePlayerKey = worst;
				if (leaderNpc != null)
					leaderNpc.active = false;
			}

			// A defended town pays out. Raids are a loop, not a tax.
			// Bought-off raids pay nothing here (#48): the tribute
			// already bought the ending, and Fun/Defence already
			// skip their parts. Exact copper in mixed denominations,
			// not gold-floored: 2700 copper used to round up to a
			// full gold coin. Mark is the StartRaid snapshot.
			if (!boughtOff && squadKilled >= Math.Max(2, squadSpawned / 2))
			{
				int coins = 2000 + squadKilled * 350;
				if (markedAtStart)
					coins = (int)(coins * 1.5f);
				DropCoinsExact(anchor, ProbeRaidLayer.RewardCopper(
					ProbeRaidLayer.Enabled, coins));
				Announce(Loc.M("RaidTownHeld"));
			}

			// Raid spends attention proportionally (simulated
			// economy, issue #34): a flat -6 left a hot world hot
			// enough to re-fire at the next eligible night.
			ledger.AddAttention(-DirectorSystem.Attention * 0.65f);
			TownLifeSystem.ClearAlert();
			ThreatCache.ClearExternalThreat();
			squad.Clear();
			leaderNpc = null;
		}

		private void MaybeLeaveGift(Faction faction)
		{
			// No gift here: TributeBeaconSystem's dawn gift is the
			// single truce-gift path. Two independent rolls stacked
			// into a near-guaranteed payout.
		}

		private LocMsg TelegraphLine(Faction faction, EntryArc arc, ThreatLedger ledger)
		{
			LocMsg who = faction switch {
				Faction.Wilds => Loc.M("FactionWilds"),
				Faction.Corruption => Loc.M("FactionCorruption"),
				Faction.Crimson => Loc.M("FactionCrimson"),
				Faction.Jungle => Loc.M("FactionJungle"),
				Faction.Snow => Loc.M("FactionSnow"),
				Faction.Desert => Loc.M("FactionDesert"),
				Faction.Ocean => Loc.M("FactionOcean"),
				Faction.Underworld => Loc.M("FactionUnderworld"),
				Faction.Hallow => Loc.M("FactionHallow"),
				_ => Loc.M("FactionDungeon")
			};
			LocMsg where = arc switch {
				EntryArc.West => Loc.M("ArcWest"),
				EntryArc.East => Loc.M("ArcEast"),
				EntryArc.Above => Loc.M("ArcAbove"),
				_ => Loc.M("ArcBelow")
			};
			bool plural = faction is Faction.Snow or Faction.Desert
				or Faction.Ocean or Faction.Underworld;
			LocMsg verb = Loc.M(plural ? "VerbAre" : "VerbIs");
			LocMsg line = Loc.M("Telegraph", who, verb, where);
			// Returning leader tell (#63): if this faction's named
			// survivor is alive and scarred, TagLeader will reuse
			// that exact leader, so name them in the dusk warning
			// before the first wave, not after combat starts.
			// Tentative wording: the schedule can still be
			// cancelled at nightfall, and a cancelled forecast
			// grants nothing. Same announce line, so Silent stays
			// silent and no extra chat message appears.
			LeaderRecord leader = ledger.Of(faction).Leader;
			if (leader.Alive && leader.Scars > 0
				&& !string.IsNullOrEmpty(leader.Name))
				line = Loc.Join(line, Loc.M("LeaderSighting", leader.Name));
			LocMsg? hint = ledger.AdaptationHint(faction);
			if (hint != null)
				line = Loc.Join(line, hint.Value);
			return line;
		}

		// Every raid line funnels through here, so the
		// rewards/narration layer switch silences raid
		// narration in one place; raid mechanics never read it.
		internal static void Announce(LocMsg line)
		{
			if (!ProbeRaidLayer.ShouldAnnounce(ProbeRaidLayer.Enabled))
				return;
			Announcer.Announce(line, new Color(255, 220, 160));
		}

		private static void DropCoinsExact(Vector2 pos, int copper)
		{
			int gold = copper / 10000;
			int silver = copper % 10000 / 100;
			int rest = copper % 100;
			if (gold > 0)
				Item.NewItem(new EntitySource_Misc("MoonlitNeighborsRaidReward"),
					pos, ItemID.GoldCoin, gold);
			if (silver > 0)
				Item.NewItem(new EntitySource_Misc("MoonlitNeighborsRaidReward"),
					pos, ItemID.SilverCoin, silver);
			if (rest > 0)
				Item.NewItem(new EntitySource_Misc("MoonlitNeighborsRaidReward"),
					pos, ItemID.CopperCoin, rest);
		}

		internal void NoteBuyOff()
		{
			if (!raidActive || boughtOff)
				return;
			boughtOff = true;
			retreating = true;
			wavesLeft = 0;
			foreach (NPC npc in squad)
			{
				if (npc != null && npc.active && npc.GetGlobalNPC<RaidNPC>().IsRaid)
					npc.GetGlobalNPC<RaidNPC>().Retreating = true;
			}
		}

		internal void NoteSquadKill()
		{
			squadKilled++;
		}

		internal void NoteLeaderEscaped()
		{
			if (raidActive)
				leaderEscapedPending = true;
		}

		internal void NoteLeaderDied()
		{
			// Killed during retreat: no survival credit, even if
			// an escape was somehow already recorded.
			leaderEscapedPending = false;
		}
	}

	public enum DoorChoiceSetting
	{
		Inherit,
		Prefer,
		Avoid
	}

	// Raid squad behaviour plus the kill bookkeeping that feeds the
	// ledger. Steer, don't drive: capped velocity bias in PostAI,
	// vanilla AI keeps the wheel, npc.ai[] is never written.
	public class RaidNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		public bool IsRaid;
		public bool IsLeader;
		public bool Retreating;
		public Faction Faction = Faction.Wilds;
		// Held siege door objective (#134). Only ever set while
		// the door-choice experiment is on and this type
		// resolves to Prefer; Inherit and Avoid never hold one,
		// so default behaviour is untouched. Cleared on raid
		// end, retreat, disable and slot reuse.
		private Features.DoorObjective doorObjective;
		private Vector2 doorApproach;
		private int doorTimer;
		private bool doorPhased;
		private int doorAttemptTicks;
		private int doorDoneCellX;
		private int doorDoneCellY;
		private int doorDoneRaidId;

		internal Vector2 Anchor;
		private int retreatTicks;
		private int stuckTicks;
		private string lastHitterKey;
		private DamageClass lastDamageClass;
		private int lastHitTick = -100000;
		private int lastHitDamage;
		private bool releaseSettled;
		private int lastEnvHitTick = -100000;
		private int retargetTimer;
		private bool retargetPhased;

		// Slot reuse must never inherit raid identity (issue #37).
		// SetDefaults runs on spawn/transform, OnSpawn on spawn;
		// marks are applied after NewNPC, so resetting here is safe.
		private void ResetState()
		{
			IsRaid = false;
			IsLeader = false;
			Retreating = false;
			Faction = Faction.Wilds;
			doorObjective = default;
			doorApproach = Vector2.Zero;
			doorTimer = 0;
			doorPhased = false;
			doorAttemptTicks = 0;
			doorDoneCellX = 0;
			doorDoneCellY = 0;
			doorDoneRaidId = 0;
			Anchor = Vector2.Zero;
			retreatTicks = 0;
			stuckTicks = 0;
			lastHitterKey = null;
			lastDamageClass = null;
			lastHitTick = -100000;
			lastHitDamage = 0;
			releaseSettled = false;
			lastEnvHitTick = -100000;
			retargetTimer = 0;
			retargetPhased = false;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		public override bool CheckActive(NPC npc)
		{
			if (!IsRaid || Retreating)
				return true;
			npc.despawnEncouraged = false;
			npc.timeLeft = 60 * 60 * 10;
			return false;
		}

		public override void PostAI(NPC npc)
		{
			if (!IsRaid || npc.boss || SteerGlobalNPC.IsYielded(npc))
				return;
			// Policy release mid-role (#75): this type was set to
			// Vanilla after the raid recruited it. Settle exactly
			// once through the existing bounded retreat path: no
			// kill credit, no escape report, no stuck wave. The
			// NPC keeps its HP and position; only the role ends.
			if (!releaseSettled && AiPolicy.TypeSetToVanilla(npc.type))
			{
				releaseSettled = true;
				Retreating = true;
			}
			// Stuck in solid ground (underground arcs): rescue to
			// open space instead of sitting in rock. A retreating
			// NPC must never be rescued toward town (#72): the
			// inward teleport below would move it halfway to its
			// Anchor, the exact direction it is fleeing from. While
			// retreating, skip the inward rescue; prefer ordinary
			// outward movement, then a bounded outward-only rescue,
			// then the existing retreat-timeout cleanup below.
			{
				int tx = (int)(npc.Center.X / 16f), ty = (int)(npc.Center.Y / 16f);
				bool solid = tx > 0 && ty > 0 && tx < Main.maxTilesX && ty < Main.maxTilesY
					&& Main.tile[tx, ty] != null && Main.tile[tx, ty].HasTile
					&& Main.tileSolid[Main.tile[tx, ty].TileType];
				if (Retreating)
				{
					if (solid && ++stuckTicks > 180)
					{
						stuckTicks = 0;
						TryOutwardRescue(npc);
					}
					else if (!solid)
						stuckTicks = 0;
				}
				else if (solid && ++stuckTicks > 180)
				{
					stuckTicks = 0;
					npc.Center = RaidSystem.FindOpenSpawn(
						Vector2.Lerp(npc.Center, Anchor, 0.5f));
					npc.velocity = Vector2.Zero;
					npc.netUpdate = true;
				}
				else if (!solid)
					stuckTicks = 0;
			}
			if (!Retreating)
			{
				npc.despawnEncouraged = false;
				if (npc.timeLeft < 60 * 60)
					npc.timeLeft = 60 * 60 * 10;
			}

			if (Retreating)
			{
				// Retreat withdraws the door objective on the
				// tick seen (#134); the door block below is
				// never reached while retreating, so without
				// this the held objective outlived the raid
				// role it belonged to.
				if (doorObjective.Active)
					Features.DoorChoice.Withdraw(
						ref doorObjective);
				retreatTicks++;
				Vector2 away = npc.Center - Anchor;
				if (away.LengthSquared() < 1f)
					away = new Vector2(npc.direction, -0.3f);
				away.Normalize();
				Vector2 desired = away * Math.Max(3f, npc.velocity.Length());
				npc.velocity = Vector2.Lerp(npc.velocity, desired, 0.08f);
				// Clean despawn once clear of town, or after a 20s
				// retreat. No chase across the map, and a stuck
				// survivor must not block EndRaid forever.
				if (Vector2.DistanceSquared(npc.Center, Anchor) > 1600f * 1600f
					|| retreatTicks > 60 * 20)
				{
					if (IsLeader)
						ModContent.GetInstance<RaidSystem>()?.NoteLeaderEscaped();
					npc.active = false;
				}
				return;
			}

			// Advance on the town when far out. Some vanilla types
			// (antlions, slimes) will happily sit where they spawned
			// forever; a raid that never arrives is not a raid.
			// Capped bias only, vanilla AI still drives in close.
			float distToAnchor = Vector2.Distance(npc.Center, Anchor);
			if (distToAnchor > 30f * 16f)
			{
				Vector2 toward = Anchor - npc.Center;
				toward.Normalize();
				Vector2 desired = toward * Math.Max(2.5f, npc.velocity.Length());
				npc.velocity = Vector2.Lerp(npc.velocity, desired, 0.05f);
			}

			// Siege door objective (#134): only under an explicit
			// Prefer does a barricaded door bend the advance.
			// Selection and revalidation run on a phased 30-tick
			// timer; withdrawal is not timed -- raid end, retreat
			// (above), turning the experiment off and a mid-raid
			// switch to Calm all clear the objective on the tick
			// they are seen. Steering
			// is the same capped bias as the anchor advance and
			// never touches a tile.
			if (!doorPhased)
			{
				doorPhased = true;
				doorTimer = npc.whoAmI % 30;
			}
			bool doorDue = ++doorTimer >= 30;
			if (doorDue)
				doorTimer = 0;
			if (doorObjective.Active || doorDue)
			{
				var doorConfig =
					ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				DoorChoiceSetting doorSetting = doorConfig == null
					? DoorChoiceSetting.Inherit
					: doorConfig.DoorChoiceFor(npc.type);
				if (Features.DoorChoice.MustWithdraw(
					doorSetting, RaidSystem.IsRaidActive,
					doorConfig != null && doorConfig.Level
						== MoonlitNeighborsLevel.Calm))
				{
					Features.DoorChoice.Withdraw(ref doorObjective);
				}
				else if (doorDue)
				{
					var defence =
						ModContent.GetInstance<Features.DefenceSystem>();
					if (defence == null)
					{
						Features.DoorChoice.Withdraw(
							ref doorObjective);
					}
					else if (doorObjective.Active
						&& !defence.DoorObjectiveStillValid(
							doorObjective, doorSetting))
					{
						// Removed, replaced, defence disabled
						// or raid changed: drop it whole.
						Features.DoorChoice.Withdraw(
							ref doorObjective);
					}
					if (defence != null && !doorObjective.Active
						&& defence.TryDoorApproach(npc,
							out Vector2 approach,
							out Features.DoorObjective picked)
						&& !(picked.RaidId == doorDoneRaidId
							&& picked.CellX == doorDoneCellX
							&& picked.CellY == doorDoneCellY))
					{
						doorObjective = picked;
						doorApproach = approach;
						doorAttemptTicks = 0;
					}
				}
			}
			if (doorObjective.Active)
			{
				float doorDist = Vector2.Distance(npc.Center,
					doorApproach);
				if (doorDist <= 32f)
				{
					// Reached the approach: objective done,
					// do not re-pin to the same door this raid.
					doorDoneCellX = doorObjective.CellX;
					doorDoneCellY = doorObjective.CellY;
					doorDoneRaidId = doorObjective.RaidId;
					Features.DoorChoice.Withdraw(ref doorObjective);
				}
				else
				{
					Vector2 towardDoor = doorApproach - npc.Center;
					towardDoor.Normalize();
					Vector2 desiredDoor = towardDoor
						* Math.Max(2.5f, npc.velocity.Length());
					npc.velocity = Vector2.Lerp(npc.velocity,
						desiredDoor, 0.05f);
					// Bounded retries: a door that stays
					// unreached through MaxAttempts approach
					// windows is dropped for this raid.
					if (++doorAttemptTicks >= 600)
					{
						doorAttemptTicks = 0;
						int cellX = doorObjective.CellX;
						int cellY = doorObjective.CellY;
						int raidId = doorObjective.RaidId;
						if (!Features.DoorChoice.NoteFailedAttempt(
								ref doorObjective))
						{
							doorDoneCellX = cellX;
							doorDoneCellY = cellY;
							doorDoneRaidId = raidId;
						}
					}
				}
			}

			// Target preference bends toward high-pressure and marked
			// players, away from grace and idle farmers. Re-rolled on a
			// timer, weighted, never a hard lock.
			// First roll is phased by slot (#70): a wave spawns on one
			// tick, and unphased timers made every raider re-roll on
			// the same tick forever. Seeding the timer from whoAmI
			// (the codebase's usual phase source) spreads first rolls
			// over ticks 1..120: never later than the old fixed 120,
			// so initial targeting is not delayed, and the 120-tick
			// period is unchanged afterwards.
			if (!retargetPhased)
			{
				retargetPhased = true;
				retargetTimer = npc.whoAmI % 120;
			}
			if (++retargetTimer >= 120)
			{
				retargetTimer = 0;
				int pick = PickTarget(npc);
				if (pick >= 0)
					npc.target = pick;
			}
		}

		// Outward-only stuck rescue for a retreating NPC (#72).
		// Searches a bounded set of points further from the Anchor
		// than the NPC already is, nearest first, and moves only to
		// a point whose whole hitbox is clear of solid tiles. Never
		// moves toward the Anchor, never changes terrain, and if no
		// outward point is clear the NPC stays put: the retreat
		// branch's timeout cleanup still despawns it (recording a
		// leader escape exactly once via NoteLeaderEscaped).
		private void TryOutwardRescue(NPC npc)
		{
			Vector2 away = npc.Center - Anchor;
			if (away.LengthSquared() < 1f)
				away = new Vector2(npc.direction, -0.3f);
			away.Normalize();
			Vector2 perp = new Vector2(-away.Y, away.X);
			float startDist = Vector2.Distance(npc.Center, Anchor);
			int[] laterals = { 0, -1, 1, -2, 2, -3, 3 };
			for (int step = 1; step <= 8; step++)
			{
				foreach (int lateral in laterals)
				{
					Vector2 candidate = npc.Center
						+ away * (step * 16f)
						+ perp * (lateral * 16f);
					if (Vector2.Distance(candidate, Anchor) <= startDist)
						continue;
					if (!HitboxClear(candidate, npc.width, npc.height))
						continue;
					npc.Center = candidate;
					npc.velocity = Vector2.Zero;
					npc.netUpdate = true;
					return;
				}
			}
		}

		// True when every tile overlapped by a hitbox of the given
		// size centred at the point is in-world and not solid.
		// FindOpenSpawn checks only the centre tile and can return
		// its blocked input; a rescue move needs the stronger check.
		private static bool HitboxClear(Vector2 center, int width, int height)
		{
			int x0 = (int)((center.X - width / 2f) / 16f);
			int x1 = (int)((center.X + width / 2f - 1f) / 16f);
			int y0 = (int)((center.Y - height / 2f) / 16f);
			int y1 = (int)((center.Y + height / 2f - 1f) / 16f);
			for (int x = x0; x <= x1; x++)
			{
				for (int y = y0; y <= y1; y++)
				{
					if (x < 1 || y < 1 || x >= Main.maxTilesX - 1 || y >= Main.maxTilesY - 1)
						return false;
					Tile t = Main.tile[x, y];
					if (t != null && t.HasTile && Main.tileSolid[t.TileType])
						return false;
				}
			}
			return true;
		}

		private int PickTarget(NPC npc)
		{
			float total = 0f;
			// Stack scratch, not a heap array (#70): this ran per
			// raider per re-roll, allocating float[Main.maxPlayers]
			// (1,020 payload bytes) every time. stackalloc is
			// uninitialised, so Clear is load-bearing: skipped
			// slots (inactive, dead, unperceived) are read as 0 by
			// the scan below exactly as the zero-filled array read.
			// Player order, weights, and the single RNG draw for a
			// nonempty roll are unchanged.
			Span<float> weights = stackalloc float[Main.maxPlayers];
			weights.Clear();
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				var hp = player.GetModPlayer<MoonlitNeighborsPlayer>();
				float weight = hp.TargetWeight;
				// A leader with a grudge prefers that player. Personal.
				if (IsLeader)
				{
					string grudge = ThreatLedger.Instance.Of(Faction).Leader.GrudgePlayerKey;
					if (!string.IsNullOrEmpty(grudge) && grudge == hp.PlayerKey)
						weight *= 2f;
				}
				// Distance still matters; they are not teleporting.
				float dist = Vector2.Distance(npc.Center, player.Center);
				// Mutual darkness: raid advance on the town is
				// director knowledge, but singling out a player
				// requires perceiving them. An unperceived
				// player gets no target weight; if nobody is
				// perceivable the squad keeps advancing on the
				// anchor instead of homing in the dark.
				PerceptionVerdict pv = Perception.Evaluate(npc, player);
				if (pv.State == PerceptionState.Unperceived ||
					pv.State == PerceptionState.LostTrack)
					continue;
				weight *= 1200f / (1200f + dist);
				weights[i] = weight;
				total += weight;
			}
			if (total <= 0f)
				return -1;
			float roll = Main.rand.NextFloat() * total;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				roll -= weights[i];
				if (roll <= 0f && weights[i] > 0f)
					return i;
			}
			return -1;
		}

		public override void OnHitByItem(NPC npc, Player player, Item item, NPC.HitInfo hit, int damageDone)
		{
			// Stable PlayerKey, not display name (#43):
			// RecordKill keys grudge/truce by this string.
			lastHitterKey = player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			lastDamageClass = item.DamageType;
			lastHitTick = (int)Main.GameUpdateCount;
			lastHitDamage = damageDone;
		}

		public override void OnHitByProjectile(NPC npc, Projectile projectile, NPC.HitInfo hit, int damageDone)
		{
			// Traps record as environment (#47): dart/flame/spear
			// traps and boulders carry projectile.trap and usually
			// no player owner, so trap kills used to teach nothing
			// and adaptation never learned to avoid the trap line.
			// A player-built trap is still environment learning,
			// not a damage class and not a grudge.
			if (projectile.trap
				|| projectile.owner < 0 || projectile.owner >= Main.maxPlayers)
			{
				lastEnvHitTick = (int)Main.GameUpdateCount;
				return;
			}
			Player owner = Main.player[projectile.owner];
			if (owner != null)
			{
				lastHitterKey = owner.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
				lastDamageClass = projectile.DamageType;
				lastHitTick = (int)Main.GameUpdateCount;
				lastHitDamage = damageDone;
			}
		}

		public override void OnKill(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			ThreatLedger ledger = ThreatLedger.Instance;
			if (npc.boss)
			{
				// Boss kills are loud: the whole wilds hears about it.
				ledger.AddAttention(12f);
				return;
			}
			if (npc.friendly || npc.townNPC || npc.lifeMax <= 5)
				return;

			Faction faction = IsRaid ? Faction : Features.ModCallApi.FactionFor(npc);
			// Attribution expires: a tap minutes ago does not make a
			// lava death your kill. Fresh hit (~10s) or environmental.
			int now = (int)Main.GameUpdateCount;
			int sinceHit = now - lastHitTick;
			bool freshHit = lastHitterKey != null && sinceHit <= 600;
			bool freshEnv = now - lastEnvHitTick <= 600;
			// Tap + lava teaches environment, not melee (#47): a
			// small or stale hit followed by a lava death is the
			// moat doing the work. The tapper still earns grudge;
			// composition learns to send flyers, not fewer melee.
			bool tapThenLava = npc.lavaWet && freshHit
				&& (sinceHit > 120 || lastHitDamage < npc.lifeMax * 0.1f);

			if (freshEnv && (!freshHit || lastEnvHitTick >= lastHitTick))
			{
				// Trap/environment landed the last word.
				ledger.RecordKill(faction, null, null, environmental: true);
				ledger.AddAttention(0.15f);
			}
			else if (tapThenLava)
			{
				ledger.RecordKill(faction, lastHitterKey, lastDamageClass, environmental: true);
				ledger.AddAttention(IsRaid ? 0.4f : 0.15f);
			}
			else if (freshHit)
			{
				ledger.RecordKill(faction, lastHitterKey, lastDamageClass, environmental: false);
				ledger.AddAttention(IsRaid ? 0.4f : 0.15f);
			}
			else if (npc.lavaWet)
			{
				ledger.RecordKill(faction, null, null, environmental: true);
				ledger.AddAttention(0.15f);
			}

			if (IsRaid)
			{
				ModContent.GetInstance<RaidSystem>()?.NoteSquadKill();
				if (IsLeader)
				{
					FactionMemory mem = ledger.Of(faction);
					mem.Leader.Alive = false;
					mem.Fear = Math.Min(100f, mem.Fear + 25f);
					string name = string.IsNullOrEmpty(mem.Leader.Name) ? Loc.T("TheirLeader") : mem.Leader.Name;
					RaidSystem.Announce(name == Loc.T("TheirLeader") ? Loc.M("LeaderDead", Loc.M("TheirLeader")) : Loc.M("LeaderDead", name));
					mem.Leader.Name = "";
					mem.Leader.GrudgePlayerKey = "";
					mem.Leader.Scars = 0;
					ModContent.GetInstance<RaidSystem>()?.NoteLeaderDied();
				}
			}
		}
	}
}
