using System;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using Microsoft.Xna.Framework;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.Chat;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Features
{
	// Hollow Hours: the rare night the world feels wrong. Temporal-storm
	// energy, anti-masochism rules: forecast a minute ahead by flicker
	// and one plain line, spawn pool remixes to out-of-place existing
	// enemies (no new enemies, ever), ends at dawn or when the player
	// is inside a proper house. Atmosphere and a choice, not a meter
	// punishing you for existing. One night, one owner: never stacks
	// on blood moon / eclipse / invasion / boss nights.
	public class HollowHoursSystem : ModSystem
	{
		public static bool Active { get; private set; }
		public static bool ForecastTonight { get; private set; }

		private int lastHollowDay = -100;
		private bool decidedToday;
		private bool announcedForecast;

		// Rare. Roughly one night in twelve at Stirring, a bit more
		// when the world is already loud, never two close together.
		private const int MinGapDays = 5;

		public const byte SyncPacketId = 0xD2;

		public override void ClearWorld()
		{
			Active = false;
			ForecastTonight = false;
			decidedToday = false;
			announcedForecast = false;
			lastHollowDay = -100;
		}

		// LoadWorldData restores saved state; do not zero it here.
		public override void OnWorldLoad() { }

		public override void OnWorldUnload()
		{
			Active = false;
			ForecastTonight = false;
		}

		public override void PostUpdateWorld()
		{
			// Clients render synced state; they never decide it.
			// Previously client PostUpdateWorld overwrote the
			// forecast to false every tick.
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			bool enabled = config != null && config.Level != MoonlitNeighborsLevel.Calm
				&& Presets.Current.HollowHoursEnabled;

			// The kill switch works mid-night (#49): Active
			// used to ignore disable entirely, refreshing
			// alert/threat until dawn whatever the config
			// said. Turning it off ends it now, forecast
			// included, with no survival reward for a night
			// the player switched off.
			if (!enabled && (Active || ForecastTonight))
			{
				bool wasActive = Active;
				ForecastTonight = false;
				if (wasActive)
					EndHollowHour(reward: false);
				else
					Broadcast();
				return;
			}

			// Dawn ends it, whatever else is happening.
			if (Main.dayTime)
			{
				if (Active)
					EndHollowHour();
				// Decide during the day so dusk can forecast it.
				if (!decidedToday && Main.time < 1000)
				{
					decidedToday = true;
					announcedForecast = false;
					ForecastTonight = enabled && DecideTonight(config);
				Broadcast();
				}
				// Forecast flicker in the last stretch before dusk:
				// lights stutter, critters get skittish, one plain line.
				if (ForecastTonight && enabled && Main.time > 46000 &&
					config.ForecastEnabled)
					ForecastFlicker();
				return;
			}

			decidedToday = false;

			if (Active)
			{
				// Alert/threat refresh for the whole night, not
				// just the first 30 seconds.
				TownLifeSystem.SetAlert(180);
				ThreatCache.SetExternalThreat(RaidSystem.TownAnchor(), 1f, 180);
				return;
			}
			if (!ForecastTonight)
				return;
			if (!enabled || NightOwnedBySomeoneElse())
			{
				ForecastTonight = false;
				Broadcast();
				return;
			}

			// Nightfall: it starts.
			Active = true;
			ForecastTonight = false;
			Broadcast();
			lastHollowDay = ThreatLedger.Instance.DayCount;
			Announce(Loc.T("HollowForecast"));
			TownLifeSystem.SetAlert(900); // capped, refreshed while live
			ThreatCache.SetExternalThreat(RaidSystem.TownAnchor(), 1f, 900);
		}

		private bool DecideTonight(MoonlitNeighborsServerConfig config)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return false;
			if (ThreatLedger.Instance.DayCount - lastHollowDay < MinGapDays)
				return false;
			// Pre-boss worlds stay gentle. This is a hardmode-leaning
			// mood, with a small chance once probing starts.
			Era era = ThreatLedger.CurrentEra();
			if (era == Era.PreBoss)
				return false;

			float chance = config.Level switch {
				MoonlitNeighborsLevel.Frenzy => 0.10f,
				MoonlitNeighborsLevel.FullMoon => 0.14f,
				_ => 0.07f
			};
			// A loud world gets stranger nights. Capped, still rare.
			chance += Math.Min(0.05f, ThreatLedger.Instance.Attention / 400f); // rescaled economy
			return Main.rand.NextFloat() < chance;
		}

		private static bool NightOwnedBySomeoneElse()
		{
			if (Main.bloodMoon || Main.eclipse || Main.invasionType > 0)
				return true;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active && npc.boss)
					return true;
			}
			return false;
		}

		private void ForecastFlicker()
		{
			// Server decides, clients render. The flicker itself is
			// client-side light work in HollowHoursClient below; here
			// we only send the one plain warning line, once.
			if (announcedForecast || Main.netMode == NetmodeID.MultiplayerClient)
				return;
			announcedForecast = true;
			Announce(Loc.T("HollowStart"));
		}

		private void EndHollowHour(bool reward = true)
		{
			Active = false;
			TownLifeSystem.ClearAlert();
			ThreatCache.ClearExternalThreat();
			Broadcast();
			// Surviving it settles the world a little. No loot pinata,
			// no punishment either. Quiet is the reward.
			if (reward && Main.netMode != NetmodeID.MultiplayerClient)
				ThreatLedger.Instance.AddAttention(-3f);
		}

		internal static void Announce(string line) =>
			Announcer.Announce(line, new Color(200, 190, 230));

		public override void SaveWorldData(TagCompound tag)
		{
			tag["lastHollowDay"] = lastHollowDay;
			tag["active"] = Active;
			tag["forecastTonight"] = ForecastTonight;
			tag["decidedToday"] = decidedToday;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			lastHollowDay = tag.ContainsKey("lastHollowDay") ? tag.GetInt("lastHollowDay") : -100;
			Active = tag.GetBool("active");
			ForecastTonight = tag.GetBool("forecastTonight");
			decidedToday = tag.GetBool("decidedToday");
		}

		private static void Broadcast()
		{
			if (Main.netMode != NetmodeID.Server || Main.gameMenu)
				return; // load-time: packet not registered yet
			ModPacket packet = ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(Active);
			packet.Write(ForecastTonight);
			packet.Send();
		}

		internal static void HandleSyncPacket(System.IO.BinaryReader reader, int whoAmI)
		{
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return;
			if (reader.BaseStream.Length - reader.BaseStream.Position < 2)
				return;
			Active = reader.ReadBoolean();
			ForecastTonight = reader.ReadBoolean();
		}

		public override void NetSend(System.IO.BinaryWriter writer)
		{
			writer.Write(Active);
			writer.Write(ForecastTonight);
		}

		public override void NetReceive(System.IO.BinaryReader reader)
		{
			Active = reader.ReadBoolean();
			ForecastTonight = reader.ReadBoolean();
		}
	}

	// Spawn remix: while a hollow hour runs, the ambient pool leans
	// out-of-place. Existing vanilla enemies only, era-gated, and the
	// total spawn pressure barely moves. Wrong, not harder.
	public class HollowHoursSpawns : GlobalNPC
	{
		public override void EditSpawnPool(System.Collections.Generic.IDictionary<int, float> pool, NPCSpawnInfo spawnInfo)
		{
			if (!HollowHoursSystem.Active ||
				!Presets.Current.HollowHoursEnabled)
				return;
			// Inside a proper house the night leaves you alone.
			if (spawnInfo.Player != null && spawnInfo.Player.ZonePeaceCandle)
				return;

			bool hardmode = Main.hardMode;
			// Things that should not be here. Weights are modest so
			// the biome still reads as itself, just wrong around
			// the edges.
			pool[NPCID.DemonEye] = pool.TryGetValue(NPCID.DemonEye, out float eye) ? eye + 0.3f : 0.3f;
			pool[NPCID.CaveBat] = pool.TryGetValue(NPCID.CaveBat, out float bat) ? bat + 0.2f : 0.2f;
			if (hardmode)
			{
				pool[NPCID.Wraith] = pool.TryGetValue(NPCID.Wraith, out float wraith) ? wraith + 0.25f : 0.25f;
				pool[NPCID.PossessedArmor] = pool.TryGetValue(NPCID.PossessedArmor, out float armor) ? armor + 0.15f : 0.15f;
			}
			else
			{
				pool[NPCID.Zombie] = pool.TryGetValue(NPCID.Zombie, out float zombie) ? zombie + 0.2f : 0.2f;
			}
		}

		public override void EditSpawnRate(Player player, ref int spawnRate, ref int maxSpawns)
		{
			if (!HollowHoursSystem.Active ||
				!Presets.Current.HollowHoursEnabled)
				return;
			// Barely busier. Dread is the point, not a spawn flood.
			spawnRate = Math.Max(60, (int)(spawnRate * 0.9f));
			maxSpawns += 1;
		}
	}

	// Client feel: light flicker on forecast, music ducked while it
	// runs. Ducking is done by scaling the current track's fade
	// target down; if another mod owns the music, worst case this
	// does nothing audible. Never touches the player's volume setting.
	public class HollowHoursClient : ModSystem
	{
		private int flickerTimer;

		public override void PostUpdatePlayers()
		{
			if (Main.netMode == NetmodeID.Server || Main.gameMenu)
				return;
			Player player = Main.LocalPlayer;
			if (player == null || !player.active)
				return;

			var serverConfig = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			// Client copy of the server config is synced, so the
			// kill switch gates local feel too (#49) instead of
			// flickering on until the next broadcast lands.
			bool enabled = serverConfig == null ||
				(serverConfig.Level != MoonlitNeighborsLevel.Calm &&
				 Presets.Current.HollowHoursEnabled);
			if (HollowHoursSystem.ForecastTonight && enabled && Main.dayTime && Main.time > 46000 &&
				(serverConfig == null || serverConfig.ForecastEnabled))
			{
				// Lamps stutter. A soft light around the player
				// breathing in and out sells it without a UI element.
				flickerTimer++;
				float pulse = 0.5f + 0.5f * (float)Math.Sin(flickerTimer * 0.35f);
				if (Main.rand.NextFloat() < 0.08f)
					pulse *= 0.3f; // the stutter
				Lighting.AddLight(player.Center, 0.25f * pulse, 0.22f * pulse, 0.35f * pulse);
			}

			if (HollowHoursSystem.Active && enabled && !Main.dayTime)
			{
				// Duck the music, keep the world audible. Restores
				// itself when the hollow hour ends because vanilla
				// re-raises fade targets every tick.
				int track = Main.curMusic;
				if (track >= 0 && track < Main.musicFade.Length)
					Main.musicFade[track] = Math.Min(Main.musicFade[track], 0.45f);
				Lighting.AddLight(player.Center, 0.10f, 0.09f, 0.16f);
			}
		}
	}
}
