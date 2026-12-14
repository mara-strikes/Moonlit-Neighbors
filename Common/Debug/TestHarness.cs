using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Hysteria.Common.Ambient;
using Hysteria.Common.Config;
using Hysteria.Common.Ledger;
using Hysteria.Common.Systems;
using Hysteria.Common.Features;
using Hysteria.Common.NPCs;

namespace Hysteria.Common.Debug
{
	// Rig-only behaviour test harness. Not for release builds.
	// Empty dedicated servers hibernate, so this drives the systems and
	// NPC updates manually from a thread after world load.
	// HYSTEST_LAYOUT = shoebox | sky | underground | platform
	public class TestHarness : ModSystem
	{
		private static string Layout =>
			Environment.GetEnvironmentVariable("HYSTEST_LAYOUT") ?? "shoebox";
		private static bool PerfMode => Environment.GetEnvironmentVariable("HYSTEST_PERF") == "1";
		private static bool TdMode =>
			Environment.GetEnvironmentVariable("HYSTEST_TD") == "1";
		private static bool EconMode =>
			Environment.GetEnvironmentVariable("HYSTEST_ECON") == "1";
		private static bool ClassifyMode =>
			Environment.GetEnvironmentVariable("HYSTEST_CLASSIFY") == "1";
		private static string SoakStage =>
			Environment.GetEnvironmentVariable("HYSTEST_SOAK") ?? "";
		private static readonly System.Collections.Generic.List<(int x,int y)> TdDoors = new();

		private static void Log(string msg) =>
			ModContent.GetInstance<global::Hysteria.Hysteria>().Logger.Info("[HYSTEST] " + msg);

		public override void OnWorldLoad()
		{
			Log($"world loaded layout={Layout} dayTime={Main.dayTime} time={Main.time} spawn={Main.spawnTileX},{Main.spawnTileY} world={Main.maxTilesX}x{Main.maxTilesY}");
			System.Threading.Tasks.Task.Run(async () =>
			{
				await System.Threading.Tasks.Task.Delay(3000);
				try { Run(); }
				catch (Exception e) { Log("HARNESS EXCEPTION: " + e); }
			});
		}

		private static void Step(int ticks)
		{
			var director = ModContent.GetInstance<DirectorSystem>();
			var raid = ModContent.GetInstance<RaidSystem>();
			var forecast = ModContent.GetInstance<ForecastSystem>();
			var threat = ModContent.GetInstance<ThreatCache>();
			for (int t = 0; t < ticks; t++)
			{
				Main.time += 1;
				if (Main.dayTime && Main.time >= 54000) { Main.dayTime = false; Main.time = 0; }
				else if (!Main.dayTime && Main.time >= 32400) { Main.dayTime = true; Main.time = 0; }
				director.PostUpdateWorld();
				ThreatLedger.Instance.PostUpdateWorld();
				forecast.PostUpdateWorld();
				raid.PostUpdateWorld();
				ModContent.GetInstance<DefenceSystem>().PostUpdateWorld();
				threat.PostUpdateNPCs();
				for (int i = 0; i < Main.maxNPCs; i++)
				{
					NPC n = Main.npc[i];
					if (n.active)
					{
						try { n.UpdateNPC(i); } catch (Exception e) { Log($"npc update exception type={n.type}: {e.Message}"); n.active = false; }
					}
				}
			}
		}

		private static int RaidCount(out int leaders, out string sample, Vector2 anchor)
		{
			leaders = 0; sample = "";
			int count = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC n = Main.npc[i];
				if (!n.active) continue;
				var r = n.GetGlobalNPC<RaidNPC>();
				if (!r.IsRaid) continue;
				count++;
				if (r.IsLeader) leaders++;
				if (sample.Length < 220)
					sample += $"{n.type}{(r.IsLeader ? "*" : "")}@{(int)(n.Center.X / 16)},{(int)(n.Center.Y / 16)} d={(int)(Vector2.Distance(n.Center, anchor) / 16)}t solid={SolidAt(n.Center)} retr={r.Retreating} ";
			}
			return count;
		}

		private static bool SolidAt(Vector2 worldPos)
		{
			int x = (int)(worldPos.X / 16f), y = (int)(worldPos.Y / 16f);
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY) return false;
			Tile t = Main.tile[x, y];
			return t != null && t.HasTile && Main.tileSolid[t.TileType];
		}

		private static void Snapshot(string label, Vector2 anchor)
		{
			int probes = 0, hostiles = 0, town = 0, coins = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC n = Main.npc[i];
				if (!n.active) continue;
				if (n.type == NPCID.GoblinScout || n.type == NPCID.PirateDeckhand) probes++;
				if (n.townNPC) town++;
				else if (!n.friendly && n.catchItem == 0) hostiles++;
			}
			for (int i = 0; i < Main.maxItems; i++)
				if (Main.item[i].active && Main.item[i].type == ItemID.GoldCoin) coins += Main.item[i].stack;
			int raid = RaidCount(out int leaders, out string sample, anchor);
			Log($"{label}: day={Main.dayTime} time={Main.time:F0} night={DirectorSystem.NightCount} probePlanned={DirectorSystem.ProbePlannedTonight} probes={probes} raid={raid} leaders={leaders} hostiles={hostiles} town={town} goldCoins={coins} dirAtt={DirectorSystem.Attention:F1} ledgerAtt={ThreatLedger.Instance.Attention:F1} raidSample=[{sample}]");
		}

		private static void Place(int x, int y, int type)
		{
			if (x < 1 || y < 1 || x >= Main.maxTilesX - 1 || y >= Main.maxTilesY - 1) return;
			WorldGen.PlaceTile(x, y, type, mute: true, forced: true);
		}

		private static void Clear(int x, int y)
		{
			if (x < 1 || y < 1 || x >= Main.maxTilesX - 1 || y >= Main.maxTilesY - 1) return;
			WorldGen.KillTile(x, y, noItem: true);
		}

		// Returns anchor tile for the layout and builds the minimum
		// nonsense structure. Architecture judgement is not the point;
		// housed NPCs are.
		private static (int x, int y) BuildLayout()
		{
			int sx = Main.spawnTileX, sy = Main.spawnTileY;
			switch (Layout)
			{
				case "sky":
				{
					int y = 90;
					for (int x = sx - 15; x <= sx + 15; x++) Place(x, y + 2, TileID.Platforms);
					return (sx, y);
				}
				case "underground":
				{
					int y = Math.Min(sy + 160, Main.maxTilesY - 80);
					for (int x = sx - 12; x <= sx + 12; x++)
						for (int yy = y - 6; yy <= y + 1; yy++) Clear(x, yy);
					for (int x = sx - 12; x <= sx + 12; x++) Place(x, y + 2, TileID.Platforms);
					return (sx, y);
				}
				case "platform":
				{
					for (int x = sx - 20; x <= sx + 20; x++) Place(x, sy + 2, TileID.Platforms);
					return (sx, sy);
				}
				default: // shoebox tower
				{
					for (int yy = sy - 14; yy <= sy + 2; yy++)
					{
						Place(sx - 4, yy, TileID.WoodBlock);
						Place(sx + 4, yy, TileID.WoodBlock);
					}
					for (int x = sx - 4; x <= sx + 4; x++)
					{
						Place(x, sy - 14, TileID.WoodBlock);
						Place(x, sy + 2, TileID.WoodBlock);
						Place(x, sy - 6, TileID.Platforms);
					}
					return (sx, sy - 4);
				}
			}
		}

		private static string DoorStates()
		{
			string r = "";
			foreach (var d in TdDoors)
				for (int dx = -2; dx <= 2; dx++)
					for (int dy = -3; dy <= 1; dy++)
					{
						Tile t = Main.tile[d.x + dx, d.y + dy];
						if (t.HasTile && (t.TileType == TileID.OpenDoor || t.TileType == TileID.ClosedDoor))
							r += $"{d.x + dx},{d.y + dy}:{(t.TileType == TileID.OpenDoor ? "open" : "closed")} ";
					}
			return r;
		}

		private static void BuildDefences(int ax, int ay)
		{
			// Walls + traps + wiring-ish investment around town.
			for (int x = ax - 12; x <= ax + 12; x++)
			{
				Place(x, ay + 3, TileID.StoneSlab);
				if (x % 3 == 0) Place(x, ay + 4, TileID.Traps);
			}
			for (int yy = ay - 8; yy <= ay + 3; yy++)
			{
				Place(ax - 12, yy, TileID.StoneSlab);
				Place(ax + 12, yy, TileID.StoneSlab);
			}
			// Campfire beacons on the platform line.
			foreach (int dx in new[] { -6, 0, 6 })
			{
				Place(ax + dx, ay + 2, TileID.StoneSlab);
				Place(ax + dx + 1, ay + 2, TileID.StoneSlab);
				Place(ax + dx + 2, ay + 2, TileID.StoneSlab);
				for (int i = 0; i < 3; i++)
					for (int j = 0; j < 2; j++)
					{
						Tile ct2 = Main.tile[ax + dx + i, ay + j];
						ct2.ResetToType(TileID.Campfire);
						ct2.TileFrameX = (short)(i * 18);
						ct2.TileFrameY = (short)(j * 18);
					}
				Tile ct = Main.tile[ax + dx, ay];
				Log($"td campfire dx={dx} tile={ct.TileType} frame={ct.TileFrameX},{ct.TileFrameY}");
			}
			// Two open doors in the side walls.
			foreach (int dx in new[] { -12, 12 })
			{
				int x = ax + dx;
				for (int yy = ay - 2; yy <= ay + 1; yy++) Clear(x, yy);
				Place(x, ay + 2, TileID.StoneSlab);
				Place(x, ay - 3, TileID.StoneSlab);
				for (int xx = x; xx <= x + 1; xx++)
					for (int yy = ay - 1; yy <= ay + 1; yy++)
					{
						Tile dt = Main.tile[xx, yy];
						dt.ResetToType(TileID.OpenDoor);
						dt.TileFrameX = (short)((xx - x) * 18);
						dt.TileFrameY = (short)((yy - (ay - 1)) * 18);
					}
				bool opened = true;
				Log($"td door forced opened={opened} tile={Main.tile[x, ay + 1].TileType}");
				TdDoors.Add((x, ay + 1));
				Log($"td door at {x},{ay+1} opened={opened}");
			}
		}


		private static void StepEcon(int ticks, bool injectDayInputs)
		{
			var director = ModContent.GetInstance<DirectorSystem>();
			var raid = ModContent.GetInstance<RaidSystem>();
			var forecast = ModContent.GetInstance<ForecastSystem>();
			for (int t = 0; t < ticks; t++)
			{
				Main.time += 1;
				if (Main.dayTime && Main.time >= 54000) { Main.dayTime = false; Main.time = 0; }
				else if (!Main.dayTime && Main.time >= 32400) { Main.dayTime = true; Main.time = 0; }
				// Normal early play inputs spread over the day:
				// 40 kills x 0.15 + 4 min mining (0.1 per 5 s) = 10.8/day.
				if (injectDayInputs && Main.dayTime && t % 600 == 0)
					DirectorSystem.AddAttention(10.8f / 90f);
				director.PostUpdateWorld();
				ThreatLedger.Instance.PostUpdateWorld();
				forecast.PostUpdateWorld();
				raid.PostUpdateWorld();
				// NPC updates only when something is actually out there.
				if (DirectorSystem.ProbeTonight || RaidSystem.IsRaidActive)
				{
					for (int i = 0; i < Main.maxNPCs; i++)
					{
						NPC n = Main.npc[i];
						if (n.active && !n.townNPC)
						{
							try { n.UpdateNPC(i); } catch (Exception e) { Log($"npc update exception type={n.type}: {e.Message}"); n.active = false; }
						}
					}
				}
			}
		}

		private static void RunEcon(Vector2 anchor)
		{
			var config = ModContent.GetInstance<HysteriaServerConfig>();
			config.Level = HysteriaLevel.Stirring;
			Main.hardMode = false;
			Main.bloodMoon = false; Main.eclipse = false; Main.invasionType = 0;
			Main.dayTime = true; Main.time = 0;
			Log($"econ start att={DirectorSystem.Attention:F2} night={DirectorSystem.NightCount} dayCount={ThreatLedger.Instance.DayCount} housed={TownAnchor.HousedNpcCount} level={config.Level} hardMode={Main.hardMode}");
			Snapshot("econ-day1-dawn", anchor);
			bool probeSeen = false, raidSeen = false;
			for (int day = 1; day <= 6; day++)
			{
				StepEcon(47000, injectDayInputs: true);
				Snapshot($"econ-day{day}-telegraph", anchor);
				StepEcon(7000, injectDayInputs: true); // to dusk
				Snapshot($"econ-night{day}-dusk", anchor);
				StepEcon(3600, injectDayInputs: false); // first night hour: probe/raid spawn
				Snapshot($"econ-night{day}-early", anchor);
				if (DirectorSystem.ProbeTonight) probeSeen = true;
				if (RaidSystem.IsRaidActive) raidSeen = true;
				StepEcon(32400 - 3600, injectDayInputs: false); // rest of night to dawn
				Snapshot($"econ-night{day}-dawn", anchor);
				Log($"econ day{day} done probeSeen={probeSeen} raidSeen={raidSeen} lastProbeNight={DirectorSystem.LastProbeNight} lastRaidNight={RaidSystem.LastRaidNight}");
				if (probeSeen && raidSeen) break;
			}
			Log($"econ RESULT probeSeen={probeSeen} raidSeen={raidSeen} att={DirectorSystem.Attention:F2}");
			Log("HARNESS DONE");
		}

		// Compat enumeration: spawn every ModNPC type from every loaded
		// mod, classify it, assert no unregistered modded enemy is ever
		// MayFlee/Steerable (unknown modded = AmbientOnly/Exempt only).
		private static void RunClassify()
		{
			int sx = Main.spawnTileX, sy = Main.spawnTileY;
			Main.player[0].active = true;
			Main.player[0].name = "hystest-dummy";
			Main.player[0].position = new Vector2(sx * 16f, sy * 16f);
			Main.player[0].statLife = Main.player[0].statLifeMax = 1000;
			Main.player[0].immune = true;
			Main.player[0].immuneTime = 100000;

			var byMod = new System.Collections.Generic.Dictionary<string, int>();
			var byHandling = new System.Collections.Generic.Dictionary<string, int>();
			var violations = new System.Collections.Generic.List<string>();
			var failures = new System.Collections.Generic.List<string>();
			int total = 0, spawned = 0, classified = 0, registered = 0;
			int spawnFailed = 0, exceptions = 0;

			foreach (ModNPC modNpc in ModContent.GetContent<ModNPC>())
			{
				total++;
				string modName = modNpc.Mod?.Name ?? "?";
				byMod[modName] = byMod.TryGetValue(modName, out int mc) ? mc + 1 : 1;
				int idx = -1;
				try
				{
					idx = NPC.NewNPC(new EntitySource_Misc("hystest-classify"),
						sx * 16, (sy - 4) * 16, modNpc.Type);
					if (idx < 0 || idx >= Main.maxNPCs || !Main.npc[idx].active)
					{
						spawnFailed++;
						if (failures.Count < 40)
							failures.Add($"{modName}/{modNpc.Name} type={modNpc.Type} spawnIdx={idx}");
						continue;
					}
					spawned++;
					NPC npc = Main.npc[idx];
					EnemyTraits t = TraitClassifier.Classify(npc);
					classified++;
					if (t.IsRegistered) registered++;
					string h = t.Handling.ToString();
					byHandling[h] = byHandling.TryGetValue(h, out int hc) ? hc + 1 : 1;
					if (t.IsModded && !t.IsRegistered &&
						(t.Handling == Handling.MayFlee || t.Handling == Handling.Steerable))
						violations.Add($"{modName}/{modNpc.Name} type={modNpc.Type} handling={h} humanoid={t.Humanoid} boss={t.IsBoss} friendly={t.IsFriendly} town={t.IsTown} critter={t.IsCritter} segment={t.IsSegment} event={t.IsEventEnemy}");
				}
				catch (Exception e)
				{
					exceptions++;
					if (failures.Count < 40)
						failures.Add($"{modName}/{modNpc.Name} type={modNpc.Type} EXCEPTION {e.GetType().Name}: {e.Message}");
				}
				finally
				{
					// Clear the spawned NPC plus anything it brought
					// with it (segments, minions, town slots).
					for (int i = 0; i < Main.maxNPCs; i++)
						if (Main.npc[i].active)
							Main.npc[i].active = false;
				}
			}

			string mods = "";
			foreach (var kv in byMod) mods += $"{kv.Key}={kv.Value} ";
			string handlings = "";
			foreach (var kv in byHandling) handlings += $"{kv.Key}={kv.Value} ";
			Log($"classify mods=[{mods.Trim()}]");
			Log($"classify total={total} spawned={spawned} classified={classified} registered={registered} spawnFailed={spawnFailed} exceptions={exceptions} violations={violations.Count}");
			Log($"classify handling=[{handlings.Trim()}]");
			foreach (string v in violations) Log("classify VIOLATION " + v);
			foreach (string f in failures) Log("classify FAILURE " + f);
			Log($"classify RESULT pass={violations.Count == 0 && exceptions == 0} violations={violations.Count} exceptions={exceptions}");
			Log("HARNESS DONE");
		}

		// Compat soak: set progression stage + seed attention + housed town,
		// then hands off. SeatBot joins as real player, world ticks naturally.
		private static void RunSoak()
		{
			string stage = SoakStage;
			Main.hardMode = stage != "pre";
			NPC.downedBoss1 = stage != "pre";
			NPC.downedPlantBoss = stage == "plantera";
			var config = ModContent.GetInstance<HysteriaServerConfig>();
			config.Level = HysteriaLevel.Frenzy;
			config.ProbesEnabled = true;
			config.ForecastEnabled = true;
			int ax = Main.spawnTileX, ay = Main.spawnTileY;
			int[] types = { NPCID.Guide, NPCID.Merchant, NPCID.Nurse, NPCID.Demolitionist, NPCID.DyeTrader, NPCID.Angler };
			for (int k = 0; k < types.Length; k++)
			{
				int i = NPC.NewNPC(new EntitySource_Misc("hystest-soak"), ax * 16 + (k - 2) * 32, ay * 16, types[k]);
				if (i >= 0 && i < Main.maxNPCs)
				{
					Main.npc[i].homeless = false;
					Main.npc[i].homeTileX = ax + (k - 2) * 2;
					Main.npc[i].homeTileY = ay;
				}
			}
			TownAnchor.Refresh();
			DirectorSystem.AddAttention(35f);
			Main.moonPhase = 0;
			Main.dayTime = true;
			Main.time = 46500;
			Log($"soak stage={stage} era={ThreatLedger.CurrentEra()} hardMode={Main.hardMode} plantera={NPC.downedPlantBoss} att={DirectorSystem.Attention:F1} housed={TownAnchor.HousedNpcCount} time={Main.time}");
		}

		private static void Run()
		{
			if (ClassifyMode) { RunClassify(); return; }
			if (SoakStage.Length > 0) { RunSoak(); return; }
			// Fresh world should only have the Guide; clear any town NPCs
			// so layouts do not accumulate across runs.
			for (int i = 0; i < Main.maxNPCs; i++)
				if (Main.npc[i].active && Main.npc[i].townNPC) Main.npc[i].active = false;

			var (ax, ay) = BuildLayout();
			Vector2 anchor = new Vector2(ax * 16f, ay * 16f);
			Log($"layout={Layout} anchorTile={ax},{ay} solidAtAnchor={SolidAt(anchor)}");

			Main.hardMode = true; // bigger era budget so waves are real
			var config = ModContent.GetInstance<HysteriaServerConfig>();
			config.Level = HysteriaLevel.Hysteria;
			config.ProbesEnabled = true;
			config.ForecastEnabled = true;
			if (TdMode)
			{
				Presets.Apply(HysteriaPreset.HoldTheTown);
				config.Level = HysteriaLevel.Hysteria;
				BuildDefences(ax, ay);
				Log($"td preset={Presets.CurrentPreset} tdEnabled={DefenceSystem.TowerDefenceActive} doors={TdDoors.Count} doorStates={DoorStates()}");
			}

			Main.player[0].active = true;
			Main.player[0].name = "hystest-dummy";
			Main.player[0].position = anchor;
			Main.player[0].statLife = Main.player[0].statLifeMax = 1000;
			Main.player[0].immune = true;
			Main.player[0].immuneTime = 100000;

			int[] types = { NPCID.Guide, NPCID.Merchant, NPCID.Nurse };
			for (int k = 0; k < types.Length; k++)
			{
				int i = NPC.NewNPC(new EntitySource_Misc("hystest"), ax * 16 + (k - 1) * 32, ay * 16, types[k]);
				if (i >= 0 && i < Main.maxNPCs)
				{
					Main.npc[i].homeless = false;
					Main.npc[i].homeTileX = ax + (k - 1) * 2;
					Main.npc[i].homeTileY = ay;
					Main.npc[i].position = new Vector2((ax + (k - 1) * 2) * 16f, ay * 16f);
				}
			}
			TownAnchor.Refresh();
			Log($"town hasTown={TownAnchor.HasTown} housed={TownAnchor.HousedNpcCount} anchorWorld={TownAnchor.AnchorWorld} raidAnchor={RaidSystem.TownAnchor()}");


			if (PerfMode)
			{
				for (int k = 0; k < 150; k++)
				{
					int i = NPC.NewNPC(new EntitySource_Misc("hystest"), ax * 16 + (k % 30 - 15) * 32, ay * 16 - 64, NPCID.Zombie);
					if (i >= 0 && i < Main.maxNPCs)
					{
						Main.npc[i].despawnEncouraged = false;
						SteerGlobalNPC.SetSteer(Main.npc[i], SteerMode.BiasToward, anchor, 0.3f, 100000);
					}
				}
				var sw = System.Diagnostics.Stopwatch.StartNew();
				Step(600);
				sw.Stop();
				Log($"perf npcs=150 ticks=600 totalMs={sw.ElapsedMilliseconds} msPerTick={sw.ElapsedMilliseconds / 600.0:F3}");
				sw.Restart(); Step(600); sw.Stop();
				Log($"perf2 totalMs={sw.ElapsedMilliseconds} msPerTick={sw.ElapsedMilliseconds / 600.0:F3} frameEma={PerfSystem.FrameMsEma:F2} degraded={PerfSystem.Degraded}");
				return;
			}

			if (EconMode) { RunEcon(anchor); return; }
			DirectorSystem.AddAttention(40f);
			ThreatLedger.Instance.AddAttention(200f);
			Main.moonPhase = 0; // full moon: forecast line guaranteed if attention high
			Main.dayTime = true;
			Main.time = 46500; // before telegraph window (>47000) and dusk
			Snapshot("setup", anchor);

			Step(1200); // telegraph at >47000, still daytime
			Snapshot("telegraph-window", anchor);

			Step(8000); // through dusk (54000) into night: forecast, probe, raid wave 1+2
			Snapshot("raid-start", anchor);

			if (TdMode)
			{
				Step(600); // let defence scan + barricade fire
				Log($"td rating={DefenceSystem.DefenceRating:F3} budgetMult={DefenceSystem.BudgetMultiplier:F3} payoutMult={DefenceSystem.PayoutMultiplier:F3} doorsDuringRaid={DoorStates()}");
				// Beacon slow: park a raider by a campfire, set velocity,
				// drive only DefenceSystem (no NPC update) for 30 calls.
				for (int i = 0; i < Main.maxNPCs; i++)
				{
					NPC n = Main.npc[i];
					if (!n.active || !n.GetGlobalNPC<RaidNPC>().IsRaid) continue;
					n.position = new Vector2(ax * 16f, (ay + 1) * 16f);
					n.velocity = new Vector2(10f, 0f);
					float before = n.velocity.Length();
					var def = ModContent.GetInstance<DefenceSystem>();
					for (int k = 0; k < 30; k++) def.PostUpdateWorld();
					Log($"td beaconSlow before={before:F2} after={n.velocity.Length():F2}");
					break;
				}
				// Mid-raid tribute buy-off: drop 5 gold at anchor.
				int item = Item.NewItem(new EntitySource_Misc("hystest"), anchor, ItemID.GoldCoin, 5);
				Log($"td tribute dropped item={item}");
				Step(600);
				Snapshot("td-after-tribute", anchor);
				Step(7200);
				Snapshot("td-retreat", anchor);
				Log($"td doorsAfterRaid={DoorStates()}");
				Log("HARNESS DONE");
				return;
			}
			Step(3600); // persistence over time/distance
			Snapshot("raid-persist", anchor);

			// Kill leader + half the squad: morale break, retreat, payout.
			int killed = 0, seen = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC n = Main.npc[i];
				if (!n.active) continue;
				var r = n.GetGlobalNPC<RaidNPC>();
				if (!r.IsRaid) continue;
				if (r.IsLeader || seen++ % 2 == 0)
				{
					Log($"killing raid npc type={n.type} leader={r.IsLeader} name={n.GivenName} life={n.life}/{n.lifeMax}");
					n.life = 1;
					n.StrikeNPC(new NPC.HitInfo { Damage = 99999, Knockback = 0f, HitDirection = 1 });
					killed++;
				}
			}
			Log($"killed={killed}");
			Snapshot("after-kills", anchor);

			Step(7200); // retreat + despawn + EndRaid payout
			Snapshot("retreat", anchor);

			Step(7200);
			Snapshot("late-night", anchor);
			Log("HARNESS DONE");
		}
	}
}
