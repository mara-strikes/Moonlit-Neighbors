using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.UI;

namespace MoonlitNeighbors.Common.Debug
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
		private static bool PolicyMode =>
			Environment.GetEnvironmentVariable("HYSTEST_POLICY") == "1";
		private static string SoakStage =>
			Environment.GetEnvironmentVariable("HYSTEST_SOAK") ?? "";
		private static bool DarkMode =>
			Environment.GetEnvironmentVariable("HYSTEST_DARK") == "1";
		private static bool EarnedMode =>
			Environment.GetEnvironmentVariable("HYSTEST_EARNED") == "1";
		// Earned-progression state machine (#64): natural ticking
		// with SeatBot player, clock accelerated x60 (disclosed rig
		// speed only). Progression flags are NOT set by the harness:
		// Eye/Wall/Plantera are spawned and killed, vanilla death
		// code sets downedBoss1/hardMode/downedPlantBoss, boss-kill
		// attention (+12) is earned through OnKill. Each stage then
		// waits for a real probe/raid cycle, kills the raid squad,
		// and logs payout coins. Compat stack = whatever mods the
		// rig save has enabled; mod list is logged at setup.
		private static int earnedStage = -1; // -1 setup, 0 eye, 1 wall, 2 plantera, 3 done
		private static int earnedTick;
		private static int earnedStageStartDay;
		private static bool earnedRaidSeen;
		private static bool earnedProbeSeen;
		private static long earnedCoinsBefore;
		private static int earnedExceptions;
		// Dark-cave state machine (natural ticking, SeatBot player).
		private static int darkPhase;
		private static int darkTick;
		private static int darkEnemy = -1;
		private static float darkMinDist;
		private static int darkCaveY;
		private static readonly System.Collections.Generic.List<(int x,int y)> TdDoors = new();

		private static void Log(string msg) =>
			ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().Logger.Info("[HYSTEST] " + msg);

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

		// #73 resolver fixtures: pure AiPolicy.Resolve calls with
		// synthetic traits, no NPC instances, so precedence, caps,
		// the leader floor and safety exclusions are proven without
		// a live fight. Layers are restored afterwards.
		private static void RunPolicyFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"POLICYFIXTURE PASS {name}"); }
				else { fail++; Log($"POLICYFIXTURE FAIL {name}"); }
			}
			EnemyTraits Fighter() => new EnemyTraits
			{
				Movement = MovementFamily.Ground,
				Attack = AttackStyle.Contact,
				Handling = Handling.Steerable,
				Humanoid = true, LifeMax = 200, Damage = 20
			};
			try
			{
				// Empty rules: native tier passes through untouched.
				var p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("empty-rules-native", p.Tier == Intelligence.Cunning &&
					!p.Released && p.SourceKind == PolicySourceKind.Inherited);

				// Server all-rule applies, then a world type rule
				// overrides it, then a session group rule does NOT
				// beat the world type rule (layer before kind).
				AiPolicy.Server.All = HostileSetting.Instinct;
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("server-all", p.Tier == Intelligence.Instinct &&
					p.Layer == PolicyLayer.Server &&
					p.SourceKind == PolicySourceKind.All);
				AiPolicy.World.Compile(100, new[] { 42 },
					new[] { HostileSetting.Tactician });
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("world-type-over-server-all",
					p.Tier == Intelligence.Tactician &&
					p.Layer == PolicyLayer.World &&
					p.SourceKind == PolicySourceKind.Type);
				AiPolicy.Session.Groups[(int)AiGroup.Humanoid] =
					HostileSetting.Instinct;
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("session-group-over-world-type",
					p.Tier == Intelligence.Instinct &&
					p.Layer == PolicyLayer.Session &&
					p.SourceKind == PolicySourceKind.Group);
				AiPolicy.Session.Groups[(int)AiGroup.Humanoid] =
					HostileSetting.Inherit;

				// Vanilla releases entirely.
				AiPolicy.World.Compile(100, new[] { 42 },
					new[] { HostileSetting.Vanilla });
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("vanilla-releases", p.Released &&
					p.Tier == Intelligence.Dumb);
				AiPolicy.World.Compile(100, null, null);

				// Safety exclusion beats a Tactician type rule.
				var boss = Fighter(); boss.Handling = Handling.Exempt;
				AiPolicy.Server.Compile(100, new[] { 42 },
					new[] { HostileSetting.Tactician });
				p = AiPolicy.Resolve(42, 0, boss,
					Intelligence.Cunning, true, HostileSetting.Inherit);
				Check("exempt-beats-rule", p.Released &&
					p.Clamp == PolicyClamp.Exempt);
				AiPolicy.Server.Compile(100, null, null);
				AiPolicy.Server.All = HostileSetting.Inherit;

				// Ambient-only promotion caps at Instinct.
				var unknown = Fighter();
				unknown.Handling = Handling.AmbientOnly; unknown.Humanoid = false;
				AiPolicy.Server.All = HostileSetting.Tactician;
				p = AiPolicy.Resolve(42, 0, unknown,
					Intelligence.Dumb, false, HostileSetting.Inherit);
				Check("ambient-cap", p.Tier == Intelligence.Instinct &&
					p.Clamp == PolicyClamp.AmbientOnlyCap);

				// Slime family caps at Instinct even as leader.
				p = AiPolicy.Resolve(42, 1, Fighter(),
					Intelligence.Dumb, true, HostileSetting.Inherit);
				Check("slime-cap-no-leader-tactics",
					p.Tier == Intelligence.Instinct);

				// Leader floor: steerable fighter floored to
				// Cunning; player cap applied after the floor
				// still wins and reports PlayerCap.
				AiPolicy.Server.All = HostileSetting.Inherit;
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Instinct, true, HostileSetting.Inherit);
				Check("leader-floor", p.Tier == Intelligence.Cunning);
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Instinct, true, HostileSetting.Instinct);
				Check("player-cap-after-floor",
					p.Tier == Intelligence.Instinct &&
					p.Clamp == PolicyClamp.PlayerCap);

				// Orphaned / invalid type ids never index blindly.
				AiPolicy.World.Compile(10, new[] { -3, 999 },
					new[] { HostileSetting.Tactician, HostileSetting.Tactician });
				p = AiPolicy.Resolve(5, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("orphan-ids-inactive",
					p.Tier == Intelligence.Cunning &&
					p.SourceKind == PolicySourceKind.Inherited);
				AiPolicy.World.Compile(0, null, null);
			}
			catch (Exception e)
			{
				fail++;
				Log("POLICYFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				AiPolicy.Server.Clear();
				AiPolicy.World.Clear();
				AiPolicy.Session.Clear();
				AiPolicy.BumpRevision();
			}
			Log($"POLICYFIXTURE DONE pass={pass} fail={fail}");
			RunSettingsFixtures();
		}

		// #74 fixtures: stable identity round-trip, world rule
		// storage, two-world isolation, orphaned rules staying
		// inactive, and session rules dying with the world.
		private static void RunSettingsFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"SETTINGSFIXTURE PASS {name}"); }
				else { fail++; Log($"SETTINGSFIXTURE FAIL {name}"); }
			}
			try
			{
				int slime = Terraria.ID.NPCID.GreenSlime;
				Check("identity-roundtrip",
					AiSettingsSystem.TryIdentity(slime, out string mod, out string name) &&
					mod == "" && AiSettingsSystem.ResolveType(mod, name) == slime);
				Check("identity-negative",
					!AiSettingsSystem.TryIdentity(-2000, out _, out _) &&
					AiSettingsSystem.TryIdentity(-1, out _, out _));

				Check("world-rule-set",
					AiSettingsSystem.SetWorldTypeRule(slime, HostileSetting.Vanilla) &&
					AiSettingsSystem.WorldTypeRule(slime) == HostileSetting.Vanilla);
				Check("world-rule-count", AiSettingsSystem.WorldRuleCount == 1);

				// Simulated world switch: ClearWorld wipes the
				// delta, so world B never sees world A's rule.
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();
				Check("world-isolation",
					AiSettingsSystem.WorldRuleCount == 0 &&
					AiSettingsSystem.WorldTypeRule(slime) == HostileSetting.Inherit);

				// A stored rule for missing content compiles to
				// nothing and stays stored.
				var tag = new Terraria.ModLoader.IO.TagCompound();
				ModContent.GetInstance<AiSettingsSystem>().SaveWorldData(tag);
				Check("save-version", tag.GetInt("aiVersion") ==
					AiSettingsSystem.WorldDataVersion);

				// Session rule applies, then dies on unload.
				AiSettingsSystem.SetSessionTypeRule(slime, HostileSetting.Tactician);
				Check("session-applies",
					AiPolicy.Session.ForType(slime) == HostileSetting.Tactician);
				AiSettingsSystem.ClearSession();
				Check("session-clears",
					AiPolicy.Session.ForType(slime) == HostileSetting.Inherit);

				// Server refresh from the live config compiles
				// without throwing and bumps the revision.
				int before = AiPolicy.Revision;
				AiSettingsSystem.RefreshServer();
				Check("server-refresh-revision", AiPolicy.Revision > before);
			}
			catch (Exception e)
			{
				fail++;
				Log("SETTINGSFIXTURE EXCEPTION: " + e);
			}
			Log($"SETTINGSFIXTURE DONE pass={pass} fail={fail}");
			RunReleaseFixtures();
		}

		// #75/#76 fixtures: recruitment Vanilla check layering
		// and friendly per-type policy resolution.
		private static void RunReleaseFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"RELEASEFIXTURE PASS {name}"); }
				else { fail++; Log($"RELEASEFIXTURE FAIL {name}"); }
			}
			try
			{
				int slime = Terraria.ID.NPCID.GreenSlime;
				int guide = Terraria.ID.NPCID.Guide;
				Check("recruit-default-eligible",
					!AiPolicy.TypeSetToVanilla(slime));
				AiSettingsSystem.SetWorldTypeRule(slime, HostileSetting.Vanilla);
				Check("recruit-world-vanilla",
					AiPolicy.TypeSetToVanilla(slime));
				// A session rule above the world rule re-allows it.
				AiSettingsSystem.SetSessionTypeRule(slime, HostileSetting.Cunning);
				Check("recruit-session-overrides",
					!AiPolicy.TypeSetToVanilla(slime));
				AiSettingsSystem.ClearSession();
				Check("recruit-world-again",
					AiPolicy.TypeSetToVanilla(slime));
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();
				Check("recruit-cleared", !AiPolicy.TypeSetToVanilla(slime));

				// Friendly: default is the designed behaviour.
				Check("town-default-full",
					FriendlyPolicy.EffectiveTownFor(guide) ==
					TownSetting.FullReactions);
				AiSettingsSystem.SetWorldTownTypeRule(guide, TownSetting.ShelterOnly);
				Check("town-world-shelter",
					FriendlyPolicy.EffectiveTownFor(guide) ==
					TownSetting.ShelterOnly);
				AiSettingsSystem.SetSessionTownTypeRule(guide, TownSetting.Vanilla);
				Check("town-session-vanilla",
					FriendlyPolicy.EffectiveTownFor(guide) ==
					TownSetting.Vanilla);
				AiSettingsSystem.ClearSession();
				Check("town-back-to-world",
					FriendlyPolicy.EffectiveTownFor(guide) ==
					TownSetting.ShelterOnly);
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();

				int bunny = Terraria.ID.NPCID.Bunny;
				AiSettingsSystem.SetWorldCritterTypeRule(bunny, CritterSetting.WarningsOnly);
				Check("critter-world-warnings",
					FriendlyPolicy.EffectiveCritterFor(bunny) ==
					CritterSetting.WarningsOnly);
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();
				Check("critter-cleared",
					FriendlyPolicy.EffectiveCritterFor(bunny) ==
					CritterSetting.FullReactions);
			}
			catch (Exception e)
			{
				fail++;
				Log("RELEASEFIXTURE EXCEPTION: " + e);
			}
			Log($"RELEASEFIXTURE DONE pass={pass} fail={fail}");
			RunMutationFixtures();
		}

		// #77 fixtures: the rig is a dedicated server, so the
		// public Apply must deny (no connected player is host);
		// the validated core is exercised directly for apply,
		// stale revision, undo and stale undo.
		private static void RunMutationFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"MUTATIONFIXTURE PASS {name}"); }
				else { fail++; Log($"MUTATIONFIXTURE FAIL {name}"); }
			}
			try
			{
				int slime = Terraria.ID.NPCID.GreenSlime;
				var request = new AiChangeRequest
				{
					Type = slime,
					Kind = AiRuleKind.Hostile,
					Scope = AiScope.Session,
					Setting = (int)HostileSetting.Vanilla,
					ExpectedRevision = AiPolicy.Revision
				};
				Check("dedicated-denies",
					AiMutation.Apply(request, 3) == MutationResult.Denied);
				Check("apply-validated",
					AiMutation.ApplyValidated(request, 3) == MutationResult.Applied &&
					AiPolicy.Session.ForType(slime) == HostileSetting.Vanilla);
				Check("stale-rejected",
					AiMutation.ApplyValidated(request, 3) ==
					MutationResult.StaleRevision);
				request.ExpectedRevision = AiPolicy.Revision;
				request.Setting = 99;
				Check("invalid-setting",
					AiMutation.ApplyValidated(request, 3) == MutationResult.Invalid);
				request.Setting = (int)HostileSetting.Cunning;
				Check("second-apply",
					AiMutation.ApplyValidated(request, 4) == MutationResult.Applied);
				// Sender 3's undo is now stale: sender 4 changed
				// state after it.
				Check("stale-undo",
					AiMutation.UndoValidated(3) == MutationResult.StaleRevision);
				Check("undo-current",
					AiMutation.UndoValidated(4) == MutationResult.Applied &&
					AiPolicy.Session.ForType(slime) == HostileSetting.Vanilla);
				AiSettingsSystem.ClearSession();
				Check("cleared",
					AiPolicy.Session.ForType(slime) == HostileSetting.Inherit);
			}
			catch (Exception e)
			{
				fail++;
				Log("MUTATIONFIXTURE EXCEPTION: " + e);
			}
			Log($"MUTATIONFIXTURE DONE pass={pass} fail={fail}");
			RunCatalogFixtures();
		}

		// #78/#79/#80 fixtures: catalog filtering at 1k and 10k
		// synthetic rows (with timings), the recent ring, and an
		// atomic copy/paste batch with undo.
		private static void RunCatalogFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"CATALOGFIXTURE PASS {name}"); }
				else { fail++; Log($"CATALOGFIXTURE FAIL {name}"); }
			}
			try
			{
				foreach (int size in new[] { 1000, 10000 })
				{
					var rows = new CatalogEntry[size];
					for (int i = 0; i < size; i++)
					{
						string display = i % 97 == 0 ? "Cave Bat" : "Creature " + i;
						string internalName = i % 97 == 0 ? "CaveBat" : "Creature" + i;
						string mod = i % 3 == 0 ? "othermod" : "";
						rows[i] = new CatalogEntry
						{
							Type = i,
							DisplayName = display,
							InternalName = internalName,
							ModName = mod,
							SearchText = CreatureCatalog.Normalize(
								display + " " + internalName + " " + mod),
							Category = CreatureCategory.Hostile
						};
					}
					var results = new System.Collections.Generic.List<int>();
					var watch = System.Diagnostics.Stopwatch.StartNew();
					CreatureCatalog.FilterEntries(rows, "cave bat",
						CreatureCategory.None, results);
					watch.Stop();
					int expected = (size + 96) / 97;
					Check($"scale-{size}-search",
						results.Count == expected);
					Log($"CATALOGFIXTURE scale={size} searchMs={watch.ElapsedMilliseconds} hits={results.Count}");
					CreatureCatalog.FilterEntries(rows, "othermod",
						CreatureCategory.None, results);
					Check($"scale-{size}-modfilter", results.Count > 0);
					CreatureCatalog.FilterEntries(rows, "zzz-no-match",
						CreatureCategory.None, results);
					Check($"scale-{size}-empty", results.Count == 0);
				}

				// Recent ring: bounded, newest first, dedupes head.
				RecentCreatures.Clear();
				for (int i = 0; i < 20; i++)
					RecentCreatures.Record(100 + i, true, i);
				Check("recent-bounded", RecentCreatures.Count == RecentCreatures.Capacity);
				Check("recent-newest-first", RecentCreatures.At(0).Type == 119);
				RecentCreatures.Record(119, true, 99);
				Check("recent-head-dedupe", RecentCreatures.Count == RecentCreatures.Capacity &&
					RecentCreatures.At(0).Tick == 99);
				RecentCreatures.Record(0, false, 100);
				Check("recent-unknown-kept", !RecentCreatures.At(0).Known);
				RecentCreatures.Clear();

				// Copy/paste: two hostile types, one atomic batch,
				// cross-role target skipped, batch undo restores.
				int bat = Terraria.ID.NPCID.CaveBat;
				int eye = Terraria.ID.NPCID.DemonEye;
				int guide = Terraria.ID.NPCID.Guide;
				AiSettingsSystem.SetSessionTypeRule(bat, HostileSetting.Vanilla);
				CatalogClipboard.CopyFrom(bat, CreatureCategory.Hostile);
				var skipped = new System.Collections.Generic.List<int>();
				var batch = CatalogClipboard.BuildPaste(
					new[] { eye, guide },
					new[] { CreatureCategory.Hostile, CreatureCategory.Town },
					AiScope.Session, AiPolicy.Revision, skipped);
				Check("paste-builds", batch != null && batch.Length == 1);
				Check("paste-skips-town", skipped.Count == 1 && skipped[0] == guide);
				Check("paste-applies",
					AiMutation.ApplyBatchValidated(batch, 5) == MutationResult.Applied &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Vanilla);
				Check("paste-undo-atomic",
					AiMutation.UndoValidated(5) == MutationResult.Applied &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Inherit);
				AiSettingsSystem.ClearSession();
				CatalogClipboard.Clear();
			}
			catch (Exception e)
			{
				fail++;
				Log("CATALOGFIXTURE EXCEPTION: " + e);
			}
			Log($"CATALOGFIXTURE DONE pass={pass} fail={fail}");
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
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			config.Level = MoonlitNeighborsLevel.Stirring;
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
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			config.Level = MoonlitNeighborsLevel.Frenzy;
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

		// Dark cave for mutual-darkness SeatBot check. Tunnel
		// 160 tiles below spawn, floor, no lights. SeatBot
		// teleports in via packet 13 (SEATBOT_DY_TILES=160,
		// patrol 0); phases then spawn a cunning ground fighter
		// 700px east and log verdict/range/distance:
		//  phase 0 dark player, dark enemy: Unperceived, no close
		//  phase 1 torch at player: Perceived, closes
		//  phase 2 torch at enemy only, player dark: still
		//          Unperceived (max(light) regression check)
		private static void RunDarkSetup()
		{
			int sx = Main.spawnTileX;
			darkCaveY = Math.Min(Main.spawnTileY + 160, Main.maxTilesY - 80);
			for (int x = sx - 60; x <= sx + 60; x++)
			{
				for (int yy = darkCaveY - 6; yy <= darkCaveY + 1; yy++)
					Clear(x, yy);
				Place(x, darkCaveY + 2, TileID.StoneSlab);
			}
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			config.Level = MoonlitNeighborsLevel.Stirring;
			config.MutualDarknessEnabled = true;
			config.AffinitiesEnabled = true;
			Main.dayTime = false;
			Main.time = 1000;
			Log($"dark setup caveTile={sx},{darkCaveY} level={config.Level} mutualDarkness={config.MutualDarknessEnabled}");
		}

		public override void PostUpdateWorld()
		{
			if (EarnedMode) { EarnedTick(); return; }
			if (!DarkMode || darkPhase >= 3)
				return;
			Player player = null;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player pl = Main.player[i];
				if (pl != null && pl.active && !pl.dead &&
					Math.Abs(pl.Center.Y / 16f - darkCaveY) < 12f)
					player = pl;
			}
			if (player == null)
			{
				// SeatBot position sync underground is rejected
				// by the server; teleport server-side on join.
				// Bot controls already report cave Y, so client
				// and server agree after the teleport.
				for (int i = 0; i < Main.maxPlayers; i++)
				{
					Player pl = Main.player[i];
					if (pl != null && pl.active && !pl.dead &&
						pl.Center.Y / 16f < darkCaveY - 12f)
					{
						pl.position = new Vector2(
							Main.spawnTileX * 16f, darkCaveY * 16f);
						pl.velocity = Vector2.Zero;
						Log($"dark teleported player to cave tile={Main.spawnTileX},{darkCaveY}");
					}
				}
				if ((int)Main.GameUpdateCount % 600 == 0)
					for (int i = 0; i < Main.maxPlayers; i++)
					{
						Player pl = Main.player[i];
						if (pl != null && pl.active)
							Log($"dark waiting playerTile={(int)(pl.Center.X / 16)},{(int)(pl.Center.Y / 16)} caveY={darkCaveY} dead={pl.dead}");
					}
				return; // SeatBot not in the cave yet
			}
			player.immune = true;
			player.immuneTime = 600;
			player.statLife = player.statLifeMax;
			int sx = Main.spawnTileX;
			if (darkEnemy < 0)
			{
				// Fresh enemy per phase, 700px east, same floor.
				for (int i = 0; i < Main.maxNPCs; i++)
					if (Main.npc[i].active && !Main.npc[i].townNPC &&
						!Main.npc[i].friendly)
						Main.npc[i].active = false;
				// Clear torches from previous phase.
				for (int x = sx - 60; x <= sx + 60; x++)
					for (int yy = darkCaveY - 6; yy <= darkCaveY + 1; yy++)
						if (Main.tile[x, yy].TileType == TileID.Torches)
							Clear(x, yy);
				Affinities.ClearLightCache();
				if (darkPhase == 1)
					Main.tile[sx - 3, darkCaveY].ResetToType(TileID.Torches);
				if (darkPhase == 2)
					Main.tile[sx + 41, darkCaveY].ResetToType(TileID.Torches);
				Log($"dark phase={darkPhase} torchTiles player={Main.tile[sx - 3, darkCaveY].TileType} enemy={Main.tile[sx + 41, darkCaveY].TileType} torchId={TileID.Torches}");
				Affinities.ClearLightCache();
				darkEnemy = NPC.NewNPC(new EntitySource_Misc("hystest-dark"),
					sx * 16 + 700, darkCaveY * 16, NPCID.Zombie);
				if (darkEnemy >= 0 && darkEnemy < Main.maxNPCs)
				{
					Main.npc[darkEnemy].despawnEncouraged = false;
					Main.npc[darkEnemy].timeLeft = 60 * 60 * 10;
				}
				darkTick = 0;
				darkMinDist = float.MaxValue;
				Log($"dark phase={darkPhase} spawned enemy idx={darkEnemy} playerTile={(int)(player.Center.X / 16)},{(int)(player.Center.Y / 16)}");
				return;
			}
			NPC npc = darkEnemy < Main.maxNPCs ? Main.npc[darkEnemy] : null;
			if (npc == null || !npc.active)
			{
				Log($"dark phase={darkPhase} enemy gone minDist={darkMinDist:F0} tick={darkTick} life={npc?.life} timeLeft={npc?.timeLeft} pos={npc?.Center} day={Main.dayTime} time={Main.time:F0}");
				darkEnemy = -1;
				darkPhase++;
				return;
			}
			darkTick++;
			float dist = Vector2.Distance(npc.Center, player.Center);
			darkMinDist = Math.Min(darkMinDist, dist);
			if (darkTick % 60 == 0)
			{
				PerceptionVerdict v = Perception.Evaluate(npc, player);
				Log($"dark phase={darkPhase} t={darkTick} state={v.State} range={v.Range:F0} dist={dist:F0} minDist={darkMinDist:F0} lightNpc={v.LightNpc:F2} lightPlayer={v.LightPlayer:F2} npcTarget={npc.target} velX={npc.velocity.X:F2}");
			}
			if (darkTick >= 900)
			{
				PerceptionVerdict v = Perception.Evaluate(npc, player);
				Log($"dark RESULT phase={darkPhase} state={v.State} range={v.Range:F0} startDist=700 minDist={darkMinDist:F0} endDist={dist:F0} lightNpc={v.LightNpc:F2} lightPlayer={v.LightPlayer:F2}");
				npc.active = false;
				darkEnemy = -1;
				darkPhase++;
				if (darkPhase >= 3)
					Log("HARNESS DONE");
			}
		}

		private static long CoinTotal()
		{
			long total = 0;
			for (int i = 0; i < Main.maxItems; i++)
			{
				Item it = Main.item[i];
				if (it == null || !it.active) continue;
				total += it.type switch {
					ItemID.CopperCoin => it.stack,
					ItemID.SilverCoin => it.stack * 100L,
					ItemID.GoldCoin => it.stack * 10000L,
					ItemID.PlatinumCoin => it.stack * 1000000L,
					_ => 0L
				};
			}
			return total;
		}

		private static void KillNpc(NPC npc)
		{
			if (npc == null || !npc.active) return;
			npc.life = 1;
			npc.StrikeNPC(new NPC.HitInfo {
				Damage = 999999, HitDirection = 1, Crit = true
			}, false, false);
			if (npc.active && npc.life > 0)
			{
				npc.life = 0;
				npc.checkDead();
			}
		}

		private static void RunEarnedSetup()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			config.Level = MoonlitNeighborsLevel.Frenzy;
			config.ProbesEnabled = true;
			config.ForecastEnabled = true;
			int ax = Main.spawnTileX, ay = Main.spawnTileY;
			int[] types = { NPCID.Guide, NPCID.Merchant, NPCID.Nurse, NPCID.Demolitionist, NPCID.DyeTrader, NPCID.Angler };
			for (int k = 0; k < types.Length; k++)
			{
				int i = NPC.NewNPC(new EntitySource_Misc("hystest-earned"), ax * 16 + (k - 2) * 32, ay * 16, types[k]);
				if (i >= 0 && i < Main.maxNPCs)
				{
					Main.npc[i].homeless = false;
					Main.npc[i].homeTileX = ax + (k - 2) * 2;
					Main.npc[i].homeTileY = ay;
				}
			}
			TownAnchor.Refresh();
			string mods = "";
			foreach (Mod m in ModLoader.Mods) mods += m.Name + " ";
			Main.dayTime = true;
			Main.time = 20000;
			Log($"earned setup mods=[{mods.Trim()}] era={ThreatLedger.CurrentEra()} hardMode={Main.hardMode} boss1={NPC.downedBoss1} plantera={NPC.downedPlantBoss} att={DirectorSystem.Attention:F1} housed={TownAnchor.HousedNpcCount} fresh={( !Main.hardMode && !NPC.downedBoss1 && !NPC.downedPlantBoss)}");
			earnedStage = -1;
		}

		private static Player EarnedPlayer()
		{
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player pl = Main.player[i];
				if (pl != null && pl.active && !pl.dead) return pl;
			}
			return null;
		}

		private static void EarnedAdvanceClock()
		{
			// x60 rig clock: +59 on top of the natural tick.
			Main.time += 59;
			if (Main.dayTime && Main.time >= 54000)
			{ Main.dayTime = false; Main.time -= 54000; }
			else if (!Main.dayTime && Main.time >= 32400)
			{ Main.dayTime = true; Main.time -= 32400; }
		}

		private static void EarnedBossKill(Player player, int type, string label)
		{
			int i = NPC.NewNPC(new EntitySource_Misc("hystest-earned"),
				(int)player.Center.X + 320, (int)player.Center.Y, type);
			Log($"earned stage={earnedStage} spawning {label} type={type} idx={i} eraBefore={ThreatLedger.CurrentEra()} attBefore={DirectorSystem.Attention:F1}");
			if (i >= 0 && i < Main.maxNPCs)
			{
				Main.npc[i].target = player.whoAmI;
				KillNpc(Main.npc[i]);
			}
			Log($"earned stage={earnedStage} killed {label} eraAfter={ThreatLedger.CurrentEra()} hardMode={Main.hardMode} boss1={NPC.downedBoss1} plantera={NPC.downedPlantBoss} attAfter={DirectorSystem.Attention:F1}");
		}

		private static void EarnedTick()
		{
			try { EarnedTickInner(); }
			catch (Exception e)
			{
				earnedExceptions++;
				Log($"earned EXCEPTION stage={earnedStage} tick={earnedTick}: {e.GetType().Name} {e.Message}");
			}
		}

		private static void EarnedTickInner()
		{
			if (earnedStage >= 3) return;
			Player player = EarnedPlayer();
			if (player == null)
			{
				if ((int)Main.GameUpdateCount % 600 == 0)
					Log("earned waiting for SeatBot player");
				return;
			}
			player.immune = true;
			player.immuneTime = 600;
			player.statLife = player.statLifeMax;
			earnedTick++;

			if (earnedStage == -1)
			{
				// Wealth proxy with modded gear: highest-value
				// modded item in the stack goes in the bag; the
				// multiplier must stay inside the era band.
				float before = ThreatLedger.CapabilityMultiplier(player);
				int bestType = 0; int bestValue = 0;
				for (int t = ItemID.Count; t < ItemLoader.ItemCount; t++)
				{
					Item sample = ContentSamples.ItemsByType[t];
					if (sample != null && sample.value > bestValue)
					{ bestValue = sample.value; bestType = t; }
				}
				string itemName = "none";
				if (bestType > 0)
				{
					player.inventory[10] = new Item(bestType);
					itemName = ContentSamples.ItemsByType[bestType].Name;
				}
				float after = ThreatLedger.CapabilityMultiplier(player);
				Log($"earned wealth era={ThreatLedger.CurrentEra()} capabilityBefore={before:F3} moddedItem={itemName} type={bestType} value={bestValue} capabilityAfter={after:F3} inBand={after >= 0.75f && after <= 1.25f}");
				earnedStage = 0;
				earnedTick = 0;
				earnedStageStartDay = ThreatLedger.Instance.DayCount;
				EarnedBossKill(player, NPCID.EyeofCthulhu, "EyeOfCthulhu");
				return;
			}

			EarnedAdvanceClock();

			// Observe probe/raid; fight the raid when it comes.
			int raidCount = 0;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC n = Main.npc[i];
				if (!n.active) continue;
				if (n.GetGlobalNPC<RaidNPC>().IsRaid) raidCount++;
				if ((n.type == NPCID.GoblinScout || n.type == NPCID.PirateDeckhand)
					&& !earnedProbeSeen)
				{
					earnedProbeSeen = true;
					Log($"earned stage={earnedStage} probeSeen type={n.type} day={ThreatLedger.Instance.DayCount} night={DirectorSystem.NightCount} att={DirectorSystem.Attention:F1}");
				}
			}
			if (RaidSystem.IsRaidActive && !earnedRaidSeen)
			{
				earnedRaidSeen = true;
				earnedCoinsBefore = CoinTotal();
				Log($"earned stage={earnedStage} raidSeen count={raidCount} era={ThreatLedger.CurrentEra()} day={ThreatLedger.Instance.DayCount} night={DirectorSystem.NightCount} att={DirectorSystem.Attention:F1} coinsBefore={earnedCoinsBefore}");
			}
			if (RaidSystem.IsRaidActive && earnedTick % 60 == 0)
			{
				for (int i = 0; i < Main.maxNPCs; i++)
				{
					NPC n = Main.npc[i];
					if (n.active && n.GetGlobalNPC<RaidNPC>().IsRaid)
						KillNpc(n);
				}
			}

			bool raidResolved = earnedRaidSeen && !RaidSystem.IsRaidActive;
			int daysInStage = ThreatLedger.Instance.DayCount - earnedStageStartDay;
			if (earnedTick % 600 == 0)
				Log($"earned stage={earnedStage} tick={earnedTick} day={ThreatLedger.Instance.DayCount} daysInStage={daysInStage} dayTime={Main.dayTime} time={Main.time:F0} era={ThreatLedger.CurrentEra()} att={DirectorSystem.Attention:F1} probeSeen={earnedProbeSeen} raidSeen={earnedRaidSeen} raidActive={RaidSystem.IsRaidActive} raidCount={raidCount}");
			if (!raidResolved && daysInStage < 7 && earnedTick < 60 * 600)
				return;

			Log($"earned stage={earnedStage} RESULT era={ThreatLedger.CurrentEra()} probeSeen={earnedProbeSeen} raidSeen={earnedRaidSeen} raidResolved={raidResolved} coinsBefore={earnedCoinsBefore} coinsAfter={CoinTotal()} payout={CoinTotal() - earnedCoinsBefore} daysInStage={daysInStage} exceptions={earnedExceptions}");
			earnedRaidSeen = false;
			earnedProbeSeen = false;
			earnedTick = 0;
			earnedStage++;
			earnedStageStartDay = ThreatLedger.Instance.DayCount;
			// Boss kills happen in daylight so the stage's nights
			// belong to probe/raid, not the boss.
			Main.dayTime = true;
			Main.time = 20000;
			if (earnedStage == 1)
				EarnedBossKill(player, NPCID.WallofFlesh, "WallOfFlesh");
			else if (earnedStage == 2)
				EarnedBossKill(player, NPCID.Plantera, "Plantera");
			else
				Log($"earned DONE era={ThreatLedger.CurrentEra()} hardMode={Main.hardMode} boss1={NPC.downedBoss1} plantera={NPC.downedPlantBoss} exceptions={earnedExceptions}\nHARNESS DONE");
		}

		private static void Run()
		{
			if (PolicyMode) { RunPolicyFixtures(); return; }
			if (EarnedMode) { RunEarnedSetup(); return; }
			if (ClassifyMode) { RunClassify(); return; }
			if (DarkMode) { RunDarkSetup(); return; }
			if (SoakStage.Length > 0) { RunSoak(); return; }
			// Fresh world should only have the Guide; clear any town NPCs
			// so layouts do not accumulate across runs.
			for (int i = 0; i < Main.maxNPCs; i++)
				if (Main.npc[i].active && Main.npc[i].townNPC) Main.npc[i].active = false;

			var (ax, ay) = BuildLayout();
			Vector2 anchor = new Vector2(ax * 16f, ay * 16f);
			Log($"layout={Layout} anchorTile={ax},{ay} solidAtAnchor={SolidAt(anchor)}");

			Main.hardMode = true; // bigger era budget so waves are real
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			config.Level = MoonlitNeighborsLevel.FullMoon;
			config.ProbesEnabled = true;
			config.ForecastEnabled = true;
			if (TdMode)
			{
				Presets.Apply(MoonlitNeighborsPreset.HoldTheTown);
				config.Level = MoonlitNeighborsLevel.FullMoon;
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
