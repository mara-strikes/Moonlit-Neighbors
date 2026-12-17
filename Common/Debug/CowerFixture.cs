using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Debug
{
	internal static class CowerFixture
	{
		private static NPC Spawn(Vector2 center, List<NPC> spawned)
		{
			int index = NPC.NewNPC(new EntitySource_Misc("hystest-cower"),
				(int)center.X, (int)center.Y, NPCID.Zombie);
			if (index < 0 || index >= Main.maxNPCs)
				throw new InvalidOperationException(
					"Cower fixture could not spawn a zombie.");
			NPC npc = Main.npc[index];
			if (npc == null || !npc.active)
				throw new InvalidOperationException(
					"Cower fixture spawn did not produce an active zombie.");
			npc.Center = center;
			npc.velocity = Vector2.Zero;
			npc.despawnEncouraged = false;
			npc.timeLeft = 60 * 60 * 10;
			spawned.Add(npc);
			return npc;
		}

		private static void KillForFixture(NPC npc)
		{
			npc.life = 0;
			npc.active = false;
			npc.GetGlobalNPC<MoraleGlobalNPC>().OnKill(npc);
		}

		private static void SetTile(int x, int y, bool solid)
		{
			if (x < 1 || y < 1 || x >= Main.maxTilesX - 1 ||
				y >= Main.maxTilesY - 1)
				return;
			if (solid)
				WorldGen.PlaceTile(x, y, TileID.Stone, mute: true, forced: true);
			else
				WorldGen.KillTile(x, y, noItem: true);
		}

		private static void SetWallColumn(int tileX, int centerTileY, bool solid)
		{
			for (int y = centerTileY - 8; y <= centerTileY + 8; y++)
				SetTile(tileX, y, solid);
		}

		private static void SetCage(int tileX, int tileY, bool solid)
		{
			for (int x = tileX - 2; x <= tileX + 2; x++)
				for (int y = tileY - 2; y <= tileY + 2; y++)
					if (x == tileX - 2 || x == tileX + 2 ||
						y == tileY - 2 || y == tileY + 2)
					{
						if (x == tileX - 2 && y == tileY)
							continue;
						SetTile(x, y, solid);
					}
		}

		private static void Deactivate(List<NPC> spawned)
		{
			for (int i = 0; i < spawned.Count; i++)
			{
				NPC npc = spawned[i];
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.MoraleCower);
				npc.active = false;
			}
			spawned.Clear();
		}

		public static void Run(Vector2 anchor, Action<string> log)
		{
			int pass = 0;
			int fail = 0;
			var spawned = new List<NPC>();
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			MoonlitNeighborsLevel oldLevel = config.Level;
			bool oldEnabled = config.CowerEnabled;
			int centerTileX = (int)(anchor.X / 16f) + 48;
			int centerTileY = (int)(anchor.Y / 16f) - 6;
			int wallTileX = centerTileX - 3;
			int cageTileX = -1;
			int cageTileY = -1;
			bool wallActive = false;
			try
			{
				void Check(string name, bool ok)
				{
					if (ok)
					{
						pass++;
						log($"COWERFIXTURE PASS {name}");
					}
					else
					{
						fail++;
						log($"COWERFIXTURE FAIL {name}");
					}
				}

				config.Level = MoonlitNeighborsLevel.Frenzy;
				config.CowerEnabled = true;

				NPC probe = Spawn(new Vector2(centerTileX * 16f,
					centerTileY * 16f), spawned);
				EnemyTraits probeTraits = TraitClassifier.Classify(probe);
				Intelligence probeTier = Behaviour.TierFor(probe, probeTraits);
				bool supported = probeTraits.Handling == Handling.MayFlee &&
					!AiPolicy.Resolve(probe, probeTraits).Released &&
					(probeTier == Intelligence.Tactician ||
					 (probeTier != Intelligence.Dumb &&
					  Behaviour.FactionPanic(
						ThreatLedger.FactionForNPC(probe)) == PanicMode.Flee));
				if (!supported)
				{
					log("COWERFIXTURE BLOCKED: zombie is not an eligible, non-Vanilla Flee witness");
					return;
				}
				Deactivate(spawned);

				Vector2 lossPos = new Vector2(centerTileX * 16f - 96f,
					centerTileY * 16f);
				Vector2 witnessPos = new Vector2(centerTileX * 16f,
					centerTileY * 16f);
				Vector2 allyPos = new Vector2(centerTileX * 16f + 72f,
					centerTileY * 16f);
				NPC loss = Spawn(lossPos, spawned);
				NPC witness = Spawn(witnessPos, spawned);
				Spawn(allyPos, spawned);
				bool visibleLine = Collision.CanHitLine(witness.Center, 1, 1,
					loss.Center, 1, 1);
				KillForFixture(loss);
				var witnessSteer = witness.GetGlobalNPC<SteerGlobalNPC>();
				Check("visible-loss-uses-cover",
					visibleLine &&
					witness.GetGlobalNPC<MoraleGlobalNPC>().IsCowering &&
					witnessSteer.Owner == SteerOwner.MoraleCower &&
					witnessSteer.Mode == SteerMode.BiasToward);
				Deactivate(spawned);

				SetWallColumn(wallTileX, centerTileY, true);
				wallActive = true;
				loss = Spawn(lossPos, spawned);
				witness = Spawn(witnessPos, spawned);
				bool wallOccludes = !Collision.CanHitLine(witness.Center, 1, 1,
					loss.Center, 1, 1);
				Check("test-wall-blocks-sight", wallOccludes);
				KillForFixture(loss);
				Check("occluded-loss-ignored",
					wallOccludes &&
					!witness.GetGlobalNPC<MoraleGlobalNPC>().IsCowering);
				SetWallColumn(wallTileX, centerTileY, false);
				wallActive = false;
				Deactivate(spawned);

				loss = Spawn(lossPos, spawned);
				witness = Spawn(witnessPos, spawned);
				KillForFixture(loss);
				witnessSteer = witness.GetGlobalNPC<SteerGlobalNPC>();
				Check("last-ally-backs-away",
					witness.GetGlobalNPC<MoraleGlobalNPC>().IsCowering &&
					witnessSteer.Owner == SteerOwner.MoraleCower &&
					witnessSteer.Mode == SteerMode.BiasToward &&
					witness.direction == Math.Sign(
						witness.Center.X - lossPos.X));
				Deactivate(spawned);

				NPC firstLoss = Spawn(lossPos, spawned);
				NPC secondLoss = Spawn(allyPos, spawned);
				witness = Spawn(witnessPos, spawned);
				KillForFixture(firstLoss);
				int firstCowerUntil = witness.GetGlobalNPC<MoraleGlobalNPC>()
					.CowerUntilTick;
				KillForFixture(secondLoss);
				Check("multiple-deaths-one-episode-one-response",
					firstCowerUntil > 0 &&
					witness.GetGlobalNPC<MoraleGlobalNPC>().CoweredThisEpisode &&
					witness.GetGlobalNPC<MoraleGlobalNPC>().CowerUntilTick ==
						firstCowerUntil);
				Deactivate(spawned);

				loss = Spawn(lossPos, spawned);
				witness = Spawn(witnessPos, spawned);
				cageTileX = (int)(witness.Center.X / 16f);
				cageTileY = (int)(witness.Center.Y / 16f);
				SetCage(cageTileX, cageTileY, true);
				bool cageLeavesSight = Collision.CanHitLine(witness.Center, 1, 1,
					lossPos, 1, 1);
				KillForFixture(loss);
				var morale = witness.GetGlobalNPC<MoraleGlobalNPC>();
				int expiresAt = morale.CowerUntilTick;
				morale.UpdateCower(witness, expiresAt);
				Check("trapped-survivor-clears",
					cageLeavesSight && expiresAt > 0 && !morale.IsCowering &&
					witness.GetGlobalNPC<SteerGlobalNPC>().Owner !=
						SteerOwner.MoraleCower);
				SetCage(cageTileX, cageTileY, false);
				cageTileX = -1;
				cageTileY = -1;
				Deactivate(spawned);

				config.Level = MoonlitNeighborsLevel.Calm;
				loss = Spawn(lossPos, spawned);
				witness = Spawn(witnessPos, spawned);
				KillForFixture(loss);
				Check("calm-disables-cower",
					!witness.GetGlobalNPC<MoraleGlobalNPC>().IsCowering);
				Deactivate(spawned);
				config.Level = MoonlitNeighborsLevel.Frenzy;

				loss = Spawn(lossPos, spawned);
				witness = Spawn(witnessPos, spawned);
				KillForFixture(loss);
				config.CowerEnabled = false;
				witness.GetGlobalNPC<MoraleGlobalNPC>().UpdateCower(
					witness, (int)Main.GameUpdateCount + 1);
				Check("live-disable-clears",
					!witness.GetGlobalNPC<MoraleGlobalNPC>().IsCowering &&
					witness.GetGlobalNPC<SteerGlobalNPC>().Owner !=
						SteerOwner.MoraleCower);
				Deactivate(spawned);

				loss = Spawn(lossPos, spawned);
				witness = Spawn(witnessPos, spawned);
				config.CowerEnabled = true;
				KillForFixture(loss);
				witness.GetGlobalNPC<MoraleGlobalNPC>().OnSpawn(witness,
					new EntitySource_Misc("hystest-cower-slot-reuse"));
				witness.GetGlobalNPC<SteerGlobalNPC>().OnSpawn(witness,
					new EntitySource_Misc("hystest-cower-slot-reuse"));
				Check("slot-reuse-clears-state",
					!witness.GetGlobalNPC<MoraleGlobalNPC>().IsCowering &&
					!witness.GetGlobalNPC<MoraleGlobalNPC>()
						.CoweredThisEpisode &&
					witness.GetGlobalNPC<SteerGlobalNPC>().Owner !=
						SteerOwner.MoraleCower);

				log($"COWERFIXTURE DONE pass={pass} fail={fail}");
			}
			finally
			{
				if (wallActive)
					SetWallColumn(wallTileX, centerTileY, false);
				if (cageTileX >= 0 && cageTileY >= 0)
					SetCage(cageTileX, cageTileY, false);
				Deactivate(spawned);
				config.Level = oldLevel;
				config.CowerEnabled = oldEnabled;
			}
		}
	}
}
