using System;
using System.IO;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Systems
{
	// The director paces pressure over nights. It does not spawn anything
	// itself; it decides whether tonight is a probe night, a rest night,
	// or a night somebody else already owns (blood moon, invasion, boss).
	// Server-authoritative: clients only receive state for display.
	public class DirectorSystem : ModSystem
	{
		private const int SchemaVersion = 1;
		private const int TickInterval = 60; // once a second, not per frame

		public static float Attention { get; private set; }
		public static int NightCount { get; private set; }
		public static int LastProbeNight { get; private set; } = -10;
		public static EntryArc LastProbeArc { get; private set; } = EntryArc.West;
		public static bool ProbeEscapedLastTime { get; private set; }
		public static bool ProbePlannedTonight { get; private set; }
		public static bool ProbeTonight { get; private set; }

		private int tickTimer;
		private bool wasDaytime = true;
		private double lastTime;
		private int broadcastTimer;
		private static float lastBroadcastAttention;

		public static MoonlitNeighborsServerConfig ServerConfig =>
			ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		// Reset in ClearWorld, not OnWorldLoad: LoadWorldData runs
		// before OnWorldLoad, so zeroing there wipes saved state.
		public override void ClearWorld()
		{
			Attention = 0f;
			NightCount = 0;
			LastProbeNight = -10;
			LastProbeArc = EntryArc.West;
			ProbeEscapedLastTime = false;
			ProbePlannedTonight = false;
			ProbeTonight = false;
			tickTimer = 0;
			broadcastTimer = 0;
			TownAnchor.Reset();
		}

		public override void OnWorldLoad()
		{
			// Transient probe flags never leak into the next world.
			ProbePlannedTonight = false;
			ProbeTonight = false;
			tickTimer = 0;
			broadcastTimer = 0;
			wasDaytime = Main.dayTime;
			lastTime = Main.time;
			TownAnchor.Refresh();
		}

		public override void OnWorldUnload()
		{
			ProbePlannedTonight = false;
			ProbeTonight = false;
			tickTimer = 0;
			// No stale anchor leaks into the next world (#46).
			TownAnchor.Reset();
		}

		public override void PostUpdateWorld()
		{
			// Server-authoritative: clients receive state via sync
			// packet and never mutate NightCount/Attention/probe
			// flags locally, or their copies drift between syncs.
			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				wasDaytime = Main.dayTime;
				lastTime = Main.time;
				return;
			}

			// Dusk: a new night begins, decide what kind it is. Dawn
			// clears tonight's flags so a stale ProbeTonight is never
			// read as tomorrow's plan. Time jumps (sundial/moondial)
			// can skip a whole phase with no transition observed:
			// same phase, clock far behind where it was, means a
			// cycle wrapped. Count the missed night instead of
			// letting NightCount and every gap rule stall (#47).
			bool wrapped = Main.dayTime == wasDaytime
				&& Main.time < lastTime - 1000;
			if (wasDaytime && !Main.dayTime)
			{
				NightCount++;
				PlanNight();
			}
			else if (!wasDaytime && Main.dayTime)
			{
				ProbePlannedTonight = false;
				ProbeTonight = false;
				BroadcastState();
			}
			else if (wrapped)
			{
				NightCount++;
				if (!Main.dayTime)
					PlanNight(); // jumped into a new night: decide it
				else
				{
					ProbePlannedTonight = false;
					ProbeTonight = false;
					BroadcastState();
				}
			}
			wasDaytime = Main.dayTime;
			lastTime = Main.time;

			if (++tickTimer < TickInterval)
				return;
			tickTimer = 0;

			TownAnchor.Refresh();

			// Attention economy (simulated, issue #34). Old shape was
			// unreachable early and saturating late: flat 27/day decay
			// against night-only town feed that landed after the dusk
			// decisions it was supposed to feed, and linear housed
			// feed that pinned the cap at 10 NPCs.
			// New shape, per second:
			//   decay = 0.002 flat + 0.045% of current (proportional
			//     decay is what stops late-game saturation: the
			//     louder it gets, the faster it cools)
			//   town feed = 0.0016 * sqrt(min(housed,6)), full rate
			//     by day (before dusk decisions), half at night.
			//     Sqrt + cap: a 10-NPC town is not 5x a 2-NPC town.
			// Simulated normal early day (3 housed, 40 kills, 4 min
			// mining): probe night 2, raid night 4, then raid every
			// 4 nights with a probe between. Passive 10-NPC town
			// equilibrates ~2.9, under every threshold. Boss +12
			// alone crosses probe and nearly raid. See thresholds.
			float decay = 0.002f + Attention * 0.00045f;
			Attention = Utils.Clamp(Attention - decay, 0f, AttentionCap());
			if (TownAnchor.HasTown)
			{
				float feed = 0.0016f
					* (float)Math.Sqrt(Math.Min(TownAnchor.HousedNpcCount, 6))
					* (Main.dayTime ? 1f : 0.5f)
					* Features.Presets.Current.AttentionGainMultiplier;
				Attention = Utils.Clamp(Attention + feed, 0f, AttentionCap());
			}

			if (ProbePlannedTonight)
			{
				ProbePlannedTonight = false;
				// Revalidate at spawn, not just at plan (#47): an
				// event may own the night now, the town may be
				// gone, the level may have dropped to Calm, or
				// dawn may have jumped past us. A cancelled plan
				// clears ProbeTonight so forecast/scout logic
				// never sees a phantom scout.
				if (CanSpawnProbe())
				{
					ProbeTonight = true;
					// Stamp the gap at spawn attempt, not outcome: a
					// failed spawn or a reload mid-probe must still
					// spend the rest gap (issue #35).
					LastProbeNight = NightCount;
					ProbeSystem.SpawnProbe(ChooseArc());
				}
				else
					ProbeTonight = false;
				BroadcastState();
			}

			// Attention moves every second but used to sync only at
			// dusk/probe events, so clients read a stale meter all
			// day (#47). Flush on a slow cadence when it moved.
			if (++broadcastTimer >= 10)
			{
				broadcastTimer = 0;
				if (Math.Abs(Attention - lastBroadcastAttention) >= 0.5f)
					BroadcastState();
			}
		}

		private void PlanNight()
		{
			ProbePlannedTonight = false;
			ProbeTonight = false;
			TownAnchor.Refresh(); // decide on tonight's town, not a stale scan

			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				BroadcastState();
				return;
			}
			if (!ServerConfig.ProbesEnabled || ServerConfig.Level == MoonlitNeighborsLevel.Calm)
			{
				BroadcastState();
				return;
			}

			// One night, one owner. Blood moons, eclipses, and invasions
			// already have the stage; we do not pile on.
			if (Main.bloodMoon || Main.eclipse || Main.invasionType != InvasionID.None)
			{
				BroadcastState();
				return;
			}

			// One night, one owner, shared with raids (issue #35):
			// a scheduled/active raid owns tonight, and the night
			// after a raid is a guaranteed rest night. RaidSystem
			// mirrors this for probe nights.
			if (Ledger.RaidSystem.IsRaidActive
				|| Ledger.RaidSystem.ScheduledTonight
				|| (Ledger.RaidSystem.LastRaidNight > 0
					&& NightCount - Ledger.RaidSystem.LastRaidNight < 2))
			{
				BroadcastState();
				return;
			}

			// Rest nights are guaranteed: never probe two nights running,
			// and higher levels only shorten the gap, never remove it.
			int minGap = ServerConfig.Level == MoonlitNeighborsLevel.FullMoon ? 2 : 3;
			if (NightCount - LastProbeNight < minGap)
			{
				BroadcastState();
				return;
			}

			// Nobody home, nobody to scout. Early game stays quiet until
			// the player actually has a town worth watching.
			if (!TownAnchor.HasTown)
			{
				BroadcastState();
				return;
			}

			// On the simulated economy scale: Stirring probe 10,
			// raid 16 (RaidSystem). Scouts precede raids.
			float threshold = ServerConfig.Level switch
			{
				MoonlitNeighborsLevel.Frenzy => 7f,
				MoonlitNeighborsLevel.FullMoon => 5f,
				_ => 10f // Stirring
			};

			if (Attention >= threshold)
				ProbePlannedTonight = true; // ProbeTonight sets at spawn
			BroadcastState();
		}

		private static bool CanSpawnProbe()
		{
			return !Main.dayTime
				&& ServerConfig.ProbesEnabled
				&& ServerConfig.Level != MoonlitNeighborsLevel.Calm
				&& !Main.bloodMoon && !Main.eclipse
				&& Main.invasionType == InvasionID.None
				&& !Ledger.RaidSystem.IsRaidActive
				&& TownAnchor.HasTown;
		}

		// Rotate arcs, and lean away from the arc the player just defended.
		// Killing the scout is counterplay: the next probe comes from
		// somewhere else, not with more health.
		private EntryArc ChooseArc()
		{
			EntryArc[] arcs = { EntryArc.West, EntryArc.East, EntryArc.Above, EntryArc.Below };
			EntryArc pick = arcs[Main.rand.Next(arcs.Length)];
			if (pick == LastProbeArc)
				pick = arcs[(System.Array.IndexOf(arcs, pick) + 1) % arcs.Length];
			return pick;
		}

		// Era caps the band. A rich new player is rich, not capable, and
		// must not read as endgame to the director.
		public static float AttentionCap() => Main.hardMode ? 100f : 40f;

		// Other systems report loud actions here (boss kills, farming,
		// mining). Amounts are small; attention is a slow signal.
		public static void AddAttention(float amount)
		{
			// NaN/Infinity from a Mod.Call must never poison the
			// meter: every threshold comparison goes false forever
			// and the poison saves to the world file (issue #42).
			if (float.IsNaN(amount) || float.IsInfinity(amount))
				return;
			if (float.IsNaN(Attention) || float.IsInfinity(Attention))
				Attention = 0f;
			float gain = amount > 0f ? Features.Presets.Current.AttentionGainMultiplier : 1f;
			if (float.IsNaN(gain) || float.IsInfinity(gain))
				gain = 1f;
			Attention = Utils.Clamp(Attention + amount * gain, 0f, AttentionCap());
		}

		public static void RecordProbeOutcome(EntryArc arc, bool escaped)
		{
			// LastProbeNight was stamped at spawn; outcome only
			// records arc/escape and settles attention.
			LastProbeArc = arc;
			ProbeEscapedLastTime = escaped;
			// An escaped scout means they know the layout now. A dead one
			// means the town is alert. Either way attention settles a bit.
			Attention = Utils.Clamp(Attention * (escaped ? 0.7f : 0.5f), 0f, AttentionCap());
			BroadcastState();
		}

		// ---- sync ----------------------------------------------------
		// NetSend/NetReceive cover join-time world sync; the packet
		// covers changes during play (dusk plan, probe spawn/outcome)
		// so clients actually see ProbeTonight in multiplayer.
		public const byte SyncPacketId = 0xD1;

		private static void BroadcastState()
		{
			lastBroadcastAttention = Attention;
			if (Main.netMode != NetmodeID.Server || Main.gameMenu)
				return; // load-time: packet not registered yet
			ModPacket packet = ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().GetPacket();
			packet.Write(SyncPacketId);
			WriteState(packet);
			packet.Send(-1, -1);
		}

		private static void WriteState(BinaryWriter writer)
		{
			writer.Write(Attention);
			writer.Write(NightCount);
			writer.Write(LastProbeNight);
			writer.Write((byte)LastProbeArc);
			writer.Write(ProbeEscapedLastTime);
			writer.Write(ProbePlannedTonight);
			writer.Write(ProbeTonight);
		}

		private static void ReadState(BinaryReader reader)
		{
			float attention = reader.ReadSingle();
			Attention = float.IsNaN(attention) || float.IsInfinity(attention)
				? 0f : Utils.Clamp(attention, 0f, AttentionCap());
			NightCount = Math.Max(0, reader.ReadInt32());
			LastProbeNight = reader.ReadInt32();
			byte arc = reader.ReadByte();
			LastProbeArc = Enum.IsDefined(typeof(EntryArc), (int)arc)
				? (EntryArc)arc : EntryArc.West;
			ProbeEscapedLastTime = reader.ReadBoolean();
			ProbePlannedTonight = reader.ReadBoolean();
			ProbeTonight = reader.ReadBoolean();
		}

		public static void HandleSyncPacket(BinaryReader reader, int whoAmI)
		{
			// Only the server originates director state.
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return;
			if (reader.BaseStream.Length - reader.BaseStream.Position < 16)
				return; // truncated packet: never throw on read
			ReadState(reader);
		}

		public override void SaveWorldData(TagCompound tag)
		{
			tag["schema"] = SchemaVersion;
			tag["attention"] = Attention;
			tag["nightCount"] = NightCount;
			tag["lastProbeNight"] = LastProbeNight;
			tag["lastProbeArc"] = (int)LastProbeArc;
			tag["probeEscaped"] = ProbeEscapedLastTime;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			float saved = tag.GetFloat("attention");
			Attention = float.IsNaN(saved) || float.IsInfinity(saved)
				? 0f : Utils.Clamp(saved, 0f, AttentionCap());
			NightCount = Math.Max(0, tag.GetInt("nightCount"));
			LastProbeNight = tag.ContainsKey("lastProbeNight") ? tag.GetInt("lastProbeNight") : -10;
			int savedArc = tag.GetInt("lastProbeArc");
			LastProbeArc = Enum.IsDefined(typeof(EntryArc), savedArc)
				? (EntryArc)savedArc : EntryArc.West;
			ProbeEscapedLastTime = tag.GetBool("probeEscaped");
		}

		public override void NetSend(BinaryWriter writer) => WriteState(writer);

		public override void NetReceive(BinaryReader reader) => ReadState(reader);
	}
}
