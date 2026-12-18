using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Ledger
{
	// Factions are by biome/evil, never by mod. An enemy we cannot place
	// belongs to the Wilds, which is the safe, gentle default.
	public enum Faction
	{
		None = -1,
		Wilds = 0,
		Corruption,
		Crimson,
		Jungle,
		Snow,
		Desert,
		Ocean,
		Underworld,
		Hallow,
		Dungeon
	}

	// Progression eras. The era caps everything: budget, composition,
	// how personal the memory gets. Wealth only moves pressure inside
	// the era band, never out of it.
	public enum Era
	{
		PreBoss,
		Probing,
		Hardmode,
		PostPlantera,
		PostMoonLord
	}


	// One remembered leader per faction. Nemesis-lite: a name, a grudge,
	// a scar count. No captain hierarchy, no immunities.
	public class LeaderRecord
	{
		public string Name = "";
		public string GrudgePlayerKey = "";
		public int Scars;
		public int RaidsSurvived;
		public bool Alive;

		public TagCompound Save() => new TagCompound {
			["name"] = Name,
			["grudge"] = GrudgePlayerKey,
			["scars"] = Scars,
			["raids"] = RaidsSurvived,
			["alive"] = Alive
		};

		public static LeaderRecord Load(TagCompound tag) =>
			tag == null ? new LeaderRecord() : new LeaderRecord {
			Name = tag.GetString("name"),
			GrudgePlayerKey = tag.GetString("grudge"),
			Scars = tag.GetInt("scars"),
			RaidsSurvived = tag.GetInt("raids"),
			Alive = tag.GetBool("alive")
		};
	}

	// Per-faction memory. This is the merged system the scope seat asked
	// for: adaptation and faction reputation are the same ledger, read
	// three ways (composition knobs, entry arcs, per-player standing).
	public class FactionMemory
	{
		// Per-player standing, keyed by player name. Names are not stable
		// IDs in Terraria; this is the pragmatic key and the known risk.
		public Dictionary<string, float> Grudge = new Dictionary<string, float>();
		public Dictionary<string, float> TruceProgress = new Dictionary<string, float>();

		// Fear is faction-wide: wipe their probes clean and they get wary.
		public float Fear;

		// What killed them lately. Decays daily. Drives the three
		// composition knobs only; there are no per-build hard counters.
		public float DiedToMelee;
		public float DiedToRanged;
		public float DiedToMagic;
		public float DiedToSummon;
		public float DiedToEnvironment; // lava, traps, fall setups

		// Entry arcs that got a probe killed. Next raid avoids the worst.
		public float[] ArcDeaths = new float[4];

		public int LastRaidDay = -100;
		public int ProbesWipedInARow;
		public LeaderRecord Leader = new LeaderRecord();

		public float GrudgeFor(string playerKey) =>
			Grudge.TryGetValue(playerKey, out float v) ? v : 0f;

		public float TruceFor(string playerKey) =>
			TruceProgress.TryGetValue(playerKey, out float v) ? v : 0f;

		// Standing thresholds. Truce needs both progress and a cooled grudge.
		public bool IsAtTruce(string playerKey) =>
			TruceFor(playerKey) >= 100f && GrudgeFor(playerKey) < 25f;

		public bool IsHunting(string playerKey) => GrudgeFor(playerKey) >= 60f;

		public void DecayDay()
		{
			// Memory fades so old answers stop working and truces need
			// occasional upkeep, but grudges fade slowest. They remember.
			foreach (string key in new List<string>(Grudge.Keys))
				Grudge[key] = Math.Max(0f, Grudge[key] * 0.92f - 0.5f);
			foreach (string key in new List<string>(TruceProgress.Keys))
				TruceProgress[key] = Math.Max(0f, TruceProgress[key] * 0.97f - 0.25f);
			Fear = Math.Max(0f, Fear * 0.85f - 1f);
			DiedToMelee *= 0.8f;
			DiedToRanged *= 0.8f;
			DiedToMagic *= 0.8f;
			DiedToSummon *= 0.8f;
			DiedToEnvironment *= 0.8f;
			for (int i = 0; i < ArcDeaths.Length; i++)
				ArcDeaths[i] *= 0.8f;
		}

		public TagCompound Save()
		{
			var tag = new TagCompound {
				["fear"] = Fear,
				["dMelee"] = DiedToMelee,
				["dRanged"] = DiedToRanged,
				["dMagic"] = DiedToMagic,
				["dSummon"] = DiedToSummon,
				["dEnv"] = DiedToEnvironment,
				["arcDeaths"] = new List<float>(ArcDeaths),
				["lastRaidDay"] = LastRaidDay,
				["probesWiped"] = ProbesWipedInARow,
				["leader"] = Leader.Save()
			};
			var grudgeKeys = new List<string>();
			var grudgeVals = new List<float>();
			foreach (var pair in Grudge) { grudgeKeys.Add(pair.Key); grudgeVals.Add(pair.Value); }
			tag["grudgeKeys"] = grudgeKeys;
			tag["grudgeVals"] = grudgeVals;
			var truceKeys = new List<string>();
			var truceVals = new List<float>();
			foreach (var pair in TruceProgress) { truceKeys.Add(pair.Key); truceVals.Add(pair.Value); }
			tag["truceKeys"] = truceKeys;
			tag["truceVals"] = truceVals;
			return tag;
		}

		public static FactionMemory Load(TagCompound tag)
		{
			var mem = new FactionMemory {
				Fear = tag.GetFloat("fear"),
				DiedToMelee = tag.GetFloat("dMelee"),
				DiedToRanged = tag.GetFloat("dRanged"),
				DiedToMagic = tag.GetFloat("dMagic"),
				DiedToSummon = tag.GetFloat("dSummon"),
				DiedToEnvironment = tag.GetFloat("dEnv"),
				LastRaidDay = tag.ContainsKey("lastRaidDay") ? tag.GetInt("lastRaidDay") : -100,
				ProbesWipedInARow = tag.GetInt("probesWiped"),
				Leader = LeaderRecord.Load(tag.GetCompound("leader"))
			};
			var arcs = tag.GetList<float>("arcDeaths");
			for (int i = 0; i < Math.Min(4, arcs.Count); i++)
				mem.ArcDeaths[i] = arcs[i];
			var gk = tag.GetList<string>("grudgeKeys");
			var gv = tag.GetList<float>("grudgeVals");
			for (int i = 0; i < Math.Min(gk.Count, gv.Count); i++)
				if (!string.IsNullOrEmpty(gk[i]))
					mem.Grudge[gk[i]] = gv[i];
			var tk = tag.GetList<string>("truceKeys");
			var tv = tag.GetList<float>("truceVals");
			for (int i = 0; i < Math.Min(tk.Count, tv.Count); i++)
				if (!string.IsNullOrEmpty(tk[i]))
					mem.TruceProgress[tk[i]] = tv[i];
			return mem;
		}
	}

	// The one ledger. One director reads it; nothing else keeps its own
	// memory. Server-authoritative: clients receive a summary for hints.
	public class ThreatLedger : ModSystem
	{
		public static ThreatLedger Instance => ModContent.GetInstance<ThreatLedger>();

		public Dictionary<Faction, FactionMemory> Factions { get; private set; }
			= new Dictionary<Faction, FactionMemory>();

		// Attention: how loud the world has been lately. ONE economy,
		// owned by DirectorSystem (town presence, decay, probe gate);
		// the ledger reads and feeds the same meter so the raid gate
		// can never starve on a separate, unfed value. Director scale:
		// cap 40 pre-hardmode, 100 hardmode.
		public float Attention => Systems.DirectorSystem.Attention;

		public int DayCount { get; private set; }
		private bool wasDayTime = true;
		private double lastTime;

		// Reset in ClearWorld, not OnWorldLoad: LoadWorldData runs
		// before OnWorldLoad, so zeroing there wipes saved state.
		public override void ClearWorld()
		{
			Factions = new Dictionary<Faction, FactionMemory>();
			foreach (Faction f in Enum.GetValues(typeof(Faction)))
				Factions[f] = new FactionMemory();
			DayCount = 0;
		}

		public override void OnWorldLoad()
		{
			if (Factions == null || Factions.Count == 0)
			{
				Factions = new Dictionary<Faction, FactionMemory>();
				foreach (Faction f in Enum.GetValues(typeof(Faction)))
					Factions[f] = new FactionMemory();
			}
			wasDayTime = Main.dayTime;
			lastTime = Main.time;
		}

		public override void OnWorldUnload()
		{
			Factions = new Dictionary<Faction, FactionMemory>();
		}

		public FactionMemory Of(Faction faction)
		{
			if (!Factions.TryGetValue(faction, out FactionMemory mem))
			{
				mem = new FactionMemory();
				Factions[faction] = mem;
			}
			return mem;
		}

		public static Era CurrentEra()
		{
			if (NPC.downedMoonlord) return Era.PostMoonLord;
			if (NPC.downedPlantBoss) return Era.PostPlantera;
			if (Main.hardMode) return Era.Hardmode;
			if (NPC.downedBoss1 || NPC.downedBoss2 || NPC.downedBoss3) return Era.Probing;
			return Era.PreBoss;
		}

		// ---- inputs ----------------------------------------------------

		public void AddAttention(float amount, float playerWeight = 1f)
		{
			if (float.IsNaN(amount) || float.IsInfinity(amount)
				|| float.IsNaN(playerWeight) || float.IsInfinity(playerWeight))
				return;
			Systems.DirectorSystem.AddAttention(amount * playerWeight);
		}

		// A kill feeds grudge against the killer and teaches the faction
		// what killed it. Farming one faction is how you get hunted by it.
		public void RecordKill(Faction faction, string playerKey, DamageClass damageClass, bool environmental)
		{
			FactionMemory mem = Of(faction);
			// Environmental kills have no player: composition only,
			// never a Grudge[""] entry that decays and saves forever.
			if (string.IsNullOrEmpty(playerKey))
			{
				if (environmental) mem.DiedToEnvironment += 1f;
				return;
			}
			float grudgeGain = 1.5f;
			if (mem.IsAtTruce(playerKey))
			{
				// Breaking a truce is worse than never having one.
				mem.TruceProgress[playerKey] = 0f;
				grudgeGain = 12f;
			}
			mem.Grudge[playerKey] = Math.Min(150f, mem.GrudgeFor(playerKey) + grudgeGain);

			if (environmental)
			{
				mem.DiedToEnvironment += 1f;
				return;
			}
			// CountsAsClass, not reference equality (#47): modded
			// subclasses (true melee, summoner hybrids, throwing
			// offshoots) never equalled the vanilla class objects,
			// so adaptation learned nothing from them. A class that
			// counts as several parents shares the one death across
			// them instead of double-counting or picking a winner.
			if (damageClass == null)
				return;
			bool melee = damageClass.CountsAsClass(DamageClass.Melee);
			bool ranged = damageClass.CountsAsClass(DamageClass.Ranged);
			bool magic = damageClass.CountsAsClass(DamageClass.Magic);
			bool summon = damageClass.CountsAsClass(DamageClass.Summon);
			int matched = (melee ? 1 : 0) + (ranged ? 1 : 0)
				+ (magic ? 1 : 0) + (summon ? 1 : 0);
			if (matched == 0)
				return; // standalone modded class: grudge only
			float share = 1f / matched;
			if (melee) mem.DiedToMelee += share;
			if (ranged) mem.DiedToRanged += share;
			if (magic) mem.DiedToMagic += share;
			if (summon) mem.DiedToSummon += share;
		}

		// Sparing a scout, leaving tribute, and simply not farming a
		// faction all build toward truce. Tribute value is in copper;
		// log-scaled so a rich player cannot buy peace in one dump.
		public void OfferTribute(Faction faction, string playerKey, long coinValueCopper)
		{
			if (coinValueCopper <= 0 || string.IsNullOrEmpty(playerKey)) return;
			FactionMemory mem = Of(faction);
			float gain = (float)(Math.Log10(1 + coinValueCopper) * 8.0);
			mem.TruceProgress[playerKey] = Math.Min(150f, mem.TruceFor(playerKey) + gain);
			mem.Grudge[playerKey] = Math.Max(0f, mem.GrudgeFor(playerKey) - gain * 0.5f);
		}

		// Clean spare: scout completed its watch unharmed with the
		// player present. +32 makes mercy alone reachable: four clean
		// escapes at three-night intervals cross 100 even after dawn
		// decay (#61). Ambiguous escapes (hurt, timed out, never
		// finished watching) keep the small +6. Grudge gate unchanged.
		public void RecordSparedScout(Faction faction, string playerKey, bool cleanObservation = false)
		{
			if (string.IsNullOrEmpty(playerKey)) return;
			FactionMemory mem = Of(faction);
			float gain = cleanObservation ? 32f : 6f;
			mem.TruceProgress[playerKey] = Math.Min(150f, mem.TruceFor(playerKey) + gain);
		}

		public void RecordProbeOutcome(Faction faction, bool wipedClean, EntryArc arc)
		{
			FactionMemory mem = Of(faction);
			if (wipedClean)
			{
				mem.ProbesWipedInARow++;
				mem.Fear = Math.Min(100f, mem.Fear + 12f);
				mem.ArcDeaths[(int)arc] += 2f;
			}
			else
			{
				mem.ProbesWipedInARow = 0;
			}
		}

		// ---- adaptation reads (capped, composition only) ----------------

		// Three knobs: melee density, ranged density, flyer density.
		// Each shifts at most +-40% from the faction's base mix, and only
		// after the ledger has seen enough deaths to mean it (two probes'
		// worth). No resistances, no stat changes, no hard counters.
		public (float melee, float ranged, float flyer) CompositionKnobs(Faction faction)
		{
			FactionMemory mem = Of(faction);
			float total = mem.DiedToMelee + mem.DiedToRanged + mem.DiedToMagic
				+ mem.DiedToSummon + mem.DiedToEnvironment;
			if (total < 12f)
				return (1f, 1f, 1f);

			float meleeShare = mem.DiedToMelee / total;
			float rangedShare = (mem.DiedToRanged + mem.DiedToMagic) / total;
			float envShare = mem.DiedToEnvironment / total;

			// Died to melee: bring more ranged, fewer bodies to chew on.
			// Died to ranged/magic: close faster with more melee/flyers.
			// Died to lava/traps: flyers and ranged, avoid the moat.
			float melee = 1f + ClampShift(rangedShare - meleeShare);
			float ranged = 1f + ClampShift(meleeShare + envShare - rangedShare);
			float flyer = 1f + ClampShift(envShare * 1.5f + rangedShare * 0.5f - 0.25f);
			return (melee, ranged, flyer);
		}

		private static float ClampShift(float shift) =>
			MathHelper.Clamp(shift * Features.Presets.Current.AdaptationSpeed, -0.4f, 0.4f);

		// The arc they have died on least, with a little randomness so
		// the player cannot just wall one side forever. Below only
		// unlocks once the world is organised enough to dig around.
		public EntryArc PreferredArc(Faction faction)
		{
			FactionMemory mem = Of(faction);
			EntryArc best = EntryArc.West;
			float bestScore = float.MaxValue;
			int arcCount = CurrentEra() >= Era.Hardmode ? 4 : 3;
			for (int i = 0; i < arcCount; i++)
			{
				float score = mem.ArcDeaths[i] + Main.rand.NextFloat(0f, 1.5f);
				if (score < bestScore)
				{
					bestScore = score;
					best = (EntryArc)i;
				}
			}
			return best;
		}

		// Plain-language telegraph for the dominant adaptation, or null
		// when nothing has shifted enough to be worth saying. Vanilla
		// style, specific, no trailer voice.
		public LocMsg? AdaptationHint(Faction faction)
		{
			var (melee, ranged, flyer) = CompositionKnobs(faction);
			if (flyer > 1.2f) return Loc.M("AdaptFlyers");
			if (ranged > 1.2f) return Loc.M("AdaptRanged");
			if (melee > 1.2f) return Loc.M("AdaptMelee");
			return null;
		}

		// ---- capability proxy ------------------------------------------

		// Log-scaled sell value of what the player is wearing and carrying
		// at the top end. Modded items carry values, so this reads modded
		// power without knowing the mod. Coins count on a log scale with
		// a hard cap; storage is never looked at. Returns a multiplier
		// inside the era band only: 0.75 to 1.25.
		public static float CapabilityMultiplier(Player player)
		{
			long gearValue = 0;
			for (int i = 0; i < player.armor.Length; i++)
			{
				Item item = player.armor[i];
				if (item != null && !item.IsAir)
					gearValue += item.value;
			}
			// Top few inventory items, not the whole bag. A hoard is not power.
			long[] top = new long[4];
			long coins = 0;
			for (int i = 0; i < player.inventory.Length; i++)
			{
				Item item = player.inventory[i];
				if (item == null || item.IsAir) continue;
				switch (item.type)
				{
					case ItemID.CopperCoin: coins += item.stack; continue;
					case ItemID.SilverCoin: coins += item.stack * 100L; continue;
					case ItemID.GoldCoin: coins += item.stack * 10000L; continue;
					case ItemID.PlatinumCoin: coins += item.stack * 1000000L; continue;
				}
				for (int t = 0; t < top.Length; t++)
				{
					if (item.value > top[t])
					{
						for (int s = top.Length - 1; s > t; s--) top[s] = top[s - 1];
						top[t] = item.value;
						break;
					}
				}
			}
			foreach (long v in top) gearValue += v;

			double gearScore = Math.Log10(1 + gearValue);          // ~2 weak, ~7 endgame
			double coinScore = Math.Min(3.0, Math.Log10(1 + coins) * 0.5);
			double score = gearScore + coinScore;

			// Era band: a rich pre-boss player gets the spicy end of
			// pre-boss, never a hardmode raid.
			double eraCentre = CurrentEra() switch {
				Era.PreBoss => 3.0,
				Era.Probing => 4.0,
				Era.Hardmode => 5.5,
				Era.PostPlantera => 6.5,
				_ => 7.5
			};
			double relative = (score - eraCentre) / 4.0;
			return MathHelper.Clamp(1f + (float)relative, 0.75f, 1.25f);
		}

		// ---- faction classification (vanilla seed table) ----------------
		// The trait classifier chunk owns the general case. This table
		// only places well-known vanilla enemies; everything else is
		// Wilds until the classifier says otherwise.
		public static Faction FactionForNPC(NPC npc) => FactionForType(npc.type);

		public static Faction FactionForType(int npcType)
		{
			switch (npcType)
			{
				case NPCID.EaterofSouls:
				case NPCID.CorruptSlime:
				case NPCID.Slimer:
				case NPCID.Corruptor:
				case NPCID.DarkMummy:
					return Faction.Corruption;
				case NPCID.Crimera:
				case NPCID.FaceMonster:
				case NPCID.BloodCrawler:
				case NPCID.BloodJelly:
				case NPCID.Crimslime:
					return Faction.Crimson;
				case NPCID.Hornet:
				case NPCID.JungleBat:
				case NPCID.ManEater:
				case NPCID.Snatcher:
				case NPCID.Derpling:
				case NPCID.AngryTrapper:
					return Faction.Jungle;
				case NPCID.IceSlime:
				case NPCID.SpikedIceSlime:
				case NPCID.IceBat:
				case NPCID.SnowFlinx:
				case NPCID.UndeadViking:
					return Faction.Snow;
				case NPCID.Antlion:
				case NPCID.Vulture:
				case NPCID.SandSlime:
				case NPCID.Tumbleweed:
					return Faction.Desert;
				case NPCID.Shark:
				case NPCID.Crab:
				case NPCID.Squid:
				case NPCID.SeaSnail:
					return Faction.Ocean;
				case NPCID.FireImp:
				case NPCID.Demon:
				case NPCID.Hellbat:
				case NPCID.LavaSlime:
					return Faction.Underworld;
				case NPCID.Pixie:
				case NPCID.Unicorn:
				case NPCID.Gastropod:
				case NPCID.IlluminantBat:
				case NPCID.IlluminantSlime:
					return Faction.Hallow;
				case NPCID.AngryBones:
				case NPCID.DarkCaster:
				case NPCID.CursedSkull:
				case NPCID.DungeonSlime:
					return Faction.Dungeon;
				default:
					return Faction.Wilds;
			}
		}

		// ---- ticking, save/load, sync -----------------------------------

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				wasDayTime = Main.dayTime;
				lastTime = Main.time;
				return;
			}

			// Dawn: a new day, memory decays. Time jumps can skip
			// dawn entirely (sundial from daytime to next dawn,
			// moondial through a day): same phase with the clock
			// far behind where it was means a cycle wrapped and a
			// day passed unobserved. Without this DayCount stalls
			// and every schedule/gap keyed to it stalls with it.
			bool wrapped = Main.dayTime == wasDayTime
				&& Main.time < lastTime - 1000;
			if ((Main.dayTime && !wasDayTime) || wrapped)
			{
				DayCount++;
				foreach (FactionMemory mem in Factions.Values)
					mem.DecayDay();
			}
			wasDayTime = Main.dayTime;
			lastTime = Main.time;
		}

		public override void SaveWorldData(TagCompound tag)
		{
			// Attention itself is saved by DirectorSystem (one economy).
			tag["dayCount"] = DayCount;
			foreach (var pair in Factions)
				tag["faction_" + pair.Key] = pair.Value.Save();
		}

		public override void LoadWorldData(TagCompound tag)
		{
			if (Factions == null)
				Factions = new Dictionary<Faction, FactionMemory>();
			// Legacy saves carried a separate ledger attention on a
			// 0..200 scale. Seed the unified meter from it once if the
			// director has nothing yet, scaled onto director range.
			float legacy = tag.GetFloat("attention");
			if (legacy > 0f && Systems.DirectorSystem.Attention <= 0f)
				Systems.DirectorSystem.AddAttention(legacy * 0.2f);
			DayCount = tag.GetInt("dayCount");
			foreach (Faction f in Enum.GetValues(typeof(Faction)))
			{
				string key = "faction_" + f;
				if (tag.ContainsKey(key))
					Factions[f] = FactionMemory.Load(tag.GetCompound(key));
			}
		}

		// Clients only need enough to show hints: attention and the
		// loudest grudge. The full ledger stays server-side.
		public override void NetSend(System.IO.BinaryWriter writer)
		{
			writer.Write(Attention);
			writer.Write(DayCount);
		}

		public override void NetReceive(System.IO.BinaryReader reader)
		{
			// Display value only; DirectorSystem sync is authoritative.
			reader.ReadSingle();
			DayCount = reader.ReadInt32();
		}
	}
}
