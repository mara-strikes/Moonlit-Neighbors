using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Chat;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Features
{
	// Fun pass. Observer-only: this file edits no other system, it
	// watches raid/probe state through public hooks and adds the
	// moments around them. Payout top-up, leader recognition, dawn
	// aftermath, scout interception, first-probe teaching.
	//
	// Voice: restrained vanilla register, proper sentences, dry.
	// One line at a time, never a speech. Silent chattiness in
	// singleplayer suppresses every line here.
	public class FunSystem : ModSystem
	{
		private int tickTimer;
		private bool wasDaytime = true;

		// Raid observation. References, not indices: NPC slots reuse.
		private readonly HashSet<NPC> seenRaid = new HashSet<NPC>();
		private int seenRaidId;
		private int scoutRewardDay = -100;
		private int raidSpawned;
		private int raidKilled;
		private Faction raidFaction = Faction.Wilds;
		private string leaderName = "";
		private bool leaderDiedThisRaid;
		private NPC announcedLeader;
		// Payout inputs snapshotted when the raid is first seen
		// (#48): era/level/defence/mark read at raid end could be
		// toggled or built up in the last seconds for a bigger
		// payout. The mark itself is RaidSystem's StartRaid
		// snapshot (near town, at start), copied here so a later
		// raid cannot overwrite it before this payout reads it.
		private float payoutEraMult = 1f;
		private float payoutLevelMult = 1f;
		private float payoutDefenceMult = 1f;
		private bool payoutMarked;

		// Night memory for the dawn moment.
		private bool troubleLastNight;
		private bool leaderDiedLastNight;
		private string deadLeaderName = "";

		// First-probe teaching, once per world.
		private bool taughtFirstProbe;
		private bool taughtFirstOutcome;
		private bool probeWasTonight;

		public override void ClearWorld()
		{
			seenRaid.Clear();
			seenRaidId = 0;
			scoutRewardDay = -100;
			raidSpawned = 0;
			raidKilled = 0;
			leaderName = "";
			leaderDiedThisRaid = false;
			announcedLeader = null;
			payoutEraMult = 1f;
			payoutLevelMult = 1f;
			payoutDefenceMult = 1f;
			payoutMarked = false;
			troubleLastNight = false;
			leaderDiedLastNight = false;
			deadLeaderName = "";
			taughtFirstProbe = false;
			taughtFirstOutcome = false;
			probeWasTonight = false;
			wasDaytime = true;
		}

		public override void OnWorldLoad() => wasDaytime = Main.dayTime;

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;

			// Dawn transition: the aftermath moment, once.
			if (!wasDaytime && Main.dayTime)
				OnDawn();
			wasDaytime = Main.dayTime;

			if (++tickTimer < 30)
				return;
			tickTimer = 0;

			ObserveProbe();
			ObserveRaid();
		}

		// ---- first probe teaching -----------------------------------
		// The first scout teaches the loop by existing. One plain line
		// when it shows up, one when the outcome lands. After that the
		// player knows, and we shut up about it forever.

		private void ObserveProbe()
		{
			bool probeTonight = DirectorSystem.ProbeTonight && !Main.dayTime;
			if (probeTonight && !probeWasTonight)
			{
				troubleLastNight = true;
				// Layer off: do not consume the once-per-world
				// teaching line silently; it is still owed if
				// the layer is turned back on.
				if (!taughtFirstProbe && ProbeRaidLayer.Enabled)
				{
					taughtFirstProbe = true;
					Announce(Loc.M("ScoutTeaching"));
				}
			}
			probeWasTonight = probeTonight;
		}

		// Called by ProbeSystem when the marked scout itself dies
		// (#60: identity, not type heuristic, so hardmode Pirate
		// Deckhand scouts count and ambient goblins do not).
		// Interception is real counterplay: the raid it
		// was feeding gets weaker, and the town pays a little coin.
		internal void OnScoutIntercepted(NPC npc, Faction faction)
		{
			// Once per night: interception is counterplay, not a farm.
			int today = ThreatLedger.Instance.DayCount;
			if (scoutRewardDay == today)
				return;
			scoutRewardDay = today;
			ThreatLedger ledger = ThreatLedger.Instance;
			// One attention economy now; a single deduction.
			ledger.AddAttention(-4f);
			FactionMemory mem = ledger.Of(faction);
			mem.Fear = Math.Min(100f, mem.Fear + 8f);

			// Small coin, era-scaled. A scout's pockets, not a vault.
			int copper = ThreatLedger.CurrentEra() switch {
				Era.PreBoss => 2500,
				Era.Probing => 4000,
				Era.Hardmode => 8000,
				Era.PostPlantera => 12000,
				_ => 16000
			};
			// Counterplay above (attention/fear) is mechanics
			// and stays; the coin and the line are the layer.
			DropCoins(npc.Center,
				ProbeRaidLayer.RewardCopper(ProbeRaidLayer.Enabled, copper),
				"MoonlitNeighborsScoutReward");

			if (!taughtFirstOutcome && ProbeRaidLayer.Enabled)
			{
				taughtFirstOutcome = true;
				Announce(Loc.M("ScoutDownFirst"));
			}
			else
			{
				Announce(Pick(new[] {
					Loc.M("ScoutDown1"),
					Loc.M("ScoutDown2"),
					Loc.M("ScoutDown3")
				}), chattyOnly: true);
			}
		}

		// ---- raid observation ---------------------------------------

		private void ObserveRaid()
		{
			// Lifecycle first, scan second: scanning first counted
			// the new raid's squad, then the id-change branch reset
			// the counters it had just incremented.
			if (RaidSystem.IsRaidActive && RaidSystem.RaidId != seenRaidId)
			{
				// A previous raid ended and a new one began between
				// polls: pay the old one from its own snapshot before
				// overwriting it. Last* still describe the old raid.
				if (seenRaidId != 0)
					OnRaidEnd();
				seenRaidId = RaidSystem.RaidId;
				troubleLastNight = true;
				leaderDiedThisRaid = false;
				raidSpawned = 0;
				raidKilled = 0;
				seenRaid.Clear();
				SnapshotPayoutInputs();
			}
			else if (!RaidSystem.IsRaidActive && seenRaidId != 0
				&& seenRaidId == RaidSystem.RaidId)
			{
				seenRaidId = 0;
				OnRaidEnd();
			}

			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null || !npc.active)
					continue;
				var raid = npc.GetGlobalNPC<RaidNPC>();
				if (!raid.IsRaid)
					continue;
				raidFaction = raid.Faction;
				if (seenRaid.Add(npc))
					raidSpawned++;
				if (raid.IsLeader && npc != announcedLeader)
				{
					announcedLeader = npc;
					leaderName = string.IsNullOrEmpty(npc.GivenName)
						? Loc.T("TheirLeader") : npc.GivenName;
					AnnounceLeaderIntro(raid.Faction);
				}
			}
		}

		private void SnapshotPayoutInputs()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			payoutEraMult = ThreatLedger.CurrentEra() switch {
				Era.PreBoss => 1f,
				Era.Probing => 1.6f,
				Era.Hardmode => 3f,
				Era.PostPlantera => 4.5f,
				_ => 6f
			};
			payoutLevelMult = config == null ? 1f : config.Level switch {
				MoonlitNeighborsLevel.Stirring => 1f,
				MoonlitNeighborsLevel.Frenzy => 1.3f,
				MoonlitNeighborsLevel.FullMoon => 1.6f,
				_ => 0.8f
			};
			payoutDefenceMult = DefenceSystem.PayoutMultiplier;
			payoutMarked = RaidSystem.RaidChallengeMarked;
		}

		internal void NoteRaidKill(NPC npc, bool wasLeader)
		{
			raidKilled++;
			if (wasLeader)
			{
				leaderDiedThisRaid = true;
				leaderDiedLastNight = true;
				deadLeaderName = leaderName;
			}
		}

		// Fresh leaders get recognised. Returning leaders already get
		// their grudge line from RaidSystem, so we only speak when
		// this name has no history: no scars, no grudge.
		private void AnnounceLeaderIntro(Faction faction)
		{
			LeaderRecord leader = ThreatLedger.Instance.Of(faction).Leader;
			if (leader.Scars > 0 || !string.IsNullOrEmpty(leader.GrudgePlayerKey))
				return;
			string name = leaderName;
			Announce(Pick(new[] {
				Loc.M("LeaderIntro1", name),
				Loc.M("LeaderIntro2", name),
				Loc.M("LeaderIntro3", name)
			}), chattyOnly: true);
		}

		// ---- payout tuning ------------------------------------------
		// RaidSystem pays a flat-ish base (about a gold at rig
		// budgets) and Defence adds a small bonus. This tops the
		// total up to a target that scales with squad size, era,
		// level, defence, and challenge marks, so a defended town
		// feels paid in proportion to what it held off. Only the
		// remainder drops here; nothing double-pays.

		private void OnRaidEnd()
		{
			// Authoritative counts: pooled NPC slots in a HashSet
			// undercount when slots reuse mid-raid.
			int spawned = RaidSystem.LastSpawned;
			int killed = RaidSystem.LastKilled;
			if (RaidSystem.LastBoughtOff)
			{
				seenRaid.Clear();
				announcedLeader = null;
				return; // bought off: no payout on top of tribute
			}
			seenRaid.Clear();
			raidSpawned = 0;
			raidKilled = 0;
			announcedLeader = null;

			// Same bar as RaidSystem: the town actually held.
			if (spawned < 4 || killed < Math.Max(2, spawned / 2))
				return;

			// Snapshotted at raid start (#48), never re-scanned at
			// the end: no mark toggle, level change, era jump, or
			// last-second building inflates this raid's payout.
			bool marked = payoutMarked;

			// Target total in copper: roughly half a gold per raider
			// faced pre-hardmode, scaling up by era. A small early
			// raid pays a few gold; a post-Moon-Lord squad pays real
			// money. Capped so farming raids is a loop, not a mint.
			float target = spawned * 5000f * payoutEraMult * payoutLevelMult
				* payoutDefenceMult
				* (marked ? 1.5f : 1f)
				* (leaderDiedThisRaid ? 1.25f : 1f);
			target = Math.Min(target, 750000f); // 75 gold ceiling

			// What the other systems already dropped: RaidSystem base
			// (exact copper now, same snapshot mark) plus the Defence
			// bonus. Defence polls on the same cadence and may not
			// have paid yet when this runs, so anticipate its bonus
			// from the snapshotted rating instead of double-paying:
			// rating >= 0.25 pays max(1, rating*4) gold.
			int baseCoins = 2000 + killed * 350;
			if (marked)
				baseCoins = (int)(baseCoins * 1.5f);
			float rating = (payoutDefenceMult - 1f) / 0.5f;
			int expectedBonus = rating >= 0.25f
				? Math.Max(1, (int)(rating * 4f)) * 10000 : 0;
			float alreadyPaid = baseCoins
				+ Math.Max(DefenceSystem.LastBonusPaidCopper, expectedBonus);

			int remainder = ProbeRaidLayer.RewardCopper(
				ProbeRaidLayer.Enabled, (int)(target - alreadyPaid));
			if (remainder < 100) // less than a silver: not worth a drop
				return;
			DropCoins(RaidSystem.TownAnchor(), remainder, "MoonlitNeighborsRaidPayoutTopUp");
		}

		// Mixed denominations, so the drop reads like loot instead of
		// a single gold coin doing all the work.
		private static void DropCoins(Vector2 pos, int copper, string source)
		{
			int gold = copper / 10000;
			int silver = copper % 10000 / 100;
			int rest = copper % 100;
			if (gold > 0)
				Item.NewItem(new EntitySource_Misc(source), pos, ItemID.GoldCoin, gold);
			if (silver > 0)
				Item.NewItem(new EntitySource_Misc(source),
					pos + new Vector2(Main.rand.Next(-24, 25), 0), ItemID.SilverCoin, silver);
			if (rest > 0)
				Item.NewItem(new EntitySource_Misc(source),
					pos + new Vector2(Main.rand.Next(-24, 25), 0), ItemID.CopperCoin, rest);
		}

		// ---- dawn aftermath -----------------------------------------
		// The morning after trouble: town NPCs drift together instead
		// of pacing alone, critters come back, and at most one plain
		// line. Quiet nights get a quiet dawn; nothing happens.

		private void OnDawn()
		{
			if (!troubleLastNight)
				return;
			troubleLastNight = false;

			Vector2 anchor = RaidSystem.TownAnchor();

			// Quiet gaps (#170): at most one new dawn vignette
			// per locality per cooldown, least recently shown
			// kind first. Off/Inherit-resolved-off admits the
			// full original dawn exactly as before. Callers of
			// the quiet path are cosmetic only: real danger,
			// payouts and raid state above are already done.
			MoonlitNeighborsServerConfig pacingConfig = null;
			try { pacingConfig = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>(); } catch { }
			if (AmbientPacing.EnabledFor(
					pacingConfig?.DawnPacing ?? AmbientPacingSetting.Inherit,
					pacingConfig))
				OnDawnPacified(anchor);
			else
				OnDawnFull(anchor);
		}

		// Original dawn, preserved exactly when pacing is off.
		private void OnDawnFull(Vector2 anchor)
		{
			ClusterTownNpc(anchor);
			ReturnDawnCritters(anchor);
			AnnounceDawnLine();
		}

		// Eligibility for the pick: the same critter-cap check
		// ReturnDawnCritters uses, so the pacing pick never
		// records a cooldown for critters that will not
		// actually be returned when the area is already full.
		private static bool DawnCrittersEligible(Vector2 anchor)
		{
			int critters = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active && npc.catchItem != 0
					&& Vector2.DistanceSquared(npc.Center, anchor) < 60f * 16f * 60f * 16f)
					critters++;
			}
			return critters < 3;
		}

		// Quiet dawn (#170): one admitted vignette, least
		// recently shown first. Critter return still checks
		// the area cap inside its helper. AnnounceDawnLine
		// consumes the leader-death memory; every other
		// branch below consumes it too, so a deferred line
		// can never leak into a later morning.
		private void OnDawnPacified(Vector2 anchor)
		{
			// A capped-out critter return is a no-op: exclude it
			// so the cooldown is only spent on a vignette that
			// will actually happen (see DawnCrittersEligible).
			var candidates = DawnCrittersEligible(anchor) ? new[]
			{
				AmbientVignetteKind.DawnCluster,
				AmbientVignetteKind.DawnCritters,
				AmbientVignetteKind.DawnLine
			} : new[]
			{
				AmbientVignetteKind.DawnCluster,
				AmbientVignetteKind.DawnLine
			};
			AmbientVignetteKind? pick = AmbientPacing.PickKind(
				candidates, anchor, (long)Main.GameUpdateCount);
			if (pick == null)
			{
				// In cooldown: quiet dawn. Still consume the
				// leader-death memory so it cannot leak a
				// stale dawn line into a later morning.
				leaderDiedLastNight = false;
				deadLeaderName = "";
				return;
			}
			switch (pick.Value)
			{
				case AmbientVignetteKind.DawnCluster:
					ClusterTownNpc(anchor);
					leaderDiedLastNight = false;
					deadLeaderName = "";
					break;
				case AmbientVignetteKind.DawnCritters:
					ReturnDawnCritters(anchor);
					leaderDiedLastNight = false;
					deadLeaderName = "";
					break;
				default:
					AnnounceDawnLine();
					break;
			}
		}

		private void ClusterTownNpc(Vector2 anchor)
		{
			// NPCs cluster near the anchor for a moment. Capped bias,
			// horizontal only, same manners as FriendlyAI.
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null || !npc.active || !npc.townNPC)
					continue;
				float dx = anchor.X - npc.Center.X;
				if (Math.Abs(dx) > 40f * 16f || Math.Abs(dx) < 3f * 16f)
					continue;
				npc.velocity.X = MathHelper.Clamp(
					npc.velocity.X + Math.Sign(dx) * 0.6f, -1.6f, 1.6f);
				npc.direction = Math.Sign(dx);
			}
		}

		private void ReturnDawnCritters(Vector2 anchor)
		{
			// Critters return, if the area is not already full of them.
			int critters = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active && npc.catchItem != 0
					&& Vector2.DistanceSquared(npc.Center, anchor) < 60f * 16f * 60f * 16f)
					critters++;
			}
			if (critters < 3)
			{
				int[] dawnCritters = { NPCID.Bunny, NPCID.Bird, NPCID.Squirrel, NPCID.Butterfly };
				for (int n = 0; n < 3; n++)
				{
					Vector2 pos = RaidSystem.FindOpenSpawn(anchor
						+ new Vector2(Main.rand.Next(-30, 31) * 16f, -6f * 16f));
					NPC.NewNPC(new EntitySource_Misc("MoonlitNeighborsDawnCritters"),
						(int)pos.X, (int)pos.Y, dawnCritters[Main.rand.Next(dawnCritters.Length)]);
				}
			}
		}

		private void AnnounceDawnLine()
		{
			if (leaderDiedLastNight && !string.IsNullOrEmpty(deadLeaderName))
			{
				string name = deadLeaderName;
				Announce(Pick(new[] {
					Loc.M("DawnLeaderDead1", name),
					Loc.M("DawnLeaderDead2", name),
					Loc.M("DawnLeaderDead3", name)
				}), chattyOnly: true);
			}
			else
			{
				Announce(Pick(new[] {
					Loc.M("DawnHeld1"),
					Loc.M("DawnHeld2"),
					Loc.M("DawnHeld3")
				}), chattyOnly: true);
			}
			leaderDiedLastNight = false;
			deadLeaderName = "";
		}

		// ---- plumbing ------------------------------------------------

		private static LocMsg Pick(LocMsg[] lines) => lines[Main.rand.Next(lines.Length)];

		// Every Fun line is probe/raid narration (scout
		// teaching/down, leader intro, dawn aftermath), so the
		// layer switch silences them here in one place.
		internal static void Announce(LocMsg line, bool chattyOnly = false)
		{
			if (!ProbeRaidLayer.ShouldAnnounce(ProbeRaidLayer.Enabled))
				return;
			Announcer.Announce(line, new Color(255, 220, 160), chattyOnly);
		}

		public override void SaveWorldData(TagCompound tag)
		{
			tag["taughtFirstProbe"] = taughtFirstProbe;
			tag["taughtFirstOutcome"] = taughtFirstOutcome;
			// Persisted (#48): unsaved, reloading the world on a
			// probe night reset the once-per-night scout reward
			// and farmed it.
			tag["scoutRewardDay"] = scoutRewardDay;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			taughtFirstProbe = tag.GetBool("taughtFirstProbe");
			taughtFirstOutcome = tag.GetBool("taughtFirstOutcome");
			scoutRewardDay = tag.ContainsKey("scoutRewardDay")
				? tag.GetInt("scoutRewardDay") : -100;
		}
	}

	// Kill watching for the fun pass: raid kills for payout maths.
	// Scout interception lives in ProbeSystem (#60).
	public class FunNPC : GlobalNPC
	{
		public override void OnKill(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			var fun = ModContent.GetInstance<FunSystem>();
			if (fun == null)
				return;

			var raid = npc.GetGlobalNPC<RaidNPC>();
			if (raid.IsRaid)
			{
				fun.NoteRaidKill(npc, raid.IsLeader);
				return;
			}

			// Scout interception is routed by ProbeSystem from the
			// marked probe kill (#60), never inferred from type here.
		}
	}
}
