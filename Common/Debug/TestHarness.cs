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
		private static bool Enabled =>
			Environment.GetEnvironmentVariable("HYSTEST_ENABLED") == "1";
		private static string Layout =>
			Environment.GetEnvironmentVariable("HYSTEST_LAYOUT") ?? "";
		private static bool PerfMode => Environment.GetEnvironmentVariable("HYSTEST_PERF") == "1";
		private static bool ScentMode =>
			Environment.GetEnvironmentVariable("HYSTEST_SCENT") == "1";
		private static bool TdMode =>
			Environment.GetEnvironmentVariable("HYSTEST_TD") == "1";
		private static bool EconMode =>
			Environment.GetEnvironmentVariable("HYSTEST_ECON") == "1";
		private static bool ClassifyMode =>
			Environment.GetEnvironmentVariable("HYSTEST_CLASSIFY") == "1";
		private static bool PolicyMode =>
			Environment.GetEnvironmentVariable("HYSTEST_POLICY") == "1";
		private static bool TerritoryMode =>
			Environment.GetEnvironmentVariable("HYSTEST_TERRITORY") == "1";
		private static string SoakStage =>
			Environment.GetEnvironmentVariable("HYSTEST_SOAK") ?? "";
		private static bool DarkMode =>
			Environment.GetEnvironmentVariable("HYSTEST_DARK") == "1";
		private static bool EarnedMode =>
			Environment.GetEnvironmentVariable("HYSTEST_EARNED") == "1";
		private static bool DamageMode =>
			Environment.GetEnvironmentVariable("HYSTEST_DAMAGE") == "1";
		private static bool FarMode =>
			Environment.GetEnvironmentVariable("HYSTEST_FAR") == "1";
		private static bool RetreatMode =>
			Environment.GetEnvironmentVariable("HYSTEST_RETREAT") == "1";
		private static bool DamagePlayerMode =>
			Environment.GetEnvironmentVariable("HYSTEST_DAMAGEPLAYER") == "1";
		private static bool ModCallMode =>
			Environment.GetEnvironmentVariable("HYSTEST_MODCALL") == "1";
		private static bool MoraleMode =>
			Environment.GetEnvironmentVariable("HYSTEST_MORALE") == "1";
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
			if (!Enabled)
				return;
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

				// #105: a faction whose whole pool is released to
				// Vanilla must report no eligible recruits, so no raid
				// is telegraphed or launched for it. Default state is
				// eligible; an All-Vanilla rule empties every pool;
				// clearing restores eligibility.
				Check("raid-pool-default-eligible",
					RaidSystem.PoolHasEligible(Faction.Wilds));
				AiSettingsSystem.SetWorldAll(HostileSetting.Vanilla);
				Check("raid-pool-all-vanilla-empty",
					!RaidSystem.PoolHasEligible(Faction.Wilds) &&
					!RaidSystem.PoolHasEligible(Faction.Jungle));
				AiSettingsSystem.SetWorldAll(HostileSetting.Inherit);
				Check("raid-pool-restored",
					RaidSystem.PoolHasEligible(Faction.Wilds));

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
				// Paste preview (#103): describes the batch, flags
				// the change, mutates nothing, and names the no-op.
				var preview = CatalogClipboard.BuildPreview(batch);
				Check("paste-preview-shape",
					preview.Length == 1 && preview[0].Type == eye &&
					preview[0].Kind == AiRuleKind.Hostile &&
					preview[0].Setting == (int)HostileSetting.Vanilla);
				Check("paste-preview-would-change",
					preview[0].Changed &&
					preview[0].Current == (int)HostileSetting.Inherit);
				Check("paste-preview-no-mutation",
					AiPolicy.Session.ForType(eye) == HostileSetting.Inherit);
				Check("paste-preview-format",
					CatalogClipboard.FormatPreviewLine(preview[0], "Demon Eye")
					.Contains("Inherit -> Vanilla"));
				AiSettingsSystem.SetSessionTypeRule(eye, HostileSetting.Vanilla);
				var noopPreview = CatalogClipboard.BuildPreview(batch);
				Check("paste-preview-noop",
					noopPreview.Length == 1 && !noopPreview[0].Changed &&
					CatalogClipboard.FormatPreviewLine(noopPreview[0], "")
					.Contains("(unchanged)"));
				Check("paste-preview-empty",
					CatalogClipboard.BuildPreview(null).Length == 0);
				AiSettingsSystem.SetSessionTypeRule(eye, HostileSetting.Inherit);
				AiSettingsSystem.ClearSession();
				CatalogClipboard.Clear();
			}
			catch (Exception e)
			{
				fail++;
				Log("CATALOGFIXTURE EXCEPTION: " + e);
			}
			Log($"CATALOGFIXTURE DONE pass={pass} fail={fail}");
			RunOptOutFixtures();
		}

		// #171 OptOutFixture: exercises both registration orders, cache warm-up,
		// a segmented instance, a high user tier and a content reload with type ID reuse.
		// Proves no mod steering, awareness, hunt assignment or recruitment for opted-out instance.
		private static void RunOptOutFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"OPTOUTFIXTURE PASS {name}"); }
				else { fail++; Log($"OPTOUTFIXTURE FAIL {name}"); }
			}
			try
			{
				int testType = 9999;
				var npc = new NPC();
				npc.SetDefaults(Terraria.ID.NPCID.GreenSlime);
				npc.type = testType;

				// 1. Order A: OptOut then RegisterEnemy
				TraitClassifier.ClearCache();
				TraitClassifier.OptOut(testType);
				ModCallApi.HandleCall(new object[] { "RegisterEnemy", testType, "Ground", "Contact", "Steerable", false });
				var traits = TraitClassifier.Classify(npc);
				Check("order-a-optout-then-register", traits.Handling == Handling.Exempt);

				// 2. Order B: RegisterEnemy then OptOut
				TraitClassifier.ClearCache();
				ModCallApi.HandleCall(new object[] { "RegisterEnemy", testType, "Ground", "Contact", "Steerable", false });
				TraitClassifier.OptOut(testType);
				traits = TraitClassifier.Classify(npc);
				Check("order-b-register-then-optout", traits.Handling == Handling.Exempt);

				// 3. Cache warm-up: classify first (warm cache), then opt out
				TraitClassifier.ClearCache();
				_ = TraitClassifier.Classify(npc);
				TraitClassifier.OptOut(testType);
				traits = TraitClassifier.Classify(npc);
				Check("cache-warmup-optout", traits.Handling == Handling.Exempt);

				// 4. Segmented instance: segmented NPC with opt-out
				TraitClassifier.ClearCache();
				TraitClassifier.OptOut(testType);
				npc.realLife = 0;
				traits = TraitClassifier.Classify(npc);
				Check("segmented-instance-optout-exempt", traits.Handling == Handling.Exempt);
				npc.realLife = -1;

				// 5. High user tier & policy resolution: prove no mod steering, awareness, hunt assignment or recruitment
				AiPolicy.Server.All = HostileSetting.Tactician;
				var policy = AiPolicy.Resolve(testType, 0, traits, Intelligence.Tactician, false, HostileSetting.Inherit);
				Check("high-tier-policy-released-exempt", policy.Released && policy.Clamp == PolicyClamp.Exempt);
				AiPolicy.Server.All = HostileSetting.Inherit;

				// 6. Content reload with type ID reuse: clear cache, re-verify opt-out remains intact
				TraitClassifier.ResetContent();
				traits = TraitClassifier.Classify(npc);
				Check("content-reload-type-reuse-cleared",
					traits.Handling == Handling.AmbientOnly);
				TraitClassifier.OptOut(testType);
				traits = TraitClassifier.Classify(npc);
				Check("content-reload-type-reuse-reopted",
					traits.Handling == Handling.Exempt);
			}
			catch (Exception e)
			{
				fail++;
				Log("OPTOUTFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				TraitClassifier.ClearCache();
			}
			Log($"OPTOUTFIXTURE DONE pass={pass} fail={fail}");
			RunModCallFixtures();
			RunDamageWorldFixture();
		}

		// #173 ModCallFixture: exercises the real MoonlitNeighbors.Call entry point
		// for absent dependency, present discovery, version check / wrong version,
		// RegisterEnemy (humanoid MayFlee and non-humanoid MayFlee downgrade),
		// instance restrictions winning over registration, RegisterFaction, OptOut,
		// rejected calls and content reload reset + re-registration.
		private static void RunModCallFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"MODCALLFIXTURE PASS {name}"); }
				else { fail++; Log($"MODCALLFIXTURE FAIL {name}"); }
			}
			try
			{
				TraitClassifier.ResetContent();
				ModCallApi.ResetContent();

				// 1. Dependency absent: optional discovery returns false cleanly.
				bool absentFound = ModLoader.TryGetMod("NonExistentOptionalMod", out Mod absentMod);
				Check("dependency-absent", !absentFound && absentMod == null);

				// 2. Dependency present + version check + wrong version skip.
				bool presentFound = ModLoader.TryGetMod("MoonlitNeighbors", out Mod moonlit);
				object versionResult = presentFound ? moonlit.Call("Version") : null;
				bool versionOk = versionResult is string ver && ver == ModCallApi.ApiVersion;
				bool wrongVersionOk = versionResult is string wrongVer && wrongVer == "999";
				Check("dependency-present-version", presentFound && moonlit != null && versionOk);
				Check("wrong-version-skipped", !wrongVersionOk);

				if (moonlit == null)
					return;

				int skirmisherType = 9996;
				int beastType = 9995;
				int gimmickType = 9994;
				int invalidType = 9993;

				var skirmisher = new NPC();
				skirmisher.SetDefaults(NPCID.GreenSlime);
				skirmisher.type = skirmisherType;

				var beast = new NPC();
				beast.SetDefaults(NPCID.GreenSlime);
				beast.type = beastType;

				var gimmick = new NPC();
				gimmick.SetDefaults(NPCID.GreenSlime);
				gimmick.type = gimmickType;

				var invalid = new NPC();
				invalid.SetDefaults(NPCID.GreenSlime);
				invalid.type = invalidType;

				// 3. Valid humanoid MayFlee registration + faction registration.
				object regSkirmisher = moonlit.Call("RegisterEnemy", skirmisherType,
					"Ground", "Ranged", "MayFlee", true);
				var tSkirmisher = TraitClassifier.Classify(skirmisher);
				Check("register-humanoid-mayflee",
					regSkirmisher is bool b1 && b1 &&
					tSkirmisher.IsRegistered &&
					tSkirmisher.Movement == MovementFamily.Ground &&
					tSkirmisher.Attack == AttackStyle.Ranged &&
					tSkirmisher.Humanoid &&
					tSkirmisher.Handling == Handling.MayFlee &&
					!tSkirmisher.NeverFlees);

				object regFaction = moonlit.Call("RegisterFaction", skirmisherType, "Jungle");
				object gotFaction = moonlit.Call("GetFaction", skirmisherType);
				Check("register-faction",
					regFaction is bool b2 && b2 &&
					gotFaction is string fStr && fStr == "Jungle" &&
					ModCallApi.FactionFor(skirmisher) == Faction.Jungle);

				// 4. Non-humanoid MayFlee request is downgraded to Steerable.
				object regBeast = moonlit.Call("RegisterEnemy", beastType,
					"Fly", "Contact", "MayFlee", false);
				var tBeast = TraitClassifier.Classify(beast);
				Check("non-humanoid-mayflee-downgraded",
					regBeast is bool b3 && b3 &&
					tBeast.IsRegistered &&
					tBeast.Movement == MovementFamily.Fly &&
					tBeast.Attack == AttackStyle.Contact &&
					!tBeast.Humanoid &&
					tBeast.Handling == Handling.Steerable);

				object regBeastDefault = moonlit.Call("RegisterEnemy", beastType,
					"Fly", "Contact", "MayFlee");
				var tBeastDefault = TraitClassifier.Classify(beast);
				Check("omitted-humanoid-mayflee-downgraded",
					regBeastDefault is bool b3b && b3b &&
					!tBeastDefault.Humanoid &&
					tBeastDefault.Handling == Handling.Steerable);

				// 5. Instance restrictions still win over RegisterEnemy.
				skirmisher.boss = true;
				var tBoss = TraitClassifier.Classify(skirmisher);
				Check("instance-boss-wins",
					tBoss.IsBoss && tBoss.Handling == Handling.Exempt && tBoss.NeverFlees);
				skirmisher.boss = false;

				skirmisher.friendly = true;
				var tFriendly = TraitClassifier.Classify(skirmisher);
				Check("instance-friendly-wins",
					tFriendly.IsFriendly && tFriendly.Handling == Handling.Exempt && tFriendly.NeverFlees);
				skirmisher.friendly = false;

				skirmisher.realLife = 0;
				var tSegment = TraitClassifier.Classify(skirmisher);
				Check("instance-segment-wins",
					tSegment.IsSegment && tSegment.Handling == Handling.AmbientOnly && tSegment.NeverFlees);
				skirmisher.realLife = -1;

				var tRestored = TraitClassifier.Classify(skirmisher);
				Check("type-handling-restored-after-instance",
					tRestored.Handling == Handling.MayFlee && !tRestored.NeverFlees);

				// 6. OptOut makes the type Exempt and holds across RegisterEnemy.
				object optOutRes = moonlit.Call("OptOut", gimmickType);
				var tGimmick = TraitClassifier.Classify(gimmick);
				Check("optout-exempt",
					optOutRes is bool b4 && b4 &&
					tGimmick.Handling == Handling.Exempt && tGimmick.NeverFlees);

				object registerAfterOptOut = moonlit.Call("RegisterEnemy", gimmickType,
					"Ground", "Contact", "MayFlee", true);
				tGimmick = TraitClassifier.Classify(gimmick);
				Check("optout-beats-subsequent-register",
					registerAfterOptOut is bool b5 && b5 &&
					tGimmick.Handling == Handling.Exempt);

				// 7. Rejected / invalid calls return null/false and leave fallback intact.
				object unknownVerb = moonlit.Call("NoSuchVerb", skirmisherType);
				object badEnemy = moonlit.Call("RegisterEnemy", invalidType,
					"Teleport", "Contact", "Steerable", false);
				var tInvalid = TraitClassifier.Classify(invalid);
				object badFaction = moonlit.Call("RegisterFaction", invalidType, "Moon");
				object fallbackFaction = moonlit.Call("GetFaction", invalidType);
				object badOptOut = moonlit.Call("OptOut", "not-an-int");
				Check("rejected-calls-safe",
					unknownVerb == null &&
					badEnemy is bool b6 && !b6 && !tInvalid.IsRegistered &&
					badFaction is bool b7 && !b7 &&
					fallbackFaction is string ff && ff == "Wilds" &&
					badOptOut is bool b8 && !b8);

				Log($"MODCALLFIXTURE trace version={versionResult} skirmisher=({regSkirmisher},{tSkirmisher.Handling},{gotFaction}) beast=({regBeast},{tBeast.Handling}) gimmick=({optOutRes},{tGimmick.Handling}) rejected=({badEnemy},{badFaction},{badOptOut},{unknownVerb ?? "null"})");

				// 8. Reload lifecycle clears prior state and re-registration succeeds.
				TraitClassifier.ResetContent();
				ModCallApi.ResetContent();
				var tCleared = TraitClassifier.Classify(skirmisher);
				var tGimmickCleared = TraitClassifier.Classify(gimmick);
				object factionCleared = moonlit.Call("GetFaction", skirmisherType);
				Check("reload-clears-registrations",
					!tCleared.IsRegistered &&
					tGimmickCleared.Handling != Handling.Exempt &&
					factionCleared is string fc && fc == "Wilds");

				moonlit.Call("RegisterEnemy", skirmisherType, "Ground", "Ranged", "MayFlee", true);
				moonlit.Call("RegisterFaction", skirmisherType, "Jungle");
				moonlit.Call("OptOut", gimmickType);
				var tRebuilt = TraitClassifier.Classify(skirmisher);
				var tGimmickRebuilt = TraitClassifier.Classify(gimmick);
				object factionRebuilt = moonlit.Call("GetFaction", skirmisherType);
				Check("reload-reregisters-cleanly",
					tRebuilt.IsRegistered && tRebuilt.Handling == Handling.MayFlee &&
					tGimmickRebuilt.Handling == Handling.Exempt &&
					factionRebuilt is string fr && fr == "Jungle");
			}
			catch (Exception e)
			{
				fail++;
				Log("MODCALLFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				TraitClassifier.ResetContent();
				ModCallApi.ResetContent();
			}
			Log($"MODCALLFIXTURE DONE pass={pass} fail={fail}");
		}

		private static void RunDamageWorldFixture()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"DAMAGEFIXTURE PASS {name}"); }
				else { fail++; Log($"DAMAGEFIXTURE FAIL {name}"); }
			}
			try
			{
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				if (config == null) return;

				config.OutgoingPvEDamage = 100;
				config.IncomingPvEDamage = 100;

				int npcType = Terraria.ID.NPCID.GreenSlime;
				NPC npc = new NPC();
				npc.SetDefaults(npcType);
				npc.active = true;
				npc.life = npc.lifeMax = 100;

				Player player = Main.player[0];
				player.active = true;

				// 1. Melee outgoing hit test (150%)
				config.OutgoingPvEDamage = 150;
				int rawDamage = 40;
				var hit = new NPC.HitInfo { Damage = rawDamage, Crit = false };
				int damageDone = 0;

				var globalNpc = new MoonlitNeighbors.Common.Features.DamageControlGlobalNPC();
				int before = hit.Damage;
				globalNpc.ModifyHitByItem(npc, player, new Item(Terraria.ID.ItemID.WoodenSword), ref hit, ref damageDone);
				int after = hit.Damage;
				Check("melee-outgoing-150", before == 40 && after == 60);
				Log($"DAMAGEFIXTURE trace melee before={before} after={after} expected=60");

				// 2. Projectile outgoing hit test (150%)
				hit = new NPC.HitInfo { Damage = 40 };
				var proj = new Projectile(); proj.active = true; proj.owner = 0; proj.damage = 40;
				globalNpc.ModifyHitByProjectile(npc, proj, ref hit, ref damageDone);
				Check("projectile-outgoing-150", hit.Damage == 60);
				Log($"DAMAGEFIXTURE trace projectile before=40 after={hit.Damage} expected=60");

				// 3. Summon projectile hit test (150%)
				hit = new NPC.HitInfo { Damage = 40 };
				proj.minion = true;
				globalNpc.ModifyHitByProjectile(npc, proj, ref hit, ref damageDone);
				Check("summon-outgoing-150", hit.Damage == 60);
				Log($"DAMAGEFIXTURE trace summon before=40 after={hit.Damage} expected=60");

				// 4. Criticals & defense / interaction
				hit = new NPC.HitInfo { Damage = 40, Crit = true };
				globalNpc.ModifyHitByProjectile(npc, proj, ref hit, ref damageDone);
				Check("critical-outgoing-150", hit.Damage == 60 && hit.Crit);

				// 5. Excluded damage (Boss excluded)
				npc.boss = true;
				hit = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByProjectile(npc, proj, ref hit, ref damageDone);
				Check("excluded-boss-damage", hit.Damage == 40);
				npc.boss = false;

				// 6. Incoming contact damage test (150%)
				config.IncomingPvEDamage = 150;
				npc.active = true;
				int npcIndex = 1; Main.npc[npcIndex] = npc;
				var hurtInfo = new Player.HurtInfo { Damage = 30, DamageSource = PlayerDeathReason.ByNPC(npcIndex) };
				int hurtBefore = hurtInfo.Damage;
				var modPlayer = player.GetModPlayer<MoonlitNeighborsPlayer>();
				modPlayer.ModifyHurt(ref hurtInfo);
				int hurtAfter = hurtInfo.Damage;
				Check("contact-incoming-150", hurtBefore == 30 && hurtAfter == 45);
				Log($"DAMAGEFIXTURE trace contact before={hurtBefore} after={hurtAfter} expected=45");

				// 7. Excluded environment damage
				hurtInfo = new Player.HurtInfo { Damage = 30, DamageSource = PlayerDeathReason.ByOther(0) };
				modPlayer.ModifyHurt(ref hurtInfo);
				Check("excluded-environment-damage", hurtInfo.Damage == 30);

				// 8. Restore defaults / neutral (100%) bypasses entirely
				config.OutgoingPvEDamage = 100;
				config.IncomingPvEDamage = 100;
				hit = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByItem(npc, player, new Item(Terraria.ID.ItemID.WoodenSword), ref hit, ref damageDone);
				Check("neutral-100-bypasses", hit.Damage == 40);

				// 9. Test with another modifier enabled (RaidBudgetMultiplier)
				config.OutgoingPvEDamage = 120;
				config.RaidBudgetMultiplier = 1.5f;
				hit = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByItem(npc, player, new Item(Terraria.ID.ItemID.WoodenSword), ref hit, ref damageDone);
				Check("with-other-modifier-enabled", hit.Damage == 60 && config.RaidBudgetMultiplier == 1.5f);

				// Restore defaults
				config.OutgoingPvEDamage = 100;
				config.IncomingPvEDamage = 100;
			}
			catch (Exception e)
			{
				fail++;
				Log("DAMAGEFIXTURE EXCEPTION: " + e);
			}
			Log($"DAMAGEFIXTURE DONE pass={pass} fail={fail}");
			RunDamagePlayerFixture();
		}

		// #195 DamagePlayerFixture: two clients hitting the same NPC, one shared
		// area attack, a minion, denied edits, death, reconnect and reused slots.
		private static void RunDamagePlayerFixture()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"DAMAGEPLAYERFIXTURE PASS {name}"); }
				else { fail++; Log($"DAMAGEPLAYERFIXTURE FAIL {name}"); }
			}
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null)
				return;

			Player p0 = Main.player[0];
			Player p1 = Main.player[1];
			bool prevP0Active = p0.active;
			bool prevP1Active = p1.active;
			bool prevP0Dead = p0.dead;
			MoonlitNeighborsPlayer mp0 = null;
			MoonlitNeighborsPlayer mp1 = null;
			NPC savedNpc1 = Main.npc[1];

			void ResetBalanceConfig()
			{
				config.Level = MoonlitNeighborsLevel.Stirring;
				config.OutgoingPvEDamage = 100;
				config.IncomingPvEDamage = 100;
				config.AllowPersonalOutgoingPvEDamage = false;
				config.PersonalOutgoingPvEDamageMin = 50;
				config.PersonalOutgoingPvEDamageMax = 150;
				config.AllowPersonalIncomingPvEDamage = false;
				config.PersonalIncomingPvEDamageMin = 50;
				config.PersonalIncomingPvEDamageMax = 150;
			}

			void SendSyncPayload(int whoAmI, int playerIndex, int pressure, bool mark,
				Chattiness chattiness, string stableId, bool overOut, int persOut, bool overIn, int persIn)
			{
				using var ms = new System.IO.MemoryStream();
				using (var bw = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
				{
					bw.Write((byte)playerIndex);
					bw.Write((short)pressure);
					bw.Write(mark);
					bw.Write((byte)chattiness);
					bw.Write(stableId ?? "");
					bw.Write(overOut);
					bw.Write((short)persOut);
					bw.Write(overIn);
					bw.Write((short)persIn);
				}
				ms.Position = 0;
				using var br = new System.IO.BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true);
				MoonlitNeighborsPlayer.HandleSyncPacket(br, whoAmI);
			}

			try
			{
				ResetBalanceConfig();
				p0.active = true;
				p0.dead = false;
				p0.whoAmI = 0;
				p1.active = true;
				p1.dead = false;
				p1.whoAmI = 1;
				FarEnsureModPlayer(p0);
				FarEnsureModPlayer(p1);
				mp0 = p0.GetModPlayer<MoonlitNeighborsPlayer>();
				mp1 = p1.GetModPlayer<MoonlitNeighborsPlayer>();
				mp0.ResetForSlotReuse(clearIdentity: true);
				mp1.ResetForSlotReuse(clearIdentity: true);
				MoonlitNeighborsPlayer.ClearAllSyncRateLimits();

				NPC npc = new NPC();
				npc.SetDefaults(Terraria.ID.NPCID.GreenSlime);
				npc.active = true;
				npc.life = npc.lifeMax = 500;
				npc.target = 1;
				Main.npc[1] = npc;

				var globalNpc = new DamageControlGlobalNPC();
				int damageDone = 0;
				var sword = new Item(Terraria.ID.ItemID.WoodenSword);

				// 1. Inherit world settings by default even when host permits personal.
				config.OutgoingPvEDamage = 120;
				config.IncomingPvEDamage = 80;
				config.AllowPersonalOutgoingPvEDamage = true;
				config.AllowPersonalIncomingPvEDamage = true;
				var h0 = new NPC.HitInfo { Damage = 50 };
				var h1 = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref h0, ref damageDone);
				globalNpc.ModifyHitByItem(npc, p1, sword, ref h1, ref damageDone);
				var hurt0 = new Player.HurtInfo { Damage = 50, DamageSource = PlayerDeathReason.ByNPC(1) };
				var hurt1 = new Player.HurtInfo { Damage = 50, DamageSource = PlayerDeathReason.ByNPC(1) };
				mp0.ModifyHurt(ref hurt0);
				mp1.ModifyHurt(ref hurt1);
				Check("inherit-world-by-default",
					h0.Damage == 60 && h1.Damage == 60 &&
					hurt0.Damage == 40 && hurt1.Damage == 40 &&
					DamageControl.ResolveOutgoing(p0).Scope == PvEDamageScope.World &&
					DamageControl.ResolveIncoming(p1).Scope == PvEDamageScope.World);

				// 2. Two clients hitting same NPC: personal replaces world, never multiplies, no cross-player leakage.
				mp0.ApplyPersonalPvEDamage(true, 150, true, 50);
				mp1.ApplyPersonalPvEDamage(true, 60, true, 140);
				h0 = new NPC.HitInfo { Damage = 100 };
				h1 = new NPC.HitInfo { Damage = 100 };
				var h0Again = new NPC.HitInfo { Damage = 100 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref h0, ref damageDone);
				globalNpc.ModifyHitByItem(npc, p1, sword, ref h1, ref damageDone);
				globalNpc.ModifyHitByItem(npc, p0, sword, ref h0Again, ref damageDone);
				hurt0 = new Player.HurtInfo { Damage = 100, DamageSource = PlayerDeathReason.ByNPC(1) };
				hurt1 = new Player.HurtInfo { Damage = 100, DamageSource = PlayerDeathReason.ByNPC(1) };
				mp0.ModifyHurt(ref hurt0);
				mp1.ModifyHurt(ref hurt1);
				Check("two-clients-same-npc-replace-no-leak",
					h0.Damage == 150 && h1.Damage == 60 && h0Again.Damage == 150 &&
					hurt0.Damage == 50 && hurt1.Damage == 140);
				Log($"DAMAGEPLAYERFIXTURE trace two-clients out=({h0.Damage},{h1.Damage}) in=({hurt0.Damage},{hurt1.Damage})");

				// 3. Shared area attack resolved by verified attacker; unowned/hostile excluded.
				var areaProj = new Projectile { active = true, owner = 0, damage = 40, friendly = true };
				var hArea0 = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByProjectile(npc, areaProj, ref hArea0, ref damageDone);
				areaProj.owner = 1;
				var hArea1 = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByProjectile(npc, areaProj, ref hArea1, ref damageDone);
				var unownedProj = new Projectile { active = true, owner = 255, damage = 40 };
				var hUnowned = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByProjectile(npc, unownedProj, ref hUnowned, ref damageDone);
				Check("shared-area-attack-verified-attacker",
					hArea0.Damage == 60 && hArea1.Damage == 24 && hUnowned.Damage == 40);

				// 4. Minion attack resolved by verified owner.
				mp0.ApplyPersonalPvEDamage(true, 140, true, 100);
				mp1.ApplyPersonalPvEDamage(true, 70, true, 100);
				var minionProj = new Projectile { active = true, owner = 0, minion = true, damage = 50 };
				var hMinion0 = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByProjectile(npc, minionProj, ref hMinion0, ref damageDone);
				minionProj.owner = 1;
				var hMinion1 = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByProjectile(npc, minionProj, ref hMinion1, ref damageDone);
				Check("minion-verified-owner",
					hMinion0.Damage == 70 && hMinion1.Damage == 35);

				// 5. Host limits clamp personal values; host disallow denies personal; spoofed sync denied.
				config.OutgoingPvEDamage = 110;
				config.IncomingPvEDamage = 105;
				config.PersonalOutgoingPvEDamageMin = 80;
				config.PersonalOutgoingPvEDamageMax = 120;
				config.PersonalIncomingPvEDamageMin = 90;
				config.PersonalIncomingPvEDamageMax = 110;
				mp0.ApplyPersonalPvEDamage(true, 150, true, 50);
				var effOutClamped = DamageControl.ResolveOutgoing(p0);
				var effInClamped = DamageControl.ResolveIncoming(p0);
				var hClamped = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hClamped, ref damageDone);
				hurt0 = new Player.HurtInfo { Damage = 100, DamageSource = PlayerDeathReason.ByNPC(1) };
				mp0.ModifyHurt(ref hurt0);
				Check("host-limits-clamp",
					effOutClamped.Percent == 120 && effOutClamped.Scope == PvEDamageScope.PersonalClamped && hClamped.Damage == 60 &&
					effInClamped.Percent == 90 && effInClamped.Scope == PvEDamageScope.PersonalClamped && hurt0.Damage == 90);

				config.AllowPersonalOutgoingPvEDamage = false;
				var effOutDenied = DamageControl.ResolveOutgoing(p0);
				var hDenied = new NPC.HitInfo { Damage = 100 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hDenied, ref damageDone);
				Check("host-disallow-denies-personal-live",
					effOutDenied.Percent == 110 && effOutDenied.Scope == PvEDamageScope.WorldDenied && hDenied.Damage == 110);

				string id1 = System.Guid.NewGuid().ToString("N");
				MoonlitNeighborsPlayer.ClearSyncRateLimit(1);
				SendSyncPayload(1, 1, 100, false, Chattiness.Vanilla, id1, true, 85, false, 100);
				SendSyncPayload(0, 1, 180, true, Chattiness.Chatty, System.Guid.NewGuid().ToString("N"), true, 150, true, 50);
				bool spoofDenied = Main.netMode != NetmodeID.Server ||
					(mp1.PersonalOutgoingPvEDamage == 85 && !mp1.OverrideIncomingPvEDamage && mp1.PersonalPressure == 100);
				MoonlitNeighborsPlayer.ClearSyncRateLimit(1);
				SendSyncPayload(1, 1, 100, false, Chattiness.Vanilla, id1, true, 999, true, 10);
				Check("denied-edits-and-sync-clamping",
					spoofDenied && mp1.PersonalOutgoingPvEDamage == 150 && mp1.PersonalIncomingPvEDamage == 50);

				// 6. Exact neutral behavior at 100% even when world differs.
				config.AllowPersonalOutgoingPvEDamage = true;
				config.AllowPersonalIncomingPvEDamage = true;
				config.PersonalOutgoingPvEDamageMin = 50;
				config.PersonalOutgoingPvEDamageMax = 150;
				config.PersonalIncomingPvEDamageMin = 50;
				config.PersonalIncomingPvEDamageMax = 150;
				config.OutgoingPvEDamage = 150;
				config.IncomingPvEDamage = 150;
				mp0.ApplyPersonalPvEDamage(true, 100, true, 100);
				var hNeutral = new NPC.HitInfo { Damage = 37, Crit = true };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hNeutral, ref damageDone);
				var hurtNeutral = new Player.HurtInfo { Damage = 37, DamageSource = PlayerDeathReason.ByNPC(1) };
				mp0.ModifyHurt(ref hurtNeutral);
				Check("neutral-100-exact",
					hNeutral.Damage == 37 && hNeutral.Crit && hurtNeutral.Damage == 37 &&
					DamageControl.ResolveOutgoing(p0).IsNeutral && DamageControl.ResolveIncoming(p0).IsNeutral);

				// 7. PersonalPressure stays independent of personal PvE damage.
				config.OutgoingPvEDamage = 100;
				config.IncomingPvEDamage = 100;
				mp0.ApplyPersonalPressure(200);
				mp1.ApplyPersonalPressure(0);
				mp0.ApplyPersonalPvEDamage(false, 100, false, 100);
				mp1.ApplyPersonalPvEDamage(true, 150, true, 50);
				var hPress0 = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hPress0, ref damageDone);
				Check("personal-pressure-independent",
					hPress0.Damage == 40 && mp0.PersonalPressure == 200 && mp1.PersonalPressure == 0 &&
					mp1.PersonalOutgoingPvEDamage == 150 && mp1.PersonalIncomingPvEDamage == 50);

				// 8. Respects Calm, Vanilla, and OptOut exclusions.
				mp0.ApplyPersonalPvEDamage(true, 150, true, 50);
				config.Level = MoonlitNeighborsLevel.Calm;
				var hCalm = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hCalm, ref damageDone);
				config.Level = MoonlitNeighborsLevel.Stirring;
				AiSettingsSystem.SetSessionTypeRule(npc.type, HostileSetting.Vanilla);
				var hVanilla = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hVanilla, ref damageDone);
				AiSettingsSystem.ClearSession();
				int optType = 9998;
				NPC optNpc = new NPC();
				optNpc.SetDefaults(Terraria.ID.NPCID.GreenSlime);
				optNpc.type = optType;
				optNpc.active = true;
				TraitClassifier.OptOut(optType);
				var hOptOut = new NPC.HitInfo { Damage = 40 };
				globalNpc.ModifyHitByItem(optNpc, p0, sword, ref hOptOut, ref damageDone);
				TraitClassifier.ResetContent();
				Check("respects-calm-vanilla-optout",
					hCalm.Damage == 40 && hVanilla.Damage == 40 && hOptOut.Damage == 40);

				// 9. Death, reconnect, and reused player slots clear transient state with zero leakage.
				string id0 = System.Guid.NewGuid().ToString("N");
				MoonlitNeighborsPlayer.ClearSyncRateLimit(0);
				SendSyncPayload(0, 0, 120, false, Chattiness.Vanilla, id0, true, 130, true, 70);
				p0.dead = true;
				mp0.Kill(50, 1, false, PlayerDeathReason.ByNPC(1));
				var hWhileDead = new NPC.HitInfo { Damage = 50 };
				var deadProj = new Projectile { active = true, owner = 0, damage = 50 };
				globalNpc.ModifyHitByProjectile(npc, deadProj, ref hWhileDead, ref damageDone);
				p0.dead = false;
				bool keptAfterDeath = mp0.GraceTicks > 0 && hWhileDead.Damage == 65 &&
					mp0.OverrideOutgoingPvEDamage && mp0.PersonalOutgoingPvEDamage == 130 &&
					mp0.OverrideIncomingPvEDamage && mp0.PersonalIncomingPvEDamage == 70;

				// Disconnect -> inactive slot cannot leak -> reconnect restores same player's synced tuning.
				p0.active = false;
				mp0.ResetForSlotReuse(clearIdentity: true);
				MoonlitNeighborsPlayer.ClearSyncRateLimit(0);
				var hDisconnected = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByProjectile(npc, deadProj, ref hDisconnected, ref damageDone);
				p0.active = true;
				SendSyncPayload(0, 0, 120, false, Chattiness.Vanilla, id0, true, 130, true, 70);
				var hReconnected = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByItem(npc, p0, sword, ref hReconnected, ref damageDone);

				// Slot reuse on slot 1: old player had 150%/50% and grace; new player inherits world with 0 leakage.
				mp1.ApplyPersonalPvEDamage(true, 150, true, 50);
				mp1.Kill(50, 1, false, PlayerDeathReason.ByNPC(1));
				string id2 = System.Guid.NewGuid().ToString("N");
				MoonlitNeighborsPlayer.ClearSyncRateLimit(1);
				SendSyncPayload(1, 1, 100, false, Chattiness.Vanilla, id2, false, 100, false, 100);
				var hReusedSlot = new NPC.HitInfo { Damage = 50 };
				globalNpc.ModifyHitByItem(npc, p1, sword, ref hReusedSlot, ref damageDone);
				Check("death-reconnect-slot-reuse",
					keptAfterDeath && hDisconnected.Damage == 50 && hReconnected.Damage == 65 &&
					!mp1.OverrideOutgoingPvEDamage && mp1.PersonalOutgoingPvEDamage == 100 &&
					!mp1.OverrideIncomingPvEDamage && mp1.PersonalIncomingPvEDamage == 100 &&
					mp1.GraceTicks == 0 && hReusedSlot.Damage == 50);
			}
			catch (Exception e)
			{
				fail++;
				Log("DAMAGEPLAYERFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				ResetBalanceConfig();
				AiSettingsSystem.ClearSession();
				TraitClassifier.ResetContent();
				mp0?.ResetForSlotReuse(clearIdentity: true);
				mp1?.ResetForSlotReuse(clearIdentity: true);
				MoonlitNeighborsPlayer.ClearAllSyncRateLimits();
				p0.active = prevP0Active;
				p0.dead = prevP0Dead;
				p1.active = prevP1Active;
				Main.npc[1] = savedNpc1;
			}
			Log($"DAMAGEPLAYERFIXTURE DONE pass={pass} fail={fail}");
		}

		// #120 fixtures: pure window/threshold calls, no NPC or
		// fight needed. Proves sustained weak hits add up to the
		// old single-hit thresholds, an expired or foreign
		// window restarts, and no hit size triggers Dumb.
		private static void RunDamageFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"REPOSITIONFIXTURE PASS {name}"); }
				else { fail++; Log($"REPOSITIONFIXTURE FAIL {name}"); }
			}
			try
			{
				const int life = 1000;
				Check("cunning-single-at-threshold",
					Behaviour.DamageTriggersReposition(Intelligence.Cunning, life, 60));
				Check("cunning-single-below-threshold",
					!Behaviour.DamageTriggersReposition(Intelligence.Cunning, life, 59));
				Check("tactician-single-at-threshold",
					Behaviour.DamageTriggersReposition(Intelligence.Tactician, life, 60));
				Check("instinct-single-at-threshold",
					Behaviour.DamageTriggersReposition(Intelligence.Instinct, life, 100));
				Check("instinct-single-below-threshold",
					!Behaviour.DamageTriggersReposition(Intelligence.Instinct, life, 99));
				Check("dumb-never-triggers",
					!Behaviour.DamageTriggersReposition(Intelligence.Dumb, life, 1000));
				Check("zero-life-never-triggers",
					!Behaviour.DamageTriggersReposition(Intelligence.Cunning, 0, 9999));
				// Sustained fire: three 20-damage hits inside the
				// window reach the Cunning threshold only together.
				int w = Behaviour.WindowDamage(0, 0, -1, 100, 0, 20);
				w = Behaviour.WindowDamage(100, w, 0, 115, 0, 20);
				Check("cunning-two-weak-hits-below",
					!Behaviour.DamageTriggersReposition(Intelligence.Cunning, life, w));
				w = Behaviour.WindowDamage(100, w, 0, 130, 0, 20);
				Check("cunning-three-weak-hits-trigger",
					Behaviour.DamageTriggersReposition(Intelligence.Cunning, life, w));
				// Same idea at the Instinct threshold: 33+33+33
				// stays under 10%, one more point crosses it.
				w = Behaviour.WindowDamage(100, 66, 0, 140, 0, 33);
				Check("instinct-sustained-below",
					!Behaviour.DamageTriggersReposition(Intelligence.Instinct, life, w));
				w = Behaviour.WindowDamage(100, w, 0, 150, 0, 1);
				Check("instinct-sustained-crosses",
					Behaviour.DamageTriggersReposition(Intelligence.Instinct, life, w));
				// Edge of the window still counts; past it restarts.
				Check("window-edge-inclusive",
					Behaviour.WindowDamage(100, 50, 0, 160, 0, 10) == 60);
				Check("window-expired-restarts",
					Behaviour.WindowDamage(100, 50, 0, 161, 0, 10) == 10);
				// A different attacker does not inherit the window.
				Check("attacker-change-restarts",
					Behaviour.WindowDamage(100, 50, 0, 110, 1, 20) == 20 &&
					!Behaviour.DamageTriggersReposition(Intelligence.Cunning, life,
						Behaviour.WindowDamage(100, 50, 0, 110, 1, 20)));
				// A cleared window (post-trigger) starts fresh.
				Check("cleared-window-restarts",
					Behaviour.WindowDamage(0, 0, 0, 500, 0, 30) == 30);
				// Zero/negative damage (heal ticks, odd modded
				// hits) never fills or restarts the window.
				Check("zero-damage-adds-nothing",
					Behaviour.WindowDamage(100, 50, 0, 110, 0, 0) == 50);
				Check("negative-damage-adds-nothing",
					Behaviour.WindowDamage(100, 50, 0, 110, 0, -25) == 50);
				foreach (int lm in new[] { 40, 200, 1000, 10000 })
					foreach (Intelligence t in new[] { Intelligence.Instinct,
						Intelligence.Cunning, Intelligence.Tactician })
						Log($"REPOSITIONFIXTURE threshold tier={t} lifeMax={lm} " +
							$"damageNeeded>={(int)Math.Ceiling(Behaviour.RepositionThreshold(t) * lm)}");
			}
			catch (Exception e)
			{
				fail++;
				Log($"REPOSITIONFIXTURE EXCEPTION: {e}");
			}
			Log($"REPOSITIONFIXTURE DONE pass={pass} fail={fail}");
			Log("HARNESS DONE");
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

		// Perf step (#69): Step() plus the two ambient systems the
		// old perf workload never drove (ScentSystem and
		// BehaviourSystem.PostUpdateWorld), so the baseline covers
		// the hot paths it claims to cover. Other harness modes
		// keep the original Step() untouched.
		private static void PerfStep(int ticks)
		{
			var director = ModContent.GetInstance<DirectorSystem>();
			var raid = ModContent.GetInstance<RaidSystem>();
			var forecast = ModContent.GetInstance<ForecastSystem>();
			var threat = ModContent.GetInstance<ThreatCache>();
			var scent = ModContent.GetInstance<ScentSystem>();
			var behaviour = ModContent.GetInstance<BehaviourSystem>();
			for (int t = 0; t < ticks; t++)
			{
				Main.time += 1;
				if (Main.dayTime && Main.time >= 54000) { Main.dayTime = false; Main.time = 0; }
				else if (!Main.dayTime && Main.time >= 32400) { Main.dayTime = true; Main.time = 0; }
				director.PostUpdateWorld();
				ThreatLedger.Instance.PostUpdateWorld();
				forecast.PostUpdateWorld();
				raid.PostUpdateWorld();
				scent.PostUpdateWorld();
				behaviour.PostUpdateWorld();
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

		private static void ClearHostiles()
		{
			for (int i = 0; i < Main.maxNPCs; i++)
				if (Main.npc[i].active && !Main.npc[i].townNPC)
					Main.npc[i].active = false;
		}

		private static void SpawnPerfZombies(Vector2 anchor, int count)
		{
			int ax = (int)(anchor.X / 16f), ay = (int)(anchor.Y / 16f);
			for (int k = 0; k < count; k++)
			{
				int i = NPC.NewNPC(new EntitySource_Misc("hystest"), ax * 16 + (k % 30 - 15) * 32, ay * 16 - 64, NPCID.Zombie);
				if (i >= 0 && i < Main.maxNPCs)
				{
					Main.npc[i].despawnEncouraged = false;
					Main.npc[i].timeLeft = 60 * 60 * 10;
					SteerGlobalNPC.SetSteer(Main.npc[i], SteerMode.BiasToward, anchor, 0.3f, 100000);
				}
			}
		}

		// Drive the scent grid to just under its 8,192-cell cap
		// (#69/#83): one deposit per cell over a wide field around
		// the anchor, stopping at 8,050 cells. The grid is
		// coordinate-only, so the field does not need to be inside
		// the world. Stopping short matters: a deposit that finds
		// the grid still full after an aggressive prune clears
		// the whole grid (the #83 behaviour), so an overshooting
		// fill would measure an empty grid, not a saturated one.
		private static void FillScentGrid(Vector2 anchor)
		{
			for (int dx = -70; dx < 70 && Scent.CellCount < 8050; dx++)
				for (int dy = -30; dy < 30 && Scent.CellCount < 8050; dy++)
					Scent.Deposit(
						anchor + new Vector2(
							dx * Scent.CellPixels + 128f,
							dy * Scent.CellPixels + 128f),
						ScentKind.Death, 4f);
			Log($"perfbase scentfill cells={Scent.CellCount}");
		}

		// Far-pressure setup (#69): the dummy player moved 4,200px
		// east of town (past the 2,500px town radius), ringed by
		// non-dumb steerable hostiles 700-1,500px out, inside
		// BehaviourSystem.FarApartPressure's candidate band. The
		// dummy is player[0] on purpose: slots 1+ are bare Player
		// objects whose mod-player arrays were never built, and
		// FarApartPressure's GetModPlayer call throws on them.
		private static void SetupFarPressure(Vector2 anchor)
		{
			Main.dayTime = true;
			Main.time = 20000;
			Vector2 far = anchor + new Vector2(4200f, 0f);
			Main.player[0].position = far;
			for (int k = 0; k < 80; k++)
			{
				double ang = k * (Math.PI * 2.0 / 80.0);
				float r = 700f + (k % 5) * 200f;
				Vector2 pos = far + new Vector2(
					(float)Math.Cos(ang) * r, (float)Math.Sin(ang) * r * 0.5f);
				int type = k % 2 == 0 ? NPCID.DemonEye : NPCID.SkeletonArcher;
				int i = NPC.NewNPC(new EntitySource_Misc("hystest"),
					(int)pos.X, (int)pos.Y, type);
				if (i >= 0 && i < Main.maxNPCs)
				{
					Main.npc[i].despawnEncouraged = false;
					Main.npc[i].timeLeft = 60 * 60 * 10;
					Main.npc[i].target = 0;
				}
			}
		}

		private static void RunPerfVariant(string name, Vector2 anchor,
			Action setup, Action beforeRun = null)
		{
			ClearHostiles();
			Main.player[0].position = anchor;
			Scent.Clear();
			setup();
			PerfProbe.Enabled = false;
			PerfStep(120); // warmup, unmeasured
			for (int run = 1; run <= 2; run++)
			{
				beforeRun?.Invoke();
				PerfProbe.Reset();
				PerfProbe.Enabled = true;
				var sw = System.Diagnostics.Stopwatch.StartNew();
				PerfStep(600);
				sw.Stop();
				PerfProbe.Enabled = false;
				Log($"perfbase variant={name} run={run} ticks=600 totalMs={sw.ElapsedMilliseconds} msPerTick={sw.ElapsedMilliseconds / 600.0:F3} scentCells={Scent.CellCount} frameEma={PerfSystem.FrameMsEma:F2} degraded={PerfSystem.Degraded}");
				foreach (string line in PerfProbe.Report().Split('\n'))
					if (line.Length > 0)
						Log($"{line} variant={name} run={run}");
			}
		}

		// Baseline measurement (#69): per-path p50/p95/p99 +
		// allocation deltas for the named hot paths, per workload
		// variant. Variants: the pre-existing 150-zombie workload
		// (now driving scent + behaviour too), a saturated scent
		// grid at the 8,192 cap, and far-apart-player pressure.
		private static void RunPerf(Vector2 anchor)
		{
			RunPerfVariant("existing", anchor,
				() => SpawnPerfZombies(anchor, 150));
			RunPerfVariant("saturated-scent", anchor,
				() => { SpawnPerfZombies(anchor, 150); FillScentGrid(anchor); },
				() => FillScentGrid(anchor));
			RunPerfVariant("far-pressure", anchor,
				() => SetupFarPressure(anchor));
			Log("HARNESS DONE");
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

		// Scent saturation scenario (#83). Own counters: the #69
		// instrumentation has not landed, so per-deposit timing is
		// measured here with a Stopwatch and preallocated arrays.
		// Fill the grid to just under the 8,192 cap with fresh
		// cells (910 non-overlapping splats = 8,190 cells), mark a
		// town cell, then burst 100 distant deposits at saturation
		// and check: town survives, existing cells still refresh
		// (including a centre whose earlier splat cells are new),
		// deposit cost stays bounded, decay returns capacity, and
		// a world load resets ScentSystem timer + playerWasDead.
		private static void RunScent()
		{
			static Vector2 CellPos(int cx, int cy) =>
				new Vector2(cx * 256f + 128f, cy * 256f + 128f);

			// Normal (non-saturated) behaviour sanity.
			Scent.Clear();
			Scent.Deposit(CellPos(0, 0), ScentKind.Death, 1f);
			float sanityCentre = Scent.Sample(CellPos(0, 0)).Death;
			float sanityOrtho = Scent.Sample(CellPos(1, 0)).Death;
			Log($"scent sanity centre={sanityCentre:F3} ortho={sanityOrtho:F3} cells={Scent.CellCount}");

			// Fill: centres 3 cells apart, splats tile contiguously
			// without overlapping, 9 new cells per deposit.
			Scent.Clear();
			for (int k = 0; k < 910; k++)
				Scent.Deposit(CellPos(1 + 3 * (k % 46), 1 + 3 * (k / 46)),
					ScentKind.Death, 1f);
			int fillCount = Scent.CellCount;
			Log($"scent fill cells={fillCount}");

			// Marked town cell on an existing centre.
			Vector2 townPos = CellPos(1, 1);
			Scent.Deposit(townPos, ScentKind.Town, 2f);
			float townBefore = Scent.Sample(townPos).Town;
			Log($"scent town marked town={townBefore:F3} cells={Scent.CellCount}");

			// Burst 100 distant deposits, timing each one.
			long[] burstNs = new long[100];
			var sw = new System.Diagnostics.Stopwatch();
			for (int b = 0; b < 100; b++)
			{
				sw.Restart();
				Scent.Deposit(CellPos(2000 + 3 * b, 2000),
					ScentKind.Danger, 1f);
				sw.Stop();
				burstNs[b] = sw.ElapsedTicks;
			}
			Array.Sort(burstNs);
			double tickUs = 1_000_000.0 / System.Diagnostics.Stopwatch.Frequency;
			Log($"scent burst cells={Scent.CellCount} townAfter={Scent.Sample(townPos).Town:F3} " +
				$"depositUs p50={burstNs[50] * tickUs:F1} p99={burstNs[98] * tickUs:F1} max={burstNs[99] * tickUs:F1}");

			// Refresh at saturation: centre on the filled block's
			// -x edge, so new splat cells (dx=-1) are visited
			// before the existing centre.
			Vector2 edgePos = CellPos(0, 30);
			float edgeBefore = Scent.Sample(edgePos).Death;
			Scent.Deposit(edgePos, ScentKind.Death, 1f);
			float edgeAfter = Scent.Sample(edgePos).Death;
			Log($"scent refresh edgeBefore={edgeBefore:F3} edgeAfter={edgeAfter:F3} cells={Scent.CellCount}");

			// Expired capacity returns via the periodic prune.
			Scent.Prune(1_000_000_000);
			Log($"scent pruneFuture cells={Scent.CellCount}");

			// World-load reset of ScentSystem state (reflection:
			// timer and playerWasDead are private by design).
			var sys = ModContent.GetInstance<ScentSystem>();
			const System.Reflection.BindingFlags priv =
				System.Reflection.BindingFlags.NonPublic |
				System.Reflection.BindingFlags.Instance;
			var timerField = typeof(ScentSystem).GetField("timer", priv);
			var deadField = typeof(ScentSystem).GetField("playerWasDead", priv);
			timerField.SetValue(sys, 777);
			((bool[])deadField.GetValue(sys))[0] = true;
			Scent.Deposit(CellPos(5, 5), ScentKind.Death, 1f);
			sys.OnWorldLoad();
			bool wasDeadAfter = ((bool[])deadField.GetValue(sys))[0];
			Log($"scent worldReset timer={(int)timerField.GetValue(sys)} wasDead={wasDeadAfter} cells={Scent.CellCount}");
			Log("HARNESS DONE");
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
		//  phases 3-5 (#127 split): same cave, pure-function
		//          PerceptionRange logs at detection 0, 1, 2
		//          for a light-hating profile (zombie) and a
		//          light-loving one, plus avoidance scaling
		//          logged as visible config values. Rig runs
		//          these headless; no live claim is made here.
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
			// #127 fixture: detection bend vs avoidance, pure
			// function, log-only (rig fixture section of #127).
			var hater = new AffinityProfile { Light = -0.8f };
			var lover = new AffinityProfile { Light = 0.9f };
			foreach (float det in new[] { 0f, 1f, 2f })
			{
				Log($"light127 det={det} haterDarkRange={Affinities.PerceptionRange(0.1f, 0.1f, hater, det):F0} haterLitRange={Affinities.PerceptionRange(0.1f, 0.9f, hater, det):F0} loverLitRange={Affinities.PerceptionRange(0.1f, 0.9f, lover, det):F0} loverDarkRange={Affinities.PerceptionRange(0.9f, 0.1f, lover, det):F0}");
			}
			Log($"light127 config detection={config.LightDetectionStrength} avoidance={config.LightAvoidanceStrength} affinity={config.AffinityStrength}");
		}

		public override void PostUpdateWorld()
		{
			if (!Enabled)
				return;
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

		// #71 far-pressure exercise helpers. FarApartPressure is
		// invoked via reflection so this same harness runs against
		// the pre-fix build for the before numbers: the fix must
		// not be load-bearing for its own baseline.
		private static System.Reflection.MethodInfo FarMethod()
		{
			return typeof(BehaviourSystem).GetMethod("FarApartPressure",
				System.Reflection.BindingFlags.NonPublic |
				System.Reflection.BindingFlags.Static);
		}

		private static long FarCounter(string name)
		{
			var prop = typeof(BehaviourSystem).GetProperty(name,
				System.Reflection.BindingFlags.Public |
				System.Reflection.BindingFlags.Static);
			return prop == null ? -1 : (long)prop.GetValue(null);
		}

		private static void FarClearSteers(int[,] cand)
		{
			for (int pi = 0; pi < cand.GetLength(0); pi++)
				for (int k = 0; k < cand.GetLength(1); k++)
				{
					int idx = cand[pi, k];
					if (idx < 0 || idx >= Main.maxNPCs)
						continue;
					NPC n = Main.npc[idx];
					if (n != null && n.active)
					{
						SteerGlobalNPC.ClearSteer(n, SteerOwner.FarPressure);
						SteerGlobalNPC.ClearSteer(n, SteerOwner.Behaviour);
					}
				}
		}

		// Alternate a small offset on players and candidates each
		// round so idle/farm detection (which the natural server
		// tick may or may not be advancing while this thread runs)
		// never trips mid-exercise. Relative geometry is unchanged.
		private static void FarJiggle(int[,] cand, int round)
		{
			float dx = round % 2 == 0 ? 8f : -8f;
			for (int pi = 0; pi < cand.GetLength(0); pi++)
			{
				Player p = Main.player[pi];
				if (p != null && p.active)
					p.position.X += dx;
				for (int k = 0; k < cand.GetLength(1); k++)
				{
					int idx = cand[pi, k];
					if (idx >= 0 && idx < Main.maxNPCs &&
						Main.npc[idx] != null && Main.npc[idx].active)
						Main.npc[idx].position.X += dx;
				}
			}
		}

		// One far-pressure round. Returns per-player accepted
		// FarPressure steers; distinctSteered counts distinct NPC
		// indices steered, so a double claim shows up as
		// total > distinct. Steers are cleared afterwards, standing
		// in for the 55-tick expiry between real 60-tick rounds.
		private static int[] FarRound(System.Reflection.MethodInfo far,
			int[,] cand, int round, out int total, out int distinct)
		{
			FarJiggle(cand, round);
			try { far.Invoke(null, null); }
			catch (System.Reflection.TargetInvocationException e)
			{
				Log($"far invoke EXCEPTION round={round}: {e.InnerException}");
			}
			int players = cand.GetLength(0);
			var counts = new int[players];
			var seen = new System.Collections.Generic.HashSet<int>();
			total = 0;
			for (int pi = 0; pi < players; pi++)
				for (int k = 0; k < cand.GetLength(1); k++)
				{
					int idx = cand[pi, k];
					if (idx < 0 || idx >= Main.maxNPCs)
						continue;
					NPC n = Main.npc[idx];
					if (n == null || !n.active)
						continue;
					var steer = n.GetGlobalNPC<SteerGlobalNPC>();
					if (steer.IsSteering && steer.Owner == SteerOwner.FarPressure)
					{
						counts[pi]++;
						total++;
						seen.Add(idx);
					}
				}
			distinct = seen.Count;
			FarClearSteers(cand);
			return counts;
		}

		// Dummy slots never joined, so tModLoader never ran its
		// per-slot ModPlayer setup for them and GetModPlayer
		// throws IndexOutOfRange (Player.TML.cs). Real joined
		// players always have this done; do it for the dummies
		// via the same internal entry the join path uses.
		private static void FarEnsureModPlayer(Player p)
		{
			try { p.GetModPlayer<MoonlitNeighborsPlayer>(); return; }
			catch { }
			var setup = typeof(PlayerLoader).GetMethod("SetupPlayer",
				System.Reflection.BindingFlags.NonPublic |
				System.Reflection.BindingFlags.Static);
			if (setup != null)
				setup.Invoke(null, new object[] { p });
		}

		private static string FarCounts(int[] counts)
		{
			string s = "";
			for (int i = 0; i < counts.Length; i++)
				s += (i > 0 ? "," : "") + counts[i];
			return s;
		}

		// #71: 8 distant eligible players, disjoint candidate
		// groups of 4, shared cap 8 and per-player cap 2, so every
		// round is saturated and rotation decides who is served.
		// Then: denied steers, a disconnect, and a boss on one
		// player. Ends with an allocation / per-round cost loop
		// over the same workload (own counters, #69 not landed).
		private static void RunFar()
		{
			for (int i = 0; i < Main.maxNPCs; i++)
				if (Main.npc[i].active && Main.npc[i].townNPC)
					Main.npc[i].active = false;
			var (ax, ay) = BuildLayout();
			Main.hardMode = true;
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			config.Level = MoonlitNeighborsLevel.FullMoon;
			config.ProbesEnabled = true;
			config.ForecastEnabled = true;
			config.MutualDarknessEnabled = false;
			Main.dayTime = false;
			Main.time = 1000;
			Main.bloodMoon = false;
			Main.eclipse = false;
			Main.invasionType = 0;
			Main.pumpkinMoon = false;
			Main.snowMoon = false;

			int[] townTypes = { NPCID.Guide, NPCID.Merchant, NPCID.Nurse };
			for (int k = 0; k < townTypes.Length; k++)
			{
				int i = NPC.NewNPC(new EntitySource_Misc("hystest-far"),
					ax * 16 + (k - 1) * 32, ay * 16, townTypes[k]);
				if (i >= 0 && i < Main.maxNPCs)
				{
					Main.npc[i].homeless = false;
					Main.npc[i].homeTileX = ax + (k - 1) * 2;
					Main.npc[i].homeTileY = ay;
					Main.npc[i].position = new Vector2(
						(ax + (k - 1) * 2) * 16f, ay * 16f);
				}
			}
			TownAnchor.Refresh();
			Vector2 town = RaidSystem.TownAnchor();
			Log($"far setup townAnchor={town} housed={TownAnchor.HousedNpcCount}");

			const int Players = 8;
			const int PerGroup = 4;
			var cand = new int[Players, PerGroup];
			int spawned = 0;
			for (int pi = 0; pi < Players; pi++)
			{
				Player p = Main.player[pi];
				p.active = true;
				FarEnsureModPlayer(p);
				p.name = "far" + pi;
				p.position = town + new Vector2(3000f + pi * 3520f, 0f);
				p.statLife = p.statLifeMax = 1000;
				p.immune = true;
				p.immuneTime = 100000;
				for (int k = 0; k < PerGroup; k++)
				{
					int idx = NPC.NewNPC(new EntitySource_Misc("hystest-far"),
						(int)(p.Center.X + 800f + k * 80f), (int)p.Center.Y,
						NPCID.Zombie);
					cand[pi, k] = idx;
					if (idx >= 0 && idx < Main.maxNPCs)
					{
						spawned++;
						NPC n = Main.npc[idx];
						n.target = pi;
						n.despawnEncouraged = false;
						n.timeLeft = 60 * 60 * 10;
					}
				}
			}
			int sample = cand[0, 0];
			EnemyTraits st = sample >= 0
				? TraitClassifier.Classify(Main.npc[sample])
				: default;
			Log($"far setup players={Players} candidates={spawned} sampleHandling={st.Handling} sampleTier={(sample >= 0 ? Behaviour.TierFor(Main.npc[sample], st).ToString() : "?")}");

			var far = FarMethod();
			if (far == null)
			{
				Log("far RESULT pass=False reason=FarApartPressure-not-found");
				Log("HARNESS DONE");
				return;
			}

			bool ok = true;
			// Fairness: 4 saturated rounds. Everyone must be served
			// within any 2 consecutive rounds, nobody over the
			// per-player cap, total never over the shared cap, and
			// no NPC claimed twice in a round.
			var servedTotal = new int[Players];
			for (int r = 0; r < 4; r++)
			{
				int[] counts = FarRound(far, cand, r, out int total, out int distinct);
				for (int pi = 0; pi < Players; pi++)
					servedTotal[pi] += counts[pi];
				bool roundOk = total == 8 && distinct == total;
				for (int pi = 0; pi < Players; pi++)
					if (counts[pi] > 2)
						roundOk = false;
				if (r % 2 == 1)
					for (int pi = 0; pi < Players; pi++)
						if (servedTotal[pi] == 0)
							roundOk = false;
				ok &= roundOk;
				Log($"far round={r} counts=[{FarCounts(counts)}] total={total} distinct={distinct} ok={roundOk}");
			}
			Log($"far fairness servedTotal=[{FarCounts(servedTotal)}]");

			// Denied steers: player 0's first two candidates are
			// already under a Critical Behaviour steer. A rival
			// Ambient FarPressure order on one of them must be
			// refused outright, and the round must neither claim
			// nor count them: player 0 is served by its remaining
			// candidates only.
			for (int k = 0; k < 2; k++)
			{
				NPC n = Main.npc[cand[0, k]];
				bool pre = SteerGlobalNPC.SetSteer(n, SteerMode.BiasAway,
					n.Center + new Vector2(100f, 0f), 0.3f, 100000, 0f,
					SteerPriority.Critical, SteerOwner.Behaviour);
				Log($"far denied preSteer k={k} accepted={pre}");
			}
			NPC deniedNpc = Main.npc[cand[0, 0]];
			bool denied = !SteerGlobalNPC.SetSteer(deniedNpc,
				SteerMode.BiasToward, Main.player[0].Center, 0.22f, 55, 0f,
				SteerPriority.Ambient, SteerOwner.FarPressure);
			Log($"far denied rivalOrderRefused={denied}");
			ok &= denied;
			{
				int[] counts = FarRound(far, cand, 4, out int total, out int distinct);
				// counts only ever count FarPressure-owned steers,
				// so counts[0] == 2 with two of player 0's four
				// candidates pre-steered proves the pair was
				// neither claimed nor counted: the only candidates
				// left to serve player 0 are the other two.
				bool roundOk = counts[0] == 2 && total <= 8 && distinct == total;
				ok &= roundOk;
				Log($"far denied round counts=[{FarCounts(counts)}] total={total} distinct={distinct} ok={roundOk}");
				FarClearSteers(cand);
			}

			// Disconnect: player 2 leaves. No steers for them, the
			// round still saturates from the remaining players.
			Main.player[2].active = false;
			{
				int[] counts = FarRound(far, cand, 5, out int total, out int distinct);
				bool roundOk = counts[2] == 0 && total == 8 && distinct == total;
				ok &= roundOk;
				Log($"far disconnect round counts=[{FarCounts(counts)}] total={total} distinct={distinct} ok={roundOk}");
			}
			Main.player[2].active = true;

			// Boss: an Eye targeting player 5 exempts only player 5.
			int bossIdx = NPC.NewNPC(new EntitySource_Misc("hystest-far"),
				(int)(Main.player[5].Center.X + 100f),
				(int)Main.player[5].Center.Y, NPCID.EyeofCthulhu);
			if (bossIdx >= 0 && bossIdx < Main.maxNPCs)
			{
				Main.npc[bossIdx].target = 5;
				Main.npc[bossIdx].despawnEncouraged = false;
				Main.npc[bossIdx].timeLeft = 60 * 60 * 10;
			}
			Log($"far boss spawned idx={bossIdx} bossFlag={(bossIdx >= 0 ? Main.npc[bossIdx].boss.ToString() : "?")}");
			for (int br = 0; br < 2; br++)
			{
				int[] counts = FarRound(far, cand, 6 + br, out int total, out int distinct);
				// Second round must wrap past the exempt player 5
				// and still serve player 0: the boss exempts one
				// player, it does not stall the scan.
				bool roundOk = counts[5] == 0 && total == 8 && distinct == total &&
					(br == 0 || counts[0] == 2);
				ok &= roundOk;
				Log($"far boss round={br} counts=[{FarCounts(counts)}] total={total} distinct={distinct} ok={roundOk}");
			}
			if (bossIdx >= 0 && bossIdx < Main.maxNPCs)
				Main.npc[bossIdx].active = false;

			// Cost loop over the same saturated workload: per-round
			// wall time and managed allocations on this thread,
			// invoke only (counting and clearing stay outside).
			const int PerfRounds = 200;
			var perRoundTicks = new long[PerfRounds];
			long allocBefore = GC.GetAllocatedBytesForCurrentThread();
			long roundsBefore = FarCounter("FarRounds");
			long npcScansBefore = FarCounter("FarNpcSlotsScanned");
			long bossScansBefore = FarCounter("FarBossSlotsScanned");
			var sw = new System.Diagnostics.Stopwatch();
			for (int r = 0; r < PerfRounds; r++)
			{
				FarJiggle(cand, r);
				sw.Restart();
				far.Invoke(null, null);
				sw.Stop();
				perRoundTicks[r] = sw.ElapsedTicks;
				FarClearSteers(cand);
			}
			long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
			Array.Sort(perRoundTicks);
			double TickToUs = 1000000.0 / System.Diagnostics.Stopwatch.Frequency;
			long p50 = perRoundTicks[PerfRounds / 2];
			long p99 = perRoundTicks[(int)(PerfRounds * 0.99)];
			long max = perRoundTicks[PerfRounds - 1];
			Log($"farperf rounds={PerfRounds} allocBytes={allocBytes} allocPerRound={allocBytes / (double)PerfRounds:F1} p50us={p50 * TickToUs:F1} p99us={p99 * TickToUs:F1} maxus={max * TickToUs:F1} farRoundsDelta={(roundsBefore < 0 ? -1 : FarCounter("FarRounds") - roundsBefore)} npcScansDelta={(npcScansBefore < 0 ? -1 : FarCounter("FarNpcSlotsScanned") - npcScansBefore)} bossScansDelta={(bossScansBefore < 0 ? -1 : FarCounter("FarBossSlotsScanned") - bossScansBefore)} maxNPCs={Main.maxNPCs} maxPlayers={Main.maxPlayers}");
			Log($"far RESULT pass={ok}");
			Log("HARNESS DONE");
		}

		// Retreat-rescue check (#72): drives RaidNPC.PostAI directly
		// (no physics step, so any position change is the rescue
		// itself) for trapped retreaters, a trapped attacker and an
		// open-sky retreater, and logs distances to the anchor.
		private static NPC MakeRaidNpc(Vector2 center, Vector2 anchor,
			bool retreating, bool leader)
		{
			int i = NPC.NewNPC(new EntitySource_Misc("hystest-retreat"),
				(int)center.X, (int)center.Y, NPCID.Zombie);
			if (i < 0 || i >= Main.maxNPCs) return null;
			NPC npc = Main.npc[i];
			var r = npc.GetGlobalNPC<RaidNPC>();
			r.IsRaid = true;
			r.IsLeader = leader;
			r.Retreating = retreating;
			r.Anchor = anchor;
			npc.Center = center;
			npc.velocity = Vector2.Zero;
			npc.despawnEncouraged = false;
			npc.timeLeft = 60 * 60 * 10;
			return npc;
		}

		private static void FillSolid(int cx, int cy, int halfW, int halfH)
		{
			for (int x = cx - halfW; x <= cx + halfW; x++)
				for (int y = cy - halfH; y <= cy + halfH; y++)
					Place(x, y, TileID.StoneSlab);
		}

		private static void ClearRect(int cx, int cy, int halfW, int halfH)
		{
			for (int x = cx - halfW; x <= cx + halfW; x++)
				for (int y = cy - halfH; y <= cy + halfH; y++)
					Clear(x, y);
		}

		// Issue #122 rig fixture: skeleton archers carry a 45% HP
		// ambient retreat threshold; other types keep the 25% default
		// (registered traits are defaulted in Classify/Register).
		private static void RunMorale()
		{
			int sx = Main.spawnTileX, sy = Main.spawnTileY;
			Main.player[0].active = true;
			Main.player[0].name = "hystest-dummy";
			Main.player[0].position = new Vector2(sx * 16f, sy * 16f);
			Main.player[0].statLife = Main.player[0].statLifeMax = 1000;
			Main.player[0].immune = true;
			Main.player[0].immuneTime = 100000;
			bool pass = true;
			(int type, float want)[] cases =
			{
				(NPCID.SkeletonArcher, 0.45f),
				(NPCID.Zombie, TraitClassifier.DefaultRetreatHpFrac),
				(NPCID.Skeleton, TraitClassifier.DefaultRetreatHpFrac),
			};
			foreach ((int type, float want) in cases)
			{
				int idx = NPC.NewNPC(new EntitySource_Misc("hystest-morale"), sx * 16, (sy - 4) * 16, type);
				bool spawned = idx >= 0 && idx < Main.maxNPCs && Main.npc[idx].active;
				float got = spawned ? TraitClassifier.Classify(Main.npc[idx]).RetreatHpFrac : -1f;
				bool ok = spawned && Math.Abs(got - want) < 0.001f;
				pass &= ok;
				Log($"morale122 type={type} spawned={spawned} retreatHpFrac={got:F2} want={want:F2} pass={ok}");
				for (int i = 0; i < Main.maxNPCs; i++)
					if (Main.npc[i].active && !Main.npc[i].townNPC && Main.npc[i].whoAmI != 0)
						Main.npc[i].active = false;
			}
			Log($"morale122 OVERALL pass={pass}");
			Log("HARNESS DONE");
		}

		private static void RunRetreat()
		{
			var (ax, ay) = BuildLayout();
			Vector2 anchor = new Vector2(ax * 16f, ay * 16f);
			Log($"retreat72 layout={Layout} anchorTile={ax},{ay}");

			// A: leader + follower encased in a large solid block
			// east of town (away = east), no outward opening within
			// the bounded rescue search. Expect: no inward move at
			// the 181-tick rescue, no move at all, and the retreat
			// timeout cleanup deactivates each exactly once.
			int txA = ax + 60, tyA = ay;
			FillSolid(txA, tyA, 10, 6);
			NPC leader = MakeRaidNpc(new Vector2(txA * 16f, tyA * 16f), anchor, true, true);
			NPC follower = MakeRaidNpc(new Vector2((txA + 2) * 16f, tyA * 16f), anchor, true, false);
			float distA0 = Vector2.Distance(leader.Center, anchor);
			float distF0 = Vector2.Distance(follower.Center, anchor);
			float minDistA = distA0, minDistF = distF0;
			int leaderOffAt = -1, followerOffAt = -1, leaderOffCount = 0, followerOffCount = 0;
			bool leaderWasActive = true, followerWasActive = true;
			for (int t = 1; t <= 1250; t++)
			{
				if (leader.active) leader.GetGlobalNPC<RaidNPC>().PostAI(leader);
				if (follower.active) follower.GetGlobalNPC<RaidNPC>().PostAI(follower);
				if (leader.active) minDistA = Math.Min(minDistA, Vector2.Distance(leader.Center, anchor));
				if (follower.active) minDistF = Math.Min(minDistF, Vector2.Distance(follower.Center, anchor));
				if (leaderWasActive && !leader.active) { leaderOffAt = t; leaderOffCount++; }
				if (followerWasActive && !follower.active) { followerOffAt = t; followerOffCount++; }
				leaderWasActive = leader.active; followerWasActive = follower.active;
				if (t == 250)
					Log($"retreat72 A t=250 leaderActive={leader.active} leaderDist={Vector2.Distance(leader.Center, anchor):F0} followerActive={follower.active} followerDist={Vector2.Distance(follower.Center, anchor):F0} startLeader={distA0:F0} startFollower={distF0:F0}");
			}
			bool passA = minDistA >= distA0 - 0.01f && minDistF >= distF0 - 0.01f
				&& leaderOffAt > 250 && followerOffAt > 250
				&& leaderOffCount == 1 && followerOffCount == 1;
			Log($"retreat72 A RESULT pass={passA} minLeaderDist={minDistA:F0} minFollowerDist={minDistF:F0} leaderOffAt={leaderOffAt} followerOffAt={followerOffAt} leaderOffCount={leaderOffCount} followerOffCount={followerOffCount}");

			// B: retreater in a small solid pocket west of town with
			// open ground further west. Expect the rescue at tick
			// 181 to move it outward (distance grows), landing on a
			// non-solid centre tile.
			int txB = ax - 60, tyB = ay;
			ClearRect(txB - 8, tyB, 5, 3);
			FillSolid(txB, tyB, 3, 3);
			NPC esc = MakeRaidNpc(new Vector2(txB * 16f, tyB * 16f), anchor, true, false);
			float distB0 = Vector2.Distance(esc.Center, anchor);
			float distB181 = -1f; bool solidB181 = true;
			for (int t = 1; t <= 250; t++)
			{
				if (esc.active) esc.GetGlobalNPC<RaidNPC>().PostAI(esc);
				if (t == 181) { distB181 = Vector2.Distance(esc.Center, anchor); solidB181 = SolidAt(esc.Center); }
			}
			bool passB = distB181 > distB0 && !solidB181 && esc.active;
			Log($"retreat72 B RESULT pass={passB} startDist={distB0:F0} distAt181={distB181:F0} solidAt181={solidB181} activeAt250={esc.active} endDist={Vector2.Distance(esc.Center, anchor):F0}");
			esc.active = false;

			// C: still-attacking NPC encased east/above town.
			// Vanilla-compatible behaviour is unchanged: at tick 181
			// it is rescued halfway toward the anchor.
			int txC = ax + 40, tyC = ay - 20;
			FillSolid(txC, tyC, 6, 6);
			NPC atk = MakeRaidNpc(new Vector2(txC * 16f, tyC * 16f), anchor, false, false);
			float distC0 = Vector2.Distance(atk.Center, anchor);
			float distC181 = -1f; bool solidC181 = true;
			for (int t = 1; t <= 200; t++)
			{
				if (atk.active) atk.GetGlobalNPC<RaidNPC>().PostAI(atk);
				if (t == 181) { distC181 = Vector2.Distance(atk.Center, anchor); solidC181 = SolidAt(atk.Center); }
			}
			bool passC = distC181 > 0f && distC181 < distC0 * 0.75f && !solidC181;
			Log($"retreat72 C RESULT pass={passC} startDist={distC0:F0} distAt181={distC181:F0} solidAt181={solidC181}");
			atk.active = false;

			// D: sky comparison. Retreater in open air, never solid:
			// no rescue, no teleport, position untouched.
			Vector2 skyPos = new Vector2((ax + 60) * 16f, (ay - 40) * 16f);
			ClearRect(ax + 60, ay - 40, 4, 4);
			NPC sky = MakeRaidNpc(skyPos, anchor, true, false);
			for (int t = 1; t <= 250; t++)
				if (sky.active) sky.GetGlobalNPC<RaidNPC>().PostAI(sky);
			bool passD = sky.active && Vector2.Distance(sky.Center, skyPos) < 0.01f;
			Log($"retreat72 D RESULT pass={passD} active={sky.active} moved={Vector2.Distance(sky.Center, skyPos):F1} solidAtStart={SolidAt(skyPos)}");
			sky.active = false;

			Log($"retreat72 OVERALL pass={passA && passB && passC && passD} A={passA} B={passB} C={passC} D={passD}");
			Log("HARNESS DONE");
		}

		// #129 fixtures: pure territory decisions (edge stop, 60s
		// give-up, return home, re-aggro) plus a live claim on a
		// spawned predator. Pure checks need no fight; the live
		// check drives PostAI directly on the rig server, as the
		// retreat fixtures do.
		private static void RunTerritoryFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"TERRITORYFIXTURE PASS {name}"); }
				else { fail++; Log($"TERRITORYFIXTURE FAIL {name}"); }
			}
			try
			{
				Vector2 home = new Vector2(100f * 16f, 100f * 16f);
				Check("predator-types",
					TerritoryGlobalNPC.IsPredatorType(NPCID.BloodWolf) &&
					TerritoryGlobalNPC.IsPredatorType(NPCID.Werewolf) &&
					!TerritoryGlobalNPC.IsPredatorType(NPCID.Zombie) &&
					!TerritoryGlobalNPC.IsPredatorType(NPCID.Bunny));
				Check("distance-tiles",
					Math.Abs(TerritoryGlobalNPC.TilesBetween(home,
						home + new Vector2(150f * 16f, 0f)) - 150f) < 0.01f);
				Check("inside-edge-free",
					!TerritoryGlobalNPC.PastEdge(149f) &&
					!TerritoryGlobalNPC.PastEdge(TerritoryGlobalNPC.LeashTiles));
				Check("past-edge-stops",
					TerritoryGlobalNPC.PastEdge(TerritoryGlobalNPC.LeashTiles + 1f));
				Check("player-outside",
					TerritoryGlobalNPC.PlayerOutside(151f) &&
					!TerritoryGlobalNPC.PlayerOutside(150f));
				Check("give-up-after-60s",
					!TerritoryGlobalNPC.ShouldGiveUp(TerritoryGlobalNPC.GiveUpTicks - 15) &&
					TerritoryGlobalNPC.ShouldGiveUp(TerritoryGlobalNPC.GiveUpTicks));
				Check("reached-home",
					TerritoryGlobalNPC.ReachedHome(TerritoryGlobalNPC.HomeTiles) &&
					!TerritoryGlobalNPC.ReachedHome(TerritoryGlobalNPC.HomeTiles + 1f));
				Check("reaggro-inside",
					TerritoryGlobalNPC.PlayerBackInTerritory(10f) &&
					!TerritoryGlobalNPC.PlayerBackInTerritory(TerritoryGlobalNPC.LeashTiles));

				// Live claim: a spawned predator claims its ground,
				// holds despawn off, and drops a chase whose target
				// stays outside past the 60 second give-up.
				var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				config.TerritoryEnabled = true;
				config.Level = MoonlitNeighborsLevel.Stirring;
				Main.player[0].active = true;
				Main.player[0].dead = false;
				Vector2 spawn = new Vector2(200f * 16f, 200f * 16f);
				Main.player[0].Center = spawn;
				int idx = NPC.NewNPC(new EntitySource_Misc("hystest-territory"),
					(int)spawn.X, (int)spawn.Y, NPCID.BloodWolf);
				Check("live-spawn", idx >= 0 && idx < Main.maxNPCs);
				NPC wolf = Main.npc[idx];
				wolf.despawnEncouraged = false;
				wolf.timeLeft = 60 * 60 * 10;
				var territory = wolf.GetGlobalNPC<TerritoryGlobalNPC>();
				for (int k = 0; k < 20; k++)
				{
					Main.GameUpdateCount += 15;
					territory.PostAI(wolf);
				}
				Check("live-claims-home", territory.IsTerritorial);
				Check("live-home-at-spawn",
					TerritoryGlobalNPC.TilesBetween(territory.HomeCenter, spawn) < 40f);
				// Target far outside the 150 tile range, held there
				// past the give-up window: chase must be dropped.
				Main.player[0].Center = spawn + new Vector2(200f * 16f, 0f);
				// 100 tiles out: past the 24 tile home-arrival radius,
				// so the returning state is observable, not instantly
				// settled back to Claimed.
				wolf.Center = spawn + new Vector2(100f * 16f, 0f);
				wolf.target = 0;
				for (int k = 0; k < 300; k++)
				{
					Main.GameUpdateCount += 15;
					territory.PostAI(wolf);
				}
				Check("live-gives-up-outside", territory.IsReturningHome);
				Check("live-target-dropped", wolf.target == -1);
				wolf.active = false;
			}
			catch (Exception e)
			{
				fail++;
				Log("TERRITORYFIXTURE EXCEPTION: " + e);
			}
			Log($"TERRITORYFIXTURE DONE pass={pass} fail={fail}");
		}

		private static void Run()
		{
			if (!Enabled)
				return;
			if (MoraleMode) { RunMorale(); return; }
			if (TerritoryMode) { RunTerritoryFixtures(); return; }
			if (PolicyMode) { RunPolicyFixtures(); return; }
			if (DamageMode) { RunDamageFixtures(); RunDamageWorldFixture(); return; }
			if (DamagePlayerMode) { RunDamagePlayerFixture(); return; }
			if (ModCallMode) { RunModCallFixtures(); return; }
			if (FarMode) { RunFar(); return; }
			if (RetreatMode) { RunRetreat(); return; }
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
				RunPerf(anchor);
				return;
			}

			if (ScentMode) { RunScent(); return; }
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
