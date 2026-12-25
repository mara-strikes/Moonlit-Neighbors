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
		private static bool ModCallMode =>
			Environment.GetEnvironmentVariable("HYSTEST_MODCALL") == "1";
		private static string SoakStage =>
			Environment.GetEnvironmentVariable("HYSTEST_SOAK") ?? "";
		private static bool DarkMode =>
			Environment.GetEnvironmentVariable("HYSTEST_DARK") is "1" or
				"modded:zombie" or "released:zombie" or
				"modded:demon-eye" or "released:demon-eye" or
				"modded:eater-of-souls" or "released:eater-of-souls" or "summon-contact" or "reacquire:zombie";
		private static bool EarnedMode =>
			Environment.GetEnvironmentVariable("HYSTEST_EARNED") == "1";
		private static bool FarMode =>
			Environment.GetEnvironmentVariable("HYSTEST_FAR") == "1";
		private static bool QuietGapMode =>
			Environment.GetEnvironmentVariable("HYSTEST_QUIETGAP") == "1";
		private static bool RetreatMode =>
			Environment.GetEnvironmentVariable("HYSTEST_RETREAT") == "1";
		private static bool HearingMode =>
			Environment.GetEnvironmentVariable("HYSTEST_HEARING") == "1";
		private static bool MiningNoiseMode =>
			Environment.GetEnvironmentVariable("HYSTEST_MININGNOISE") == "1";
		private static bool IdleLightMode =>
			Environment.GetEnvironmentVariable("HYSTEST_IDLE") == "1";
		private static bool PressureMode =>
			Environment.GetEnvironmentVariable("HYSTEST_PRESSURE") == "1";
		private static bool WoundMode =>
			Environment.GetEnvironmentVariable("HYSTEST_WOUND") == "1";
		private static bool LastStandMode =>
			Environment.GetEnvironmentVariable("HYSTEST_LASTSTAND") == "1";
		private static bool StrikeExitMode =>
			Environment.GetEnvironmentVariable("HYSTEST_STRIKEEXIT") == "1";
		private static bool ChargeMissMode =>
			Environment.GetEnvironmentVariable("HYSTEST_CHARGEMISS") == "1";
		private static bool RushGapMode =>
			Environment.GetEnvironmentVariable("HYSTEST_RUSHGAP") == "1";
		private static bool PhaseYieldMode =>
			Environment.GetEnvironmentVariable("HYSTEST_PHASEYIELD") == "1";
		private static bool StillnessMode =>
			Environment.GetEnvironmentVariable("HYSTEST_STILLNESS") == "1";
		private static bool WatchExpiryMode =>
			Environment.GetEnvironmentVariable("HYSTEST_WATCHEXPIRY") == "1";
		private static bool WatchFacingMode =>
			Environment.GetEnvironmentVariable("HYSTEST_WATCHFACING") == "1";
		private static bool CatalogResetMode =>
			Environment.GetEnvironmentVariable("HYSTEST_CATALOGRESET") == "1";
		private static bool SearchInputMode =>
			Environment.GetEnvironmentVariable("HYSTEST_SEARCHINPUT") == "1";
		private static bool DoorChoiceMode => Environment.GetEnvironmentVariable("HYSTEST_DOORCHOICE") == "1";
		private static bool EventWeightMode => Environment.GetEnvironmentVariable("HYSTEST_EVENTWEIGHT") == "1";
		private static bool LiveTrialMode => Environment.GetEnvironmentVariable("HYSTEST_LIVETRIAL") == "1";
		private static bool BrowserPerfMode => Environment.GetEnvironmentVariable("HYSTEST_BROWSERPERF") == "1";
		private static bool WinningRuleMode => Environment.GetEnvironmentVariable("HYSTEST_WINNINGRULE") == "1";
		private static bool CatalogStartMode => Environment.GetEnvironmentVariable("HYSTEST_CATALOGSTART") == "1";
		private static bool DoorstepMode => Environment.GetEnvironmentVariable("HYSTEST_DOORSTEP") == "1";
		private static bool GrazeMode => Environment.GetEnvironmentVariable("HYSTEST_GRAZE") == "1";
		private static bool PetOutingMode => Environment.GetEnvironmentVariable("HYSTEST_PETOUTING") == "1";
		// Enabled gate: true if any HYSTEST_* mode is set, false for no-flag path.
		private static bool RaidGateMode => Environment.GetEnvironmentVariable("HYSTEST_RAID_GATE") is "1" or "night";
		private static bool raidGateRan;
		private static bool Enabled => RaidGateMode ||
			(Environment.GetEnvironmentVariable("HYSTEST_LAYOUT") is
				"shoebox" or "sky" or "underground" or "platform") ||
			PerfMode || ScentMode || TdMode || EconMode || ClassifyMode ||
			PolicyMode || ModCallMode || DarkMode || EarnedMode || FarMode || RetreatMode ||
			HearingMode || MiningNoiseMode || IdleLightMode || PressureMode || WoundMode || LastStandMode || StrikeExitMode || ChargeMissMode || RushGapMode || PhaseYieldMode || StillnessMode ||
			WatchExpiryMode || WatchFacingMode || CatalogResetMode ||
			SearchInputMode || DoorChoiceMode || EventWeightMode || LiveTrialMode ||
			BrowserPerfMode || WinningRuleMode || CatalogStartMode || DoorstepMode || GrazeMode || PetOutingMode ||
			SoakStage.Length > 0;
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
		private static float darkStartDist;
		private static int darkCaveY;
		private static int darkNpcType;
		private static int darkInvalid;
		private static volatile bool darkReady;
		private static bool darkMovementOnly;
		private static bool darkPolicyReleased;
		private static bool summonContactMode;
		private static bool reacquireMode, reacquireLost;
		private static int reacquirePlayer, reacquireLastVerdict, reacquirePreviousRemaining;
		private static PerceptionVerdict reacquireSeen;
		private static PerceptionVerdict summonDirect;
		private static int summonFailed;
		private static readonly System.Collections.Generic.List<(int x,int y)> TdDoors = new();

		private static void Log(string msg) =>
			ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>().Logger.Info("[HYSTEST] " + msg);

		public override void OnWorldLoad()
		{
			if (!Enabled) return;
			darkReady = false;
			Hearing.Clear(); // fresh world, fresh noise ring (#130)
			Log($"world loaded layout={Layout} dayTime={Main.dayTime} time={Main.time} spawn={Main.spawnTileX},{Main.spawnTileY} world={Main.maxTilesX}x{Main.maxTilesY}");
			System.Threading.Tasks.Task.Run(async () =>
			{
				await System.Threading.Tasks.Task.Delay(3000);
				try { Run(); }
				catch (Exception e) { Log("HARNESS EXCEPTION: " + e); }
			});
		}

		// #130 hearing fixtures: pure range/coarsen math plus ring
		// behaviour, no live fight. Key invariant: raising and querying
		// a noise never touches perception, so by construction an
		// unperceived enemy stays unperceived with no last-seen point.
		private static void RunHearingFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"HEARINGFIXTURE PASS {name}"); }
				else { fail++; Log($"HEARINGFIXTURE FAIL {name}"); }
			}
			try
			{
				Hearing.Clear();
				Vector2 coarse = Hearing.Coarsen(new Vector2(129f, 257f));
				Check("coarsen-snaps-to-cell-centre",
					coarse == new Vector2(192f, 320f));
				float gunDry = Hearing.EffectiveRange(1.15f, 1f, false, 0);
				float gunRain = Hearing.EffectiveRange(1.15f, 1f, true, 0);
				Check("rain-muffles", gunRain < gunDry * 0.6f);
				float gunWall = Hearing.EffectiveRange(1.15f, 1f, false, 2);
				Check("walls-muffle", gunWall < gunDry * 0.4f);
				Check("dumb-ears-are-zero",
					Hearing.TierEar(Intelligence.Dumb) == 0f &&
					Hearing.TierEar(Intelligence.Cunning) > Hearing.TierEar(Intelligence.Instinct));
				int now = (int)Main.GameUpdateCount;
				Hearing.Raise(new Vector2(5000f, 5000f), 1.15f, 0);
				Check("ring-has-event", Hearing.Count == 1);
				// A zombie 300px from the coarse cell hears it; one at
				// 4000px does not. Query is read-only for perception.
				int idx = NPC.NewNPC(new EntitySource_Misc("hystest-hearing"),
					(int)coarse.X + 300, (int)coarse.Y, NPCID.Zombie);
				int farIdx = NPC.NewNPC(new EntitySource_Misc("hystest-hearing"),
					(int)coarse.X + 4000, (int)coarse.Y, NPCID.Zombie);
				Check("spawned", idx >= 0 && idx < Main.maxNPCs && farIdx >= 0 && farIdx < Main.maxNPCs);
				if (idx >= 0 && idx < Main.maxNPCs && farIdx >= 0 && farIdx < Main.maxNPCs)
				{
					NPC near = Main.npc[idx];
					NPC far = Main.npc[farIdx];
					near.despawnEncouraged = false; near.timeLeft = 60 * 60;
					far.despawnEncouraged = false; far.timeLeft = 60 * 60;
					// Terrain must not decide this fixture: ghosts hear
					// through walls by design, range math is the subject.
					near.noTileCollide = true;
					far.noTileCollide = true;
					float ear = Hearing.TierEar(Behaviour.TierFor(near,
						TraitClassifier.Classify(near)));
					bool heardNear = Hearing.TryGetHeardNoise(near, ear, now, out NoiseEvent got);
					bool heardFar = Hearing.TryGetHeardNoise(far, ear, now, out NoiseEvent _);
					// Anchor handed to the steer is the coarse cell,
					// within one cell of the true noise position.
					bool coarseOnly = heardNear &&
						Vector2.Distance(got.CoarsePos, new Vector2(5000f, 5000f)) <= 128f;
					Check("near-hears-coarse-only", coarseOnly);
					Check("far-does-not-hear", !heardFar);
					// If the zombie is tier-gated dumb, ear is 0 and
					// near must NOT hear: either way the invariant is
					// hearing follows the ear, never free information.
					Check("hearing-follows-ear", ear <= 0f ? !heardNear : heardNear);
					Check("no-perception-from-noise",
						Perception.Cached(near).State != PerceptionState.Perceived);
					// Stale events expire even for a listener in range.
					bool staleHeard = Hearing.TryGetHeardNoise(near,
						ear, now + Hearing.NoiseTicks + 1, out NoiseEvent _);
					Check("stale-expires", !staleHeard);
					near.active = false;
					far.active = false;
				}
			}
			catch (Exception e) { fail++; Log($"HEARINGFIXTURE EXCEPTION {e}"); }
			Log($"HEARINGFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}


		// #147 mining-noise fixtures: replay accepted and rejected
		// breaks against the pure evaluator, then the coalescing /
		// cap / occupied-buffer behaviour of the hearing ring.
		// No live fight: a break is a watched cell going absent,
		// everything else must stay quiet.
		// #134 siege door choice: pure selection over validated
		// candidates. Ordinary door nearer than the barricade:
		// Inherit keeps the pre-#134 nearest rule, Prefer takes
		// the barricade, Avoid takes the ordinary door and, with
		// only barricades offered, nothing. Replaced, protected
		// and unreachable candidates are never scored, a held
		// objective dies on removal/replacement/disable/raid
		// end, and retries are bounded.
		private static void RunDoorChoiceFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"DOORCHOICEFIXTURE PASS {name}"); }
				else { fail++; Log($"DOORCHOICEFIXTURE FAIL {name}"); }
			}
			DoorCandidate Cand(bool barricade, float dist, int snap) =>
				new DoorCandidate {
					IsBarricade = barricade, Validated = true,
					Permitted = true, Reachable = true,
					DistanceSquared = dist * dist,
					CellX = snap, CellY = 100, Snapshot = snap
				};
			try
			{
				var ordinary = Cand(false, 64f, 1);
				var barricade = Cand(true, 160f, 2);
				var both = new[] { ordinary, barricade };
				Check("inherit-nearest-ordinary",
					DoorChoice.Select(DoorChoiceSetting.Inherit,
						both, 2) == 0);
				Check("prefer-barricade-over-nearer-ordinary",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						both, 2) == 1);
				Check("avoid-ordinary",
					DoorChoice.Select(DoorChoiceSetting.Avoid,
						both, 2) == 0);
				Check("avoid-barricade-only-none",
					DoorChoice.Select(DoorChoiceSetting.Avoid,
						new[] { barricade }, 1) == -1);
				Check("prefer-ordinary-fallback",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						new[] { ordinary }, 1) == 0);
				Check("inherit-nearest-barricade",
					DoorChoice.Select(DoorChoiceSetting.Inherit,
						new[] { barricade, Cand(true, 96f, 3) },
						2) == 1);

				// Replaced tile: snapshot no longer validates.
				var replaced = Cand(true, 32f, 4);
				replaced.Validated = false;
				Check("replaced-never-scored",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						new[] { replaced, ordinary }, 2) == 1);
				// Protected build: interaction not permitted.
				var protectedDoor = Cand(true, 32f, 5);
				protectedDoor.Permitted = false;
				Check("protected-never-scored",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						new[] { protectedDoor }, 1) == -1);
				// Unreachable objective: no clear approach.
				var unreachable = Cand(true, 32f, 6);
				unreachable.Reachable = false;
				Check("unreachable-never-scored",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						new[] { unreachable }, 1) == -1);
				Check("beyond-reach-cap-never-scored",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						new[] { Cand(true, 400f, 7) }, 1) == -1);
				Check("empty-none",
					DoorChoice.Select(DoorChoiceSetting.Prefer,
						both, 0) == -1);

				// Resolution: disabled and invalid are Inherit;
				// a per-type rule is a one-type exception.
				Check("disabled-is-inherit",
					DoorChoice.Resolve(false,
						DoorChoiceSetting.Prefer,
						DoorChoiceSetting.Avoid)
						== DoorChoiceSetting.Inherit);
				Check("per-type-exception",
					DoorChoice.Resolve(true,
						DoorChoiceSetting.Avoid,
						DoorChoiceSetting.Prefer)
						== DoorChoiceSetting.Prefer
					&& DoorChoice.Resolve(true,
						DoorChoiceSetting.Avoid,
						DoorChoiceSetting.Inherit)
						== DoorChoiceSetting.Avoid);
				Check("invalid-is-inherit",
					DoorChoice.Resolve(true,
						(DoorChoiceSetting)99,
						DoorChoiceSetting.Inherit)
						== DoorChoiceSetting.Inherit);

				// Held objective invalidation.
				var objective = DoorChoice.Begin(barricade, 7);
				bool Valid(DoorChoiceSetting setting, bool defence,
					bool raid, int raidId, int snap, bool validated) =>
					DoorChoice.StillValid(objective, setting, defence,
						raid, raidId, snap, validated, validated);
				Check("objective-holds",
					Valid(DoorChoiceSetting.Prefer, true, true, 7,
						2, true));
				Check("objective-removed",
					!Valid(DoorChoiceSetting.Prefer, true, true, 7,
						0, false));
				Check("objective-replaced",
					!Valid(DoorChoiceSetting.Prefer, true, true, 7,
						9, true));
				Check("objective-defence-disabled",
					!Valid(DoorChoiceSetting.Prefer, false, true, 7,
						2, true));
				Check("objective-raid-ended",
					!Valid(DoorChoiceSetting.Prefer, true, false, 7,
						2, true)
					&& !Valid(DoorChoiceSetting.Prefer, true, true,
						8, 2, true));
				Check("objective-avoid-turned-on",
					!Valid(DoorChoiceSetting.Avoid, true, true, 7,
						2, true));

				// Bounded retries, then withdrawal.
				var retry = DoorChoice.Begin(barricade, 7);
				Check("retries-bounded",
					DoorChoice.NoteFailedAttempt(ref retry)
					&& DoorChoice.NoteFailedAttempt(ref retry)
					&& !DoorChoice.NoteFailedAttempt(ref retry)
					&& !retry.Active);
				var held = DoorChoice.Begin(barricade, 7);
				DoorChoice.Withdraw(ref held);
				Check("withdraw-clears", !held.Active);

				// Per-tick held gate: only Prefer in a live
				// raid outside Calm keeps steering. A mid-raid
				// Calm switch withdraws a held objective, it
				// does not merely block new picks.
				Check("held-gate-prefer-holds",
					!DoorChoice.MustWithdraw(
						DoorChoiceSetting.Prefer, true, false));
				Check("held-gate-calm-withdraws",
					DoorChoice.MustWithdraw(
						DoorChoiceSetting.Prefer, true, true));
				Check("held-gate-avoid-withdraws",
					DoorChoice.MustWithdraw(
						DoorChoiceSetting.Avoid, true, false)
					&& DoorChoice.MustWithdraw(
						DoorChoiceSetting.Inherit, true, false));
				Check("held-gate-raid-ended-withdraws",
					DoorChoice.MustWithdraw(
						DoorChoiceSetting.Prefer, false, false));

				// Config surface: off by default resolves
				// Inherit even with Prefer rules present, and a
				// per-type rule touches just that type.
				var config =
					ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				bool priorEnabled = config.DoorChoiceEnabled;
				var priorAll = config.DoorChoiceAll;
				var priorRules = config.DoorChoiceTypeRules;
				try
				{
					config.DoorChoiceEnabled = false;
					config.DoorChoiceAll = DoorChoiceSetting.Prefer;
					config.DoorChoiceTypeRules =
						new System.Collections.Generic.List<
							DoorChoiceTypeRule> {
							new DoorChoiceTypeRule {
								Npc = new Terraria.ModLoader.Config
									.NPCDefinition(NPCID.Zombie),
								Setting = DoorChoiceSetting.Avoid
							}
						};
					Check("config-off-identical",
						config.DoorChoiceFor(NPCID.Zombie)
							== DoorChoiceSetting.Inherit);
					config.DoorChoiceEnabled = true;
					Check("config-one-type-exception",
						config.DoorChoiceFor(NPCID.Zombie)
							== DoorChoiceSetting.Avoid
						&& config.DoorChoiceFor(NPCID.DemonEye)
							== DoorChoiceSetting.Prefer);
				}
				finally
				{
					config.DoorChoiceEnabled = priorEnabled;
					config.DoorChoiceAll = priorAll;
					config.DoorChoiceTypeRules = priorRules;
				}
			}
			catch (Exception e)
			{
				fail++;
				Log("DOORCHOICEFIXTURE EXCEPTION " + e);
			}
			Log($"DOORCHOICEFIXTURE DONE pass={pass} fail={fail}");
		}

		private static void RunEventWeightFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"EVENTWEIGHTFIXTURE PASS {name}"); }
				else { fail++; Log($"EVENTWEIGHTFIXTURE FAIL {name}"); }
			}
			bool Near(float a, float b) => Math.Abs(a - b) < 0.0001f;
			try
			{
				// Ordinary night: no event, exact ordinary
				// (phase) weight, override present or not.
				Check("ordinary-night",
					Near(EventWeight.Effective(true, false, 0.6f,
						true, 1.8f), 0.6f));
				// Active event: explicit value replaces the
				// ordinary phase value whole, never multiplied
				// (0.6 * 1.8 would be 1.08, not 1.8).
				Check("active-event-replaces",
					Near(EventWeight.Effective(true, true, 0.6f,
						true, 1.8f), 1.8f));
				// Event ending before dawn: the same inputs
				// with the flag cleared restore ordinary at
				// once; no state is held between evaluations.
				Check("event-end-restores",
					Near(EventWeight.Effective(true, true, 0.6f,
						true, 1.8f), 1.8f)
					&& Near(EventWeight.Effective(true, false, 0.6f,
						true, 1.8f), 0.6f));
				// Late join / reload: a first evaluation made
				// mid-event resolves the same as one that saw
				// the event start, because nothing is cached.
				Check("late-join-same",
					Near(EventWeight.Effective(true, true, 1f,
						true, 0.25f), 0.25f));
				// No override (Inherit): ordinary falls through
				// even mid-event.
				Check("inherit-falls-through",
					Near(EventWeight.Effective(true, true, 0.6f,
						false, 1.8f), 0.6f));
				// Disabled experiment: ordinary exactly, the
				// off-path comparison against pre-#133.
				Check("disabled-identical",
					Near(EventWeight.Effective(false, true, 1f,
						true, 2f), 1f)
					&& Near(EventWeight.Apply(0.28f,
						EventWeight.Effective(false, true, 1f,
							true, 2f), 0.35f), 0.28f));
				// Bounds and invalid values.
				Check("clamped",
					Near(EventWeight.Effective(true, true, 1f,
						true, 99f), 2f)
					&& Near(EventWeight.Effective(true, true, 1f,
						true, -1f), 0f)
					&& Near(EventWeight.Effective(true, true,
						float.NaN, false, 1f), 1f)
					&& Near(EventWeight.Effective(true, true, 0.6f,
						true, float.NaN), 0.6f));
				// Apply: neutral parity, scaled, capped, zero.
				Check("apply-neutral-parity",
					Near(EventWeight.Apply(0.20f, 1f, 0.35f), 0.20f));
				Check("apply-scaled-and-capped",
					Near(EventWeight.Apply(0.20f, 1.5f, 0.35f), 0.30f)
					&& Near(EventWeight.Apply(0.28f, 2f, 0.35f), 0.35f)
					&& Near(EventWeight.Apply(0.28f, 0f, 0.35f), 0f));

				// Layer resolution: all-types default, one-type
				// exception, one-type opt-out, both Inherit.
				Check("all-types-default",
					EventWeight.TryOverride(OverrideTriState.Enabled,
						1.4f, OverrideTriState.Inherit, 1f,
						out float allW) && Near(allW, 1.4f));
				Check("one-type-exception",
					EventWeight.TryOverride(OverrideTriState.Enabled,
						1.4f, OverrideTriState.Enabled, 0.5f,
						out float oneW) && Near(oneW, 0.5f)
					&& EventWeight.TryOverride(
						OverrideTriState.Enabled, 1.4f,
						OverrideTriState.Inherit, 1f,
						out float otherW) && Near(otherW, 1.4f));
				Check("one-type-opt-out",
					!EventWeight.TryOverride(OverrideTriState.Enabled,
						1.4f, OverrideTriState.Disabled, 1f, out _));
				Check("both-inherit-none",
					!EventWeight.TryOverride(OverrideTriState.Inherit,
						1.4f, OverrideTriState.Inherit, 0.5f, out _));
				Check("invalid-setting-inherit",
					!EventWeight.TryOverride((OverrideTriState)99,
						1.4f, (OverrideTriState)99, 0.5f, out _));

				// Config surface: off by default resolves the
				// ordinary weight even with rules present; on,
				// a per-type rule touches just that type, an
				// opt-out type keeps ordinary mid-event, and a
				// type with no rule follows the all-types value.
				var config =
					ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				bool priorEnabled = config.EventWeightEnabled;
				var priorAll = config.EventWeightAll;
				float priorAllWeight = config.EventWeightAllWeight;
				var priorRules = config.EventWeightTypeRules;
				try
				{
					config.EventWeightEnabled = false;
					config.EventWeightAll = OverrideTriState.Enabled;
					config.EventWeightAllWeight = 1.4f;
					config.EventWeightTypeRules =
						new System.Collections.Generic.List<
							EventWeightTypeRule> {
							new EventWeightTypeRule {
								Npc = new Terraria.ModLoader.Config
									.NPCDefinition(NPCID.Zombie),
								Setting = OverrideTriState.Enabled,
								Weight = 0.5f
							},
							new EventWeightTypeRule {
								Npc = new Terraria.ModLoader.Config
									.NPCDefinition(NPCID.DemonEye),
								Setting = OverrideTriState.Disabled,
								Weight = 2f
							}
						};
					Check("config-off-identical",
						Near(config.EventWeightFor(NPCID.Zombie,
							true, 1f), 1f));
					config.EventWeightEnabled = true;
					Check("config-one-type-exception",
						Near(config.EventWeightFor(NPCID.Zombie,
							true, 0.6f), 0.5f)
						&& Near(config.EventWeightFor(NPCID.Skeleton,
							true, 0.6f), 1.4f));
					Check("config-opt-out-and-no-event",
						Near(config.EventWeightFor(NPCID.DemonEye,
							true, 0.6f), 0.6f)
						&& Near(config.EventWeightFor(NPCID.Zombie,
							false, 0.6f), 0.6f));
				}
				finally
				{
					config.EventWeightEnabled = priorEnabled;
					config.EventWeightAll = priorAll;
					config.EventWeightAllWeight = priorAllWeight;
					config.EventWeightTypeRules = priorRules;
				}
			}
			catch (Exception e)
			{
				fail++;
				Log("EVENTWEIGHTFIXTURE EXCEPTION " + e);
			}
			Log($"EVENTWEIGHTFIXTURE DONE pass={pass} fail={fail}");
		}

		private static void RunLiveTrialFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"LIVETRIALFIXTURE PASS {name}"); }
				else { fail++; Log($"LIVETRIALFIXTURE FAIL {name}"); }
			}
			try
			{
				// Kind/setting values are opaque ints to the
				// pure machine: kind 0, prior Inherit 0, trial 2
				// (e.g. Hostile Instinct), superseding 3.
				var t = new LiveTrial();
				Check("idle-tick", t.Tick(60, 0) ==
					LiveTrial.TickResult.Idle && !t.Active);
				Check("start-stores-prior-inherit",
					t.TryStart(10, 0, 0, 2) && t.Active &&
					t.PriorSetting == 0 && t.TrialSetting == 2 &&
					t.SecondsRemaining == 60);
				Check("one-trial-only",
					!t.TryStart(11, 0, 0, 3) && t.Type == 10);
				// Pause: zero simulation ticks consume nothing,
				// however many UI frames pass; a counter reset
				// (negative delta) is ignored, not a rewind.
				Check("pause-consumes-nothing",
					t.Tick(0, 2) == LiveTrial.TickResult.Running &&
					t.Tick(-3600, 2) ==
						LiveTrial.TickResult.Running &&
					t.TicksRemaining == LiveTrial.DurationTicks);
				// Seconds redraw value changes only per whole
				// simulated second, rounding up.
				bool seconds = t.Tick(59, 2) ==
					LiveTrial.TickResult.Running &&
					t.SecondsRemaining == 60;
				seconds &= t.Tick(1, 2) ==
					LiveTrial.TickResult.Running &&
					t.SecondsRemaining == 59;
				Check("seconds-change-per-sim-second", seconds);
				// Death and saving are not inputs: ticking
				// through them (respawn inside the minute)
				// simply continues the countdown.
				Check("death-save-no-input-continues",
					t.Tick(600, 2) ==
					LiveTrial.TickResult.Running && t.Active);
				// Expiry at exactly the duration owes a revert
				// of the stored prior rule, then idles.
				Check("expiry-reverts",
					t.Tick(LiveTrial.DurationTicks, 2) ==
						LiveTrial.TickResult.ExpiredRevert &&
					t.Active && t.Revert(2, () => true) &&
					!t.Active && t.Tick(60, 0) ==
						LiveTrial.TickResult.Idle);
				// No-op trial of the rule already in force.
				Check("noop-trial-refused",
					!t.TryStart(10, 0, 2, 2) && !t.Active);
				// Keep for session: timer ends, no revert owed,
				// and only while the trial still owns the rule.
				Check("keep-while-owning",
					t.TryStart(10, 0, 1, 2) && t.Keep(2) &&
					!t.Active);
				Check("keep-after-supersede-refused",
					t.TryStart(10, 0, 1, 2) && !t.Keep(3) &&
					!t.Active);
				// Cancel/revert now, while owning.
				Check("revert-while-owning",
					t.TryStart(10, 0, 0, 2) && t.Revert(2, () => true) &&
					!t.Active);
				// Same-type superseding edit to a different
				// value: detected on the next tick, ends with
				// no revert, so the edit is never erased.
				Check("superseding-edit-no-revert",
					t.TryStart(10, 0, 0, 2) &&
					t.Tick(60, 3) ==
						LiveTrial.TickResult.Superseded &&
					!t.Active && !t.Revert(3, () => false));
				// Explicit same-type session edit through the
				// panel (re-apply same value, or reset) takes
				// the rule back even though the value matches.
				Check("explicit-same-type-edit-supersedes",
					t.TryStart(10, 0, 0, 2) &&
					t.NoteEdit(10, 0, true) && !t.Active);
				// Unrelated edits never end the trial: another
				// type, another kind, or the world scope (world
				// writes stay opt-in and separate).
				bool unrelated = t.TryStart(10, 0, 0, 2);
				unrelated &= !t.NoteEdit(11, 0, true);
				unrelated &= !t.NoteEdit(10, 1, true);
				unrelated &= !t.NoteEdit(10, 0, false);
				unrelated &= t.Active && t.Tick(60, 2) ==
					LiveTrial.TickResult.Running;
				Check("unrelated-edits-continue", unrelated);
				// World switch / reload: cleared whole, never
				// revived, no revert owed afterwards.
				t.ClearWorldBoundary();
				Check("world-boundary-clears-no-revive",
					!t.Active && t.Tick(3600, 2) ==
						LiveTrial.TickResult.Idle &&
					!t.Revert(2, () => false) && !t.Keep(2));
				// A fresh trial after the boundary starts from
				// the new world's own prior rule.
				Check("fresh-trial-after-boundary",
					t.TryStart(12, 0, 3, 1) &&
					t.PriorSetting == 3 &&
					t.SecondsRemaining == 60);
				var manual = new LiveTrial();
				Check("manual-revert-refusal-can-keep",
					manual.TryStart(10, 0, 1, 2) &&
					!manual.Revert(2, () => false) && manual.Active &&
					manual.SecondsRemaining == 0 && manual.Keep(2) && !manual.Active);
				int staleRestoreCalls = 0;
				Check("superseded-manual-revert-skips-write",
					manual.TryStart(10, 0, 1, 2) &&
					!manual.Revert(3, () => { staleRestoreCalls++; return true; }) &&
					!manual.Active && staleRestoreCalls == 0);
				// A trial that frees a slot cannot evict an unrelated rule
				// when the list fills during the encounter. Keep retry explicit.
				AiSettingsSystem.ClearSession();
				try
				{
					var capTrial = new LiveTrial();
					AiChangeRequest Req(int type, HostileSetting setting) => new AiChangeRequest
					{
						Type = type, Kind = AiRuleKind.Hostile, Scope = AiScope.Session,
						Setting = (int)setting, ExpectedRevision = AiPolicy.Revision
					};
					int filled = 0;
					for (int i = 1; i <= AiSettingsSystem.MaxTypeRules; ++i)
						if (AiSettingsSystem.SetSessionTypeRule(i, HostileSetting.Cunning)) filled++;
					int prior = AiMutation.CurrentSetting(1, AiRuleKind.Hostile, AiScope.Session);
					bool started = filled == AiSettingsSystem.MaxTypeRules &&
						prior == (int)HostileSetting.Cunning &&
						AiMutation.ApplyValidated(Req(1, HostileSetting.Inherit), 0) == MutationResult.Applied &&
						capTrial.TryStart(1, (int)AiRuleKind.Hostile, prior, (int)HostileSetting.Inherit);
					bool unrelatedEdit = AiMutation.ApplyValidated(Req(600, HostileSetting.Cunning), 0) == MutationResult.Applied;
					int Current() => AiMutation.CurrentSetting(1, AiRuleKind.Hostile, AiScope.Session);
					int attempts = 0;
					bool Restore()
					{
						attempts++;
						return AiMutation.ApplyValidated(Req(1, HostileSetting.Cunning), 0) == MutationResult.Applied;
					}
					Check("capacity-expiry-revert-blocked-retains-trial", started && unrelatedEdit &&
						capTrial.Tick(LiveTrial.DurationTicks, Current()) == LiveTrial.TickResult.ExpiredRevert &&
						!capTrial.Revert(Current(), Restore) && capTrial.Active && capTrial.SecondsRemaining == 0 &&
						Current() == (int)HostileSetting.Inherit &&
						AiMutation.CurrentSetting(600, AiRuleKind.Hostile, AiScope.Session) == (int)HostileSetting.Cunning);
					Check("capacity-blocked-no-automatic-retry", capTrial.Tick(600, Current()) == LiveTrial.TickResult.Running &&
						attempts == 1 && capTrial.Active);
					Check("capacity-retry-restores-after-slot-freed",
						AiMutation.ApplyValidated(Req(600, HostileSetting.Inherit), 0) == MutationResult.Applied &&
						capTrial.Revert(Current(), Restore) && !capTrial.Active && attempts == 2 &&
						Current() == (int)HostileSetting.Cunning);
				}
				finally { AiSettingsSystem.ClearSession(); AiMutation.ClearAllUndo(); }
			}
			catch (Exception e)
			{
				fail++;
				Log("LIVETRIALFIXTURE EXCEPTION " + e);
			}
			Log($"LIVETRIALFIXTURE DONE pass={pass} fail={fail}");
		}

		private static void RunMiningNoiseFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"MININGNOISEFIXTURE PASS {name}"); }
				else { fail++; Log($"MININGNOISEFIXTURE FAIL {name}"); }
			}
			// Player at tile (100,100), pick aimed at (102,100).
			MiningObservation Obs(int now) => new MiningObservation {
				Now = now, Server = true, Enabled = true,
				PlayerActive = true, Tool = MiningTool.Pick,
				UsingTool = true,
				PlayerCenter = new Vector2(100 * 16f, 100 * 16f),
				TargetX = 102, TargetY = 100,
				TargetTilePresent = true, TargetTileType = 1,
				WatchPresent = true, WatchType = 1,
			};
			try
			{
				// Accepted: watched present, then absent, once only.
				var watch = default(MiningWatch);
				Check("arm-on-present",
					!MiningNoise.Evaluate(ref watch, Obs(0), out _) &&
					watch.Active);
				var gone = Obs(5);
				gone.TargetTilePresent = false; gone.WatchPresent = false;
				Check("completed-break-accepted",
					MiningNoise.Evaluate(ref watch, gone, out Vector2 at) &&
					at == new Vector2(102 * 16f + 8f, 100 * 16f + 8f) &&
					!watch.Active);
				Check("break-fires-once",
					!MiningNoise.Evaluate(ref watch, gone, out _));

				// Failed swings: cell stays present, never a break.
				watch = default;
				bool anyBreak = false;
				for (int i = 0; i < 20; i++)
					anyBreak |= MiningNoise.Evaluate(ref watch, Obs(i), out _);
				Check("failed-swings-quiet", !anyBreak && watch.Active);

				// Placement: not a mining tool; a cell gaining a
				// tile is not a break either.
				var place = Obs(30);
				place.Tool = MiningTool.None;
				place.TargetTilePresent = false; place.WatchPresent = false;
				Check("placement-quiet",
					!MiningNoise.Evaluate(ref watch, place, out _) &&
					!watch.Active);
				watch = default;
				MiningNoise.Evaluate(ref watch, Obs(40), out _);
				var replaced = Obs(45);
				replaced.WatchType = 2; replaced.TargetTileType = 2;
				Check("replaced-cell-not-break",
					!MiningNoise.Evaluate(ref watch, replaced, out _));

				// Terrain generation / mass changes: unwatched
				// cells going absent mean nothing, however many.
				watch = default;
				anyBreak = false;
				for (int i = 0; i < 50; i++)
				{
					var mass = Obs(100 + i);
					mass.TargetX = 90 + i % 10;
					mass.TargetTilePresent = false;
					mass.WatchPresent = false;
					anyBreak |= MiningNoise.Evaluate(ref watch, mass, out _);
				}
				Check("mass-unwatched-quiet", !anyBreak);

				// Distant target never arms a watch.
				watch = default;
				var far = Obs(200); far.TargetX = 200;
				MiningNoise.Evaluate(ref watch, far, out _);
				var farGone = Obs(205);
				farGone.TargetX = 200;
				farGone.TargetTilePresent = false;
				farGone.WatchPresent = false;
				Check("distant-quiet", !watch.Active &&
					!MiningNoise.Evaluate(ref watch, farGone, out _));

				// Off / Calm / client / dead: no break, watch clears.
				foreach (string gate in new[] { "off", "calm", "client", "dead" })
				{
					watch = default;
					MiningNoise.Evaluate(ref watch, Obs(300), out _);
					var gated = Obs(305);
					gated.TargetTilePresent = false;
					gated.WatchPresent = false;
					if (gate == "off") gated.Enabled = false;
					if (gate == "calm") gated.Calm = true;
					if (gate == "client") gated.Server = false;
					if (gate == "dead") gated.PlayerDead = true;
					Check($"gate-{gate}",
						!MiningNoise.Evaluate(ref watch, gated, out _) &&
						!watch.Active);
				}

				// Release grace and stale watch.
				watch = default;
				MiningNoise.Evaluate(ref watch, Obs(400), out _);
				var released = Obs(410);
				released.UsingTool = false;
				released.TargetTilePresent = false;
				released.WatchPresent = false;
				Check("release-grace-accepted",
					MiningNoise.Evaluate(ref watch, released, out _));
				watch = default;
				MiningNoise.Evaluate(ref watch, Obs(500), out _);
				var stale = Obs(500 + MiningNoise.BreakWindowTicks + 1);
				stale.TargetTilePresent = false; stale.WatchPresent = false;
				Check("stale-watch-rejected",
					!MiningNoise.Evaluate(ref watch, stale, out _));

				// Hammer breaks walls; a pick aimed at a wall-only
				// cell arms nothing.
				watch = default;
				var hammer = Obs(600);
				hammer.Tool = MiningTool.Hammer;
				hammer.TargetTilePresent = false;
				hammer.TargetWallPresent = true;
				hammer.TargetWallType = 1;
				MiningNoise.Evaluate(ref watch, hammer, out _);
				var wallGone = hammer;
				wallGone.Now = 605;
				wallGone.TargetWallPresent = false;
				wallGone.WatchPresent = false;
				Check("hammer-wall-break",
					MiningNoise.Evaluate(ref watch, wallGone, out _));
				watch = default;
				var pickWall = Obs(700);
				pickWall.TargetTilePresent = false;
				pickWall.TargetWallPresent = true;
				MiningNoise.Evaluate(ref watch, pickWall, out _);
				Check("pick-wall-no-arm", !watch.Active);

				// Simultaneous miners: independent watches, both
				// breaks accepted, one coalesced ring event.
				Hearing.Clear();
				var watchA = default(MiningWatch);
				var watchB = default(MiningWatch);
				MiningNoise.Evaluate(ref watchA, Obs(800), out _);
				MiningNoise.Evaluate(ref watchB, Obs(800), out _);
				var bothGone = Obs(805);
				bothGone.TargetTilePresent = false;
				bothGone.WatchPresent = false;
				bool a = MiningNoise.Evaluate(ref watchA, bothGone,
					out Vector2 atA);
				bool b = MiningNoise.Evaluate(ref watchB, bothGone,
					out Vector2 atB);
				Hearing.RaiseMining(atA, 0, 805);
				Hearing.RaiseMining(atB, 1, 806);
				Check("simultaneous-coalesced", a && b &&
					Hearing.FreshMiningCount(806) == 1);

				// Repeated breaks in one cell stay one event;
				// distinct cells are capped.
				for (int i = 0; i < 20; i++)
					Hearing.RaiseMining(atA, 0, 810 + i);
				Check("repeat-breaks-one-event",
					Hearing.FreshMiningCount(830) == 1);
				for (int i = 0; i < 20; i++)
					Hearing.RaiseMining(
						new Vector2(10000f + i * 1000f, 10000f), 0, 840);
				Check("mining-events-capped",
					Hearing.FreshMiningCount(840) ==
						Hearing.MaxFreshMiningEvents);

				// Occupied buffer: mining never evicts fresh
				// generic noise, but stale slots are reusable.
				Hearing.Clear();
				for (int i = 0; i < 32; i++)
					Hearing.RaiseAt(new Vector2(20000f + i * 1000f, 0f),
						1.15f, 0, NoiseKind.Generic, 900);
				Check("occupied-buffer-drops-mining",
					!Hearing.RaiseMining(atA, 0, 901) &&
					Hearing.FreshMiningCount(901) == 0);
				Check("stale-slots-reusable",
					Hearing.RaiseMining(atA, 0,
						900 + Hearing.NoiseTicks + 1));

				// Per-type resolution: one type's exception affects
				// just that type; the kill switch beats everything.
				Check("all-inherit-allows", MiningNoise.Allows(true,
					OverrideTriState.Inherit, OverrideTriState.Inherit));
				Check("type-disabled-opts-out", !MiningNoise.Allows(true,
					OverrideTriState.Inherit, OverrideTriState.Disabled));
				Check("type-enabled-exception", MiningNoise.Allows(true,
					OverrideTriState.Disabled, OverrideTriState.Enabled));
				Check("all-disabled-inherit-off", !MiningNoise.Allows(true,
					OverrideTriState.Disabled, OverrideTriState.Inherit));
				Check("kill-switch-beats-exception",
					!MiningNoise.Allows(false,
						OverrideTriState.Enabled, OverrideTriState.Enabled));
				var rule = new MiningNoiseTypeRule {
					Npc = new Terraria.ModLoader.Config.NPCDefinition(
						NPCID.Zombie),
					Setting = OverrideTriState.Disabled,
				};
				Check("rule-matches-one-type",
					rule.Matches(new Terraria.ModLoader.Config.NPCDefinition(
						NPCID.Zombie)) &&
					!rule.Matches(new Terraria.ModLoader.Config.NPCDefinition(
						NPCID.CaveBat)));
				Hearing.Clear();
			}
			catch (Exception e)
			{
				fail++;
				Log($"MININGNOISEFIXTURE EXCEPTION {e}");
			}
			Log($"MININGNOISEFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #157 wound response fixtures: pure WoundResponse calls,
		// no live fight. Each choice at/above/below the boundary,
		// huge hit vs chip damage, healing around the threshold,
		// full recovery re-arm, simultaneous leader death,
		// mandatory retreat, unseen player, one reaction per
		// episode, bounded durations, no hidden tracking.
		private static void RunWoundFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"WOUNDRESPONSEFIXTURE PASS {name}"); }
				else { fail++; Log($"WOUNDRESPONSEFIXTURE FAIL {name}"); }
			}
			WoundAction D(WoundResponseSetting setting, float prev,
				float hp, bool done = false, bool retreat = false,
				bool leaderDied = false, bool perceived = true,
				bool safety = false, bool enabled = true) =>
				WoundResponse.Decide(enabled, setting, prev, hp, done,
					retreat, leaderDied, perceived, safety);
			try
			{
				// Resolution: per-type wins, Inherit falls through,
				// invalid values reset to Inherit.
				Check("resolve-per-type-wins",
					WoundResponse.Resolve(WoundResponseSetting.Berserk,
						WoundResponseSetting.Flee) ==
						WoundResponseSetting.Berserk);
				Check("resolve-inherit-falls-through",
					WoundResponse.Resolve(WoundResponseSetting.Inherit,
						WoundResponseSetting.HoldGround) ==
						WoundResponseSetting.HoldGround);
				Check("resolve-invalid-resets",
					WoundResponse.Resolve((WoundResponseSetting)99,
						(WoundResponseSetting)99) ==
						WoundResponseSetting.Inherit);
				// Disabled ships preserving existing behaviour:
				// every choice inherits while the experiment is off.
				Check("disabled-inherits",
					D(WoundResponseSetting.Berserk, 1f, 0.1f,
						enabled: false) == WoundAction.Inherit &&
					D(WoundResponseSetting.Off, 1f, 0.1f,
						enabled: false) == WoundAction.Inherit);
				Check("inherit-choice-inherits",
					D(WoundResponseSetting.Inherit, 1f, 0.1f) ==
						WoundAction.Inherit);
				// Each choice on a downward crossing.
				Check("hold-on-crossing",
					D(WoundResponseSetting.HoldGround, 0.31f, 0.29f) ==
						WoundAction.HoldGround);
				Check("flee-on-crossing",
					D(WoundResponseSetting.Flee, 0.31f, 0.29f) ==
						WoundAction.Flee);
				Check("berserk-on-crossing",
					D(WoundResponseSetting.Berserk, 0.31f, 0.29f) ==
						WoundAction.Berserk);
				Check("off-on-crossing",
					D(WoundResponseSetting.Off, 0.31f, 0.29f) ==
						WoundAction.None);
				// At/above the boundary nothing fires; exactly at
				// the threshold is not below it.
				Check("above-boundary-quiet",
					D(WoundResponseSetting.Berserk, 0.50f, 0.31f) ==
						WoundAction.None);
				Check("at-boundary-quiet",
					D(WoundResponseSetting.Berserk, 0.31f, 0.30f) ==
						WoundAction.None &&
					D(WoundResponseSetting.Berserk, 0.30f, 0.30f) ==
						WoundAction.None);
				Check("from-boundary-fires",
					D(WoundResponseSetting.Berserk, 0.30f, 0.29f) ==
						WoundAction.Berserk);
				// Single huge hit and repeated chip damage both
				// produce exactly one crossing.
				Check("huge-hit-one-crossing",
					D(WoundResponseSetting.Flee, 1f, 0.05f) ==
						WoundAction.Flee &&
					D(WoundResponseSetting.Flee, 0.05f, 0.04f) ==
						WoundAction.None);
				int chipReactions = 0;
				float prev = 1f;
				for (float hp = 0.95f; hp >= 0.10f; hp -= 0.05f)
				{
					if (D(WoundResponseSetting.Berserk, prev, hp,
							done: chipReactions > 0) ==
							WoundAction.Berserk)
						chipReactions++;
					prev = hp;
				}
				Check("chip-damage-one-reaction", chipReactions == 1);
				// Healing around the threshold earns nothing;
				// full recovery re-arms, partial does not.
				Check("heal-around-threshold-quiet",
					D(WoundResponseSetting.HoldGround, 0.29f, 0.31f) ==
						WoundAction.None &&
					D(WoundResponseSetting.HoldGround, 0.31f, 0.29f,
						done: true) == WoundAction.None);
				Check("full-recovery-rearms",
					WoundResponse.Rearmed(1f) &&
					WoundResponse.Rearmed(0.56f) &&
					!WoundResponse.Rearmed(0.55f) &&
					!WoundResponse.Rearmed(0.31f));
				Check("rearmed-episode-fires-again",
					D(WoundResponseSetting.Berserk, 0.80f, 0.20f,
						done: false) == WoundAction.Berserk);
				// Simultaneous leader death never converts a choice.
				Check("leader-death-keeps-choice",
					D(WoundResponseSetting.HoldGround, 1f, 0.1f,
						leaderDied: true) == WoundAction.HoldGround &&
					D(WoundResponseSetting.Flee, 1f, 0.1f,
						leaderDied: true) == WoundAction.Flee &&
					D(WoundResponseSetting.Berserk, 1f, 0.1f,
						leaderDied: true) == WoundAction.Berserk);
				// Mandatory retreat and safety responses always win.
				Check("mandatory-retreat-wins",
					D(WoundResponseSetting.Berserk, 1f, 0.1f,
						retreat: true) == WoundAction.None &&
					D(WoundResponseSetting.HoldGround, 1f, 0.1f,
						retreat: true) == WoundAction.None);
				Check("safety-active-suppresses",
					D(WoundResponseSetting.Flee, 1f, 0.1f,
						safety: true) == WoundAction.None);
				// Unseen player: no steering toward or away; hold
				// needs no target; nothing is queued for later.
				Check("unseen-player-no-steer",
					D(WoundResponseSetting.Berserk, 1f, 0.1f,
						perceived: false) == WoundAction.None &&
					D(WoundResponseSetting.Flee, 1f, 0.1f,
						perceived: false) == WoundAction.None &&
					D(WoundResponseSetting.Berserk, 0.1f, 0.09f) ==
						WoundAction.None);
				Check("hold-needs-no-target",
					D(WoundResponseSetting.HoldGround, 1f, 0.1f,
						perceived: false) == WoundAction.HoldGround);
				// One reaction per episode, bounded expiry.
				Check("one-per-episode",
					D(WoundResponseSetting.Berserk, 1f, 0.1f,
						done: true) == WoundAction.None);
				Check("bounded-durations",
					WoundResponse.BraceTicks > 0 &&
					WoundResponse.BraceTicks <= 120 &&
					WoundResponse.CommitTicks > 0 &&
					WoundResponse.CommitTicks <= 120 &&
					WoundResponse.HoldTicks > 0 &&
					WoundResponse.HoldTicks <= 180 &&
					WoundResponse.CooldownTicks >=
						WoundResponse.BraceTicks +
						WoundResponse.CommitTicks);
				// Hold suppresses only wound-driven flight.
				Check("hold-suppresses-wound-flight",
					WoundResponse.WoundFleeChance(true,
						WoundResponseSetting.HoldGround, 0.20f, 0.25f,
						0.20f) == 0f &&
					WoundResponse.WoundFleeChance(true,
						WoundResponseSetting.HoldGround, 0.40f, 0.45f,
						0.20f) == 0f);
				Check("hold-leaves-other-flight",
					WoundResponse.WoundFleeChance(true,
						WoundResponseSetting.HoldGround, 0.50f, 0.25f,
						0.20f) == 0.20f &&
					WoundResponse.WoundFleeChance(false,
						WoundResponseSetting.HoldGround, 0.20f, 0.25f,
						0.20f) == 0.20f &&
					WoundResponse.WoundFleeChance(true,
						WoundResponseSetting.Berserk, 0.20f, 0.25f,
						0.20f) == 0.20f);
				Check("nan-never-crosses",
					!WoundResponse.Crossed(float.NaN, 0.1f) &&
					!WoundResponse.Crossed(1f, float.NaN) &&
					!WoundResponse.Rearmed(float.NaN));
			}
			catch (Exception e)
			{
				fail++; Log($"WOUNDRESPONSEFIXTURE EXCEPTION {e}");
			}
			Log($"WOUNDRESPONSEFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}


		// #185 skirmisher strike-exit fixtures: pure
		// StrikeExit calls, no live fight. Successful
		// contact breaks diagonally away; a missed pass
		// earns no exit (that is #184, never stacked);
		// blocked / platform-edge / second-player openings
		// are folded by the caller into the clear flags, so
		// each case below pins the choice that follows.
		// Next legal approach is the cooldown end: repeat
		// hits inside it cannot chain exits (no contact
		// spam, no endless kiting).
		private static void RunStrikeExitFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"STRIKEEXITFIXTURE PASS {name}"); }
				else { fail++; Log($"STRIKEEXITFIXTURE FAIL {name}"); }
			}
			StrikeExitChoice D(bool contact = true,
				Intelligence tier = Intelligence.Cunning,
				bool ground = true, bool contactAttack = true,
				int phase = 0, int now = 1000, int cooldown = 0,
				bool preferred = true, bool flipped = true,
				bool straight = true) =>
				StrikeExit.Decide(contact, tier, ground,
					contactAttack, phase, now, cooldown,
					preferred, flipped, straight);
			try
			{
				// Successful contact: preferred diagonal.
				Check("successful-contact-preferred",
					D() == StrikeExitChoice.Preferred);
				Check("tactician-also-exits",
					D(tier: Intelligence.Tactician) ==
						StrikeExitChoice.Preferred);
				// Missed pass: no exit, whatever is clear.
				Check("missed-pass-no-exit",
					D(contact: false) == StrikeExitChoice.None);
				// Only cunning+ ground contact types pilot it.
				Check("instinct-and-dumb-swarm",
					D(tier: Intelligence.Instinct) ==
						StrikeExitChoice.None &&
					D(tier: Intelligence.Dumb) ==
						StrikeExitChoice.None);
				Check("non-ground-or-ranged-no-exit",
					D(ground: false) == StrikeExitChoice.None &&
					D(contactAttack: false) ==
						StrikeExitChoice.None);
				// Blocked preferred exit flips the diagonal;
				// both diagonals blocked falls to straight;
				// everything blocked is cornered: None, and
				// (caller-side) no cooldown is spent.
				Check("blocked-exit-flips",
					D(preferred: false) ==
						StrikeExitChoice.Flipped);
				Check("both-diagonals-blocked-straight",
					D(preferred: false, flipped: false) ==
						StrikeExitChoice.Straight);
				Check("cornered-stays-vulnerable",
					D(preferred: false, flipped: false,
						straight: false) ==
						StrikeExitChoice.None);
				// Platform edge and second nearby player reach
				// Decide as a not-clear preferred opening (the
				// caller probes support / other players), so
				// both take the flipped opening, never the
				// unsafe preferred one.
				Check("platform-edge-avoided",
					D(preferred: false) !=
						StrikeExitChoice.Preferred);
				Check("second-player-avoided",
					D(preferred: false, flipped: false) ==
						StrikeExitChoice.Straight);
				// No stacking with another restraint phase,
				// and no chaining inside the cooldown.
				Check("phase-running-no-stack",
					D(phase: 3) == StrikeExitChoice.None &&
					D(phase: 1) == StrikeExitChoice.None);
				int start = 1000;
				int next = StrikeExit.NextLegalApproach(start);
				Check("next-legal-approach-is-cooldown-end",
					next == start + StrikeExit.CooldownTicks &&
					D(now: next - 1, cooldown: next) ==
						StrikeExitChoice.None &&
					D(now: next, cooldown: next) ==
						StrikeExitChoice.Preferred);
				// Repeated hits every tick for a full cooldown
				// produce exactly one exit: no contact spam,
				// no endless kiting.
				int exits = 0, cooldownUntil = 0, phase = 0;
				for (int now = start;
					now < start + StrikeExit.CooldownTicks; now++)
				{
					if (phase != 0 && now >= start +
						StrikeExit.ExitTicks)
						phase = 0;
					if (D(now: now, cooldown: cooldownUntil,
						phase: phase) != StrikeExitChoice.None)
					{
						exits++;
						phase = 3;
						cooldownUntil =
							StrikeExit.NextLegalApproach(now);
					}
				}
				Check("repeat-hits-one-exit-per-cooldown",
					exits == 1);
				// Anchor geometry: preferred is the shipped
				// diagonal (200 away + 160 side), flipped
				// mirrors it, straight is the plain backstep.
				Vector2 npc = new Vector2(1000f, 1000f);
				Vector2 player = new Vector2(900f, 1000f);
				Vector2 pref = StrikeExit.Anchor(npc, player, 1,
					1f, StrikeExitChoice.Preferred);
				Vector2 flip = StrikeExit.Anchor(npc, player, 1,
					1f, StrikeExitChoice.Flipped);
				Vector2 straight = StrikeExit.Anchor(npc,
					player, 1, 1f, StrikeExitChoice.Straight);
				Check("anchor-preferred-diagonal",
					Math.Abs(pref.X - 1200f) < 0.01f &&
					Math.Abs(pref.Y - 1160f) < 0.01f);
				Check("anchor-flipped-mirrors",
					Math.Abs(flip.X - 1200f) < 0.01f &&
					Math.Abs(flip.Y - 840f) < 0.01f);
				Check("anchor-straight-backstep",
					Math.Abs(straight.X - 1200f) < 0.01f &&
					Math.Abs(straight.Y - 1000f) < 0.01f);
				Check("anchor-overlap-uses-facing",
					StrikeExit.Anchor(npc, npc, 1, 1f,
						StrikeExitChoice.Straight).X < npc.X);
				// Bounded plan: exit shorter than cooldown.
				Check("bounded-durations",
					StrikeExit.ExitTicks > 0 &&
					StrikeExit.ExitTicks <= 90 &&
					StrikeExit.CooldownTicks >
						StrikeExit.ExitTicks &&
					StrikeExit.CooldownTicks <= 600);
			}
			catch (Exception e)
			{
				fail++; Log($"STRIKEEXITFIXTURE EXCEPTION {e}");
			}
			Log($"STRIKEEXITFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #184 missed-charge fixtures: pure ChargeMiss
		// calls, no live fight. Traces wind-up (never
		// armed by us), commitment (arm), then hit, miss,
		// wall, knockback and two-target resolutions.
		// Recovery is brake + retreat inside the cooldown,
		// which is the counter window after a dodge.
		private static void RunChargeMissFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"CHARGEMISSFIXTURE PASS {name}"); }
				else { fail++; Log($"CHARGEMISSFIXTURE FAIL {name}"); }
			}
			bool Arm(bool ground = true, bool contact = true,
				float dx = 200f, float dy = 0f, float vx = 5f,
				int now = 1000, int cooldown = 0) =>
				ChargeMiss.ShouldArm(ground, contact, dx, dy,
					vx, now, cooldown);
			ChargeMissOutcome Eval(int armed = 1000, int dir = 1,
				int armedTarget = 0, int target = 0,
				int now = 1030, float dx = -80f, float dy = 0f,
				float vx = 5f, int contactTick = 0,
				int damageTick = 0) =>
				ChargeMiss.Evaluate(armed, dir, armedTarget,
					target, now, dx, dy, vx, contactTick,
					damageTick);
			try
			{
				// Commitment arms; wind-up/slow/point-blank,
				// wrong-way, off-level and cooldown do not.
				Check("committed-pass-arms", Arm());
				Check("slow-or-pointblank-no-arm",
					!Arm(vx: 3f) && !Arm(dx: 30f, vx: 5f));
				Check("wrong-way-or-offlevel-no-arm",
					!Arm(vx: -5f) && !Arm(dy: 140f));
				Check("flier-or-ranged-never-arms",
					!Arm(ground: false) && !Arm(contact: false));
				Check("cooldown-blocks-arm",
					!Arm(now: 1100, cooldown: 1300) &&
					Arm(now: 1300, cooldown: 1300));
				// Clean miss: passed the target, still fast.
				Check("clean-miss-recovers",
					Eval() == ChargeMissOutcome.Recover);
				Check("still-approaching-tracks",
					Eval(dx: 120f) == ChargeMissOutcome.Tracking);
				Check("barely-past-tracks",
					Eval(dx: -20f) == ChargeMissOutcome.Tracking);
				// Wall: stalled short of the target after real
				// commitment recovers; an instant scrape does not.
				Check("wall-stall-recovers",
					Eval(dx: 90f, vx: 0.4f) ==
						ChargeMissOutcome.Recover);
				Check("instant-scrape-tracks",
					Eval(now: 1003, dx: 180f, vx: 0.4f) ==
						ChargeMissOutcome.Tracking);
				// Hit is not a miss (#185 owns it); knockback
				// during the pass already paid the counter.
				Check("contact-hit-disarms",
					Eval(contactTick: 1010) ==
						ChargeMissOutcome.Disarm);
				Check("knockback-disarms",
					Eval(dx: 90f, vx: -3f, damageTick: 1012) ==
						ChargeMissOutcome.Disarm);
				Check("old-contact-does-not-void",
					Eval(contactTick: 900, damageTick: 900) ==
						ChargeMissOutcome.Recover);
				// Two targets / another level / stale window:
				// the read is void, skip rather than guess.
				Check("target-swap-disarms",
					Eval(target: 1) == ChargeMissOutcome.Disarm);
				Check("level-drop-disarms",
					Eval(dy: 200f) == ChargeMissOutcome.Disarm);
				Check("window-expiry-disarms",
					Eval(now: 1000 + ChargeMiss.WindowTicks + 1,
						dx: 120f) == ChargeMissOutcome.Disarm);
				Check("far-pass-tracks-not-recovers",
					Eval(dx: -500f) == ChargeMissOutcome.Tracking);
				// Counter window: brake then retreat, both
				// inside the cooldown; next charge arms only
				// at cooldown end (native cooldown preserved
				// by construction -- nothing here rewrites it).
				int start = 2000;
				Check("brake-then-retreat-bounded",
					ChargeMiss.BrakeTicks > 0 &&
					ChargeMiss.RetreatTicks > 0 &&
					ChargeMiss.RecoveryTicks ==
						ChargeMiss.BrakeTicks +
						ChargeMiss.RetreatTicks &&
					ChargeMiss.RecoveryTicks <= 90);
				Check("counter-window-inside-cooldown",
					start + ChargeMiss.RecoveryTicks <
						ChargeMiss.NextLegalCharge(start) &&
					!Arm(now: start + ChargeMiss.RecoveryTicks,
						cooldown: ChargeMiss.NextLegalCharge(start)) &&
					Arm(now: ChargeMiss.NextLegalCharge(start),
						cooldown: ChargeMiss.NextLegalCharge(start)));
				// Full trace: arm, track, miss, recover once;
				// repeated evaluation cannot re-fire because
				// the caller clears the armed tick and the
				// cooldown blocks re-arming.
				int recoveries = 0, armedTick = 0, cooldown = 0;
				for (int now = 3000; now < 3400; now++)
				{
					float dx = 260f - (now - 3000) * 8f;
					if (armedTick == 0)
					{
						if (Arm(dx: dx, now: now,
							cooldown: cooldown))
							armedTick = now;
						continue;
					}
					var outcome = Eval(armed: armedTick,
						now: now, dx: dx);
					if (outcome == ChargeMissOutcome.Recover)
					{
						recoveries++;
						armedTick = 0;
						cooldown =
							ChargeMiss.NextLegalCharge(now);
					}
					else if (outcome ==
						ChargeMissOutcome.Disarm)
						armedTick = 0;
				}
				Check("trace-one-recovery-per-charge",
					recoveries == 1);
			}
			catch (Exception e)
			{
				fail++; Log($"CHARGEMISSFIXTURE EXCEPTION {e}");
			}
			Log($"CHARGEMISSFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}


		// #169 doorstep-watch fixtures: pure DoorstepWatch
		// calls, no live scene. Models a passing critter, a
		// player opening the shop, an alert, a shut door
		// (the watch is facing only, so the door is never
		// operated and position never moves) and a crowded
		// town (one watcher town-wide, then cooldown: no
		// synchronized crowd turn). Live facing, lookup
		// rotation and player proximity sit in FriendlyAI
		// and need the rig; the decision, bounds and gate
		// pinned here are what every caller shares.
		private static void RunDoorstepFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"DOORSTEPFIXTURE PASS {name}"); }
				else { fail++; Log($"DOORSTEPFIXTURE FAIL {name}"); }
			}
			DoorstepWatchInput Base() => new DoorstepWatchInput
			{
				Enabled = true, Server = true, Housed = true,
				Idle = true, CritterPresent = true,
				CritterDx = 5f * 16f, CritterDy = 0f,
				ChecksUsed = DoorstepWatch.MaxChecks,
			};
			try
			{
				DoorstepWatch.Reset();
				// Passing critter: face it, briefly, bounded.
				var watch = DoorstepWatch.Evaluate(Base());
				Check("passing-critter-faced",
					watch.Active && watch.FaceDirection == 1 &&
					watch.DurationTicks ==
						DoorstepWatch.MaxDurationTicks &&
					watch.ChecksUsed <= DoorstepWatch.MaxChecks);
				var left = Base(); left.CritterDx = -5f * 16f;
				Check("critter-left-faced-left",
					DoorstepWatch.Evaluate(left).FaceDirection == -1);
				// Shut door: facing only by construction, so
				// zero door operations and unmodified position
				// (shop access rides on both staying vanilla).
				Check("shut-door-never-operated",
					watch.DoorOperations == 0 &&
					watch.PositionDeltaPx == 0f);
				// Player opening the shop preempts whole.
				var shop = Base(); shop.PlayerInteracting = true;
				Check("player-opening-shop-preempts",
					!DoorstepWatch.Evaluate(shop).Active);
				// Alert and local danger preempt whole.
				var alert = Base(); alert.Alert = true;
				var danger = Base(); danger.LocalDanger = true;
				Check("alert-and-danger-preempt",
					!DoorstepWatch.Evaluate(alert).Active &&
					!DoorstepWatch.Evaluate(danger).Active);
				// ShelterOnly/Vanilla, Calm, homeless, moving,
				// disabled and client all stand down.
				var shelterOnly = Base();
				shelterOnly.TownReleased = true;
				var calm = Base(); calm.CalmLevel = true;
				var homeless = Base(); homeless.Housed = false;
				var moving = Base(); moving.Idle = false;
				var off = Base(); off.Enabled = false;
				var client = Base(); client.Server = false;
				Check("released-calm-homeless-moving-off-client",
					!DoorstepWatch.Evaluate(shelterOnly).Active &&
					!DoorstepWatch.Evaluate(calm).Active &&
					!DoorstepWatch.Evaluate(homeless).Active &&
					!DoorstepWatch.Evaluate(moving).Active &&
					!DoorstepWatch.Evaluate(off).Active &&
					!DoorstepWatch.Evaluate(client).Active);
				// Range bounds: underfoot, across town, a floor
				// away, absent and over-budget samples refuse.
				var underfoot = Base(); underfoot.CritterDx = 4f;
				var far = Base();
				far.CritterDx = DoorstepWatch.MaxDxPx + 16f;
				var below = Base();
				below.CritterDy = DoorstepWatch.MaxDyPx + 16f;
				var absent = Base(); absent.CritterPresent = false;
				var overBudget = Base();
				overBudget.ChecksUsed =
					DoorstepWatch.MaxChecks + 1;
				Check("range-and-budget-bounds",
					!DoorstepWatch.Evaluate(underfoot).Active &&
					!DoorstepWatch.Evaluate(far).Active &&
					!DoorstepWatch.Evaluate(below).Active &&
					!DoorstepWatch.Evaluate(absent).Active &&
					!DoorstepWatch.Evaluate(overBudget).Active);
				// Per-type Inherit / Enabled / Disabled layering.
				Check("per-type-layering",
					DoorstepWatch.Allows(true,
						OverrideTriState.Inherit,
						OverrideTriState.Inherit) &&
					!DoorstepWatch.Allows(true,
						OverrideTriState.Inherit,
						OverrideTriState.Disabled) &&
					DoorstepWatch.Allows(true,
						OverrideTriState.Disabled,
						OverrideTriState.Enabled) &&
					!DoorstepWatch.Allows(true,
						OverrideTriState.Disabled,
						OverrideTriState.Inherit) &&
					!DoorstepWatch.Allows(false,
						OverrideTriState.Enabled,
						OverrideTriState.Enabled));
				// Crowded town: twenty eligible neighbours, one
				// watcher, no synchronized turn; after release
				// the cooldown keeps the crowd still, then a
				// later single watcher may begin.
				int began = 0;
				for (int i = 0; i < 20; i++)
					if (DoorstepWatch.TryBegin(i, 22, 1000,
						DoorstepWatch.MaxDurationTicks))
						began++;
				Check("crowded-town-one-watcher", began == 1);
				DoorstepWatch.Release(0, 22, 1090);
				Check("cooldown-no-crowd-turn",
					!DoorstepWatch.TryBegin(1, 22, 1091,
						DoorstepWatch.MaxDurationTicks) &&
					DoorstepWatch.TryBegin(1, 22,
						1090 + DoorstepWatch.CooldownTicks,
						DoorstepWatch.MaxDurationTicks));
				// Slot reuse inherits nothing: same slot, new
				// type is not the holder, and a non-holder
				// release cannot end the real watch.
				long t = 1090 + DoorstepWatch.CooldownTicks;
				Check("slot-reuse-inherits-nothing",
					DoorstepWatch.IsHolder(1, 22, t) &&
					!DoorstepWatch.IsHolder(1, 17, t));
				DoorstepWatch.Release(1, 17, t);
				Check("non-holder-release-noop",
					DoorstepWatch.IsHolder(1, 22, t));
				DoorstepWatch.Reset();
				Check("world-exit-reset",
					!DoorstepWatch.IsHolder(1, 22, t) &&
					DoorstepWatch.TryBegin(2, 22, t,
						DoorstepWatch.MaxDurationTicks));
				DoorstepWatch.Reset();
			}
			catch (Exception e)
			{
				fail++; Log($"DOORSTEPFIXTURE EXCEPTION {e}");
			}
			Log($"DOORSTEPFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #165 rabbit-graze fixtures: pure RabbitGraze calls,
		// no live scene. Compares grass, bare stone, a player
		// garden, a platform edge and nearby danger; threat
		// interrupts the first and the last bite with no
		// delayed scatter; checks stay bounded to the one
		// sampled feet tile. Live nibble posture, patch
		// sampling and same-tick scatter sit in
		// CritterWarnings and need the rig; the decision,
		// bounds and transient patch memory pinned here are
		// what every caller shares.
		// #163 pet-outing fixtures: pure PetOuting calls,
		// no live scene. Covers the named cases -- chest
		// sorting (still owner), pause, ledge, closed
		// door, lava, owner moving mid-step, pet swap and
		// two owners -- plus the exclusions and the
		// zero-delta proof fields. The live projectile
		// wiring and what a second client sees need the
		// rig; they are not claimed here.
		private static void RunPetOutingFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"PETOUTINGFIXTURE PASS {name}"); }
				else { fail++; Log($"PETOUTINGFIXTURE FAIL {name}"); }
			}
			PetOutingInput Base() => new PetOutingInput
			{
				Enabled = true, OwnerSide = true,
				SupportedPet = true,
				OwnerStill = true, OwnerSafe = true,
				SpotRefusal = PetSpotRefusal.None,
				SpotDistancePx = 6f * 16f,
				ChecksUsed = PetOuting.MaxChecks,
			};
			try
			{
				int invalidPetType = Math.Min(Main.vanityPet.Length, Main.lightPet.Length);
				bool safeNative = false;
				try
				{
					safeNative = new PetOutingProjectile().PreAI(new Projectile { type = invalidPetType, owner = 0 });
				}
				catch (IndexOutOfRangeException) { }
				Log($"PETOUTINGFIXTURE ARRAY-BOUND type={invalidPetType} vanillaCount={ProjectileID.Count} vanity={Main.vanityPet.Length} light={Main.lightPet.Length}");
				Check("dedicated-invalid-pet-type-hands-back", safeNative);
				bool[] vanity = { false, true };
				bool[] lightPet = { false, false };
				Check("owner-client-and-sp-present", PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, 1, vanity, lightPet) &&
					PetOuting.CanPresent(NetmodeID.MultiplayerClient, 0, 0, 1, vanity, lightPet));
				Check("server-and-observer-hand-back", !PetOuting.CanPresent(NetmodeID.Server, 0, 0, 1, vanity, lightPet) &&
					!PetOuting.CanPresent(NetmodeID.MultiplayerClient, 1, 0, 1, vanity, lightPet));
				Check("malformed-or-non-vanity-pet-hand-back",
					!PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, -1, vanity, lightPet) &&
					!PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, 2, vanity, lightPet) &&
					!PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, 1, vanity, new bool[1]) &&
					!PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, 1, null, lightPet) &&
					!PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, 0, vanity, lightPet) &&
					!PetOuting.CanPresent(NetmodeID.SinglePlayer, 0, 0, 1, vanity, new[] {false, true}));
				// Chest sorting: owner still and safe, one
				// reachable spot -- the outing may start,
				// bounded, with zero gameplay deltas.
				var outing = PetOuting.Evaluate(Base());
				Check("chest-sorting-still-owner-starts",
					outing.Active &&
					outing.MaxDistancePx ==
						PetOuting.MaxDistancePx &&
					outing.PauseTicks == PetOuting.PauseTicks &&
					outing.ChecksUsed == PetOuting.MaxChecks);
				Check("no-buff-damage-pickup-collision-count-change",
					outing.BuffDelta == 0 &&
					outing.DamageDelta == 0 &&
					outing.PickupDelta == 0 &&
					outing.CollisionDelta == 0 &&
					outing.ProjectileCountDelta == 0 &&
					outing.HandbackDelayTicks == 0);
				// Ledge, closed door, lava, blocked row and
				// over-distance spots all refuse.
				var ledge = Base();
				ledge.SpotRefusal = PetSpotRefusal.Ledge;
				var door = Base();
				door.SpotRefusal = PetSpotRefusal.ClosedDoor;
				var lava = Base();
				lava.SpotRefusal = PetSpotRefusal.Lava;
				var blocked = Base();
				blocked.SpotRefusal = PetSpotRefusal.Blocked;
				var far = Base();
				far.SpotDistancePx =
					PetOuting.MaxDistancePx + 1f;
				var over = Base();
				over.ChecksUsed = PetOuting.MaxChecks + 1;
				Check("ledge-door-lava-blocked-far-refuse",
					!PetOuting.Evaluate(ledge).Active &&
					!PetOuting.Evaluate(door).Active &&
					!PetOuting.Evaluate(lava).Active &&
					!PetOuting.Evaluate(blocked).Active &&
					!PetOuting.Evaluate(far).Active &&
					!PetOuting.Evaluate(over).Active);
				// Exclusions: minion, sentry, light pet,
				// modded projectile and an unsupported
				// (flying/unknown) pet never qualify.
				var minion = Base(); minion.IsMinion = true;
				var sentry = Base(); sentry.IsSentry = true;
				var light = Base(); light.IsLightPet = true;
				var modded = Base(); modded.IsModded = true;
				var unsupported = Base();
				unsupported.SupportedPet = false;
				Check("minion-sentry-light-modded-excluded",
					!PetOuting.Evaluate(minion).Active &&
					!PetOuting.Evaluate(sentry).Active &&
					!PetOuting.Evaluate(light).Active &&
					!PetOuting.Evaluate(modded).Active &&
					!PetOuting.Evaluate(unsupported).Active);
				// Owner moving, combat, mounting,
				// recall/teleport and a pet swap all end
				// it; Calm, Vanilla, safety, disabled and
				// non-owner side stand down.
				var moving = Base(); moving.OwnerMoving = true;
				var combat = Base(); combat.CombatActive = true;
				var mounted = Base(); mounted.Mounted = true;
				var recalled = Base();
				recalled.RecalledOrTeleported = true;
				var swapped = Base(); swapped.PetSwapped = true;
				var calm = Base(); calm.CalmLevel = true;
				var vanilla = Base(); vanilla.VanillaPreset = true;
				var safety = Base(); safety.SafetyActive = true;
				var off = Base(); off.Enabled = false;
				var otherClient = Base();
				otherClient.OwnerSide = false;
				var restless = Base(); restless.OwnerStill = false;
				Check("move-combat-mount-recall-swap-end-it",
					!PetOuting.Evaluate(moving).Active &&
					!PetOuting.Evaluate(combat).Active &&
					!PetOuting.Evaluate(mounted).Active &&
					!PetOuting.Evaluate(recalled).Active &&
					!PetOuting.Evaluate(swapped).Active &&
					!PetOuting.Evaluate(calm).Active &&
					!PetOuting.Evaluate(vanilla).Active &&
					!PetOuting.Evaluate(safety).Active &&
					!PetOuting.Evaluate(off).Active &&
					!PetOuting.Evaluate(otherClient).Active &&
					!PetOuting.Evaluate(restless).Active);
				// Phase walk: outbound, pause for exactly
				// PauseTicks, return, hand back.
				var state = new PetOutingState
				{
					Phase = PetOutingPhase.Outbound,
					OwnerWhoAmI = 0, PetType = 1,
				};
				PetOuting.Advance(ref state, false, false, false);
				Check("outbound-walks",
					state.Phase == PetOutingPhase.Outbound);
				PetOuting.Advance(ref state, true, false, false);
				Check("arrives-and-pauses",
					state.Phase == PetOutingPhase.Pausing);
				for (int i = 0; i < PetOuting.PauseTicks - 1; i++)
					PetOuting.Advance(ref state, false, false, false);
				bool stillPausing =
					state.Phase == PetOutingPhase.Pausing;
				PetOuting.Advance(ref state, false, false, false);
				Check("pause-then-return",
					stillPausing &&
					state.Phase == PetOutingPhase.Returning);
				PetOuting.Advance(ref state, false, true, false);
				Check("return-hands-back",
					state.Phase == PetOutingPhase.None &&
					state.OwnerWhoAmI == -1);
				// Owner moving mid-step interrupts every
				// phase the same tick, identity cleared.
				foreach (PetOutingPhase phase in new[]
					{
						PetOutingPhase.Outbound,
						PetOutingPhase.Pausing,
						PetOutingPhase.Returning,
					})
				{
					var cut = new PetOutingState
					{
						Phase = phase,
						OwnerWhoAmI = 0, PetType = 1,
					};
					PetOuting.Advance(ref cut, false, false, true);
					if (cut.Phase != PetOutingPhase.None ||
						cut.OwnerWhoAmI != -1)
						Check($"interrupt-{phase}", false);
				}
				Check("interrupt-every-phase", true);
				// Pet swap: a live state does not match a
				// different pet type or owner, so the
				// wiring resets instead of inheriting.
				var live = new PetOutingState
				{
					Phase = PetOutingPhase.Outbound,
					OwnerWhoAmI = 3, PetType = 10,
				};
				Check("pet-swap-identity-mismatch",
					live.Matches(3, 10) &&
					!live.Matches(3, 11) &&
					!live.Matches(4, 10));
				// Two owners: independent states advance
				// without interfering; interrupting one
				// leaves the other walking.
				var first = new PetOutingState
				{
					Phase = PetOutingPhase.Outbound,
					OwnerWhoAmI = 0, PetType = 10,
				};
				var second = new PetOutingState
				{
					Phase = PetOutingPhase.Outbound,
					OwnerWhoAmI = 1, PetType = 10,
				};
				PetOuting.Advance(ref first, true, false, false);
				PetOuting.Advance(ref second, false, false, true);
				Check("two-owners-independent",
					first.Phase == PetOutingPhase.Pausing &&
					first.OwnerWhoAmI == 0 &&
					second.Phase == PetOutingPhase.None);
				// Per-type Inherit / Enabled / Disabled.
				Check("per-type-layering",
					PetOuting.Allows(true,
						OverrideTriState.Inherit,
						OverrideTriState.Inherit) &&
					!PetOuting.Allows(true,
						OverrideTriState.Inherit,
						OverrideTriState.Disabled) &&
					PetOuting.Allows(true,
						OverrideTriState.Disabled,
						OverrideTriState.Enabled) &&
					!PetOuting.Allows(true,
						OverrideTriState.Disabled,
						OverrideTriState.Inherit) &&
					!PetOuting.Allows(false,
						OverrideTriState.Enabled,
						OverrideTriState.Enabled));
			}
			catch (Exception e)
			{
				fail++; Log($"PETOUTINGFIXTURE EXCEPTION {e}");
			}
			Log($"PETOUTINGFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		private static void RunGrazeFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"GRAZEFIXTURE PASS {name}"); }
				else { fail++; Log($"GRAZEFIXTURE FAIL {name}"); }
			}
			RabbitGrazeInput Base() => new RabbitGrazeInput
			{
				Enabled = true, Server = true,
				OrdinaryBunny = true, Wild = true,
				Grounded = true, Idle = true,
				Surface = GrazeSurface.Grass,
				BiteElapsedTicks = 0,
				ChecksUsed = RabbitGraze.MaxChecks,
			};
			try
			{
				RabbitGraze.Reset();
				// Safe grass: brief bounded nibble, and the
				// world is untouched by construction -- no
				// tile writes, items, crops or catch change.
				var graze = RabbitGraze.Evaluate(Base());
				Check("grass-grazes-briefly",
					graze.Active &&
					graze.DurationTicks ==
						RabbitGraze.MaxDurationTicks &&
					graze.ChecksUsed == 1);
				Check("no-tiles-drops-crops-catch-change",
					graze.TileWrites == 0 &&
					graze.ItemsCreated == 0 &&
					graze.CropsConsumed == 0 &&
					graze.CatchabilityDelta == 0);
				// Bare stone, player garden, platform edge,
				// no tile and other surfaces all refuse.
				var stone = Base();
				stone.Surface = GrazeSurface.BareStone;
				var garden = Base();
				garden.Surface = GrazeSurface.PlayerGarden;
				var platform = Base();
				platform.Surface = GrazeSurface.Platform;
				var none = Base(); none.Surface = GrazeSurface.None;
				var other = Base();
				other.Surface = GrazeSurface.Other;
				Check("stone-garden-platform-refuse",
					!RabbitGraze.Evaluate(stone).Active &&
					!RabbitGraze.Evaluate(garden).Active &&
					!RabbitGraze.Evaluate(platform).Active &&
					!RabbitGraze.Evaluate(none).Active &&
					!RabbitGraze.Evaluate(other).Active);
				// Nearby danger interrupts the first bite and
				// the last bite alike, with zero scatter delay;
				// an active safety response does the same.
				var firstBite = Base();
				firstBite.ThreatPresent = true;
				firstBite.BiteElapsedTicks = 0;
				var lastBite = Base();
				lastBite.ThreatPresent = true;
				lastBite.BiteElapsedTicks =
					RabbitGraze.MaxDurationTicks - 1;
				var safety = Base(); safety.SafetyActive = true;
				var first = RabbitGraze.Evaluate(firstBite);
				var last = RabbitGraze.Evaluate(lastBite);
				Check("threat-interrupts-first-and-last-bite",
					!first.Active && !last.Active &&
					first.ScatterDelayTicks == 0 &&
					last.ScatterDelayTicks == 0 &&
					!RabbitGraze.Evaluate(safety).Active);
				// Calm, Vanilla/WarningsOnly, statue/penned,
				// variant, airborne, moving, disabled and
				// client all stand down.
				var calm = Base(); calm.CalmLevel = true;
				var released = Base();
				released.CritterReleased = true;
				var penned = Base(); penned.Wild = false;
				var variant = Base();
				variant.OrdinaryBunny = false;
				var airborne = Base(); airborne.Grounded = false;
				var moving = Base(); moving.Idle = false;
				var off = Base(); off.Enabled = false;
				var client = Base(); client.Server = false;
				Check("calm-released-penned-variant-off-client",
					!RabbitGraze.Evaluate(calm).Active &&
					!RabbitGraze.Evaluate(released).Active &&
					!RabbitGraze.Evaluate(penned).Active &&
					!RabbitGraze.Evaluate(variant).Active &&
					!RabbitGraze.Evaluate(airborne).Active &&
					!RabbitGraze.Evaluate(moving).Active &&
					!RabbitGraze.Evaluate(off).Active &&
					!RabbitGraze.Evaluate(client).Active);
				// Bounded to the sampled feet tile: a sample
				// that read more (or none) refuses whole, and
				// a bite past the bound is over.
				var over = Base();
				over.ChecksUsed = RabbitGraze.MaxChecks + 1;
				var under = Base(); under.ChecksUsed = 0;
				var past = Base();
				past.BiteElapsedTicks =
					RabbitGraze.MaxDurationTicks;
				Check("feet-tile-bound",
					!RabbitGraze.Evaluate(over).Active &&
					!RabbitGraze.Evaluate(under).Active &&
					!RabbitGraze.Evaluate(past).Active);
				// Per-type Inherit / Enabled / Disabled layering.
				Check("per-type-layering",
					RabbitGraze.Allows(true,
						OverrideTriState.Inherit,
						OverrideTriState.Inherit) &&
					!RabbitGraze.Allows(true,
						OverrideTriState.Inherit,
						OverrideTriState.Disabled) &&
					RabbitGraze.Allows(true,
						OverrideTriState.Disabled,
						OverrideTriState.Enabled) &&
					!RabbitGraze.Allows(true,
						OverrideTriState.Disabled,
						OverrideTriState.Inherit) &&
					!RabbitGraze.Allows(false,
						OverrideTriState.Enabled,
						OverrideTriState.Enabled));
				// Patch cooldown is transient memory only: a
				// cooled patch refuses, a neighbour patch is
				// free, expiry frees it, and the map is bounded.
				Check("patch-cools-down",
					RabbitGraze.CoolPatch(100, 50, 1000) &&
					RabbitGraze.IsPatchCoolingDown(100, 50, 1001) &&
					!RabbitGraze.CoolPatch(100, 50, 1001) &&
					!RabbitGraze.IsPatchCoolingDown(101, 50, 1001));
				var cooling = Base();
				cooling.PatchCoolingDown = true;
				Check("cooling-patch-refuses",
					!RabbitGraze.Evaluate(cooling).Active);
				Check("patch-cooldown-expires",
					!RabbitGraze.IsPatchCoolingDown(100, 50,
						1000 + RabbitGraze.PatchCooldownTicks));
				for (int i = 0;
					i < RabbitGraze.MaxRememberedPatches + 50; i++)
					RabbitGraze.CoolPatch(i, 900, 2000 + i);
				Check("patch-memory-bounded",
					RabbitGraze.RememberedPatches <=
						RabbitGraze.MaxRememberedPatches);
				RabbitGraze.Reset();
				Check("world-exit-reset",
					RabbitGraze.RememberedPatches == 0 &&
					!RabbitGraze.IsPatchCoolingDown(100, 50, 1001));
			}
			catch (Exception e)
			{
				fail++; Log($"GRAZEFIXTURE EXCEPTION {e}");
			}
			Log($"GRAZEFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #174 phase-yield fixtures: pure PhaseYield calls,
		// no live fight. Models one actor alternating
		// normal movement, a scripted dash, invulnerability
		// and recovery while a same-type sibling stays
		// active, plus slot reuse, two requests, expiry,
		// early release (disable) and an author opt-out /
		// player Vanilla release landing during the pause.
		// The live instance-identity, registration and
		// client gates sit in RequestPhaseYield and need
		// the rig; the deadline arithmetic pinned here is
		// the part every caller shares.
		private static void RunPhaseYieldFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"PHASEYIELDFIXTURE PASS {name}"); }
				else { fail++; Log($"PHASEYIELDFIXTURE FAIL {name}"); }
			}
			try
			{
				// Normal movement, then the scripted dash
				// asks for 90 ticks at t=1000.
				int actor = 0, sibling = 0;
				Check("dash-yield-accepted",
					PhaseYield.TryApply(actor, 1000, 90,
						out actor) && actor == 1090 &&
					PhaseYield.IsYieldedAt(actor, 1000) &&
					PhaseYield.IsYieldedAt(actor, 1089) &&
					!PhaseYield.IsYieldedAt(actor, 1090));
				// Same-type sibling never yielded.
				Check("sibling-stays-active",
					!PhaseYield.IsYieldedAt(sibling, 1045) &&
					PhaseYield.ResumeAllowed(sibling, 1045,
						true, false, false));
				// Two requests: a shorter second request
				// cannot shorten the announced suspension;
				// a longer one extends it (invulnerability
				// into recovery).
				Check("second-request-never-shortens",
					PhaseYield.TryApply(actor, 1030, 10,
						out int shorter) && shorter == 1090);
				Check("second-request-extends",
					PhaseYield.TryApply(actor, 1030, 120,
						out actor) && actor == 1150);
				// Bounds are refused whole, never clamped:
				// negative and over-max leave the deadline
				// exactly as announced.
				Check("out-of-range-refused-whole",
					!PhaseYield.TryApply(actor, 1040, -1,
						out int neg) && neg == actor &&
					!PhaseYield.TryApply(actor, 1040,
						PhaseYield.MaxTicks + 1,
						out int over) && over == actor &&
					PhaseYield.TryApply(0, 1040,
						PhaseYield.MaxTicks, out int max) &&
					max == 1040 + PhaseYield.MaxTicks);
				// Expiry alone does not resume: fresh
				// eligibility is required, and an author
				// opt-out or player Vanilla release during
				// the pause stays stronger afterwards.
				Check("expiry-resume-needs-eligibility",
					!PhaseYield.ResumeAllowed(actor, 1149,
						true, false, false) &&
					PhaseYield.ResumeAllowed(actor, 1150,
						true, false, false) &&
					!PhaseYield.ResumeAllowed(actor, 1150,
						false, false, false));
				Check("optout-and-vanilla-stay-stronger",
					!PhaseYield.ResumeAllowed(actor, 1150,
						true, true, false) &&
					!PhaseYield.ResumeAllowed(actor, 1150,
						true, false, true));
				// Disable mid-phase: 0 releases early, and
				// releasing an unyielded actor is a no-op
				// success, not an error.
				Check("zero-releases-early",
					PhaseYield.TryApply(actor, 1100, 0,
						out int released) && released == 1100 &&
					!PhaseYield.IsYieldedAt(released, 1100) &&
					PhaseYield.TryApply(0, 1100, 0,
						out int idle) && idle == 1100);
				// Slot reuse: spawn resets the deadline to
				// 0 (SteerGlobalNPC.ResetState), so the
				// replacement inherits no suspension even
				// inside the old window.
				int reusedSlot = 0;
				Check("slot-reuse-inherits-nothing",
					!PhaseYield.IsYieldedAt(reusedSlot, 1045) &&
					PhaseYield.ResumeAllowed(reusedSlot,
						1045, true, false, false));
			}
			catch (Exception e)
			{
				fail++;
				Log($"PHASEYIELDFIXTURE EXCEPTION {e}");
			}
			Log($"PHASEYIELDFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #189 rush-gap fixtures: pure RushGapGate calls, no
		// live fight. Reserve = brace 45 + commit 35 = 80.
		// Reports overlap, wait times, native attack counts
		// (modelled ungated: every attacker keeps its native
		// cadence whether queued or not) and recovery gaps
		// for solo, six attackers, two split players and a
		// charging actor despawning mid-rush.
		private static void RunRushGapFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"RUSHGAPFIXTURE PASS {name}"); }
				else { fail++; Log($"RUSHGAPFIXTURE FAIL {name}"); }
			}
			const int Reserve = 80;
			try
			{
				// Solo: granted at once, no queue, release
				// starts exactly the brief gap.
				var solo = new RushGapGate();
				Check("solo-granted-at-once",
					solo.TryRequest(0, 10, 1000, Reserve) ==
						RushVerdict.Granted &&
					solo.ActiveNpc(0) == 10 &&
					solo.QueuedCount(0) == 0);
				solo.Release(0, 10, 1080);
				Check("solo-gap-after-release",
					solo.GapUntil(0) ==
						1080 + RushGapGate.GapTicks &&
					solo.TryRequest(0, 11, 1080, Reserve) ==
						RushVerdict.Queued &&
					solo.TryRequest(0, 11,
						1080 + RushGapGate.GapTicks, Reserve) ==
						RushVerdict.Granted);

				// Six attackers, one player, all asking at
				// t=0; each holder releases at grant+Reserve,
				// waiters poll every tick. Native attacks are
				// counted on a fixed 30-tick cadence for all
				// six regardless of queue state.
				var gate = new RushGapGate();
				int[] grants = new int[6];
				for (int i = 0; i < 6; i++) grants[i] = -1;
				int nativeAttacks = 0, maxOverlap = 0;
				int holder = -1, holderUntil = -1;
				for (int now = 0; now < 700; now++)
				{
					if (now % 30 == 0) nativeAttacks += 6;
					if (holder >= 0 && now >= holderUntil)
					{
						gate.Release(0, holder, now);
						holder = -1;
					}
					for (int npc = 0; npc < 6; npc++)
					{
						if (grants[npc] >= 0) continue;
						if (gate.TryRequest(0, npc, now,
								Reserve) == RushVerdict.Granted)
						{
							grants[npc] = now;
							holder = npc;
							holderUntil = now + Reserve;
						}
					}
					int overlap = gate.ActiveNpc(0) >= 0 ? 1 : 0;
					if (overlap > maxOverlap)
						maxOverlap = overlap;
				}
				int step = Reserve + RushGapGate.GapTicks;
				bool schedule = true;
				for (int i = 0; i < 6; i++)
					schedule &= grants[i] == i * step;
				Log($"RUSHGAPFIXTURE six grants=" +
					string.Join(",", grants) +
					$" overlap={maxOverlap}" +
					$" native={nativeAttacks}" +
					$" gap={RushGapGate.GapTicks}");
				Check("six-staggered-fifo-no-burst", schedule);
				Check("six-overlap-never-above-one",
					maxOverlap == 1);
				Check("six-native-attacks-ungated",
					nativeAttacks == 6 * 24);
				Check("six-waits-bounded-by-expiry",
					grants[5] < RushGapGate.WaitExpiryTicks);

				// Two split players: independent slots, both
				// rush at once, neither queues behind the
				// other player's crowd.
				var split = new RushGapGate();
				Check("split-players-independent",
					split.TryRequest(0, 20, 0, Reserve) ==
						RushVerdict.Granted &&
					split.TryRequest(1, 21, 0, Reserve) ==
						RushVerdict.Granted &&
					split.TryRequest(0, 22, 0, Reserve) ==
						RushVerdict.Queued &&
					split.TryRequest(1, 22, 0, Reserve) ==
						RushVerdict.Queued);

				// Charging actor despawns mid-rush: release
				// frees the slot but the gap still runs, so
				// the replacement cannot rush instantly; the
				// queued head is next, a newcomer cannot jump
				// it even after the gap.
				var despawn = new RushGapGate();
				despawn.TryRequest(0, 30, 0, Reserve);
				despawn.TryRequest(0, 31, 0, Reserve);
				despawn.Release(0, 30, 30);
				Check("despawn-gap-still-applies",
					despawn.TryRequest(0, 31, 30, Reserve) ==
						RushVerdict.Queued &&
					despawn.TryRequest(0, 32,
						30 + RushGapGate.GapTicks, Reserve) ==
						RushVerdict.Queued &&
					despawn.TryRequest(0, 31,
						30 + RushGapGate.GapTicks, Reserve) ==
						RushVerdict.Granted);

				// Bounded queue: holder + MaxQueued waiters,
				// the next is denied (ordinary behaviour),
				// and an expired waiter stops blocking.
				var bound = new RushGapGate();
				bound.TryRequest(0, 40, 0, Reserve);
				bool queuedAll = true;
				for (int i = 0; i < RushGapGate.MaxQueued; i++)
					queuedAll &= bound.TryRequest(0, 41 + i,
						0, Reserve) == RushVerdict.Queued;
				Check("queue-bounded-denies-overflow",
					queuedAll &&
					bound.TryRequest(0, 99, 0, Reserve) ==
						RushVerdict.Denied);
				int after = RushGapGate.WaitExpiryTicks + 1;
				bound.Release(0, 40, after);
				Check("expired-waiters-do-not-block",
					bound.TryRequest(0, 99,
						after + RushGapGate.GapTicks,
						Reserve) == RushVerdict.Granted &&
					bound.QueuedCount(0) == 0);

				// Holder expiry without release (missed
				// despawn): slot frees, gap runs from the
				// reservation end. Stranger release is a
				// no-op and manufactures no gap.
				var lapse = new RushGapGate();
				lapse.TryRequest(0, 50, 0, Reserve);
				lapse.Release(0, 51, 10);
				Check("stranger-release-no-gap",
					lapse.GapUntil(0) == 0 &&
					lapse.ActiveNpc(0) == 50);
				lapse.TryRequest(0, 51, Reserve, Reserve);
				Check("lapsed-holder-gap-from-reserve-end",
					lapse.GapUntil(0) ==
						Reserve + RushGapGate.GapTicks &&
					lapse.TryRequest(0, 51,
						Reserve + RushGapGate.GapTicks,
						Reserve) == RushVerdict.Granted);
				Check("bad-ids-denied",
					lapse.TryRequest(-1, 1, 0, Reserve) ==
						RushVerdict.Denied &&
					lapse.TryRequest(0, -1, 0, Reserve) ==
						RushVerdict.Denied);
			}
			catch (Exception e)
			{
				fail++; Log($"RUSHGAPFIXTURE EXCEPTION {e}");
			}
			Log($"RUSHGAPFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #186 stillness fixtures: pure Stillness calls, no
		// live scene. Covered/exposed, missing light data,
		// early discovery (hit / light / close approach),
		// timeout through the cue into ordinary pursuit,
		// and every yield. Ordinary vs ultrawide captures
		// and spot-and-interrupt in a real scene stay rig
		// observations, not fixture claims: the core has no
		// camera input at all, which is the point.
		private static void RunStillnessFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"STILLNESSFIXTURE PASS {name}"); }
				else { fail++; Log($"STILLNESSFIXTURE FAIL {name}"); }
			}
			StillnessStep E(bool enabled = true, bool calm = false,
				bool server = true, bool eligible = true,
				bool released = false, bool hasTarget = true,
				float dist = 320f, bool cover = true,
				bool lightPresent = true, float light = 0.1f,
				bool hit = false,
				StillnessPhase phase = StillnessPhase.None,
				int until = 0, int now = 1000, int cooldown = 0) =>
				Stillness.Evaluate(new StillnessInput
				{
					Enabled = enabled, CalmLevel = calm,
					Server = server, Eligible = eligible,
					VanillaReleased = released,
					HasTarget = hasTarget, TargetDistance = dist,
					CoverAdjacent = cover,
					LightPresent = lightPresent, LightValue = light,
					HitSinceStart = hit, Phase = phase,
					PhaseUntilTick = until, Now = now,
					CooldownUntilTick = cooldown,
				});
			try
			{
				StillnessStep start = E();
				Check("covered-starts-hold",
					start.Action == StillnessAction.StartHold &&
					start.Phase == StillnessPhase.Holding &&
					start.PhaseUntilTick == 1000 + Stillness.HoldTicks);
				Check("exposed-refuses",
					E(light: 0.6f).Action == StillnessAction.None);
				Check("missing-light-refuses",
					E(lightPresent: false).Action ==
						StillnessAction.None);
				Check("no-cover-refuses",
					E(cover: false).Action == StillnessAction.None);
				Check("distance-window-refuses",
					E(dist: 100f).Action == StillnessAction.None &&
					E(dist: 900f).Action == StillnessAction.None);
				Check("yields-refuse",
					E(enabled: false).Action == StillnessAction.None &&
					E(calm: true).Action == StillnessAction.None &&
					E(server: false).Action == StillnessAction.None &&
					E(released: true).Action == StillnessAction.None &&
					E(eligible: false).Action == StillnessAction.None &&
					E(hasTarget: false).Action == StillnessAction.None);
				Check("cooldown-refuses-then-allows",
					E(now: 1000, cooldown: 1001).Action ==
						StillnessAction.None &&
					E(now: 1001, cooldown: 1001).Action ==
						StillnessAction.StartHold);
				Check("hold-continues",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100).Action == StillnessAction.Hold);
				Check("early-hit-breaks",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100, hit: true).Action ==
						StillnessAction.Break);
				Check("light-breaks",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100, light: 0.8f).Action ==
						StillnessAction.Break);
				Check("missing-light-breaks",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100, lightPresent: false).Action ==
						StillnessAction.Break);
				Check("close-discovery-breaks",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100, dist: 120f).Action ==
						StillnessAction.Break);
				Check("cover-lost-breaks",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100, cover: false).Action ==
						StillnessAction.Break);
				Check("live-disable-breaks",
					E(phase: StillnessPhase.Holding, until: 1150,
						now: 1100, enabled: false).Action ==
						StillnessAction.Break);
				StillnessStep cue = E(phase: StillnessPhase.Holding,
					until: 1150, now: 1150);
				Check("timeout-starts-cue",
					cue.Action == StillnessAction.StartCue &&
					cue.Phase == StillnessPhase.Cue &&
					cue.PhaseUntilTick == 1150 + Stillness.CueTicks);
				Check("cue-continues",
					E(phase: StillnessPhase.Cue, until: 1170,
						now: 1160).Action == StillnessAction.Cue);
				StillnessStep pursue = E(phase: StillnessPhase.Cue,
					until: 1170, now: 1170);
				Check("cue-then-pursue-cooldown",
					pursue.Action == StillnessAction.Pursue &&
					pursue.Phase == StillnessPhase.None &&
					pursue.CooldownUntilTick ==
						1170 + Stillness.CooldownTicks);
				Check("hit-during-cue-breaks",
					E(phase: StillnessPhase.Cue, until: 1170,
						now: 1160, hit: true).Action ==
						StillnessAction.Break);
				// Full trace: one pose per cooldown, cue
				// always between hold and pursuit.
				StillnessPhase phase = StillnessPhase.None;
				int until = 0, cooldown = 0, poses = 0, cues = 0;
				for (int now = 1000; now < 1770; now++)
				{
					StillnessStep step = E(phase: phase,
						until: until, now: now, cooldown: cooldown);
					if (step.Action == StillnessAction.StartHold)
						poses++;
					if (step.Action == StillnessAction.StartCue)
						cues++;
					phase = step.Phase;
					until = step.PhaseUntilTick;
					cooldown = step.CooldownUntilTick;
				}
				Check("trace-one-pose-per-cooldown",
					poses == 1 && cues == 1);
				Check("bounded-durations",
					Stillness.CueTicks > 0 &&
					Stillness.CueTicks < Stillness.HoldTicks &&
					Stillness.HoldTicks <= 300 &&
					Stillness.CooldownTicks > Stillness.HoldTicks &&
					Stillness.MinTargetDistance > 0f &&
					Stillness.MaxTargetDistance >
						Stillness.MinTargetDistance);
			}
			catch (Exception e)
			{
				fail++; Log($"STILLNESSFIXTURE EXCEPTION {e}");
			}
			Log($"STILLNESSFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #188 last-stand / exhausted fixtures: pure
		// WoundResponse calls, no live fight. One crossing,
		// healing jitter, simultaneous ally loss, missed lunge
		// (anchor frozen at brace start, so sidestepping works),
		// retreat, full recovery; repeated hits cannot chain
		// lunges or stack speed (one episode, bounded plan).
		private static void RunLastStandFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"LASTSTANDFIXTURE PASS {name}"); }
				else { fail++; Log($"LASTSTANDFIXTURE FAIL {name}"); }
			}
			WoundAction D(WoundResponseSetting setting, float prev,
				float hp, bool done = false, bool retreat = false,
				bool leaderDied = false, bool perceived = true,
				bool safety = false, bool enabled = true,
				bool grounded = true) =>
				WoundResponse.Decide(enabled, setting, prev, hp, done,
					retreat, leaderDied, perceived, safety, grounded);
			try
			{
				// Explicit choices replace the normal response on
				// one downward crossing, and only there.
				Check("laststand-on-crossing",
					D(WoundResponseSetting.LastStand, 0.31f, 0.29f) ==
						WoundAction.LastStand);
				Check("exhausted-on-crossing",
					D(WoundResponseSetting.Exhausted, 0.31f, 0.29f) ==
						WoundAction.Exhausted);
				Check("disabled-inherits",
					D(WoundResponseSetting.LastStand, 1f, 0.1f,
						enabled: false) == WoundAction.Inherit &&
					D(WoundResponseSetting.Exhausted, 1f, 0.1f,
						enabled: false) == WoundAction.Inherit);
				Check("resolve-per-type-wins",
					WoundResponse.Resolve(
						WoundResponseSetting.LastStand,
						WoundResponseSetting.Exhausted) ==
						WoundResponseSetting.LastStand &&
					WoundResponse.Resolve(
						WoundResponseSetting.Inherit,
						WoundResponseSetting.Exhausted) ==
						WoundResponseSetting.Exhausted);
				// Grounded only: a flying type with the choice
				// consumes the episode, never lunges.
				Check("laststand-grounded-only",
					D(WoundResponseSetting.LastStand, 1f, 0.1f,
						grounded: false) == WoundAction.None);
				// Unseen player: neither choice steers or queues.
				Check("unseen-player-no-steer",
					D(WoundResponseSetting.LastStand, 1f, 0.1f,
						perceived: false) == WoundAction.None &&
					D(WoundResponseSetting.Exhausted, 1f, 0.1f,
						perceived: false) == WoundAction.None &&
					D(WoundResponseSetting.LastStand, 0.1f, 0.09f) ==
						WoundAction.None);
				// Healing jitter around the threshold earns
				// nothing; full recovery re-arms exactly once.
				Check("healing-jitter-quiet",
					D(WoundResponseSetting.LastStand, 0.29f, 0.31f) ==
						WoundAction.None &&
					D(WoundResponseSetting.LastStand, 0.31f, 0.29f,
						done: true) == WoundAction.None &&
					!WoundResponse.Rearmed(0.40f));
				Check("full-recovery-rearms",
					WoundResponse.Rearmed(0.56f) &&
					D(WoundResponseSetting.LastStand, 0.80f, 0.20f,
						done: false) == WoundAction.LastStand);
				// Simultaneous ally/leader loss never converts
				// the choice into the other response.
				Check("ally-loss-keeps-choice",
					D(WoundResponseSetting.LastStand, 1f, 0.1f,
						leaderDied: true) == WoundAction.LastStand &&
					D(WoundResponseSetting.Exhausted, 1f, 0.1f,
						leaderDied: true) == WoundAction.Exhausted);
				// Mandatory retreat and safety always win.
				Check("retreat-wins",
					D(WoundResponseSetting.LastStand, 1f, 0.1f,
						retreat: true) == WoundAction.None &&
					D(WoundResponseSetting.Exhausted, 1f, 0.1f,
						safety: true) == WoundAction.None);
				// Repeated hits cannot chain lunges: chip damage
				// through the whole episode fires exactly once,
				// and the cooldown outlasts the full plan.
				int lunges = 0;
				float prev = 1f;
				for (float hp = 0.95f; hp >= 0.05f; hp -= 0.05f)
				{
					if (D(WoundResponseSetting.LastStand, prev, hp,
						done: lunges > 0) == WoundAction.LastStand)
						lunges++;
					prev = hp;
				}
				Check("repeated-hits-one-lunge", lunges == 1);
				Check("cooldown-outlasts-plan",
					WoundResponse.CooldownTicks >=
						WoundResponse.LastStandBraceTicks +
						WoundResponse.LastStandLungeTicks +
						WoundResponse.LastStandRecoveryTicks);
				// Plan shape: longer visible brace (sidestep
				// window), one bounded lunge at the frozen
				// anchor, longer recovery (punish window);
				// exhausted never lunges and gives ground
				// longer than the inherited tired step back.
				// No speed stacking: steer weights are the
				// existing ones, durations only.
				Check("longer-brace-sidestep-window",
					WoundResponse.BraceTicksFor(
						WoundAction.LastStand) >
						WoundResponse.BraceTicksFor(
							WoundAction.Berserk));
				Check("one-bounded-lunge",
					WoundResponse.IsLunge(WoundAction.LastStand) &&
					WoundResponse.CommitTicksFor(
						WoundAction.LastStand) > 0 &&
					WoundResponse.CommitTicksFor(
						WoundAction.LastStand) <= 60);
				Check("longer-recovery-punish-window",
					WoundResponse.RecoveryTicksFor(
						WoundAction.LastStand) >
						WoundResponse.RecoveryTicksFor(
							WoundAction.Berserk));
				Check("exhausted-shortens-pursuit",
					!WoundResponse.IsLunge(WoundAction.Exhausted) &&
					WoundResponse.CommitTicksFor(
						WoundAction.Exhausted) > 55);
				Check("bounded-durations",
					WoundResponse.LastStandBraceTicks <= 120 &&
					WoundResponse.LastStandRecoveryTicks <= 180 &&
					WoundResponse.ExhaustedGiveGroundTicks <= 180);
			}
			catch (Exception e)
			{
				fail++; Log($"LASTSTANDFIXTURE EXCEPTION {e}");
			}
			Log($"LASTSTANDFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #152 catalog world-boundary reset: dirty every piece
		// of editor state the acceptance criteria name, run the
		// reset on an uninitialized state (panel never opened /
		// closed before exit), and assert nothing world-specific
		// survives. Same-world close/reopen never calls this
		// reset, so deliberate reopen behaviour is preserved by
		// construction; the rig pass covers panel open vs closed
		// and a different server role.
		private static void RunCatalogResetFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"CATALOGRESETFIXTURE PASS {name}"); }
				else { fail++; Log($"CATALOGRESETFIXTURE FAIL {name}"); }
			}
			const System.Reflection.BindingFlags priv =
				System.Reflection.BindingFlags.NonPublic |
				System.Reflection.BindingFlags.Instance;
			try
			{
				var state = new CatalogUIState();
				void Set(string field, object value) =>
					typeof(CatalogUIState).GetField(field, priv)
						.SetValue(state, value);
				object Get(string field) =>
					typeof(CatalogUIState).GetField(field, priv)
						.GetValue(state);

				// World A: World scope, staged unapplied edit,
				// focused search, selection, live snapshot,
				// pending paste preview and marked targets.
				Set("query", "zombie");
				typeof(CatalogUIState).GetProperty("SearchFocused")
					.SetValue(state, true);
				Set("filterCategory", CreatureCategory.Hostile);
				Set("filterRecent", true);
				Set("filterChanged", true);
				Set("filterMod", "SomeMod");
				Set("scroll", 5);
				Set("selectedType", 123);
				Set("liveType", 123);
				Set("liveAiStyle", 7);
				Set("selectedEntryIndex", 3);
				Set("hasSelection", true);
				Set("scope", AiScope.World);
				Set("pendingSetting", 4);
				Set("pendingPaste", new AiChangeRequest[1]);
				Set("pendingPreview", "Paste preview (World):");
				Set("editAccessNoticePending", false);
				Set("lastSentOperation", "Undo");
				Set("lastAckSerial", -999);
				((System.Collections.Generic.List<int>)Get("results"))
					.Add(3);
				var marks = (CatalogClipboard.PasteSelection)
					Get("pasteSelection");
				marks.Toggle(new CatalogClipboard.PasteTarget
				{
					Type = 123,
					Category = CreatureCategory.Hostile,
					Known = true
				});
				AiSettingsSystem.SetSessionTypeRule(123,
					HostileSetting.Vanilla);
				CatalogClipboard.CopyFrom(123, CreatureCategory.Hostile);
				Check("dirty-state-staged",
					state.SearchFocused && marks.Count == 1 &&
					CatalogClipboard.Copied.Has);

				// World exit (panel closed / never initialized
				// here): reset must not throw and must clear all.
				state.ResetWorldBoundary();
				CatalogClipboard.Clear();

				Check("search-cleared-and-unfocused",
					(string)Get("query") == "" && !state.SearchFocused);
				Check("scope-reset-to-session",
					(AiScope)Get("scope") == AiScope.Session);
				Check("selection-cleared",
					!(bool)Get("hasSelection") &&
					(int)Get("selectedType") == 0 &&
					(int)Get("selectedEntryIndex") == -1);
				Check("pending-value-cleared",
					(int)Get("pendingSetting") == 0);
				Check("pending-paste-and-preview-cleared",
					Get("pendingPaste") == null &&
					(string)Get("pendingPreview") == "");
				Check("marked-targets-cleared", marks.Count == 0);
				Check("clipboard-invalidated",
					!CatalogClipboard.Copied.Has);
				Check("live-snapshot-cleared",
					(int)Get("liveType") == -1 &&
					(int)Get("liveAiStyle") == 0 &&
					Get("liveTraits").Equals(default(EnemyTraits)));
				Check("filters-and-scroll-reset",
					(CreatureCategory)Get("filterCategory") ==
						CreatureCategory.None &&
					!(bool)Get("filterRecent") &&
					!(bool)Get("filterChanged") &&
					Get("filterMod") == null &&
					(int)Get("scroll") == 0 &&
					((System.Collections.Generic.List<int>)
						Get("results")).Count == 0);
				Check("stale-ack-not-replayed",
					(string)Get("lastSentOperation") == "Apply" &&
					(int)Get("lastAckSerial") ==
						AiMutationSystem.AckSerial);
				Check("render-caches-invalidated",
					Get("lastRowQuery") == null &&
					Get("lastSearchQuery") == null &&
					!(bool)Get("searchTextBound") &&
					!(bool)Get("settingButtonsBound") &&
					(int)Get("lastIndexRevision") == -1 &&
					(int)Get("lastRowSelected") == -1 &&
					(int)Get("lastDetailSelected") == -1);

				// Role status is deferred to first open in
				// the new world, not judged at unload with
				// the old world's netMode, and consumed
				// exactly once so same-world reopen keeps
				// whatever status it already carries.
				Check("guest-notice-pending-after-reset",
					(bool)Get("editAccessNoticePending"));
				state.ConsumeWorldBoundaryNotice();
				Check("guest-notice-consumed-once",
					!(bool)Get("editAccessNoticePending"));
				state.ConsumeWorldBoundaryNotice();
				Check("guest-notice-not-rearmed-on-reopen",
					!(bool)Get("editAccessNoticePending"));

				// Idempotent: a second boundary (ClearWorld on
				// load after OnWorldUnload on exit) is a no-op.
				state.ResetWorldBoundary();
				Check("reset-idempotent",
					(AiScope)Get("scope") == AiScope.Session &&
					!state.SearchFocused &&
					!(bool)Get("hasSelection"));
			}
			catch (Exception e)
			{
				fail++;
				Log("CATALOGRESETFIXTURE EXCEPTION: " + e);
			}
			Log($"CATALOGRESETFIXTURE DONE pass={pass} fail={fail}");
		}

		// #150 catalog search text entry: drive the pure gate
		// through the acceptance frame sequences -- typing
		// while focused (shortcut keys are text), Escape once
		// per press (leave, hold = nothing, second = close),
		// ownership restored on blur/close, and localized /
		// pasted query text surviving sanitization. The live
		// rig pass covers real keybinds, IME and paste.
		private static void RunSearchInputFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"SEARCHINPUTFIXTURE PASS {name}"); }
				else { fail++; Log($"SEARCHINPUTFIXTURE FAIL {name}"); }
			}
			try
			{
				var gate = new CatalogSearchInput.EscapeGate();
				// Focused: shortcuts (incl. rebound K/L) are text.
				Check("focused-shortcuts-are-text",
					!CatalogSearchInput.ShortcutsAllowed(true) &&
					CatalogSearchInput.ShortcutsAllowed(false));
				Check("ownership-needs-open-and-focused",
					CatalogSearchInput.OwnsTextEntry(true, true) &&
					!CatalogSearchInput.OwnsTextEntry(false, true) &&
					!CatalogSearchInput.OwnsTextEntry(true, false));
				// First Escape press leaves text entry...
				Check("first-escape-leaves-entry",
					gate.Frame(true, true) ==
						CatalogSearchInput.EscapeAction.LeaveTextEntry);
				// ...holding it does nothing further, even
				// though focus is now gone...
				Check("held-escape-does-nothing",
					gate.Frame(true, false) ==
						CatalogSearchInput.EscapeAction.None &&
					gate.Frame(true, false) ==
						CatalogSearchInput.EscapeAction.None);
				// ...release, second press closes...
				Check("second-escape-closes",
					gate.Frame(false, false) ==
						CatalogSearchInput.EscapeAction.None &&
					gate.Frame(true, false) ==
						CatalogSearchInput.EscapeAction.ClosePanel);
				// ...and holding that press cannot re-close a
				// panel reopened under the held key.
				Check("held-close-press-consumed",
					gate.Frame(true, false) ==
						CatalogSearchInput.EscapeAction.None);
				gate.Frame(false, false);
				// Unfocused panel: one press closes directly.
				Check("unfocused-escape-closes",
					gate.Frame(true, false) ==
						CatalogSearchInput.EscapeAction.ClosePanel);
				// Localized / IME / pasted text is preserved;
				// control chars from a multi-line paste drop.
				Check("localized-query-preserved",
					CatalogSearchInput.SanitizeQuery(
						"Squélette 骷髅") == "Squélette 骷髅");
				Check("paste-controls-stripped",
					CatalogSearchInput.SanitizeQuery(
						"skele\r\nton\t") == "skeleton");
				Check("query-capped-and-null-safe",
					CatalogSearchInput.SanitizeQuery(
						new string('a', 80)).Length ==
						CatalogSearchInput.MaxQueryLength &&
					CatalogSearchInput.SanitizeQuery(null) == "");
				// Blur and close hand ownership back.
				var state = new CatalogUIState();
				typeof(CatalogUIState).GetProperty("SearchFocused")
					.SetValue(state, true);
				state.BlurSearch();
				Check("blur-restores-ownership",
					!state.SearchFocused &&
					!Terraria.GameInput.PlayerInput.WritingText);
				var system = new CatalogUISystem();
				system.Close();
				Check("close-before-load-safe", !system.IsOpen);
				system.Unload();
				Check("unload-before-load-safe", !system.IsOpen);
			}
			catch (Exception e)
			{
				fail++;
				Log("SEARCHINPUTFIXTURE EXCEPTION: " + e);
			}
			Log($"SEARCHINPUTFIXTURE DONE pass={pass} fail={fail}");
		}

		// #102 browser performance: drive the pure refresh
		// decisions through the acceptance sequences --
		// 600 idle frames search-focused then 600
		// unfocused, selected last entry of 10k, requiring
		// zero refilters, row-label rebinds, detail
		// rebuilds or search-label regenerations -- then
		// each real change and the unrelated changes that
		// must not drag other surfaces along. The live rig
		// pass measures open/search/scroll/closed cost and
		// p99 on the built panel; this fixture proves the
		// decision layer those measurements grade.
		private static void RunBrowserPerfFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"BROWSERPERFFIXTURE PASS {name}"); }
				else { fail++; Log($"BROWSERPERFFIXTURE FAIL {name}"); }
			}
			try
			{
				// Scroll clamp: last full page, never blanks.
				Check("scroll-clamp-last-page",
					CatalogRefresh.ClampScroll(9999, 10000, 12) == 9988 &&
					CatalogRefresh.ClampScroll(9988, 10000, 12) == 9988 &&
					CatalogRefresh.ClampScroll(5, 13, 12) == 1 &&
					CatalogRefresh.ClampScroll(5, 12, 12) == 0 &&
					CatalogRefresh.ClampScroll(5, 5, 12) == 0 &&
					CatalogRefresh.ClampScroll(5, 0, 12) == 0 &&
					CatalogRefresh.ClampScroll(-3, 10000, 12) == 0);

				// Idle simulation, lasts mirroring Refresh.
				string query = "zombie";
				int policy = 7, recent = 3, index = 2;
				int scroll = CatalogRefresh.ClampScroll(
					9999, 10000, 12);
				int selected = 9999, selectionVersion = 1;
				string lastQuery = query, lastRowQuery = query;
				string lastSearchQuery = query;
				int lastPolicy = policy, lastRecent = recent;
				int lastIndex = index, lastScroll = scroll;
				int lastRowPolicy = policy, lastDetailPolicy = policy;
				int lastSelectionVersion = selectionVersion;
				int lastSelected = selected;
				bool lastSearchFocused = true, searchBound = true;
				int filters = 0, rowLabels = 0, details = 0;
				int searchTexts = 0;
				for (int frame = 0; frame < 1200; frame++)
				{
					bool focused = frame < 600;
					// The one real change: focus drops at
					// frame 600, costing one search label.
					bool filter = CatalogRefresh.NeedsFilter(
						false, false, lastQuery, query, true,
						null, null, false, lastPolicy, policy,
						false, lastRecent, recent, lastIndex,
						index);
					if (filter)
					{
						filters++;
						lastQuery = query;
						lastPolicy = policy;
						lastRecent = recent;
					}
					if (CatalogRefresh.NeedsRowLabels(false,
						filter, lastScroll, scroll,
						lastRowPolicy, policy, lastRowQuery,
						query, lastSelectionVersion,
						selectionVersion, lastIndex, index))
					{
						rowLabels++;
						lastScroll = scroll;
						lastRowPolicy = policy;
						lastRowQuery = query;
						lastSelectionVersion = selectionVersion;
					}
					if (CatalogRefresh.NeedsDetail(false,
						lastSelected, selected,
						lastDetailPolicy, policy, 0, 0, true,
						false, false, lastIndex, index))
					{
						details++;
						lastSelected = selected;
						lastDetailPolicy = policy;
					}
					if (CatalogRefresh.NeedsSearchText(
						lastSearchQuery, lastSearchFocused,
						query, focused, searchBound))
					{
						searchTexts++;
						lastSearchQuery = query;
						lastSearchFocused = focused;
						searchBound = true;
					}
					lastIndex = index;
				}
				Check("idle-1200-zero-refilter-rebind-detail",
					filters == 0 && rowLabels == 0 && details == 0);
				Check("idle-focus-drop-one-search-label",
					searchTexts == 1);

				// Typing: refilter + rows + search label,
				// but the selected detail is not rebuilt.
				Check("typing-skips-detail",
					CatalogRefresh.NeedsFilter(false, false,
						query, "zomb", true, null, null, false,
						policy, policy, false, recent, recent,
						index, index) &&
					!CatalogRefresh.NeedsDetail(false, selected,
						selected, policy, policy, 0, 0, true,
						false, false, index, index) &&
					CatalogRefresh.NeedsSearchText(query, true,
						"zomb", true, true));
				// Focus toggle alone: search label only.
				Check("focus-toggle-search-only",
					CatalogRefresh.NeedsSearchText(query, false,
						query, true, true) &&
					!CatalogRefresh.NeedsFilter(false, false,
						query, query, true, null, null, false,
						policy, policy, false, recent, recent,
						index, index) &&
					!CatalogRefresh.NeedsDetail(false, selected,
						selected, policy, policy, 0, 0, true,
						false, false, index, index));
				// Selection alone: detail yes, row labels no
				// (highlight flags flip on recycled rows).
				Check("selection-only-no-row-labels",
					!CatalogRefresh.NeedsRowLabels(false, false,
						scroll, scroll, policy, policy, query,
						query, selectionVersion,
						selectionVersion, index, index) &&
					CatalogRefresh.NeedsDetail(false, selected,
						42, policy, policy, 0, 0, true, false,
						false, index, index));
				// Scroll alone: row labels yes, detail no.
				Check("scroll-rows-only",
					CatalogRefresh.NeedsRowLabels(false, false,
						scroll, scroll - 1, policy, policy,
						query, query, selectionVersion,
						selectionVersion, index, index) &&
					!CatalogRefresh.NeedsDetail(false, selected,
						selected, policy, policy, 0, 0, true,
						false, false, index, index));
				// History outside Recent: no refilter.
				// Inside Recent: refilter.
				Check("recent-revision-gated-by-filter",
					!CatalogRefresh.NeedsFilter(false, false,
						query, query, true, null, null, false,
						policy, policy, false, recent,
						recent + 1, index, index) &&
					CatalogRefresh.NeedsFilter(false, false,
						query, query, true, null, null, false,
						policy, policy, true, recent,
						recent + 1, index, index));
				// Policy outside Changed: no refilter, but
				// row summaries and detail rebind. Inside
				// Changed: refilter too.
				Check("policy-revision-gated-by-filter",
					!CatalogRefresh.NeedsFilter(false, false,
						query, query, true, null, null, false,
						policy, policy + 1, false, recent,
						recent, index, index) &&
					CatalogRefresh.NeedsFilter(false, false,
						query, query, true, null, null, true,
						policy, policy + 1, false, recent,
						recent, index, index) &&
					CatalogRefresh.NeedsRowLabels(false, false,
						scroll, scroll, policy, policy + 1,
						query, query, selectionVersion,
						selectionVersion, index, index) &&
					CatalogRefresh.NeedsDetail(false, selected,
						selected, policy, policy + 1, 0, 0,
						true, false, false, index, index));
				// Content/language index rebuild: all three.
				Check("index-rebuild-rebinds-all",
					CatalogRefresh.NeedsFilter(false, false,
						query, query, true, null, null, false,
						policy, policy, false, recent, recent,
						index, index + 1) &&
					CatalogRefresh.NeedsRowLabels(false, false,
						scroll, scroll, policy, policy, query,
						query, selectionVersion,
						selectionVersion, index, index + 1) &&
					CatalogRefresh.NeedsDetail(false, selected,
						selected, policy, policy, 0, 0, true,
						false, false, index, index + 1));
				// No selection: detail follows only the
				// empty/non-empty flip, not the query.
				Check("unselected-detail-empty-flip-only",
					CatalogRefresh.NeedsDetail(false, -1, -1,
						policy, policy, 0, 0, false, false,
						true, index, index) &&
					!CatalogRefresh.NeedsDetail(false, -1, -1,
						policy, policy, 0, 0, false, true,
						true, index, index));
				// Force and explicit invalidation still win;
				// first search bind always happens.
				Check("force-and-invalidation-win",
					CatalogRefresh.NeedsFilter(true, false,
						query, query, true, null, null, false,
						policy, policy, false, recent, recent,
						index, index) &&
					CatalogRefresh.NeedsFilter(false, true,
						query, query, true, null, null, false,
						policy, policy, false, recent, recent,
						index, index) &&
					CatalogRefresh.NeedsSearchText(query, true,
						query, true, false));
				// Type index: unknown recent type is absent,
				// never a scan fallback.
				Check("type-index-unknown-absent",
					!CreatureCatalog.TryEntry(-1,
						out CatalogEntry unknown) &&
					unknown.Type == 0 &&
					!CreatureCatalog.TryEntryIndex(-1,
						out int unknownIndex) &&
					unknownIndex == -1);
			}
			catch (Exception e)
			{
				fail++;
				Log("BROWSERPERFFIXTURE EXCEPTION: " + e);
			}
			Log($"BROWSERPERFFIXTURE DONE pass={pass} fail={fail}");
		}

		// Idle light seeking fixtures (#149): pure IdleLight
		// evaluation over fixed cached samples. Opposing
		// profiles in the same scene, equal light, missing
		// samples, sudden threat, every yield, bounded step,
		// and the off path (inactive, zero weight = vanilla).
		private static void RunIdleLightFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"IDLELIGHTFIXTURE PASS {name}"); }
				else { fail++; Log($"IDLELIGHTFIXTURE FAIL {name}"); }
			}
			IdleLightInput Scene(float profile) => new IdleLightInput
			{
				Enabled = true, EcologyEnabled = true,
				CalmLevel = false, Server = true, Eligible = true,
				VanillaReleased = false, Threatened = false,
				Orders = false, ReturningHome = false,
				ProfileLight = profile, Bias = 1f, IntervalTicks = 60,
				Center = IdleLightSample.Of(0.5f),
				East = IdleLightSample.Of(0.95f),
				West = IdleLightSample.Of(0.05f),
				North = IdleLightSample.Of(0.5f),
				South = IdleLightSample.Of(0.5f),
			};
			try
			{
				// Same scene, opposing profiles walk opposite ways.
				var lover = IdleLight.Evaluate(Scene(0.9f));
				Check("lover-steps-toward-bright-east",
					lover.Active && lover.DirX == 1f && lover.DirY == 0f);
				var hater = IdleLight.Evaluate(Scene(-0.8f));
				Check("hater-steps-toward-dark-west",
					hater.Active && hater.DirX == -1f && hater.DirY == 0f);
				Check("preferred-band-mapping",
					IdleLight.PreferredFor(1f) == 0.9f &&
					IdleLight.PreferredFor(-1f) < 0.11f &&
					IdleLight.PreferredFor(0f) == 0.5f);
				// Already resting in the band: no step.
				var inBand = Scene(0.9f);
				inBand.Center = IdleLightSample.Of(0.8f);
				Check("in-band-no-step",
					!IdleLight.Evaluate(inBand).Active);
				// Equal light everywhere: no direction is better.
				var equal = Scene(0.9f);
				equal.East = equal.West = equal.North = equal.South =
					IdleLightSample.Of(0.5f);
				Check("equal-light-no-step",
					!IdleLight.Evaluate(equal).Active);
				// Missing samples are skipped, never filled in.
				var noCenter = Scene(0.9f);
				noCenter.Center = IdleLightSample.Missing;
				Check("missing-center-no-step",
					!IdleLight.Evaluate(noCenter).Active);
				var noNeighbours = Scene(0.9f);
				noNeighbours.East = noNeighbours.West =
					noNeighbours.North = noNeighbours.South =
					IdleLightSample.Missing;
				Check("missing-neighbours-no-step",
					!IdleLight.Evaluate(noNeighbours).Active);
				var partial = Scene(0.9f);
				partial.East = IdleLightSample.Missing;
				partial.North = IdleLightSample.Of(0.95f);
				var partialStep = IdleLight.Evaluate(partial);
				Check("partial-missing-uses-available-north",
					partialStep.Active && partialStep.DirY == -1f);
				// Sudden threat cancels a step that was active.
				var threatened = Scene(0.9f);
				threatened.Threatened = true;
				var threatStep = IdleLight.Evaluate(threatened);
				Check("sudden-threat-no-step-zero-weight",
					!threatStep.Active && threatStep.Weight == 0f);
				// Every yield / off path is exactly vanilla.
				foreach (string name in new[]
				{
					"disabled", "ecology-off", "calm-level", "client",
					"ineligible", "vanilla-released", "orders",
					"returning-home",
				})
				{
					var input = Scene(0.9f);
					switch (name)
					{
						case "disabled": input.Enabled = false; break;
						case "ecology-off":
							input.EcologyEnabled = false; break;
						case "calm-level": input.CalmLevel = true; break;
						case "client": input.Server = false; break;
						case "ineligible": input.Eligible = false; break;
						case "vanilla-released":
							input.VanillaReleased = true; break;
						case "orders": input.Orders = true; break;
						case "returning-home":
							input.ReturningHome = true; break;
					}
					var step = IdleLight.Evaluate(input);
					Check(name + "-off-path-vanilla",
						!step.Active && step.Weight == 0f);
				}
				// Neutral profile / zero bias: vanilla idle stands.
				Check("neutral-profile-no-step",
					!IdleLight.Evaluate(Scene(0.05f)).Active);
				var zeroBias = Scene(0.9f); zeroBias.Bias = 0f;
				Check("zero-bias-no-step",
					!IdleLight.Evaluate(zeroBias).Active);
				// Bounded step: weight, anchor and duration caps.
				var extreme = Scene(1f);
				extreme.Center = IdleLightSample.Of(0f);
				extreme.East = IdleLightSample.Of(1f);
				extreme.IntervalTicks = 300;
				var extremeStep = IdleLight.Evaluate(extreme);
				Check("step-bounded-weight-anchor-duration",
					extremeStep.Active &&
					extremeStep.Weight <= IdleLight.MaxWeight &&
					extremeStep.AnchorDistance ==
						IdleLight.AnchorDistancePx &&
					extremeStep.DurationTicks ==
						IdleLight.MaxDurationTicks);
				Check("interval-clamped",
					IdleLight.IntervalFor(5) == 10 &&
					IdleLight.IntervalFor(9999) == 300 &&
					IdleLight.DurationFor(10) == 10);
				var halfBias = Scene(0.9f); halfBias.Bias = 0.5f;
				Check("bias-scales-weight",
					IdleLight.Evaluate(halfBias).Weight ==
						lover.Weight * 0.5f);
				// NaN inputs never produce a step.
				var nanBias = Scene(0.9f); nanBias.Bias = float.NaN;
				var nanProfile = Scene(float.NaN);
				var nanSample = Scene(0.9f);
				nanSample.Center = IdleLightSample.Of(float.NaN);
				Check("nan-inputs-no-step",
					!IdleLight.Evaluate(nanBias).Active &&
					!IdleLight.Evaluate(nanProfile).Active &&
					!IdleLight.Evaluate(nanSample).Active);
			}
			catch (Exception e)
			{
				fail++; Log("IDLELIGHTFIXTURE EXCEPTION: " + e);
			}
			Log($"IDLELIGHTFIXTURE DONE pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// Personal-pressure attention fixtures (2532): pure weight
		// math, no live player. Default pressure keeps the old
		// contribution; the slider bottom contributes exactly
		// nothing, so the weighted mining feed is absent, not
		// merely quieter.
		private static void RunPressureFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"PRESSUREFIXTURE PASS {name}"); }
				else { fail++; Log($"PRESSUREFIXTURE FAIL {name}"); }
			}
			try
			{
				Check("zero-pressure-zero-weight",
					MoonlitNeighborsPlayer.AttentionWeightFor(0) == 0f);
				Check("zero-pressure-zero-feed",
					0.1f * MoonlitNeighborsPlayer.AttentionWeightFor(0) == 0f);
				Check("default-pressure-unchanged",
					MoonlitNeighborsPlayer.AttentionWeightFor(100) == 1f);
				Check("low-pressure-below-old-floor",
					MoonlitNeighborsPlayer.AttentionWeightFor(10) == 0.1f);
				Check("max-pressure-unchanged",
					MoonlitNeighborsPlayer.AttentionWeightFor(200) == 2f);
				Check("out-of-range-clamped",
					MoonlitNeighborsPlayer.AttentionWeightFor(-50) == 0f
					&& MoonlitNeighborsPlayer.AttentionWeightFor(300) == 2f);
			}
			catch (Exception e) { fail++; Log($"PRESSUREFIXTURE EXCEPTION {e}"); }
			Log($"PRESSUREFIXTURE OVERALL pass={pass} fail={fail}");
			Log("HARNESS DONE");
		}

		// #73 resolver fixtures: pure AiPolicy.Resolve calls with
		// synthetic traits, no NPC instances, so precedence, caps,
		// the leader floor and safety exclusions are proven without
		// a live fight. Layers are restored afterwards.

		// #100 fixtures: the panel's displayed rule is the
		// runtime resolver's rule. Covers the issue conflict
		// (world All=Vanilla vs server type=Cunning), a
		// session override, a protected boss, inherited
		// friendly source, world -> session -> world with no
		// write, clearing an exception, deliberate-edit Apply
		// arming, the blank fifth choice, group/friendly-All
		// Changed detection, preview cache isolation for
		// eye/bat families, and unsupported identity ids.
		private static void RunWinningRuleFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"WINNINGRULEFIXTURE PASS {name}"); }
				else { fail++; Log($"WINNINGRULEFIXTURE FAIL {name}"); }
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
				AiPolicy.Server.Clear(); AiPolicy.World.Clear();
				AiPolicy.Session.Clear();
				// Issue conflict: layer walks fully before kind.
				AiPolicy.World.All = HostileSetting.Vanilla;
				AiPolicy.Server.Compile(100, new[] { 42 },
					new[] { HostileSetting.Cunning });
				var p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("world-all-vanilla-beats-server-type",
					p.Released && p.Layer == PolicyLayer.World
					&& p.SourceKind == PolicySourceKind.All
					&& InspectPreview.EffectiveHostileLine(p)
						.Contains("World all rule"));
				// Session override wins over the world release.
				AiPolicy.Session.All = HostileSetting.Instinct;
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("session-override",
					!p.Released && p.Tier == Intelligence.Instinct
					&& p.Layer == PolicyLayer.Session);
				// Clearing a session type exception falls back
				// to the session All rule, then to world.
				AiPolicy.Session.Compile(100, new[] { 42 },
					new[] { HostileSetting.Tactician });
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				bool exceptionWon = p.Tier == Intelligence.Tactician
					&& p.SourceKind == PolicySourceKind.Type;
				AiPolicy.Session.Compile(100, null, null);
				AiPolicy.Session.All = HostileSetting.Inherit;
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("clearing-exception-restores-world",
					exceptionWon && p.Released
					&& p.Layer == PolicyLayer.World);
				// Protected boss: safety clamp named separately.
				var boss = Fighter();
				boss.Handling = Handling.Exempt; boss.IsBoss = true;
				AiPolicy.World.All = HostileSetting.Tactician;
				p = AiPolicy.Resolve(42, 0, boss,
					Intelligence.Cunning, true, HostileSetting.Inherit);
				Check("protected-boss-clamp",
					p.Released && p.Clamp == PolicyClamp.Exempt
					&& InspectPreview.EffectiveHostileLine(p)
						.Contains("safety exclusion"));
				AiPolicy.World.All = HostileSetting.Inherit;
				AiPolicy.Server.Clear();
				// Inherited friendly settings name their source.
				FriendlyPolicy.WorldTownAll = TownSetting.ShelterOnly;
				TownSetting town = FriendlyPolicy.EffectiveTownFor(22,
					out PolicyLayer townLayer,
					out PolicySourceKind townKind);
				FriendlyPolicy.SessionTownAll = TownSetting.Vanilla;
				TownSetting town2 = FriendlyPolicy.EffectiveTownFor(22,
					out PolicyLayer townLayer2, out _);
				Check("inherited-friendly-source",
					town == TownSetting.ShelterOnly
					&& townLayer == PolicyLayer.World
					&& townKind == PolicySourceKind.All
					&& town2 == TownSetting.Vanilla
					&& townLayer2 == PolicyLayer.Session);
				FriendlyPolicy.WorldTownAll = TownSetting.Inherit;
				FriendlyPolicy.SessionTownAll = TownSetting.Inherit;
				// World -> session -> world with no write: each
				// scope reloads its own explicit rule, Apply
				// stays disarmed, revision never moves.
				int revision = AiPolicy.Revision;
				int pendingWorld = 0, pendingSession = 2;
				bool armedAfterSwitch = InspectPreview.CanApplyPending(
					true, false, pendingWorld, pendingWorld, -1,
					AiPolicy.Revision)
					|| InspectPreview.CanApplyPending(
						true, false, pendingSession, pendingSession,
						-1, AiPolicy.Revision);
				Check("scope-switch-no-write",
					!armedAfterSwitch
					&& AiPolicy.Revision == revision);
				// Deliberate-edit arming matrix.
				Check("apply-arming",
					!InspectPreview.CanApplyPending(true, false, 0, 2,
						-1, 7)
					&& InspectPreview.CanApplyPending(true, false, 0, 2,
						7, 7)
					&& !InspectPreview.CanApplyPending(true, false, 0, 2,
						6, 7)
					&& !InspectPreview.CanApplyPending(true, false, 2, 2,
						7, 7)
					&& !InspectPreview.CanApplyPending(true, true, 0, 2,
						7, 7));
				Check("no-blank-fifth-choice",
					InspectPreview.SettingCount(AiRuleKind.Town) == 4
					&& InspectPreview.SettingCount(AiRuleKind.Critter) == 4
					&& InspectPreview.SettingCount(AiRuleKind.Hostile) == 5);
				// Real index: preview traits, alias, Changed.
				CreatureCatalog.EnsureIndex();
				bool hasEye = CreatureCatalog.TryEntry(NPCID.DemonEye,
					out CatalogEntry eye);
				Check("eye-preview-flyer",
					hasEye
					&& eye.PreviewTraits.Movement == MovementFamily.Fly
					&& AiPolicy.GroupFor(eye.PreviewTraits)
						== AiGroup.Flyer);
				AiPolicy.Session.Groups[(int)AiGroup.Flyer] =
					HostileSetting.Cunning;
				Check("changed-sees-group-rule",
					hasEye && CreatureCatalog.HasExplicitRule(
						eye.Type, CreatureCategory.Hostile));
				AiPolicy.Session.Groups[(int)AiGroup.Flyer] =
					HostileSetting.Inherit;
				bool hasAlias = CreatureCatalog.TryEntry(
					NPCID.GreenSlime, out CatalogEntry alias);
				Check("negative-alias-policy-type",
					!hasAlias || (alias.IsPolicyAlias
						&& alias.PolicyType > 0));
				// Preview classification never primes live cache:
				// eye/bat probes read Fly, live spawn agrees.
				TraitClassifier.ClearCache();
				var probe = new NPC();
				probe.SetDefaults(NPCID.CaveBat);
				EnemyTraits preview = TraitClassifier.ClassifyPreview(probe);
				probe.noGravity = true;
				EnemyTraits live = TraitClassifier.Classify(probe);
				Check("bat-preview-live-agree",
					preview.Movement == MovementFamily.Fly
					&& live.Movement == MovementFamily.Fly);
				// Unsupported identities rejected, never thrown.
				Check("identity-bounds",
					!AiSettingsSystem.TryIdentity(-1024, out _, out _)
					&& AiSettingsSystem.TryIdentity(
						NPCID.GreenSlime, out _, out _)
					&& !AiSettingsSystem.TryResolveType("", "id:-1024",
						out _));
			}
			catch (Exception e)
			{
				fail++;
				Log("WINNINGRULEFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				AiPolicy.Server.Clear(); AiPolicy.World.Clear();
				AiPolicy.Session.Clear();
				FriendlyPolicy.WorldTownAll = TownSetting.Inherit;
				FriendlyPolicy.SessionTownAll = TownSetting.Inherit;
				AiPolicy.BumpRevision();
			}
			Log($"WINNINGRULEFIXTURE DONE pass={pass} fail={fail}");
		}


		// #99 fixtures: catalog startup enumerates initialized
		// samples, never negative slots. Pure sentinel matrix,
		// then the real first-open build: row count, duplicates,
		// invalid lookups, fallback probes, warm reopen (no
		// rebuild), a valid negative variant, a missing mod.
		// Language switch is not simulated (it would mutate the
		// rig's culture); the rebuild key is count+language in
		// EnsureIndex, covered by warm-reopen revision stability.
		private static void RunCatalogStartFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"CATALOGSTARTFIXTURE PASS {name}"); }
				else { fail++; Log($"CATALOGSTARTFIXTURE FAIL {name}"); }
			}
			try
			{
				int cap = NPCLoader.NPCCount;
				Check("sentinel-matrix",
					!CreatureCatalog.IsSupportedIdentity(-1024, 1, -1024, cap)
					&& !CreatureCatalog.IsSupportedIdentity(0, 0, 0, cap)
					&& !CreatureCatalog.IsSupportedIdentity(-3, 1, 1, cap)
					&& CreatureCatalog.IsSupportedIdentity(-3, 1, -3, cap)
					&& CreatureCatalog.IsSupportedIdentity(1, 1, 1, cap)
					&& !CreatureCatalog.IsSupportedIdentity(cap, cap, cap, cap)
					&& (cap <= NPCID.Count
						|| !CreatureCatalog.IsSupportedIdentity(
							NPCID.Count, NPCID.Count + 1, NPCID.Count, cap)));
				Check("live-variant-identity",
					CreatureCatalog.LiveIdentity(1, NPCID.GreenSlime)
						== NPCID.GreenSlime
					&& CreatureCatalog.LiveIdentity(1, 1) == 1
					&& CreatureCatalog.LiveIdentity(1, -1024) == 1);
				Check("missing-mod-unresolved",
					!AiSettingsSystem.TryResolveType(
						"NoSuchMod2290", "Nope", out _));
				// Real first open from a cold index.
				CreatureCatalog.Invalidate();
				long allocBefore = GC.GetAllocatedBytesForCurrentThread();
				var watch = System.Diagnostics.Stopwatch.StartNew();
				CreatureCatalog.EnsureIndex();
				watch.Stop();
				long alloc = GC.GetAllocatedBytesForCurrentThread()
					- allocBefore;
				int rows = CreatureCatalog.Count;
				var seen = new System.Collections.Generic.HashSet<int>();
				int duplicates = 0, invalid = 0, negatives = 0;
				for (int i = 0; i < rows; i++)
				{
					CatalogEntry e = CreatureCatalog.EntryAt(i);
					if (!seen.Add(e.Type)) duplicates++;
					if (e.Type < 0) negatives++;
					if (e.Type == 0
						|| e.Type <= NPCID.NegativeIDCount
						|| !AiSettingsSystem.TryIdentity(e.Type,
							out string m, out string n)
						|| !AiSettingsSystem.TryResolveType(m, n,
							out int r) || r != e.Type)
						invalid++;
				}
				Log($"CATALOGSTARTFIXTURE build rows={rows} negatives={negatives} duplicates={duplicates} invalid={invalid} skipped={CreatureCatalog.LastBuildSkipped} fallbackProbes={CreatureCatalog.LastBuildFallbackProbes} firstOpenMs={watch.ElapsedMilliseconds} allocBytes={alloc} capacity={cap}");
				Check("real-index-clean",
					rows > 0 && duplicates == 0 && invalid == 0
					&& negatives > 0);
				Check("no-fallback-probes",
					CreatureCatalog.LastBuildFallbackProbes == 0);
				bool hasVariant = CreatureCatalog.TryEntry(
					NPCID.GreenSlime, out CatalogEntry variant);
				Check("negative-variant-row",
					hasVariant && variant.IsPolicyAlias
					&& variant.PolicyType > 0
					&& CreatureCatalog.LiveIdentity(
						variant.PreviewRuntimeType, NPCID.GreenSlime)
						== NPCID.GreenSlime);
				// Warm reopen: same revision, no rebuild.
				int revision = CreatureCatalog.IndexRevision;
				CreatureCatalog.EnsureIndex();
				Check("warm-reopen-no-rebuild",
					CreatureCatalog.IndexRevision == revision
					&& CreatureCatalog.Count == rows);
				// Hidden entities stay uninspectable (#99).
				Check("inspect-ignores-hidden",
					!InspectPreview.IsInspectable(true, true, 0, true)
					&& !InspectPreview.IsInspectable(false, false, 0, true)
					&& !InspectPreview.IsInspectable(true, false, 255, true)
					&& InspectPreview.IsInspectable(true, false, 0, true));
			}
			catch (Exception e)
			{
				fail++;
				Log("CATALOGSTARTFIXTURE EXCEPTION: " + e);
			}
			Log($"CATALOGSTARTFIXTURE DONE pass={pass} fail={fail}");
		}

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

				// Within one layer: group beats all, type beats
				// group (#73 precedence, same-layer half).
				AiPolicy.Server.All = HostileSetting.Instinct;
				AiPolicy.Server.Groups[(int)AiGroup.Humanoid] =
					HostileSetting.Cunning;
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Dumb, false, HostileSetting.Inherit);
				Check("group-over-all-same-layer",
					p.Tier == Intelligence.Cunning &&
					p.SourceKind == PolicySourceKind.Group);
				AiPolicy.Server.Compile(100, new[] { 42 },
					new[] { HostileSetting.Tactician });
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Dumb, false, HostileSetting.Inherit);
				Check("type-over-group-same-layer",
					p.Tier == Intelligence.Tactician &&
					p.SourceKind == PolicySourceKind.Type);
				AiPolicy.Server.Compile(100, null, null);
				AiPolicy.Server.Groups[(int)AiGroup.Humanoid] =
					HostileSetting.Inherit;
				AiPolicy.Server.All = HostileSetting.Tactician;

				// Passive safety exclusion beats a Tactician rule.
				var passive = Fighter();
				passive.Attack = AttackStyle.Passive;
				p = AiPolicy.Resolve(42, 0, passive,
					Intelligence.Cunning, true, HostileSetting.Inherit);
				Check("passive-beats-rule", p.Released &&
					p.Clamp == PolicyClamp.Passive);

				// Segments and event enemies are protected: a
				// deliberate Tactician rule (and the leader floor)
				// never promotes them above native, though the
				// AmbientOnly cap alone would allow Instinct.
				var segment = Fighter();
				segment.Handling = Handling.AmbientOnly;
				segment.IsSegment = true;
				p = AiPolicy.Resolve(42, 0, segment,
					Intelligence.Dumb, true, HostileSetting.Inherit);
				Check("segment-no-promotion",
					p.Tier == Intelligence.Dumb && !p.Released &&
					p.Clamp == PolicyClamp.Protected);
				var eventEnemy = Fighter();
				eventEnemy.IsEventEnemy = true;
				p = AiPolicy.Resolve(42, 0, eventEnemy,
					Intelligence.Instinct, true, HostileSetting.Inherit);
				Check("event-no-promotion",
					p.Tier == Intelligence.Instinct &&
					p.Clamp == PolicyClamp.Protected);

				// Protection blocks promotion only: an explicit
				// demotion of a protected instance still applies.
				AiPolicy.Server.All = HostileSetting.Instinct;
				p = AiPolicy.Resolve(42, 0, segment,
					Intelligence.Cunning, false, HostileSetting.Inherit);
				Check("segment-demotion-allowed",
					p.Tier == Intelligence.Instinct &&
					p.Clamp == PolicyClamp.None);
				AiPolicy.Server.All = HostileSetting.Inherit;

				// A Vanilla player cap releases outright.
				p = AiPolicy.Resolve(42, 0, Fighter(),
					Intelligence.Cunning, false, HostileSetting.Vanilla);
				Check("player-cap-vanilla-releases", p.Released &&
					p.Tier == Intelligence.Dumb &&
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
			RunCompatibilityReasonFixtures();
			RunModCallFixtures();
			RunSettingsFixtures();
		}

		// #172 fixtures: the displayed compatibility reason
		// must match the runtime decision (AiPolicy.Resolve)
		// for an unregistered flyer, exempt boss, segmented
		// actor, registered humanoid, user release (player
		// Vanilla) and author opt-out. Pure traits/policy
		// only: no NPC, no SetDefaults probing, no list work.
		private static void RunCompatibilityReasonFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"COMPATREASONFIXTURE PASS {name}"); }
				else { fail++; Log($"COMPATREASONFIXTURE FAIL {name}"); }
			}
			CompatibilityReasonView View(EnemyTraits t,
				Intelligence native, bool live = false)
			{
				EffectivePolicy policy = AiPolicy.Resolve(42, 0, t,
					native, false, HostileSetting.Inherit);
				CompatibilityReasonView v =
					CompatibilityReason.Describe(t, policy, live);
				// Displayed effective handling agrees with the
				// runtime decision, and never offers a way past
				// the restriction.
				Check("agrees-" + v.Kind,
					(policy.Released ==
						v.EffectiveLabel.Contains("hands off")) &&
					!v.Line.Contains("force"));
				return v;
			}
			try
			{
				AiPolicy.Server.Clear(); AiPolicy.World.Clear();
				AiPolicy.Session.Clear();

				var flyer = new EnemyTraits
				{
					Movement = MovementFamily.Fly,
					Attack = AttackStyle.Contact,
					Handling = Handling.AmbientOnly,
					IsModded = true, IsRegistered = false,
					SourceMod = "OtherMod", LifeMax = 100,
					Damage = 10
				};
				var v = View(flyer, Intelligence.Instinct);
				Check("unregistered-flyer-ambient",
					v.Kind == CompatibilityReasonKind.AmbientOnly &&
					v.SourceLabel == "OtherMod" &&
					v.TraitsLabel == "inferred traits" &&
					v.Line.Contains("Type preview") &&
					v.RestrictionLabel.Contains("unregistered"));

				var boss = flyer; boss.IsBoss = true;
				boss.Handling = Handling.Exempt;
				v = View(boss, Intelligence.Dumb, live: true);
				Check("exempt-boss-safety",
					v.Kind == CompatibilityReasonKind.RuntimeSafety &&
					v.LiveInstance &&
					v.Line.Contains("live instance") &&
					v.RestrictionLabel.Contains("boss"));

				// Segmented actor under a Tactician rule: the
				// protected clamp is the winning restriction.
				AiPolicy.Server.All = HostileSetting.Tactician;
				var segment = flyer; segment.IsSegment = true;
				segment.Movement = MovementFamily.Burrow;
				v = View(segment, Intelligence.Dumb);
				Check("segmented-safety",
					v.Kind == CompatibilityReasonKind.RuntimeSafety &&
					v.RestrictionLabel.Contains("segmented"));
				AiPolicy.Server.All = HostileSetting.Inherit;

				var humanoid = new EnemyTraits
				{
					Movement = MovementFamily.Ground,
					Attack = AttackStyle.Contact,
					Handling = Handling.MayFlee, Humanoid = true,
					IsModded = true, IsRegistered = true,
					SourceMod = "OtherMod", LifeMax = 200,
					Damage = 20
				};
				v = View(humanoid, Intelligence.Cunning);
				Check("registered-humanoid-native",
					v.Kind ==
						CompatibilityReasonKind.NativeBehavior &&
					v.TraitsLabel == "registered traits" &&
					v.EffectiveLabel.Contains("MayFlee"));

				// User release: player Vanilla type rule.
				AiPolicy.World.Compile(100, new[] { 42 },
					new[] { HostileSetting.Vanilla });
				v = View(humanoid, Intelligence.Cunning);
				Check("user-release-player-vanilla",
					v.Kind == CompatibilityReasonKind.PlayerVanilla &&
					v.RestrictionLabel.Contains("Vanilla"));
				AiPolicy.World.Compile(100, null, null);

				// Author opt-out wins even over a Vanilla rule
				// and is named as the author's, not the player's.
				AiPolicy.World.Compile(100, new[] { 42 },
					new[] { HostileSetting.Vanilla });
				var optedOut = humanoid;
				optedOut.IsOptedOut = true;
				optedOut.Handling = Handling.Exempt;
				v = View(optedOut, Intelligence.Dumb);
				Check("author-optout-wins",
					v.Kind == CompatibilityReasonKind.AuthorOptOut &&
					v.RestrictionLabel.Contains("author opt-out"));
				AiPolicy.World.Compile(100, null, null);
			}
			catch (Exception e)
			{
				fail++;
				Log("COMPATREASONFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				AiPolicy.Server.Clear(); AiPolicy.World.Clear();
				AiPolicy.Session.Clear();
				AiPolicy.BumpRevision();
			}
			Log($"COMPATREASONFIXTURE DONE pass={pass} fail={fail}");
		}

		// #173 fixtures: the docs/mod-call.md example run against the
		// real MoonlitNeighbors.Call entry point. Fake type ids far
		// beyond any loaded NPC type, so no real registration is
		// touched and no global ResetContent() is needed (that would
		// wipe other mods' registrations for the session); the fake
		// registrations left behind match no live NPC type. Absent /
		// wrong-version are caller-side guards in the example, so
		// they are exercised as the same predicates the snippet
		// uses; reload is re-running the snippet's calls, which
		// must be idempotent. A full unload/reload cycle and
		// building the snippet in an isolated fixture mod still
		// need a tModLoader rig.
		private static void RunModCallFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"MODCALLFIXTURE PASS {name}"); }
				else { fail++; Log($"MODCALLFIXTURE FAIL {name}"); }
			}
			const int Skirmisher = 910173;
			const int Construct = 910174;
			const int OptOutFirst = 910175;
			const int Beast = 910176;
			const int Rejected = 910177;
			NPC Instance(int type) => new NPC
			{
				type = type, realLife = -1, aiStyle = 3,
				width = 18, height = 40, lifeMax = 120, damage = 24
			};
			try
			{
				var moonlit = ModContent.GetInstance<
					global::MoonlitNeighbors.MoonlitNeighbors>();

				// Optional discovery: absent dependency is a clean
				// no-op for the example, present one is found.
				Check("absent-dependency-guard",
					!ModLoader.TryGetMod("MoonlitNeighborsAbsentFixture",
						out _));
				Check("present-dependency-found",
					ModLoader.TryGetMod("MoonlitNeighbors", out var found)
					&& found == moonlit);

				// Version check before registration verbs; a
				// mismatched expectation must skip registration.
				object version = moonlit.Call("Version");
				Check("version-is-1", version is string v && v == "1");
				bool wrongVersionSkips =
					!(version is string wv && wv == "999");
				Check("wrong-version-guard",
					wrongVersionSkips
					&& !TraitClassifier.Classify(Instance(Rejected))
						.IsRegistered);

				// The exact registration sequence from the docs
				// example, with fake ids standing in for the
				// example mod's NPC types.
				object reg = moonlit.Call("RegisterEnemy", Skirmisher,
					"Ground", "Ranged", "MayFlee", true);
				object faction = moonlit.Call("RegisterFaction",
					Skirmisher, "Jungle");
				object regConstruct = moonlit.Call("RegisterEnemy",
					Construct, "Ground", "Contact", "Steerable", false);
				object optOut = moonlit.Call("OptOut", Construct);
				Check("example-calls-return-true",
					reg is true && faction is true
					&& regConstruct is true && optOut is true);
				var traits = TraitClassifier.Classify(Instance(Skirmisher));
				Check("registered-humanoid-mayflee",
					traits.IsRegistered && traits.Humanoid
					&& traits.Movement == MovementFamily.Ground
					&& traits.Attack == AttackStyle.Ranged
					&& traits.Handling == Handling.MayFlee
					&& !traits.NeverFlees);
				Check("registered-faction",
					moonlit.Call("GetFaction", Skirmisher) is string f
					&& f == "Jungle");
				Check("optout-after-register-exempt",
					TraitClassifier.Classify(Instance(Construct))
						.Handling == Handling.Exempt);

				// OptOut also wins when it arrives first (#171).
				Check("optout-before-register-wins",
					moonlit.Call("OptOut", OptOutFirst) is true
					&& moonlit.Call("RegisterEnemy", OptOutFirst,
						"Ground", "Ranged", "MayFlee", true) is true
					&& TraitClassifier.Classify(Instance(OptOutFirst))
						.Handling == Handling.Exempt);

				// Non-humanoid MayFlee is accepted but downgraded.
				Check("nonhumanoid-mayflee-downgraded",
					moonlit.Call("RegisterEnemy", Beast,
						"Ground", "Contact", "MayFlee", false) is true
					&& TraitClassifier.Classify(Instance(Beast))
						.Handling == Handling.Steerable);

				// Instance restrictions still win over registration,
				// without poisoning the cached type traits.
				var boss = Instance(Skirmisher); boss.boss = true;
				Check("boss-instance-exempt",
					TraitClassifier.Classify(boss).Handling
						== Handling.Exempt
					&& TraitClassifier.Classify(Instance(Skirmisher))
						.Handling == Handling.MayFlee);
				var segment = Instance(Skirmisher); segment.aiStyle = 6;
				Check("segment-instance-ambient",
					TraitClassifier.Classify(segment).Handling
						== Handling.AmbientOnly
					&& TraitClassifier.Classify(Instance(Skirmisher))
						.Handling == Handling.MayFlee);

				// Rejected registrations: bad enum, missing args,
				// unknown verb, empty/non-string verb. None throw,
				// none register.
				Check("rejected-registrations",
					moonlit.Call("RegisterEnemy", Rejected,
						"Ground", "Ranged", "SometimesFlees", true)
						is false
					&& moonlit.Call("RegisterEnemy", Rejected,
						"Ground") is false
					&& moonlit.Call("RegisterFaction", Rejected,
						"Atlantis") is false
					&& moonlit.Call("NoSuchVerb", Rejected) == null
					&& moonlit.Call() == null
					&& moonlit.Call(173) == null
					&& !TraitClassifier.Classify(Instance(Rejected))
						.IsRegistered);
				Check("unregistered-faction-wilds",
					moonlit.Call("GetFaction", Rejected) is string uf
					&& uf == "Wilds");

				// Verbs and enum strings are case-insensitive.
				Check("case-insensitive-verbs",
					moonlit.Call("registerenemy", Beast,
						"ground", "contact", "steerable", false) is true);

				// Reload: re-running the example's calls (as
				// PostSetupContent does after a reload) is
				// idempotent and restores the same classification.
				Check("reload-reregister-idempotent",
					moonlit.Call("Version") is string rv && rv == "1"
					&& moonlit.Call("RegisterEnemy", Skirmisher,
						"Ground", "Ranged", "MayFlee", true) is true
					&& moonlit.Call("RegisterFaction", Skirmisher,
						"Jungle") is true
					&& moonlit.Call("OptOut", Construct) is true
					&& TraitClassifier.Classify(Instance(Skirmisher))
						.Handling == Handling.MayFlee
					&& TraitClassifier.Classify(Instance(Construct))
						.Handling == Handling.Exempt);
			}
			catch (Exception e)
			{
				fail++;
				Log("MODCALLFIXTURE EXCEPTION: " + e);
			}
			Log($"MODCALLFIXTURE DONE pass={pass} fail={fail}");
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

				// Negative vanilla ids in the native config
				// compile (#74): GreenSlime is -3, loaded content,
				// not an unloaded orphan. The old Type < 0 gate
				// silently dropped every slime-variant rule.
				var config =
					ModContent.GetInstance<MoonlitNeighborsServerConfig>();
				var savedTypeRules = config.TypeRules;
				config.TypeRules =
					new System.Collections.Generic.List<AiTypeRule>
				{
					new AiTypeRule
					{
						Npc = new Terraria.ModLoader.Config.NPCDefinition(slime),
						Setting = HostileSetting.Vanilla
					}
				};
				AiSettingsSystem.RefreshServer();
				Check("server-negative-type-compiles",
					AiPolicy.Server.ForType(slime) == HostileSetting.Vanilla);
				config.TypeRules = savedTypeRules;
				AiSettingsSystem.RefreshServer();
				Check("server-negative-type-restored",
					AiPolicy.Server.ForType(slime) != HostileSetting.Vanilla ||
					(savedTypeRules != null && savedTypeRules.Exists(r => r != null && r.Npc != null &&
						!r.Npc.IsUnloaded && r.Npc.Type == slime &&
						r.Setting == HostileSetting.Vanilla)));

				Affinities.CompileOverrides(new[] {
					new AffinityTypeRule {
						Npc = new Terraria.ModLoader.Config.NPCDefinition(slime),
						OverrideLight = true, Light = 0.5f
					}
				});
				Check("affinity-negative-type-compiles",
					Affinities.HasOverride(slime));
				Affinities.RefreshOverrides();

				// Duplicate stored rules validate to one, last
				// wins; unknown enums and oversize identities
				// drop (#74). Numeric duplicates follow suit.
				var dup = new Terraria.ModLoader.IO.TagCompound();
				dup["aiVersion"] = AiSettingsSystem.WorldDataVersion;
				dup["aiRules"] =
					new System.Collections.Generic.List<
						Terraria.ModLoader.IO.TagCompound>
				{
					new Terraria.ModLoader.IO.TagCompound {
						["mod"] = "", ["name"] = name,
						["setting"] = (int)HostileSetting.Instinct },
					new Terraria.ModLoader.IO.TagCompound {
						["mod"] = "", ["name"] = name,
						["setting"] = (int)HostileSetting.Vanilla },
					new Terraria.ModLoader.IO.TagCompound {
						["mod"] = "", ["name"] = "Zombie",
						["setting"] = 99 },
					new Terraria.ModLoader.IO.TagCompound {
						["mod"] = "", ["name"] = new string('x', 300),
						["setting"] = (int)HostileSetting.Vanilla }
				};
				dup["aiNumericRules"] =
					new System.Collections.Generic.List<
						Terraria.ModLoader.IO.TagCompound>
				{
					new Terraria.ModLoader.IO.TagCompound {
						["mod"] = "", ["name"] = name,
						["HungerRatePer60Ticks"] = 2f },
					new Terraria.ModLoader.IO.TagCompound {
						["mod"] = "", ["name"] = name,
						["HungerRatePer60Ticks"] = 3f }
				};
				ModContent.GetInstance<AiSettingsSystem>()
					.LoadWorldData(dup);
				Check("load-duplicates-last-wins",
					AiSettingsSystem.WorldRuleCount == 1 &&
					AiSettingsSystem.WorldTypeRule(slime) ==
						HostileSetting.Vanilla);
				Check("load-numeric-duplicates-last-wins",
					AiSettingsSystem.TryResolveNumericValue(slime,
						NumericAiField.HungerRatePer60Ticks,
						out var numeric) &&
					numeric.Source == NumericAiSource.World &&
					numeric.Value == 3f);

				// World unload is a clean reset: stored deltas,
				// compiled tables and revision all move (#74).
				int revisionBeforeUnload = AiPolicy.Revision;
				ModContent.GetInstance<AiSettingsSystem>()
					.OnWorldUnload();
				Check("unload-clears-world-layer",
					AiSettingsSystem.WorldRuleCount == 0 &&
					AiPolicy.World.ForType(slime) ==
						HostileSetting.Inherit &&
					AiPolicy.Revision > revisionBeforeUnload);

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

				// Coalesced delta (#77): one packet carrying a
				// whole accepted action lands once, bumps the
				// local revision once, and a duplicate or stale
				// copy of it lands zero times.
				int guide = Terraria.ID.NPCID.Guide;
				int deltaRevision = Math.Max(
					AiMutationSystem.AuthoritativeRevision,
					AiMutationSystem.DeltaRevision) + 100;
				var delta = new[]
				{
					new AiChangeRequest
					{
						Type = slime, Kind = AiRuleKind.Hostile,
						Scope = AiScope.Session,
						Setting = (int)HostileSetting.Cunning
					},
					new AiChangeRequest
					{
						Type = guide, Kind = AiRuleKind.Town,
						Scope = AiScope.Session,
						Setting = (int)TownSetting.ShelterOnly
					}
				};
				int localBeforeDelta = AiPolicy.Revision;
				Check("delta-batch-one-revision",
					AiMutationSystem.TryApplyDeltaForTest(delta, deltaRevision) &&
					AiPolicy.Revision == localBeforeDelta + 1 &&
					AiPolicy.Session.ForType(slime) == HostileSetting.Cunning &&
					FriendlyPolicy.TownTypeRule(2, guide) ==
						TownSetting.ShelterOnly &&
					AiMutationSystem.DeltaRevision == deltaRevision &&
					AiMutationSystem.AuthoritativeRevision >= deltaRevision);
				Check("delta-duplicate-rejected",
					!AiMutationSystem.TryApplyDeltaForTest(delta, deltaRevision) &&
					AiPolicy.Revision == localBeforeDelta + 1);
				Check("delta-stale-rejected",
					!AiMutationSystem.TryApplyDeltaForTest(delta, deltaRevision - 1) &&
					AiPolicy.Revision == localBeforeDelta + 1);
				// One invalid member rejects the batch whole:
				// the valid first change must not half-land.
				var badDelta = new[]
				{
					new AiChangeRequest
					{
						Type = slime, Kind = AiRuleKind.Hostile,
						Scope = AiScope.Session,
						Setting = (int)HostileSetting.Tactician
					},
					new AiChangeRequest
					{
						Type = guide, Kind = AiRuleKind.Town,
						Scope = AiScope.Session, Setting = 99
					}
				};
				Check("delta-invalid-member-atomic",
					!AiMutationSystem.TryApplyDeltaForTest(
						badDelta, deltaRevision + 1) &&
					AiPolicy.Session.ForType(slime) == HostileSetting.Cunning);
				var oversize = new AiChangeRequest[65];
				for (int i = 0; i < oversize.Length; i++)
					oversize[i] = delta[0];
				Check("delta-oversize-rejected",
					!AiMutationSystem.TryApplyDeltaForTest(
						oversize, deltaRevision + 2));

				// Ack carries the current value + authoritative
				// revision (#77), through the real ack reader.
				// HandlePacket gates OpAck to multiplayer
				// clients (#97), so the rig uses the reader
				// seam; a forged ack through the dispatcher is
				// ignored on this dedicated server.
				// Malformed acks are ignored whole.
				int ackSerialBefore = AiMutationSystem.AckSerial;
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					bw.Write((byte)MutationResult.StaleRevision);
					bw.Write(deltaRevision + 50);
					bw.Write((byte)HostileSetting.Cunning);
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					AiMutationSystem.TryReadAckForTest(br);
				}
				Check("ack-current-value",
					AiMutationSystem.AckSerial == ackSerialBefore + 1 &&
					AiMutationSystem.LastAckResult ==
						MutationResult.StaleRevision &&
					AiMutationSystem.LastAckCurrentSetting ==
						(int)HostileSetting.Cunning &&
					AiMutationSystem.AuthoritativeRevision ==
						deltaRevision + 50);
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					bw.Write((byte)99); // undefined result
					bw.Write(deltaRevision + 60);
					bw.Write((byte)0);
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					AiMutationSystem.TryReadAckForTest(br);
				}
				Check("ack-malformed-ignored",
					AiMutationSystem.AckSerial == ackSerialBefore + 1 &&
					AiMutationSystem.AuthoritativeRevision ==
						deltaRevision + 50);
				// Out-of-range current setting / negative
				// revision acks are malformed too (#97).
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					bw.Write((byte)MutationResult.Applied);
					bw.Write(deltaRevision + 70);
					bw.Write((byte)99); // no such setting
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					AiMutationSystem.TryReadAckForTest(br);
				}
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					bw.Write((byte)MutationResult.Applied);
					bw.Write(-1); // negative revision
					bw.Write((byte)0);
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					AiMutationSystem.TryReadAckForTest(br);
				}
				Check("ack-out-of-range-ignored",
					AiMutationSystem.AckSerial == ackSerialBefore + 1 &&
					AiMutationSystem.AuthoritativeRevision ==
						deltaRevision + 50);
				// A client-forged OpAck through the dispatcher
				// is ignored off-client (#97): this rig is a
				// dedicated server, never an ack recipient.
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					bw.Write((byte)10); // OpAck
					bw.Write((byte)MutationResult.Applied);
					bw.Write(deltaRevision + 80);
					bw.Write((byte)0);
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					AiMutationSystem.HandlePacket(br, 3);
				}
				Check("ack-forged-ignored-off-client",
					AiMutationSystem.AckSerial == ackSerialBefore + 1 &&
					AiMutationSystem.AuthoritativeRevision ==
						deltaRevision + 50);
				// Dedicated server is never a local authority
				// and a sent edit is denied, not silently
				// dropped (#97 host-and-play counterpart).
				Check("dedicated-not-local-authority",
					!AiMutationSystem.LocalAuthority &&
					AiMutationSystem.SendUndo() ==
						MutationResult.Denied);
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

				// Source-mod filter (#78): same display name in
				// vanilla and two mods stays distinguishable;
				// an unloaded mod matches nothing. Token-AND
				// search is order-free across display/internal/
				// mod, and diacritics fold for localized names.
				CatalogEntry Row(int type, string display,
					string internalName, string mod,
					CreatureCategory category) => new CatalogEntry
				{
					Type = type,
					DisplayName = display,
					InternalName = internalName,
					ModName = mod,
					SearchText = CreatureCatalog.Normalize(
						display + " " + internalName + " " + mod),
					Category = category
				};
				var sameName = new[]
				{
					Row(1, "Cave Bat", "CaveBat", "",
						CreatureCategory.Hostile),
					Row(2, "Cave Bat", "CaveBat", "modA",
						CreatureCategory.Hostile),
					Row(3, "Cave Bat", "CaveBat", "modB",
						CreatureCategory.Hostile),
					Row(4, "Guide", "Guide", "",
						CreatureCategory.Town),
					Row(5, "Caf\u00e9 \u00dcberbat", "CafeBat", "modA",
						CreatureCategory.Critter)
				};
				var hits = new System.Collections.Generic.List<int>();
				CreatureCatalog.FilterEntries(sameName, "cave bat",
					CreatureCategory.None, null, hits);
				Check("modfilter-all-sources", hits.Count == 3);
				CreatureCatalog.FilterEntries(sameName, "cave bat",
					CreatureCategory.None, "", hits);
				Check("modfilter-vanilla-only",
					hits.Count == 1 && hits[0] == 0);
				CreatureCatalog.FilterEntries(sameName, "cave bat",
					CreatureCategory.None, "modB", hits);
				Check("modfilter-one-mod",
					hits.Count == 1 && hits[0] == 2);
				CreatureCatalog.FilterEntries(sameName, "cave bat",
					CreatureCategory.None, "MODA", hits);
				Check("modfilter-case-insensitive",
					hits.Count == 1 && hits[0] == 1);
				CreatureCatalog.FilterEntries(sameName, "",
					CreatureCategory.None, "gone-mod", hits);
				Check("modfilter-unavailable-mod", hits.Count == 0);
				CreatureCatalog.FilterEntries(sameName, "",
					CreatureCategory.Town, "", hits);
				Check("modfilter-with-category",
					hits.Count == 1 && hits[0] == 3);
				string[] distinct =
					CreatureCatalog.DistinctMods(sameName);
				Check("modfilter-distinct-sorted",
					distinct.Length == 3 && distinct[0] == "" &&
					distinct[1] == "modA" && distinct[2] == "modB");
				CreatureCatalog.FilterEntries(sameName, "modA bat",
					CreatureCategory.None, null, hits);
				Check("search-tokens-any-order", hits.Count == 2);
				CreatureCatalog.FilterEntries(sameName, "bat guide",
					CreatureCategory.None, null, hits);
				Check("search-tokens-all-required", hits.Count == 0);
				CreatureCatalog.FilterEntries(sameName, "cafe uber",
					CreatureCategory.None, null, hits);
				Check("search-diacritics-folded",
					hits.Count == 1 && hits[0] == 4);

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

				// Inspect preview (#79): scope blast radius,
				// old -> new at that scope (pinning an
				// inherited value is a change), reset wording,
				// guest permission, pending role cleanup, ack
				// verdicts, and the hidden-NPC inspect guard.
				Check("inspect-scope-session",
					InspectPreview.ScopeLabel(AiScope.Session)
						.Contains("this visit only"));
				Check("inspect-scope-world",
					InspectPreview.ScopeLabel(AiScope.World)
						.Contains("saved with the world"));
				Check("inspect-change-old-new",
					InspectPreview.ChangeLine(AiRuleKind.Hostile,
						AiScope.Session, (int)HostileSetting.Inherit,
						(int)HostileSetting.Vanilla) ==
					"Session change: Inherit -> Vanilla.");
				Check("inspect-change-noop",
					InspectPreview.ChangeLine(AiRuleKind.Hostile,
						AiScope.World, (int)HostileSetting.Vanilla,
						(int)HostileSetting.Vanilla)
						.Contains("No World change"));
				Check("inspect-change-reset",
					InspectPreview.ChangeLine(AiRuleKind.Town,
						AiScope.Session, (int)TownSetting.ShelterOnly,
						(int)TownSetting.Inherit)
						.Contains("reset to inherited"));
				Check("inspect-permission-guest",
					InspectPreview.PermissionLine(false)
						.Contains("Read-only guest"));
				Check("inspect-permission-single",
					InspectPreview.PermissionLine(true)
						.Contains("You can edit"));
				Check("inspect-role-cleanup-pending",
					InspectPreview.RoleCleanupLine(AiRuleKind.Hostile,
						(int)HostileSetting.Vanilla, false)
						.Contains("ends live raid/probe roles"));
				Check("inspect-role-cleanup-none",
					InspectPreview.RoleCleanupLine(AiRuleKind.Hostile,
						(int)HostileSetting.Cunning, false) == "" &&
					InspectPreview.RoleCleanupLine(AiRuleKind.Town,
						(int)TownSetting.Vanilla, false) == "");
				Check("inspect-ack-applied",
					InspectPreview.AckLine("Undo",
						MutationResult.Applied)
						.Contains("acknowledged: applied"));
				Check("inspect-ack-stale",
					InspectPreview.AckLine("Apply",
						MutationResult.StaleRevision)
						.Contains("settings changed first"));
				Check("inspect-ack-denied",
					InspectPreview.AckLine("Apply",
						MutationResult.Denied)
						.Contains("only the host"));
				Check("inspect-visible-only",
					InspectPreview.IsInspectable(true, false, 0, true) &&
					!InspectPreview.IsInspectable(true, true, 0, true) &&
					!InspectPreview.IsInspectable(true, false, 255, true) &&
					!InspectPreview.IsInspectable(false, false, 0, true) &&
					!InspectPreview.IsInspectable(true, false, 0, false));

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

				// #103: copying an inherited creature is an
				// empty copy, never a paste of Inherit that
				// silently clears the destination override.
				int skeleton = Terraria.ID.NPCID.Skeleton;
				Check("copy-empty-disabled",
					!CatalogClipboard.CopyFrom(skeleton,
						CreatureCategory.Hostile) &&
					!CatalogClipboard.Copied.Has &&
					CatalogClipboard.BuildPaste(
						new[] { eye },
						new[] { CreatureCategory.Hostile },
						AiScope.Session, AiPolicy.Revision,
						skipped) == null &&
					AiPolicy.Session.ForType(bat)
						== HostileSetting.Vanilla);
				// Explicit fields only: a mixed-role copy with
				// only a Hostile rule sends nothing to a Town
				// target (no Inherit write for the Town kind).
				CatalogClipboard.CopyFrom(bat,
					CreatureCategory.Hostile | CreatureCategory.Town);
				Check("paste-explicit-fields-only",
					CatalogClipboard.Copied.Has &&
					CatalogClipboard.BuildPaste(
						new[] { guide },
						new[] { CreatureCategory.Town },
						AiScope.Session, AiPolicy.Revision,
						skipped) == null);
				// The copy names its source layer.
				CatalogClipboard.CopyFrom(bat, CreatureCategory.Hostile);
				Check("copy-names-source-layer",
					CatalogClipboard.DescribeCopy("Cave Bat")
						.Contains("Cave Bat: Hostile Vanilla (Session layer)"));
				// Closing cancels a preview (#103): a staged
				// pending paste does not survive Cancel, so
				// the first Paste after reopening previews
				// again instead of applying stale confirmation.
				var pasteState = new CatalogUIState();
				var pendingField = typeof(CatalogUIState).GetField(
					"pendingPaste",
					System.Reflection.BindingFlags.NonPublic
					| System.Reflection.BindingFlags.Instance);
				pendingField.SetValue(pasteState,
					new AiChangeRequest[1]);
				pasteState.CancelPendingPaste();
				Check("paste-preview-cancelled-on-close",
					pendingField.GetValue(pasteState) == null);

				// Bounded explicit selection (#80): marks are
				// per type id (modded duplicate names stay
				// distinct), toggle off, cap at MaxTargets, and
				// search/filter work never touches them.
				int harpy = Terraria.ID.NPCID.Harpy;
				int boss = Terraria.ID.NPCID.EyeofCthulhu;
				var selection = new CatalogClipboard.PasteSelection();
				CatalogClipboard.PasteTarget Mark(int type,
					CreatureCategory category, bool excluded = false,
					bool known = true) => new CatalogClipboard.PasteTarget
					{
						Type = type, Category = category,
						Excluded = excluded, Known = known
					};
				Check("mark-adds",
					selection.Toggle(Mark(eye, CreatureCategory.Hostile)) ==
						CatalogClipboard.MarkResult.Marked &&
					selection.Toggle(Mark(harpy, CreatureCategory.Hostile)) ==
						CatalogClipboard.MarkResult.Marked &&
					selection.Count == 2);
				Check("mark-toggle-off",
					selection.Toggle(Mark(eye, CreatureCategory.Hostile)) ==
						CatalogClipboard.MarkResult.Unmarked &&
					!selection.Contains(eye) && selection.Count == 1);
				selection.Toggle(Mark(eye, CreatureCategory.Hostile));
				var capped = new CatalogClipboard.PasteSelection();
				for (int i = 0; i < CatalogClipboard.PasteSelection.MaxTargets; i++)
					capped.Toggle(Mark(20000 + i, CreatureCategory.Hostile));
				Check("mark-bounded",
					capped.Count == CatalogClipboard.PasteSelection.MaxTargets &&
					capped.Toggle(Mark(29999, CreatureCategory.Hostile)) ==
						CatalogClipboard.MarkResult.Full);
				var filterHits = new System.Collections.Generic.List<int>();
				CreatureCatalog.FilterEntries(new[]
				{
					new CatalogEntry
					{
						Type = bat, DisplayName = "Cave Bat",
						InternalName = "CaveBat", ModName = "",
						SearchText = CreatureCatalog.Normalize("Cave Bat CaveBat"),
						Category = CreatureCategory.Hostile
					}
				}, "zzz-no-match", CreatureCategory.None, filterHits);
				Check("mark-survives-filter",
					selection.Count == 2 && selection.Contains(eye) &&
					selection.Contains(harpy));

				// Plan over two vanilla flyers plus every skip
				// class: town NPC (cross-role), immune boss
				// (protected), absent mod content, duplicate.
				var skipped2 = new System.Collections.Generic.List<CatalogClipboard.PasteSkip>();
				var targets = new[]
				{
					Mark(eye, CreatureCategory.Hostile),
					Mark(harpy, CreatureCategory.Hostile),
					Mark(guide, CreatureCategory.Town),
					Mark(boss, CreatureCategory.Hostile, excluded: true),
					Mark(999999, CreatureCategory.Hostile, known: false),
					Mark(eye, CreatureCategory.Hostile)
				};
				var batch2 = CatalogClipboard.BuildPaste(targets,
					AiScope.Session, AiPolicy.Revision, skipped2);
				Check("paste-plan-two-flyers",
					batch2 != null && batch2.Length == 2);
				Check("paste-plan-skips-named",
					skipped2.Count == 4 &&
					skipped2[0].Reason == CatalogClipboard.PasteSkipReason.CrossRole &&
					skipped2[1].Reason == CatalogClipboard.PasteSkipReason.Protected &&
					skipped2[2].Reason == CatalogClipboard.PasteSkipReason.AbsentContent &&
					skipped2[3].Reason == CatalogClipboard.PasteSkipReason.Duplicate);

				// Preview is a cancel-safe read: inherited value
				// shown, no setting or revision change.
				AiPolicy.Session.All = HostileSetting.Instinct;
				int revisionBeforePreview = AiPolicy.Revision;
				var preview = CatalogClipboard.BuildPreview(batch2);
				Check("paste-preview-inherited",
					preview.Length == 2 &&
					preview[0].Current == (int)HostileSetting.Inherit &&
					preview[0].Inherited == (int)HostileSetting.Instinct &&
					CatalogClipboard.FormatPreviewLine(preview[0], "Demon Eye")
						.Contains("inherits Instinct"));
				AiPolicy.Session.All = HostileSetting.Inherit;
				Check("paste-preview-no-change",
					AiPolicy.Revision == revisionBeforePreview &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Inherit &&
					AiPolicy.Session.ForType(harpy) == HostileSetting.Inherit);

				// Concurrent edit makes the previewed batch
				// stale: rejected whole, targets untouched.
				int zombieType = Terraria.ID.NPCID.Zombie;
				Check("paste-concurrent-edit",
					AiMutation.ApplyValidated(new AiChangeRequest
					{
						Type = zombieType, Kind = AiRuleKind.Hostile,
						Scope = AiScope.Session,
						Setting = (int)HostileSetting.Cunning,
						ExpectedRevision = AiPolicy.Revision
					}, 5) == MutationResult.Applied);
				int revisionAfterConcurrent = AiPolicy.Revision;
				Check("paste-stale-rejected",
					AiMutation.ApplyBatchValidated(batch2, 5) ==
						MutationResult.StaleRevision &&
					AiPolicy.Revision == revisionAfterConcurrent &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Inherit &&
					AiPolicy.Session.ForType(harpy) == HostileSetting.Inherit);

				// Fresh batch: exactly one revision on success,
				// one on the atomic undo of the same batch.
				var batch3 = CatalogClipboard.BuildPaste(targets,
					AiScope.Session, AiPolicy.Revision, skipped2);
				int revisionBeforeApply = AiPolicy.Revision;
				Check("paste-batch-one-revision",
					AiMutation.ApplyBatchValidated(batch3, 5) ==
						MutationResult.Applied &&
					AiPolicy.Revision == revisionBeforeApply + 1 &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Vanilla &&
					AiPolicy.Session.ForType(harpy) == HostileSetting.Vanilla);
				Check("paste-batch-undo-one-revision",
					AiMutation.UndoValidated(5) == MutationResult.Applied &&
					AiPolicy.Revision == revisionBeforeApply + 2 &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Inherit &&
					AiPolicy.Session.ForType(harpy) == HostileSetting.Inherit);

				// #103 acceptance: an inherited source pasted
				// onto a customized destination changes
				// nothing (empty copy, no batch, destination
				// override and revision untouched), and a
				// fully unchanged preview is a true no-op
				// confirm (PreviewIsNoOp), so the panel skips
				// the batch apply and creates no undo entry.
				AiSettingsSystem.SetSessionTypeRule(eye, HostileSetting.Vanilla);
				int revisionBeforeNoOp = AiPolicy.Revision;
				Check("paste-inherited-onto-customized",
					!CatalogClipboard.CopyFrom(skeleton,
						CreatureCategory.Hostile) &&
					CatalogClipboard.BuildPaste(
						new[] { eye },
						new[] { CreatureCategory.Hostile },
						AiScope.Session, AiPolicy.Revision,
						skipped) == null &&
					AiPolicy.Session.ForType(eye) == HostileSetting.Vanilla &&
					AiPolicy.Revision == revisionBeforeNoOp);
				CatalogClipboard.CopyFrom(bat, CreatureCategory.Hostile);
				var noopBatch = CatalogClipboard.BuildPaste(
					new[] { eye }, new[] { CreatureCategory.Hostile },
					AiScope.Session, AiPolicy.Revision, skipped);
				Check("paste-unchanged-noop",
					noopBatch != null &&
					CatalogClipboard.PreviewIsNoOp(noopBatch) &&
					AiPolicy.Revision == revisionBeforeNoOp);
				AiSettingsSystem.SetSessionTypeRule(eye, HostileSetting.Cunning);
				Check("paste-changed-destination-not-noop",
					!CatalogClipboard.PreviewIsNoOp(noopBatch));
				AiSettingsSystem.SetSessionTypeRule(eye, HostileSetting.Inherit);

				// Named tweak set (#178): a slow pursuer and a
				// skittish critter saved by stable name, plus a
				// missing-mod entry; round trip, preview with
				// skip reasons, cancel, stale, denied gate,
				// oversized/conflict refusal, apply + exact undo.
				// Zombie still holds the concurrent-edit Cunning
				// session rule, so the preview must flag the
				// overwrite and undo must restore Cunning.
				int bunny = Terraria.ID.NPCID.Bunny;
				var tweakSet = new TweakSet("calm nights");
				Check("tweak-save-explicit",
					tweakSet.AddExplicit(zombieType,
						AiRuleKind.Hostile,
						(int)HostileSetting.Instinct) ==
						TweakSet.AddResult.Added &&
					tweakSet.AddExplicit(bunny,
						AiRuleKind.Critter,
						(int)CritterSetting.WarningsOnly) ==
						TweakSet.AddResult.Added &&
					tweakSet.AddEntry("gone-mod", "Ghost",
						AiRuleKind.Hostile,
						(int)HostileSetting.Vanilla) ==
						TweakSet.AddResult.Added);
				Check("tweak-conflict-refused",
					tweakSet.AddExplicit(zombieType,
						AiRuleKind.Hostile,
						(int)HostileSetting.Vanilla) ==
						TweakSet.AddResult.Conflict &&
					tweakSet.Count == 3);
				string tweakText = tweakSet.Serialize();
				bool tweakLoaded = TweakSet.TryDeserialize(tweakText,
					out TweakSet loaded, out _);
				Check("tweak-stable-names-only",
					tweakText.Contains("Zombie") && tweakText.Contains("Bunny") &&
					tweakLoaded &&
					loaded.Name == "calm nights" &&
					loaded.Count == 3 &&
					loaded.Serialize() == tweakText);
				if (!tweakLoaded) throw new InvalidOperationException("Tweak set fixture failed to deserialize");
				int revisionBeforeTweak = AiPolicy.Revision;
				TweakSet.Plan tweakPlan =
					loaded.BuildPlan(AiPolicy.Revision);
				Check("tweak-plan-session-default",
					tweakPlan.Scope == AiScope.Session &&
					tweakPlan.Batch.Length == 2 &&
					tweakPlan.Batch[0].Type == zombieType &&
					tweakPlan.Batch[1].Type == bunny);
				Check("tweak-plan-missing-mod-skip",
					tweakPlan.Skips.Length == 1 &&
					tweakPlan.Skips[0].Reason ==
						TweakSet.SkipReason.MissingMod &&
					tweakPlan.FormatPreview()
						.Contains("gone-mod/Ghost") &&
					tweakPlan.FormatPreview()
						.Contains("mod not loaded"));
				Check("tweak-preview-before-after",
					tweakPlan.Preview.Length == 2 &&
					tweakPlan.Preview[0].Current ==
						(int)HostileSetting.Cunning &&
					tweakPlan.Preview[0].Setting ==
						(int)HostileSetting.Instinct &&
					tweakPlan.Overwrites == 1 &&
					tweakPlan.FormatPreview()
						.Contains("(Session)"));
				// Cancel: discarding the plan is the whole
				// cancel path; nothing moved.
				Check("tweak-cancel-no-change",
					AiPolicy.Revision == revisionBeforeTweak &&
					AiPolicy.Session.ForType(zombieType) ==
						HostileSetting.Cunning &&
					FriendlyPolicy.CritterTypeRule(2, bunny) ==
						CritterSetting.Inherit);
				// Denied gate: where the sender may not edit,
				// Apply is Denied and writes nothing (on a
				// single-player rig CanEdit is true by design,
				// so the validated form carries the apply).
				Check("tweak-denied-gate",
					AiMutation.CanEdit(5) ||
					(tweakPlan.Apply(5) ==
						MutationResult.Denied &&
					AiPolicy.Revision == revisionBeforeTweak));
				// Oversized stored set: rejected whole.
				var bigText = new System.Text.StringBuilder(
					"moonlit-tweakset/1\tbig");
				for (int i = 0; i <= TweakSet.MaxEntries; i++)
					bigText.Append("\n\tCreature").Append(i)
						.Append("\tHostile\t1");
				Check("tweak-oversized-rejected",
					!TweakSet.TryDeserialize(
						bigText.ToString(), out _, out string bigError) &&
					bigError.StartsWith("oversized"));
				// Stale preview: a concurrent edit rejects the
				// whole batch, targets untouched.
				Check("tweak-concurrent-edit",
					AiMutation.ApplyValidated(new AiChangeRequest
					{
						Type = harpy,
						Kind = AiRuleKind.Hostile,
						Scope = AiScope.Session,
						Setting = (int)HostileSetting.Cunning,
						ExpectedRevision = AiPolicy.Revision
					}, 5) == MutationResult.Applied);
				Check("tweak-stale-rejected",
					tweakPlan.ApplyValidated(5) ==
						MutationResult.StaleRevision &&
					AiPolicy.Session.ForType(zombieType) ==
						HostileSetting.Cunning &&
					FriendlyPolicy.CritterTypeRule(2, bunny) ==
						CritterSetting.Inherit);
				// Fresh plan applies at Session only, one undo
				// restores the exact previous settings.
				TweakSet.Plan freshPlan =
					loaded.BuildPlan(AiPolicy.Revision);
				Check("tweak-apply-session",
					freshPlan.ApplyValidated(5) ==
						MutationResult.Applied &&
					AiPolicy.Session.ForType(zombieType) ==
						HostileSetting.Instinct &&
					FriendlyPolicy.CritterTypeRule(2, bunny) ==
						CritterSetting.WarningsOnly &&
					AiSettingsSystem.WorldTypeRule(zombieType) ==
						HostileSetting.Inherit);
				Check("tweak-undo-exact",
					AiMutation.UndoValidated(5) ==
						MutationResult.Applied &&
					AiPolicy.Session.ForType(zombieType) ==
						HostileSetting.Cunning &&
					FriendlyPolicy.CritterTypeRule(2, bunny) ==
						CritterSetting.Inherit);
				AiSettingsSystem.ClearSession();
				CatalogClipboard.Clear();
			}
			catch (Exception e)
			{
				fail++;
				Log("CATALOGFIXTURE EXCEPTION: " + e);
			}
			Log($"CATALOGFIXTURE DONE pass={pass} fail={fail}");
			RunAffinityFixtures();
			RunQuietGapFixtures();
			RunSnapshotFixtures();
			RunRewardsNarrationFixtures();
			RunPassiveDefenceRewardsFixtures();
			RunCalmRaidFixtures();
			RunWatchExpiryFixtures();
			RunWatchFacingFixtures();
		}

		// #124 fixtures: a per-creature row replaces only its
		// flagged axes, leaves the rest of the faction profile
		// intact, clamps and drops bad values, stays inert when
		// nothing is flagged, and clears cleanly. Live ProfileFor
		// precedence is proven on a spawned zombie so the dumb
		// scale cannot hide the override.
		private static void RunAffinityFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"AFFINITYFIXTURE PASS {name}"); }
				else { fail++; Log($"AFFINITYFIXTURE FAIL {name}"); }
			}
			try
			{
				var baseProfile = new AffinityProfile
				{
					Light = 0.9f, Water = 0.1f, Lava = -0.7f, Honey = 0.2f,
					HomeBlocks = 0.5f, ForeignBlocks = -0.5f
				};
				var applied = Affinities.ApplyOverride(baseProfile,
					new AffinityOverride { Light = -0.8f });
				Check("flagged-axis-replaces", applied.Light == -0.8f);
				Check("unflagged-axis-inherits",
					applied.Water == 0.1f && applied.Lava == -0.7f &&
					applied.Honey == 0.2f && applied.HomeBlocks == 0.5f &&
					applied.ForeignBlocks == -0.5f);

				int zombie = Terraria.ID.NPCID.Zombie;
				Affinities.CompileOverrides(new[] {
					new AffinityTypeRule {
						Npc = new Terraria.ModLoader.Config.NPCDefinition(zombie),
						OverrideLight = true, Light = 5f,
						OverrideWater = true, Water = float.NaN,
					}
				});
				Check("compile-one-row", Affinities.OverrideCount == 1 &&
					Affinities.HasOverride(zombie) &&
					!Affinities.HasOverride(Terraria.ID.NPCID.CaveBat));
				Check("clamp-and-drop-nan",
					Affinities.TryGetOverride(zombie, out var rule) &&
					rule.Light == 1f && rule.Water == null);

				Affinities.CompileOverrides(new[] {
					new AffinityTypeRule {
						Npc = new Terraria.ModLoader.Config.NPCDefinition(zombie),
						Light = -1f
					}
				});
				Check("unflagged-row-inert", Affinities.OverrideCount == 0);

				// Live precedence: zombie form is Wilds (light -0.15),
				// a light override flips the sign before the tier
				// scale, while unflagged lava keeps its faction value.
				Affinities.CompileOverrides(new[] {
					new AffinityTypeRule {
						Npc = new Terraria.ModLoader.Config.NPCDefinition(zombie),
						OverrideLight = true, Light = 1f
					}
				});
				int idx = NPC.NewNPC(new EntitySource_Misc("hystest-affinity"),
					Main.spawnTileX * 16, Main.spawnTileY * 16, zombie);
				Check("live-spawn", idx >= 0 && idx < Main.maxNPCs &&
					Main.npc[idx].active);
				if (idx >= 0 && idx < Main.maxNPCs)
				{
					NPC npc = Main.npc[idx];
					EnemyTraits traits = TraitClassifier.Classify(npc);
					var withRule = Affinities.ProfileFor(npc, traits);
					Affinities.ClearOverrides();
					var without = Affinities.ProfileFor(npc, traits);
					Check("live-override-wins", withRule.Light > 0f &&
						without.Light < 0f);
					Check("live-unflagged-inherits",
						withRule.Water == without.Water &&
						withRule.Lava == without.Lava &&
						withRule.Honey == without.Honey);
					var holder = new Player();
					holder.Center = new Vector2(Main.spawnTileX * 16f, (Main.spawnTileY + 160) * 16f);
					npc.Center = holder.Center + new Vector2(500f, 0f);
					holder.selectedItem = 0;
					holder.inventory[0] = new Item();
					holder.inventory[0].SetDefaults(ItemID.WoodenSword);
					Affinities.ClearLightCache();
					float unlit = Affinities.PerceptionRange(npc, holder, baseProfile);
					holder.inventory[0].SetDefaults(ItemID.Torch);
					float heldTorch = Affinities.PerceptionRange(npc, holder, baseProfile);
					holder.wet = true;
					float submerged = Affinities.PerceptionRange(npc, holder, baseProfile);
					int waterTorch = Array.FindIndex(ItemID.Sets.WaterTorches, value => value);
					holder.inventory[0].SetDefaults(waterTorch);
					float waterproof = Affinities.PerceptionRange(npc, holder, baseProfile);
					Log($"AFFINITYFIXTURE held light ranges unlit={unlit:F0} torch={heldTorch:F0} wet={submerged:F0} waterTorch={waterproof:F0}");
					Check("held-torch-visible-on-server", unlit < 400f && heldTorch > unlit + 250f);
					Check("wet-standard-torch-not-a-beacon", Math.Abs(submerged - unlit) < 1f);
					Check("water-torch-visible", waterTorch > 0 && waterproof > unlit + 250f);
					npc.active = false;
				}
			}
			catch (Exception e)
			{
				fail++;
				Log("AFFINITYFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				Affinities.ClearOverrides();
				Affinities.RefreshOverrides();
			}
			Log($"AFFINITYFIXTURE DONE pass={pass} fail={fail}");
		}


		// #98 fixtures: complete atomic snapshot replacement on
		// the real reader path (TryCollectSnapshot ->
		// TryApplySnapshotForTest -> TryReplaceSnapshot), driven
		// in-process because the rig has no second client.
		private static void RunSnapshotFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"SNAPSHOTFIXTURE PASS {name}"); }
				else { fail++; Log($"SNAPSHOTFIXTURE FAIL {name}"); }
			}
			try
			{
				int slime = Terraria.ID.NPCID.GreenSlime;
				int guide = Terraria.ID.NPCID.Guide;
				int bunny = Terraria.ID.NPCID.Bunny;

				// Late join after many edits: an empty snapshot
				// is a complete replacement - stale local rules
				// are removed, not overlaid.
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();
				AiSettingsSystem.SetWorldTypeRule(slime, HostileSetting.Vanilla);
				AiSettingsSystem.SetSessionTownTypeRule(guide, TownSetting.Vanilla);
				int revisionBeforeEmpty = AiPolicy.Revision;
				Check("empty-replacement",
					AiMutationSystem.TryApplySnapshotForTest(new AiSnapshotData(),
						AiMutationSystem.SnapshotRevision + 100) &&
					AiPolicy.World.ForType(slime) == HostileSetting.Inherit &&
					AiPolicy.Session.ForType(slime) == HostileSetting.Inherit &&
					FriendlyPolicy.TownTypeRule(2, guide) == TownSetting.Inherit &&
					AiSettingsSystem.StoredRuleCount == 0);
				// One swap compiles the layers once: exactly one
				// revision bump per accepted snapshot (#98).
				Check("empty-replacement-one-rebuild",
					AiPolicy.Revision == revisionBeforeEmpty + 1);

				// World-wide Vanilla with one exception: the
				// global default travels explicitly and the
				// single per-type exception survives.
				var global = new AiSnapshotData
				{
					WorldHostileAll = HostileSetting.Vanilla
				};
				global.Rules.Add(new AiChangeRequest
				{
					Type = slime, Kind = AiRuleKind.Hostile,
					Scope = AiScope.World,
					Setting = (int)HostileSetting.Tactician
				});
				Check("global-default-plus-exception",
					AiMutationSystem.TryApplySnapshotForTest(global,
						AiMutationSystem.SnapshotRevision + 1) &&
					AiPolicy.World.All == HostileSetting.Vanilla &&
					AiPolicy.World.ForType(slime) == HostileSetting.Tactician &&
					AiPolicy.TypeSetToVanilla(bunny));

				// Missing content: a rule whose type has no stable
				// identity locally rejects the whole snapshot with
				// no partial update.
				var bad = new AiSnapshotData();
				bad.Rules.Add(new AiChangeRequest
				{
					Type = guide, Kind = AiRuleKind.Town,
					Scope = AiScope.World,
					Setting = (int)TownSetting.Vanilla
				});
				bad.Rules.Add(new AiChangeRequest
				{
					Type = -2000, Kind = AiRuleKind.Hostile,
					Scope = AiScope.World,
					Setting = (int)HostileSetting.Vanilla
				});
				Check("missing-content-rejects-whole",
					!AiMutationSystem.TryApplySnapshotForTest(bad,
						AiMutationSystem.SnapshotRevision + 1) &&
					FriendlyPolicy.TownTypeRule(1, guide) == TownSetting.Inherit &&
					AiPolicy.World.All == HostileSetting.Vanilla);

				// Stale authoritative revision: rejected even
				// though the payload itself is valid.
				Check("stale-revision-rejects",
					!AiMutationSystem.TryApplySnapshotForTest(new AiSnapshotData(),
						AiMutationSystem.SnapshotRevision - 1) &&
					AiPolicy.World.All == HostileSetting.Vanilla);

				// Incomplete input: a truncated packet (simulated
				// by a short reader) applies nothing.
				bool truncatedKeptState;
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					bw.Write((byte)HostileSetting.Inherit);
					bw.Write((byte)TownSetting.Inherit);
					bw.Write((byte)CritterSetting.Inherit);
					bw.Write((byte)HostileSetting.Inherit);
					bw.Write((byte)TownSetting.Inherit);
					bw.Write((byte)CritterSetting.Inherit);
					bw.Write((short)1); // promises one rule...
					bw.Write(42); // ...then the stream ends
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					// Private reader via reflection (same pattern
					// as the scent fixtures): the length gate must
					// reject the truncated packet whole.
					var readSnapshot = typeof(AiMutationSystem).GetMethod(
						"ReadSnapshot",
						System.Reflection.BindingFlags.NonPublic |
						System.Reflection.BindingFlags.Static);
					// Null here must fail the check below, not pass it
					// vacuously: a missing method would otherwise look
					// exactly like a correctly rejected packet.
					if (readSnapshot == null)
						truncatedKeptState = false;
					else
					{
						readSnapshot.Invoke(null, new object[] { br });
						truncatedKeptState =
							AiPolicy.World.All == HostileSetting.Vanilla;
					}
				}
				Check("truncated-keeps-state", truncatedKeptState &&
					AiPolicy.World.All == HostileSetting.Vanilla);

				// Mixed scopes beyond the old 1,536 cap, collected
				// from the stored lists and round-tripped whole
				// via the snapshot seam.
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();
				var big = new AiSnapshotData();
				var validTypes = new System.Collections.Generic.List<int>();
				for (int t = 0; t < NPCLoader.NPCCount; t++)
				{
					if (AiSettingsSystem.TryIdentity(t, out _, out _))
						validTypes.Add(t);
				}
				// 400 rules in each of the six lists (each list
				// under its own 512 cap) = 2,400 mixed-scope rules,
				// well beyond the old 1,536 three-list ceiling.
				var combos = new (AiRuleKind Kind, AiScope Scope, int Setting)[]
				{
					(AiRuleKind.Hostile, AiScope.World, (int)HostileSetting.Vanilla),
					(AiRuleKind.Hostile, AiScope.Session, (int)HostileSetting.Cunning),
					(AiRuleKind.Town, AiScope.World, (int)TownSetting.ShelterOnly),
					(AiRuleKind.Town, AiScope.Session, (int)TownSetting.ShelterOnly),
					(AiRuleKind.Critter, AiScope.World, (int)CritterSetting.WarningsOnly),
					(AiRuleKind.Critter, AiScope.Session, (int)CritterSetting.WarningsOnly)
				};
				foreach (var combo in combos)
				{
					int take = Math.Min(400, validTypes.Count);
					for (int i = 0; i < take; i++)
					{
						big.Rules.Add(new AiChangeRequest
						{
							Type = validTypes[i], Kind = combo.Kind,
							Scope = combo.Scope, Setting = combo.Setting
						});
					}
				}
				var bigWatch = System.Diagnostics.Stopwatch.StartNew();
				bool bigApplied = AiMutationSystem.TryApplySnapshotForTest(big,
					AiMutationSystem.SnapshotRevision + 1);
				bigWatch.Stop();
				Log($"SNAPSHOTFIXTURE big-apply rules={big.Rules.Count} ms={bigWatch.ElapsedMilliseconds} applied={bigApplied}");
				Check("beyond-old-cap-applies", bigApplied &&
					big.Rules.Count > 1536 &&
					AiSettingsSystem.StoredRuleCount == big.Rules.Count);
				bool collected = AiSettingsSystem.TryCollectSnapshot(
					out AiSnapshotData roundTripped);
				Check("beyond-old-cap-collects-whole",
					collected &&
					roundTripped.Rules.Count == big.Rules.Count &&
					roundTripped.UnresolvedRules == 0);

				// Reconnect after undo: a real apply+undo round
				// trip on the sender, then a fresh snapshot still
				// replaces local state whole.
				var edit = new AiChangeRequest
				{
					Type = slime, Kind = AiRuleKind.Hostile,
					Scope = AiScope.Session,
					Setting = (int)HostileSetting.Tactician,
					ExpectedRevision = AiPolicy.Revision
				};
				bool edited = AiMutation.ApplyValidated(edit, 9) ==
					MutationResult.Applied;
				bool undone = AiMutation.UndoValidated(9) ==
					MutationResult.Applied;
				Check("reconnect-after-undo", edited && undone &&
					AiMutationSystem.TryApplySnapshotForTest(new AiSnapshotData(),
						AiMutationSystem.SnapshotRevision + 1) &&
					AiSettingsSystem.StoredRuleCount == 0);

				// Numeric rules travel with the snapshot (#98):
				// world+session values collect whole, an empty
				// snapshot clears stale local numeric state, and
				// re-applying restores value and source layer.
				AiSettingsSystem.SetWorldNumericRule(slime,
					NumericAiField.HungerRatePer60Ticks, 2.5f);
				AiSettingsSystem.SetSessionNumericRule(slime,
					NumericAiField.PursuitTicks, 600f);
				bool numericCollected =
					AiSettingsSystem.TryCollectSnapshot(
						out AiSnapshotData numericSnapshot) &&
					numericSnapshot.NumericRules.Count == 2;
				bool numericCleared =
					AiMutationSystem.TryApplySnapshotForTest(
						new AiSnapshotData(),
						AiMutationSystem.SnapshotRevision + 1) &&
					AiSettingsSystem.TryResolveNumericValue(slime,
						NumericAiField.HungerRatePer60Ticks,
						out ResolvedNumericAiValue clearedHunger) &&
					clearedHunger.Source != NumericAiSource.World &&
					AiSettingsSystem.TryResolveNumericValue(slime,
						NumericAiField.PursuitTicks,
						out ResolvedNumericAiValue clearedPursuit) &&
					clearedPursuit.Source != NumericAiSource.Session;
				Check("numeric-roundtrip", numericCollected &&
					numericCleared &&
					AiMutationSystem.TryApplySnapshotForTest(numericSnapshot,
						AiMutationSystem.SnapshotRevision + 1) &&
					AiSettingsSystem.TryResolveNumericValue(slime,
						NumericAiField.HungerRatePer60Ticks,
						out ResolvedNumericAiValue hunger) &&
					hunger.Value == 2.5f &&
					hunger.Source == NumericAiSource.World &&
					AiSettingsSystem.TryResolveNumericValue(slime,
						NumericAiField.PursuitTicks,
						out ResolvedNumericAiValue pursuit) &&
					pursuit.Value == 600f &&
					pursuit.Source == NumericAiSource.Session);

				// An invalid numeric value rejects the whole
				// snapshot: no categorical rule lands either.
				var badNumeric = new AiSnapshotData();
				badNumeric.Rules.Add(new AiChangeRequest
				{
					Type = guide, Kind = AiRuleKind.Town,
					Scope = AiScope.World,
					Setting = (int)TownSetting.Vanilla
				});
				var badValues = default(NumericAiValues);
				badValues.Set(NumericAiField.HungerRatePer60Ticks,
					new NumericAiValue { IsSet = true, Value = float.NaN });
				badNumeric.NumericRules.Add(new AiSnapshotNumericRule
				{
					Type = slime, Scope = AiScope.World, Values = badValues
				});
				Check("numeric-invalid-rejects-whole",
					!AiMutationSystem.TryApplySnapshotForTest(badNumeric,
						AiMutationSystem.SnapshotRevision + 1) &&
					FriendlyPolicy.TownTypeRule(1, guide) ==
						TownSetting.Inherit &&
					AiSettingsSystem.TryResolveNumericValue(slime,
						NumericAiField.HungerRatePer60Ticks,
						out ResolvedNumericAiValue keptHunger) &&
					keptHunger.Value == 2.5f &&
					keptHunger.Source == NumericAiSource.World);

				// A packet truncated inside the numeric section
				// (or carrying trailing bytes) applies nothing.
				bool truncatedNumericKeptState;
				using (var ms = new System.IO.MemoryStream())
				using (var bw = new System.IO.BinaryWriter(ms))
				{
					for (int i = 0; i < 6; i++)
						bw.Write((byte)0);
					bw.Write((short)0); // no categorical rules
					bw.Write((short)1); // promises one numeric rule...
					bw.Write(slime);
					bw.Write((byte)AiScope.World);
					bw.Write((byte)1); // ...one field, then the stream ends
					bw.Flush();
					ms.Position = 0;
					using var br = new System.IO.BinaryReader(ms);
					var readSnapshot = typeof(AiMutationSystem).GetMethod(
						"ReadSnapshot",
						System.Reflection.BindingFlags.NonPublic |
						System.Reflection.BindingFlags.Static);
					if (readSnapshot == null)
						truncatedNumericKeptState = false;
					else
					{
						readSnapshot.Invoke(null, new object[] { br });
						truncatedNumericKeptState =
							AiSettingsSystem.TryResolveNumericValue(slime,
								NumericAiField.HungerRatePer60Ticks,
								out ResolvedNumericAiValue afterTruncated) &&
							afterTruncated.Value == 2.5f &&
							afterTruncated.Source == NumericAiSource.World;
					}
				}
				Check("numeric-truncated-keeps-state",
					truncatedNumericKeptState);
			}
			catch (Exception e)
			{
				fail++;
				Log("SNAPSHOTFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				ModContent.GetInstance<AiSettingsSystem>().ClearWorld();
				AiSettingsSystem.ClearSession();
				AiSettingsSystem.RefreshServer();
			}
			Log($"SNAPSHOTFIXTURE DONE pass={pass} fail={fail}");
		}

		// Probe/raid reward-and-narration layer fixtures: on =
		// current behaviour (reward passes whole, lines
		// announce), off = layer absent (reward zeroed, no
		// announce), and neither state touches the probe/raid
		// mechanics switches. Live config is restored after.
		private static void RunRewardsNarrationFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"REWARDNARRATIONFIXTURE PASS {name}"); }
				else { fail++; Log($"REWARDNARRATIONFIXTURE FAIL {name}"); }
			}
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			bool priorLayer = config.ProbeRaidRewardsNarrationEnabled;
			bool priorProbes = config.ProbesEnabled;
			bool priorRaids = config.RaidsEnabled;
			try
			{
				var field = typeof(MoonlitNeighborsServerConfig)
					.GetField(nameof(
						MoonlitNeighborsServerConfig.ProbeRaidRewardsNarrationEnabled));
				var defaults = field?.GetCustomAttributes(
					typeof(System.ComponentModel.DefaultValueAttribute),
					false);
				Check("default-on",
					defaults != null && defaults.Length == 1
					&& ((System.ComponentModel.DefaultValueAttribute)
						defaults[0]).Value is true);
				Check("on-reward-whole",
					ProbeRaidLayer.RewardCopper(true, 2700) == 2700);
				Check("on-announces",
					ProbeRaidLayer.ShouldAnnounce(true));
				Check("off-reward-absent",
					ProbeRaidLayer.RewardCopper(false, 2700) == 0);
				Check("off-silent",
					!ProbeRaidLayer.ShouldAnnounce(false));
				config.ProbesEnabled = true;
				config.RaidsEnabled = true;
				config.ProbeRaidRewardsNarrationEnabled = true;
				Check("config-on-layer-on", ProbeRaidLayer.Enabled);
				config.ProbeRaidRewardsNarrationEnabled = false;
				Check("config-off-layer-off", !ProbeRaidLayer.Enabled);
				Check("off-mechanics-untouched",
					config.ProbesEnabled && config.RaidsEnabled);
			}
			catch (Exception e)
			{
				fail++;
				Log("REWARDNARRATIONFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				config.ProbeRaidRewardsNarrationEnabled = priorLayer;
				config.ProbesEnabled = priorProbes;
				config.RaidsEnabled = priorRaids;
			}
			Log($"REWARDNARRATIONFIXTURE DONE pass={pass} fail={fail}");
		}

		// Calm-ends-active-raid fixtures: toggle off = current
		// behaviour (a raid running when Calm lands finishes on
		// its own terms, the gate never fires), toggle on =
		// Calm winds the active raid down, and no other state
		// combination fires it. Live config is restored after.
		private static void RunCalmRaidFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"CALMRAIDFIXTURE PASS {name}"); }
				else { fail++; Log($"CALMRAIDFIXTURE FAIL {name}"); }
			}
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			bool priorToggle = config.CalmEndsActiveRaid;
			try
			{
				var field = typeof(MoonlitNeighborsServerConfig)
					.GetField(nameof(
						MoonlitNeighborsServerConfig.CalmEndsActiveRaid));
				var defaults = field?.GetCustomAttributes(
					typeof(System.ComponentModel.DefaultValueAttribute),
					false);
				Check("default-off",
					defaults != null && defaults.Length == 1
					&& ((System.ComponentModel.DefaultValueAttribute)
						defaults[0]).Value is false);
				// Off: current behaviour whole, even mid-raid.
				Check("off-calm-raid-finishes",
					!RaidSystem.ShouldWindDownOnCalm(
						calm: true, calmEndsActiveRaid: false,
						raidActive: true, forcedRetreat: false));
				// On: Calm winds the active raid down.
				Check("on-calm-winds-down",
					RaidSystem.ShouldWindDownOnCalm(
						calm: true, calmEndsActiveRaid: true,
						raidActive: true, forcedRetreat: false));
				Check("on-not-calm-noop",
					!RaidSystem.ShouldWindDownOnCalm(
						calm: false, calmEndsActiveRaid: true,
						raidActive: true, forcedRetreat: false));
				Check("on-calm-no-raid-noop",
					!RaidSystem.ShouldWindDownOnCalm(
						calm: true, calmEndsActiveRaid: true,
						raidActive: false, forcedRetreat: false));
				Check("on-calm-already-forced-no-retrigger",
					!RaidSystem.ShouldWindDownOnCalm(
						calm: true, calmEndsActiveRaid: true,
						raidActive: true, forcedRetreat: true));
				config.CalmEndsActiveRaid = true;
				Check("config-on-gate-on",
					RaidSystem.ShouldWindDownOnCalm(
						calm: true,
						calmEndsActiveRaid: config.CalmEndsActiveRaid,
						raidActive: true, forcedRetreat: false));
				config.CalmEndsActiveRaid = false;
				Check("config-off-gate-off",
					!RaidSystem.ShouldWindDownOnCalm(
						calm: true,
						calmEndsActiveRaid: config.CalmEndsActiveRaid,
						raidActive: true, forcedRetreat: false));
			}
			catch (Exception e)
			{
				fail++;
				Log("CALMRAIDFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				config.CalmEndsActiveRaid = priorToggle;
			}
			Log($"CALMRAIDFIXTURE DONE pass={pass} fail={fail}");
		}

		// #154 fixtures: each eligibility condition flips just
		// before the final scheduled update; canceled encounters
		// change neither attention nor ArcDeaths, an
		// uninterrupted escape credits exactly once, and an
		// extra update after completion credits nothing more.
		// The ledger here mirrors ReportEscape's two credits
		// (attention +0.8 hardmode, ArcDeaths -0.5 floored -2)
		// so both are checked separately without a live world.

		// #153 fixtures: the noticed-facing gate runs on its own
		// dwell clock, not the perception snapshot age (which a
		// continuously visible player refreshes every think, so
		// the old AgeTicks test could never fire, while a stale
		// snapshot could fire through cover). Each case steps
		// tick by tick at 600 px unless named otherwise and
		// records the exact transition tick. cueObservable is
		// the existing Perception verdict (Perceived/Disabled);
		// wall, darkness and lost track all arrive as false, so
		// the fixture needs no light sampling of its own.
		private static void RunWatchFacingFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"WATCHFACINGFIXTURE PASS {name}"); }
				else { fail++; Log($"WATCHFACINGFIXTURE FAIL {name}"); }
			}
			try
			{
				// Face away through the dwell, then turn at tick
				// 200: exactly one withdrawal, on the turn tick.
				WatchFacing w = WatchFacing.Begin(100);
				int transitions = 0, transitionTick = -1;
				for (int now = 100; now <= 260; now++)
				{
					bool facing = now >= 200;
					if (w.Observe(now, 600f, facing, true))
					{
						transitions++;
						transitionTick = now;
					}
				}
				Check("600px-turn-after-dwell-one-withdrawal",
					transitions == 1);
				Check("600px-transition-tick-is-turn-tick",
					transitionTick == 200);

				// Continuously visible and facing from the start
				// (the case the snapshot-age test could never
				// fire on): withdrawal at begin + dwell, not
				// before, and only once.
				w = WatchFacing.Begin(100);
				transitions = 0; transitionTick = -1;
				for (int now = 100; now <= 260; now++)
					if (w.Observe(now, 600f, true, true))
					{
						transitions++;
						transitionTick = now;
					}
				Check("600px-continuous-facing-one-withdrawal",
					transitions == 1);
				Check("600px-continuous-transition-at-dwell",
					transitionTick == 100 + WatchFacing.DwellTicks);

				// Turn before the dwell and keep facing: the
				// transition is the dwell tick itself.
				w = WatchFacing.Begin(100);
				transitionTick = -1;
				for (int now = 100; now <= 260; now++)
					if (w.Observe(now, 600f, now >= 130, true))
						transitionTick = now;
				Check("600px-early-turn-transition-at-dwell",
					transitionTick == 100 + WatchFacing.DwellTicks);

				// Wall, darkness, lost track: the cue is not
				// observable, so facing (even turning after the
				// dwell) never withdraws. Becoming observable
				// while facing withdraws on that tick.
				foreach (string name in new[]
					{ "wall", "darkness", "lost-track" })
				{
					w = WatchFacing.Begin(100);
					transitions = 0; transitionTick = -1;
					for (int now = 100; now <= 260; now++)
					{
						bool observable = now >= 240;
						if (w.Observe(now, 600f, now >= 200,
							observable))
						{
							transitions++;
							transitionTick = now;
						}
					}
					Check(name + "-no-withdrawal-unobservable",
						transitions == 1 && transitionTick == 240);
				}

				// Under 520 px: the preserved close exit fires
				// immediately, facing or not, observable or not.
				w = WatchFacing.Begin(100);
				Check("under-520-close-exit-immediate",
					w.Observe(100, 519f, false, false));
				Check("under-520-only-once",
					!w.Observe(101, 519f, false, false));

				// Band edges: 520 px is inside the facing band,
				// 700 px and beyond never withdraw on facing.
				w = WatchFacing.Begin(100);
				Check("at-520-facing-withdraws-after-dwell",
					!w.Observe(159, 520f, true, true) &&
					w.Observe(160, 520f, true, true));
				w = WatchFacing.Begin(100);
				transitions = 0;
				for (int now = 100; now <= 400; now++)
					if (w.Observe(now, 700f, true, true))
						transitions++;
				Check("at-700-no-facing-withdrawal",
					transitions == 0);
				w = WatchFacing.Begin(100);
				transitions = 0;
				for (int now = 100; now <= 400; now++)
					if (w.Observe(now, 900f, true, true))
						transitions++;
				Check("over-700-no-facing-withdrawal",
					transitions == 0);

				// Facing away forever at 600 px: no withdrawal.
				w = WatchFacing.Begin(100);
				transitions = 0;
				for (int now = 100; now <= 400; now++)
					if (w.Observe(now, 600f, false, true))
						transitions++;
				Check("600px-facing-away-no-withdrawal",
					transitions == 0);
			}
			catch (Exception e)
			{
				fail++;
				Log("WATCHFACINGFIXTURE EXCEPTION: " + e);
			}
			Log($"WATCHFACINGFIXTURE DONE pass={pass} fail={fail}");
		}

		private static void RunWatchExpiryFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"WATCHEXPIRYFIXTURE PASS {name}"); }
				else { fail++; Log($"WATCHEXPIRYFIXTURE FAIL {name}"); }
			}
			try
			{
				// One simulated final update. Defaults are the
				// uninterrupted escape; each case flips one
				// condition. Returns reports credited.
				int FinalUpdate(ref float attention, ref float arcDeaths,
					ref bool reported, bool completing = true,
					bool samePlayer = true, bool usable = true,
					bool fleeing = false, bool calm = false,
					bool presence = true, bool vanilla = false,
					bool exempt = false)
				{
					WatchExpiryOutcome outcome = WatchExpiry.Evaluate(
						completing, reported, samePlayer, usable,
						fleeing, calm, presence, vanilla, exempt);
					if (outcome != WatchExpiryOutcome.Credit)
						return 0;
					reported = true;
					attention += 0.8f;
					arcDeaths = Math.Max(-2f, arcDeaths - 0.5f);
					return 1;
				}
				void Canceled(string name)
				{
					float attention = 3f, arcDeaths = 1f;
					bool reported = false;
					int reports = FinalUpdate(ref attention,
						ref arcDeaths, ref reported,
						samePlayer: name != "slot-reuse" &&
							name != "player-gone-or-dead",
						usable: name != "npc-inactive-or-unusable",
						fleeing: name == "fleeing",
						calm: name == "calm",
						presence: name != "presence-off",
						vanilla: name == "vanilla-released",
						exempt: name == "exempt");
					Check(name + "-no-report", reports == 0);
					Check(name + "-attention-unchanged",
						attention == 3f);
					Check(name + "-arcdeaths-unchanged",
						arcDeaths == 1f);
				}
				// Uninterrupted escape: exactly one report, both
				// credits land, extra update adds nothing.
				float att = 3f, arc = 1f; bool rep = false;
				Check("uninterrupted-one-report",
					FinalUpdate(ref att, ref arc, ref rep) == 1 && rep);
				Check("uninterrupted-attention",
					Math.Abs(att - 3.8f) < 0.0001f);
				Check("uninterrupted-arcdeaths", arc == 0.5f);
				Check("extra-update-no-second-report",
					FinalUpdate(ref att, ref arc, ref rep) == 0
					&& Math.Abs(att - 3.8f) < 0.0001f && arc == 0.5f);
				// Not yet completing: continue, no credit.
				float att2 = 3f, arc2 = 1f; bool rep2 = false;
				Check("not-completing-continues",
					WatchExpiry.Evaluate(false, false, true, true,
						false, false, true, false, false)
						== WatchExpiryOutcome.Continue
					&& FinalUpdate(ref att2, ref arc2, ref rep2,
						completing: false) == 0
					&& att2 == 3f && arc2 == 1f && !rep2);
				// Each eligibility flip just before expiry.
				// slot-reuse: same player slot, different key.
				foreach (string name in new[]
				{
					"slot-reuse", "player-gone-or-dead",
					"npc-inactive-or-unusable", "fleeing", "calm",
					"presence-off", "vanilla-released", "exempt"
				})
					Canceled(name);
			}
			catch (Exception e)
			{
				fail++;
				Log("WATCHEXPIRYFIXTURE EXCEPTION: " + e);
			}
			Log($"WATCHEXPIRYFIXTURE DONE pass={pass} fail={fail}");
		}

		// Passive defence rewards fixtures: on = current
		// behaviour (rating shrinks budgets, raises payout,
		// pays bonus gold), off = rewards absent whole
		// (multipliers exactly 1, bonus exactly 0 at any
		// rating), and neither state touches the active
		// tower defence switch. Live config is restored.
		private static void RunPassiveDefenceRewardsFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"PASSIVEDEFENCEFIXTURE PASS {name}"); }
				else { fail++; Log($"PASSIVEDEFENCEFIXTURE FAIL {name}"); }
			}
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			bool priorRewards = config.PassiveDefenceRewardsEnabled;
			bool priorTower = config.TowerDefenceEnabled;
			try
			{
				var field = typeof(MoonlitNeighborsServerConfig)
					.GetField(nameof(
						MoonlitNeighborsServerConfig.PassiveDefenceRewardsEnabled));
				var defaults = field?.GetCustomAttributes(
					typeof(System.ComponentModel.DefaultValueAttribute),
					false);
				Check("default-on",
					defaults != null && defaults.Length == 1
					&& ((System.ComponentModel.DefaultValueAttribute)
						defaults[0]).Value is true);
				Check("on-budget-shrinks",
					DefenceSystem.BudgetMultiplierFor(true, 1f) == 0.75f
					&& DefenceSystem.BudgetMultiplierFor(true, 0f) == 1f);
				Check("on-payout-raises",
					DefenceSystem.PayoutMultiplierFor(true, 1f) == 1.5f
					&& DefenceSystem.PayoutMultiplierFor(true, 0f) == 1f);
				Check("on-bonus-pays",
					DefenceSystem.BonusGoldFor(true, 1f) == 4
					&& DefenceSystem.BonusGoldFor(true, 0.25f) == 1
					&& DefenceSystem.BonusGoldFor(true, 0.24f) == 0);
				Check("off-budget-unscaled",
					DefenceSystem.BudgetMultiplierFor(false, 1f) == 1f
					&& DefenceSystem.BudgetMultiplierFor(false, 0.5f) == 1f);
				Check("off-payout-unscaled",
					DefenceSystem.PayoutMultiplierFor(false, 1f) == 1f
					&& DefenceSystem.PayoutMultiplierFor(false, 0.5f) == 1f);
				Check("off-bonus-absent",
					DefenceSystem.BonusGoldFor(false, 1f) == 0
					&& DefenceSystem.BonusGoldFor(false, 0.25f) == 0);
				config.TowerDefenceEnabled = true;
				config.PassiveDefenceRewardsEnabled = true;
				Check("config-on-rewards-on",
					DefenceSystem.PassiveRewardsEnabled);
				config.PassiveDefenceRewardsEnabled = false;
				Check("config-off-rewards-off",
					!DefenceSystem.PassiveRewardsEnabled);
				Check("off-live-multipliers-one",
					DefenceSystem.BudgetMultiplier == 1f
					&& DefenceSystem.PayoutMultiplier == 1f);
				Check("off-tower-defence-untouched",
					config.TowerDefenceEnabled);
			}
			catch (Exception e)
			{
				fail++;
				Log("PASSIVEDEFENCEFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				config.PassiveDefenceRewardsEnabled = priorRewards;
				config.TowerDefenceEnabled = priorTower;
			}
			Log($"PASSIVEDEFENCEFIXTURE DONE pass={pass} fail={fail}");
		}

		// #170 quiet-gap fixtures: one shared locality cooldown
		// for cosmetic ambient vignettes. Pure AmbientPacing
		// calls on simulated ticks: off preserves demand
		// exactly, on admits at most one new vignette per
		// locality per cooldown, least recently shown kind
		// first, safety-critical callers never delayed, state
		// bounded, and a second player in the same locality
		// does not double the rate. Ten simulated minutes
		// (36,000 ticks) of crowded demand, crowded base vs
		// two distant players, with per-kind counts, longest
		// quiet interval and memory logged. The off/on pair
		// is the #135-timing comparison surface: same demand,
		// pacing off admits every request and records nothing.
		private static void RunQuietGapFixtures()
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"QUIETGAPFIXTURE PASS {name}"); }
				else { fail++; Log($"QUIETGAPFIXTURE FAIL {name}"); }
			}
			var pacingConfig = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>();
			bool origMaster = pacingConfig.AmbientPacingEnabled;
			AmbientPacingSetting origCritter =
				pacingConfig.CritterPacing;
			AmbientPacingSetting origDawn = pacingConfig.DawnPacing;
			var pacingSystem = ModContent.GetInstance<AmbientPacing>();
			Vector2 nearA = new Vector2(0f, 0f);
			Vector2 nearB = new Vector2(47f * 16f, 0f); // same cell
			Vector2 farCell = new Vector2(10f * AmbientPacing.CellTiles * 16f, 0f);
			try
			{
				// Off preserves existing behaviour: master off +
				// Inherit admits everything, records nothing.
				pacingConfig.AmbientPacingEnabled = false;
				pacingConfig.CritterPacing = AmbientPacingSetting.Inherit;
				pacingConfig.DawnPacing = AmbientPacingSetting.Inherit;
				AmbientPacing.Clear();
				bool offAll = AmbientPacing.Admit(
					AmbientVignetteKind.CritterFreeze, nearA, 0,
					pacingConfig, pacingConfig.CritterPacing)
					&& AmbientPacing.Admit(
					AmbientVignetteKind.CritterDrift, nearA, 0,
					pacingConfig, pacingConfig.CritterPacing)
					&& AmbientPacing.Admit(
					AmbientVignetteKind.DawnLine, nearA, 0,
					pacingConfig, pacingConfig.DawnPacing);
				Check("off-admits-all", offAll);
				Check("off-records-nothing", AmbientPacing.CellCount == 0);

				// Resolution: Inherit follows master, Off never
				// paces, On always paces.
				Check("inherit-off-unpaced",
					!AmbientPacing.EnabledFor(
						AmbientPacingSetting.Inherit, pacingConfig));
				Check("per-type-on-paces",
					AmbientPacing.EnabledFor(
						AmbientPacingSetting.On, pacingConfig));
				pacingConfig.AmbientPacingEnabled = true;
				Check("inherit-on-paces",
					AmbientPacing.EnabledFor(
						AmbientPacingSetting.Inherit, pacingConfig));
				Check("per-type-off-unpaced",
					!AmbientPacing.EnabledFor(
						AmbientPacingSetting.Off, pacingConfig));

				// Cooldown: one admission per locality, other
				// kinds and same-cell second requests wait, a
				// distant locality runs on its own clock.
				AmbientPacing.Clear();
				Check("first-admitted",
					AmbientPacing.TryAdmit(
						AmbientVignetteKind.CritterFreeze, nearA, 0));
				Check("second-kind-waits",
					!AmbientPacing.TryAdmit(
						AmbientVignetteKind.CritterDrift, nearA, 0));
				Check("same-cell-second-player-waits",
					!AmbientPacing.TryAdmit(
						AmbientVignetteKind.DawnLine, nearB, 0));
				Check("distant-locality-admits",
					AmbientPacing.TryAdmit(
						AmbientVignetteKind.DawnLine, farCell, 0));
				Check("invalid-kind-never-blocks",
					AmbientPacing.TryAdmit(
						(AmbientVignetteKind)99, nearA, 0));

				// Safety-critical: never delayed inside a
				// cooldown, and never extends it.
				Check("safety-bypasses-cooldown",
					AmbientPacing.TryAdmit(
						AmbientVignetteKind.CritterFreeze, nearA, 100,
						safetyCritical: true));
				Check("safety-does-not-extend",
					AmbientPacing.TryAdmit(
						AmbientVignetteKind.CritterFreeze, nearA,
						AmbientPacing.CooldownTicks));

				// Least recently shown eligible kind first.
				AmbientPacing.Clear();
				var pair = new[] {
					AmbientVignetteKind.CritterFreeze,
					AmbientVignetteKind.CritterDrift };
				AmbientVignetteKind? first = AmbientPacing.PickKind(
					pair, nearA, 0);
				Check("lru-first-pick",
					first == AmbientVignetteKind.CritterFreeze);
				Check("lru-cooldown-blocks",
					AmbientPacing.PickKind(pair, nearA, 10) == null);
				AmbientVignetteKind? second = AmbientPacing.PickKind(
					pair, nearA, AmbientPacing.CooldownTicks);
				Check("lru-least-recent-next",
					second == AmbientVignetteKind.CritterDrift);
				AmbientVignetteKind? third = AmbientPacing.PickKind(
					pair, nearA, 2 * AmbientPacing.CooldownTicks);
				Check("lru-rotates-back",
					third == AmbientVignetteKind.CritterFreeze);

				// Bounded state: 306 distinct localities never
				// exceed the cap, whatever the demand.
				AmbientPacing.Clear();
				for (int i = 0; i < AmbientPacing.MaxCells + 50; i++)
					AmbientPacing.TryAdmit(
						AmbientVignetteKind.CritterFreeze,
						new Vector2(i * AmbientPacing.CellTiles * 16f, 0f),
						i * (AmbientPacing.CooldownTicks + 1));
				Check("bounded-cells",
					AmbientPacing.CellCount <= AmbientPacing.MaxCells);
				Log($"QUIETGAPFIXTURE bounded cells={AmbientPacing.CellCount} cap={AmbientPacing.MaxCells}");

				// World exit clears all pacing state.
				pacingSystem.OnWorldUnload();
				Check("world-exit-clears",
					AmbientPacing.CellCount == 0 && AmbientPacing.TryAdmit(
						AmbientVignetteKind.CritterFreeze, nearA, 0));

				// Live disable cleanup: with master and both
				// families unpaced, the next world tick drops
				// recorded state instead of honouring it later.
				pacingConfig.AmbientPacingEnabled = false;
				pacingConfig.CritterPacing = AmbientPacingSetting.Inherit;
				pacingConfig.DawnPacing = AmbientPacingSetting.Inherit;
				pacingSystem.PostUpdateWorld();
				Check("live-disable-clears", AmbientPacing.CellCount == 0);

				RunQuietGapSim(nearA, farCell);
			}
			catch (Exception e)
			{
				fail++;
				Log("QUIETGAPFIXTURE EXCEPTION: " + e);
			}
			finally
			{
				pacingConfig.AmbientPacingEnabled = origMaster;
				pacingConfig.CritterPacing = origCritter;
				pacingConfig.DawnPacing = origDawn;
				AmbientPacing.Clear();
			}
			Log($"QUIETGAPFIXTURE DONE pass={pass} fail={fail}");
		}

		// Ten simulated minutes of demand. Crowded base: two
		// requesters in one locality fire every 20 ticks; a
		// second pass puts the second requester ten cells
		// away. Off pass: same demand through Admit with
		// pacing disabled. Logs per-kind counts, longest
		// quiet interval, cell count and allocated bytes.
		private static void RunQuietGapSim(Vector2 nearA, Vector2 farCell)
		{
			int pass = 0, fail = 0;
			void Check(string name, bool ok)
			{
				if (ok) { pass++; Log($"QUIETGAPFIXTURE PASS {name}"); }
				else { fail++; Log($"QUIETGAPFIXTURE FAIL {name}"); }
			}
			var kinds = new[] {
				AmbientVignetteKind.CritterFreeze,
				AmbientVignetteKind.CritterDrift,
				AmbientVignetteKind.DawnCluster,
				AmbientVignetteKind.DawnCritters,
				AmbientVignetteKind.DawnLine };
			const long SimTicks = 60L * 60L * 10L; // ten minutes
			long allocBefore = GC.GetAllocatedBytesForCurrentThread();

			// Crowded base, one player: requests every 20 ticks
			// rotating through every kind.
			AmbientPacing.Clear();
			var baseCounts = new int[AmbientPacing.KindCount];
			long baseLast = -1, baseLongestQuiet = 0;
			for (long t = 0; t < SimTicks; t += 20)
			{
				// PickKind (least recently shown) rather than a
				// rotating TryAdmit kind: the rotation period
				// divides the cooldown, so every admission
				// would land on the same kind (20/0/0/0/0).
				AmbientVignetteKind? pick =
					AmbientPacing.PickKind(kinds, nearA, t);
				if (pick != null)
				{
					baseCounts[(int)pick.Value]++;
					if (baseLast >= 0)
						baseLongestQuiet = System.Math.Max(
							baseLongestQuiet, t - baseLast);
					baseLast = t;
				}
			}
			long baseTotal = 0;
			foreach (int c in baseCounts) baseTotal += c;
			Log($"QUIETGAPFIXTURE sim base1p ticks={SimTicks} freeze={baseCounts[0]} drift={baseCounts[1]} cluster={baseCounts[2]} critters={baseCounts[3]} line={baseCounts[4]} total={baseTotal} longestQuietTicks={baseLongestQuiet} cells={AmbientPacing.CellCount}");
			Check("sim-base-one-per-cooldown",
				baseTotal == SimTicks / AmbientPacing.CooldownTicks);
			Check("sim-base-quiet-gap",
				baseLongestQuiet == AmbientPacing.CooldownTicks);

			// Same locality, second player entering: demand
			// doubles, admissions must not.
			AmbientPacing.Clear();
			Vector2 nearB = nearA + new Vector2(10f * 16f, 0f);
			var secondCounts = new int[AmbientPacing.KindCount];
			long secondTotal = 0;
			for (long t = 0; t < SimTicks; t += 20)
			{
				AmbientVignetteKind? pick =
					AmbientPacing.PickKind(kinds, nearA, t)
					?? AmbientPacing.PickKind(kinds, nearB, t);
				if (pick != null)
				{
					secondCounts[(int)pick.Value]++;
					secondTotal++;
				}
			}
			Log($"QUIETGAPFIXTURE sim base2p sameCell ticks={SimTicks} freeze={secondCounts[0]} drift={secondCounts[1]} cluster={secondCounts[2]} critters={secondCounts[3]} line={secondCounts[4]} total={secondTotal} cells={AmbientPacing.CellCount}");
			Check("sim-second-player-no-double",
				secondTotal == baseTotal && AmbientPacing.CellCount == 1);

			// Two distant players: each locality keeps its own
			// cooldown, so the combined rate is exactly twice
			// the one-locality rate and nothing more.
			AmbientPacing.Clear();
			long distantTotal = 0;
			for (long t = 0; t < SimTicks; t += 20)
			{
				if (AmbientPacing.PickKind(kinds, nearA, t) != null)
					distantTotal++;
				if (AmbientPacing.PickKind(kinds, farCell, t) != null)
					distantTotal++;
			}
			Log($"QUIETGAPFIXTURE sim distant2p ticks={SimTicks} total={distantTotal} cells={AmbientPacing.CellCount}");
			Check("sim-distant-two-localities",
				distantTotal == 2 * baseTotal && AmbientPacing.CellCount == 2);

			// Off comparison (#135 timing surface): identical
			// demand through Admit with pacing disabled admits
			// every request and records nothing. The existing
			// vignette timings are therefore preserved exactly
			// while this experiment is off.
			var config = ModContent.GetInstance<
				MoonlitNeighborsServerConfig>();
			config.AmbientPacingEnabled = false;
			config.CritterPacing = AmbientPacingSetting.Inherit;
			config.DawnPacing = AmbientPacingSetting.Inherit;
			AmbientPacing.Clear();
			long offTotal = 0;
			for (long t = 0; t < SimTicks; t += 20)
			{
				AmbientVignetteKind kind =
					kinds[(int)((t / 20) % kinds.Length)];
				if (AmbientPacing.Admit(kind, nearA, t, config,
					AmbientPacingSetting.Inherit))
					offTotal++;
			}
			long offDemand = SimTicks / 20;
			Log($"QUIETGAPFIXTURE sim off ticks={SimTicks} admitted={offTotal} demand={offDemand} cells={AmbientPacing.CellCount}");
			Check("sim-off-preserves-demand",
				offTotal == offDemand && AmbientPacing.CellCount == 0);

			long allocBytes =
				GC.GetAllocatedBytesForCurrentThread() - allocBefore;
			Log($"QUIETGAPFIXTURE sim allocBytes={allocBytes} cells={AmbientPacing.CellCount} cap={AmbientPacing.MaxCells}");
			Check("sim-bounded-memory",
				AmbientPacing.CellCount <= AmbientPacing.MaxCells);
			Log($"QUIETGAPFIXTURE SIM DONE pass={pass} fail={fail}");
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
		// patrol 0); phases spawn the selected NPC 700px east.
		// Modes other than 1 compare movement only, with Moonlit
		// still installed in both arms. Flyers are forced into the
		// same cave, not sampled in their natural spawn routes.
		//  phase 0 dark player, dark enemy: Unperceived, no close
		//  phase 1 torch at player: Perceived, closes
		//  phase 2 torch at enemy only, player dark: still
		//          Unperceived (max(light) regression check)
		private static void RunDarkSetup()
		{
			string mode = Environment.GetEnvironmentVariable("HYSTEST_DARK");
			summonContactMode = mode == "summon-contact";
			summonFailed = 0;
			reacquireMode = mode == "reacquire:zombie";
			reacquireLost = false;
			reacquireLastVerdict = -1;
			reacquirePreviousRemaining = int.MaxValue;
			darkMovementOnly = mode != "1" && !summonContactMode && !reacquireMode;
			darkPolicyReleased = mode.StartsWith("released:", StringComparison.Ordinal);
			darkNpcType = mode switch
			{
				"modded:demon-eye" or "released:demon-eye" => NPCID.DemonEye,
				"modded:eater-of-souls" or "released:eater-of-souls" => NPCID.EaterofSouls,
				_ => NPCID.Zombie
			};
			darkPhase = 0;
			darkTick = 0;
			darkInvalid = 0;
			darkEnemy = -1;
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
			if (darkMovementOnly)
				AiSettingsSystem.SetSessionTypeRule(darkNpcType, darkPolicyReleased
					? HostileSetting.Vanilla : HostileSetting.Inherit);
			Log($"dark setup mode={mode} npcType={darkNpcType} caveTile={sx},{darkCaveY} level={config.Level} mutualDarkness={config.MutualDarknessEnabled}");
			if (darkMovementOnly)
				Log("dark paired fixture: Moonlit installed in both arms; forced cave geometry; immortal movement-only NPC, not a combat or stock baseline");
			darkReady = true;
		}

		public override void PostUpdateWorld()
		{
			if (!Enabled) return;
			if (RaidGateMode) { if (!raidGateRan && Array.Exists(Main.player, p => p != null && p.active && !p.dead)) { raidGateRan = true; if (Environment.GetEnvironmentVariable("HYSTEST_RAID_GATE") == "night") RunRaidNight(); else RunRaidGate(); } RunRaidWaveCheck(); return; }
			if (EarnedMode) { EarnedTick(); return; }
			if (!DarkMode || !darkReady || darkPhase >= 3)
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
			if (summonContactMode) { RunSummonContact(player); return; }
			if (reacquireMode) { RunReacquire(player); return; }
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
				// Torches must sit on the fixture's floor, not float above it.
				if (darkPhase == 1 || darkPhase == 2)
				{
					int torchX = darkPhase == 1 ? sx - 3 : sx + 41;
					// Fixture-only tile authoring: ensure a true floor-supported torch.
					Tile floor = Main.tile[torchX, darkCaveY + 2];
					floor.ResetToType(TileID.StoneSlab);
					floor.HasTile = true;
					Tile torch = Main.tile[torchX, darkCaveY + 1];
					torch.ResetToType(TileID.Torches);
					torch.HasTile = true;
					torch.TileFrameX = 0;
					torch.TileFrameY = 0;
				}
				Log($"dark phase={darkPhase} torchTiles player={Main.tile[sx - 3, darkCaveY + 1].TileType} enemy={Main.tile[sx + 41, darkCaveY + 1].TileType} torchId={TileID.Torches}");
				Affinities.ClearLightCache();
				darkEnemy = NPC.NewNPC(new EntitySource_Misc("hystest-dark"),
					sx * 16 + 700, darkCaveY * 16, darkNpcType);
				darkTick = 0;
				if (darkEnemy < 0 || darkEnemy >= Main.maxNPCs)
				{
					Log($"dark INVALID phase={darkPhase} reason=spawn-failed ticks=0");
					EndDarkPhase(false);
					return;
				}
				NPC spawned = Main.npc[darkEnemy];
				spawned.despawnEncouraged = false;
				spawned.timeLeft = 60 * 60 * 10;
				// dontTakeDamage changes the classifier's handling. Keep
				// the specimen alive without opting out of modded steering.
				if (darkMovementOnly)
				{
					spawned.immortal = true;
					EffectivePolicy policy = AiPolicy.Resolve(spawned,
						TraitClassifier.Classify(spawned));
					if (policy.Released != darkPolicyReleased)
					{
						Log($"dark INVALID phase={darkPhase} reason=unexpected-policy-release requested={policy.Requested} released={policy.Released} expected={darkPolicyReleased}");
						spawned.active = false;
						EndDarkPhase(false);
						return;
					}
				}
				darkStartDist = Vector2.Distance(spawned.Center, player.Center);
				darkMinDist = darkStartDist;
				Log($"dark phase={darkPhase} spawned enemy idx={darkEnemy} playerTile={(int)(player.Center.X / 16)},{(int)(player.Center.Y / 16)}");
				return;
			}
			NPC npc = darkEnemy < Main.maxNPCs ? Main.npc[darkEnemy] : null;
			if (npc == null || !npc.active || npc.life <= 0 || npc.type != darkNpcType)
			{
				string reason = npc != null && npc.life <= 0 ? "npc-dead" : "npc-gone-or-replaced";
				Log($"dark INVALID phase={darkPhase} reason={reason} ticks={darkTick} startDist={darkStartDist:F0} minDist={darkMinDist:F0} life={npc?.life} pos={npc?.Center}");
				EndDarkPhase(false);
				return;
			}
			darkTick++;
			if (darkMovementOnly && darkTick == 60)
			{
				float playerLight = Affinities.LightAt(player.Center);
				float enemyAreaLight = Affinities.LightAt(new Vector2((sx + 41) * 16f, darkCaveY * 16f));
				bool validLight = darkPhase == 1 ? playerLight >= 0.45f && enemyAreaLight < 0.2f
					: playerLight < 0.2f && (darkPhase == 2 ? enemyAreaLight >= 0.45f : enemyAreaLight < 0.2f);
				Log($"dark light proof phase={darkPhase} player={playerLight:F2} enemyArea={enemyAreaLight:F2} valid={validLight}");
				if (!validLight)
				{
					Log($"dark INVALID phase={darkPhase} reason=incorrect-light");
					npc.active = false;
					EndDarkPhase(false);
					return;
				}
			}
			float dist = Vector2.Distance(npc.Center, player.Center);
			darkMinDist = Math.Min(darkMinDist, dist);
			if (darkTick % 60 == 0)
			{
				// Observe the gameplay-produced verdict in comparison runs.
				// Evaluate() writes last-seen state and could move the result.
				PerceptionVerdict v = darkMovementOnly ? Perception.Cached(npc) :
					Perception.Evaluate(npc, player);
				Log($"dark phase={darkPhase} t={darkTick} state={v.State} range={v.Range:F0} dist={dist:F0} minDist={darkMinDist:F0} lightNpc={v.LightNpc:F2} lightPlayer={v.LightPlayer:F2} npcTarget={npc.target} velX={npc.velocity.X:F2}");
			}
			if (darkTick >= 900)
			{
				PerceptionVerdict v = darkMovementOnly ? Perception.Cached(npc) :
					Perception.Evaluate(npc, player);
				Log($"dark RESULT phase={darkPhase} npcType={darkNpcType} ticks={darkTick} state={v.State} range={v.Range:F0} startDist={darkStartDist:F0} minDist={darkMinDist:F0} endDist={dist:F0} lightNpc={v.LightNpc:F2} lightPlayer={v.LightPlayer:F2}");
				npc.active = false;
				EndDarkPhase(true);
			}
		}

		// Position-controlled live perception, not steering or damage proof.
		private static void RunReacquire(Player player)
		{
			int sx = Main.spawnTileX, y = darkCaveY, wall = sx + 13;
			void End(string failure)
			{
				if (darkEnemy >= 0 && darkEnemy < Main.maxNPCs) Main.npc[darkEnemy].active = false;
				darkPhase = 3;
				Log(failure == null ? "HARNESS DONE" : "HARNESS INVALID: reacquire " + failure);
			}
			if (++darkTick > 900) { End("timeout phase=" + darkPhase); return; }
			if (darkEnemy < 0)
			{
				reacquirePlayer = player.whoAmI;
				player.Center = new Vector2(sx * 16f, y * 16f);
				player.velocity = Vector2.Zero;
				Main.tile[sx - 3, y].ResetToType(TileID.Torches);
				Affinities.ClearLightCache();
				darkEnemy = NPC.NewNPC(new EntitySource_Misc("hystest-reacquire"), sx * 16 + 480, y * 16, NPCID.Zombie);
				if (darkEnemy < 0 || darkEnemy >= Main.maxNPCs) { End("spawn failed"); return; }
				Main.npc[darkEnemy].immortal = true;
				return;
			}
			NPC npc = Main.npc[darkEnemy];
			if (!npc.active || npc.type != NPCID.Zombie || player.whoAmI != reacquirePlayer)
			{ End("subject changed"); return; }
			var v = Perception.Cached(npc);
			if (v.VerdictTick != 0 && v.VerdictTick != reacquireLastVerdict && v.Eligible && v.PlayerIndex == reacquirePlayer)
			{
				reacquireLastVerdict = v.VerdictTick;
				var aff = npc.GetGlobalNPC<AffinitiesGlobalNPC>();
				bool los = Collision.CanHitLine(npc.position, npc.width, npc.height, player.position, player.width, player.height);
				if (v.Distance < 400f || aff.HasFreshContact(reacquirePlayer, v.VerdictTick)) { End("distance/contact control"); return; }
				if (darkPhase == 0 && v.State == PerceptionState.Perceived && los && v.Distance <= v.Range)
				{
					reacquireSeen = v;
					Log($"REACQUIRE PASS acquired d={v.Distance:F0} range={v.Range:F0} tick={v.LastSeenTick}");
					for (int yy = y - 6; yy <= y + 1; yy++) Place(wall, yy, TileID.StoneSlab);
					Clear(sx - 3, y);
					Main.tile[sx - 17, y].ResetToType(TileID.Torches);
					Affinities.ClearLightCache();
					darkPhase = 1;
				}
				else if (darkPhase == 1 && v.VerdictTick > reacquireSeen.VerdictTick)
				{
					if (los || v.LastSeenTick != reacquireSeen.LastSeenTick || v.LastSeenCenter != reacquireSeen.LastSeenCenter)
					{ End("blocked sight or anchor control"); return; }
					if (v.State == PerceptionState.LostTrack && v.PursuitRemaining > 0 && v.PursuitRemaining <= v.PursuitDuration)
					{
						if (reacquirePreviousRemaining <= v.PursuitRemaining) { End("memory did not decrease"); return; }
						reacquirePreviousRemaining = v.PursuitRemaining;
						if (!reacquireLost) Log($"REACQUIRE PASS lost d={v.Distance:F0} left={v.PursuitRemaining}/{v.PursuitDuration}");
						reacquireLost = true;
					}
					else if (v.State == PerceptionState.Unperceived && reacquireLost && v.VerdictTick - reacquireSeen.LastSeenTick >= Perception.LostTrackTicks)
					{
						Log($"REACQUIRE PASS expired elapsed={v.VerdictTick - reacquireSeen.LastSeenTick}");
						for (int yy = y - 6; yy <= y + 1; yy++) Clear(wall, yy);
						Affinities.ClearLightCache();
						darkPhase = 2;
					}
					else { End("unexpected blocked state " + v.State); return; }
				}
				else if (darkPhase == 2 && v.State == PerceptionState.Perceived && los && v.Distance <= v.Range)
				{
					if (v.LastSeenTick <= reacquireSeen.LastSeenTick || Vector2.Distance(v.LastSeenCenter, reacquireSeen.LastSeenCenter) <= 200f)
					{ End("stale reacquired anchor"); return; }
					Log($"REACQUIRE PASS reacquired d={v.Distance:F0} range={v.Range:F0} tick={v.LastSeenTick}");
					End(null); return;
				}
			}
			player.Center = new Vector2((sx - (darkPhase == 0 ? 0 : 14)) * 16f, y * 16f);
			player.velocity = Vector2.Zero;
			npc.Center = new Vector2(sx * 16f + 480f, y * 16f);
			npc.velocity = Vector2.Zero;
		}

		private static void RunSummonContact(Player player)
		{
			void Check(string name, bool ok)
			{
				if (!ok) summonFailed++;
				Log($"SUMMONCONTACT {(ok ? "PASS" : "FAIL")} {name}");
			}
			int now = (int)Main.GameUpdateCount;
			if (darkPhase == 0)
			{
				darkEnemy = NPC.NewNPC(new EntitySource_Misc("hystest-summon-contact"),
					Main.spawnTileX * 16 + 700, darkCaveY * 16, NPCID.Zombie);
				if (darkEnemy < 0 || darkEnemy >= Main.maxNPCs)
				{
					darkPhase = 3;
					Log("HARNESS INVALID: summon-contact spawn failed");
					return;
				}
				NPC fresh = Main.npc[darkEnemy];
				fresh.immortal = true;
				var aff = fresh.GetGlobalNPC<AffinitiesGlobalNPC>();
				var hidden = Perception.Evaluate(fresh, player);
				Check("hidden-fresh-control", hidden.State == PerceptionState.Unperceived && aff.LastSeenPlayerIndex == -1);
				var minion = new Projectile { type = ProjectileID.WoodenArrowFriendly, owner = player.whoAmI, minion = true };
				var sentry = new Projectile { type = ProjectileID.WoodenArrowFriendly, owner = player.whoAmI, sentry = true };
				var direct = new Projectile { type = ProjectileID.WoodenArrowFriendly, owner = player.whoAmI };
				Check("projectile-kind-controls", minion.IsMinionOrSentryRelated && sentry.IsMinionOrSentryRelated && !direct.IsMinionOrSentryRelated);
				aff.OnHitByProjectile(fresh, minion, default, 1);
				Check("fresh-minion-does-not-reveal-owner", aff.LastSeenPlayerIndex == -1 && !aff.HasFreshContact(player.whoAmI, now));
				aff.OnHitByProjectile(fresh, sentry, default, 1);
				Check("fresh-sentry-does-not-reveal-owner", aff.LastSeenPlayerIndex == -1 && !aff.HasFreshContact(player.whoAmI, now));
				aff.OnHitByProjectile(fresh, direct, default, 1);
				summonDirect = aff.StoreVerdict(PerceptionState.Disabled, player.whoAmI, 0f, 0f, 0f, 0f, false);
				Check("direct-hit-seeds-contact", aff.LastSeenPlayerIndex == player.whoAmI && aff.HasFreshContact(player.whoAmI, now) && summonDirect.LastSeenTick == now && summonDirect.LastSeenCenter == player.Center);
				darkPhase = 1;
				return;
			}
			if (now <= summonDirect.LastSeenTick) return;
			NPC npc = Main.npc[darkEnemy];
			if (!npc.active || npc.type != NPCID.Zombie)
			{
				darkPhase = 3;
				Log("HARNESS INVALID: summon-contact specimen gone");
				return;
			}
			var target = npc.GetGlobalNPC<AffinitiesGlobalNPC>();
			Vector2 original = player.Center;
			try
			{
				player.Center = summonDirect.LastSeenCenter - new Vector2(96f, 0f);
				var hidden = Perception.Evaluate(npc, player);
				Check("moved-owner-still-hidden", (hidden.State == PerceptionState.LostTrack || hidden.State == PerceptionState.Unperceived) && hidden.LastSeenCenter == summonDirect.LastSeenCenter && hidden.LastSeenTick == summonDirect.LastSeenTick);
				var minion = new Projectile { type = ProjectileID.WoodenArrowFriendly, owner = player.whoAmI, minion = true };
				target.OnHitByProjectile(npc, minion, default, 1);
				var after = target.StoreVerdict(PerceptionState.Disabled, player.whoAmI, 0f, 0f, 0f, 0f, false);
				Check("later-minion-preserves-anchor-and-tick", after.LastSeenCenter == summonDirect.LastSeenCenter && after.LastSeenTick == summonDirect.LastSeenTick);
			}
			finally { player.Center = original; npc.active = false; }
			darkPhase = 3;
			Log(summonFailed == 0 ? "HARNESS DONE" : $"HARNESS INVALID: summon-contact failures={summonFailed}");
		}

		private static void EndDarkPhase(bool valid)
		{
			if (!valid)
				darkInvalid++;
			darkEnemy = -1;
			darkPhase++;
			if (darkPhase >= 3)
				Log(darkInvalid == 0 ? "HARNESS DONE" : $"HARNESS INVALID: dark phases={darkInvalid}");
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

			// E: settlement. A-D prove movement and cleanup but
			// never arm a raid, so NoteLeaderEscaped is a no-op
			// there and survivor credit is unasserted (#72 asks
			// for one settlement and correct survivor credit).
			// Arm raid state by reflection (the raidnight
			// fixture's pattern), trap a leader + follower like
			// A, let the retreat timeout clean both up, then run
			// EndRaid once: escape pending must be recorded
			// before settlement, consumed by it, credit the
			// leader exactly once, and not re-arm afterwards.
			// Every touched field is restored in finally.
			bool passE = false;
			var raidE = ModContent.GetInstance<RaidSystem>();
			var ledgerE = ThreatLedger.Instance;
			if (raidE != null && ledgerE != null)
			{
				const System.Reflection.BindingFlags privE =
					System.Reflection.BindingFlags.NonPublic |
					System.Reflection.BindingFlags.Instance;
				var rtE = typeof(RaidSystem);
				object GetE(string name) => rtE.GetField(name, privE).GetValue(raidE);
				void SetE(string name, object value) =>
					rtE.GetField(name, privE).SetValue(raidE, value);
				void SetStaticE(string name, object value) =>
					rtE.GetProperty(name).GetSetMethod(true).Invoke(null, new[] { value });
				var memE = ledgerE.Of(Faction.Wilds);
				var squadE = (System.Collections.Generic.List<NPC>)GetE("squad");
				var squadBeforeE = new System.Collections.Generic.List<NPC>(squadE);
				object raidActiveBeforeE = GetE("raidActive");
				object pendingBeforeE = GetE("leaderEscapedPending");
				object leaderNpcBeforeE = GetE("leaderNpc");
				object factionBeforeE = GetE("activeFaction");
				object anchorBeforeE = GetE("anchor");
				object spawnedBeforeE = GetE("squadSpawned");
				object killedBeforeE = GetE("squadKilled");
				object boughtOffBeforeE = GetE("boughtOff");
				object markedBeforeE = GetE("markedAtStart");
				bool isActiveBeforeE = RaidSystem.IsRaidActive;
				int lastSpawnedBeforeE = RaidSystem.LastSpawned;
				int lastKilledBeforeE = RaidSystem.LastKilled;
				bool lastBoughtOffBeforeE = RaidSystem.LastBoughtOff;
				bool aliveBeforeE = memE.Leader.Alive;
				int scarsBeforeE = memE.Leader.Scars;
				int survivedBeforeE = memE.Leader.RaidsSurvived;
				string grudgeBeforeE = memE.Leader.GrudgePlayerKey;
				float attentionBeforeE = ledgerE.Attention;
				try
				{
					NPC leaderE = MakeRaidNpc(
						new Vector2(txA * 16f, tyA * 16f), anchor, true, true);
					NPC followerE = MakeRaidNpc(
						new Vector2((txA + 2) * 16f, tyA * 16f), anchor, true, false);
					SetE("raidActive", true);
					SetStaticE("IsRaidActive", true);
					SetE("leaderEscapedPending", false);
					SetE("activeFaction", Faction.Wilds);
					SetE("anchor", anchor);
					SetE("squadSpawned", 2);
					SetE("squadKilled", 0);
					SetE("boughtOff", false);
					SetE("markedAtStart", false);
					SetE("leaderNpc", leaderE);
					squadE.Clear();
					squadE.Add(leaderE);
					squadE.Add(followerE);
					float distE0 = Vector2.Distance(leaderE.Center, anchor);
					float minDistE = distE0;
					int leaderOffCountE = 0, followerOffCountE = 0;
					bool leaderWasActiveE = true, followerWasActiveE = true;
					for (int t = 1; t <= 1250; t++)
					{
						if (leaderE.active)
							leaderE.GetGlobalNPC<RaidNPC>().PostAI(leaderE);
						if (followerE.active)
							followerE.GetGlobalNPC<RaidNPC>().PostAI(followerE);
						if (leaderE.active)
							minDistE = Math.Min(minDistE,
								Vector2.Distance(leaderE.Center, anchor));
						if (leaderWasActiveE && !leaderE.active) leaderOffCountE++;
						if (followerWasActiveE && !followerE.active) followerOffCountE++;
						leaderWasActiveE = leaderE.active;
						followerWasActiveE = followerE.active;
					}
					bool pendingRecordedE = (bool)GetE("leaderEscapedPending");
					rtE.GetMethod("EndRaid", privE)
						.Invoke(raidE, new object[] { ledgerE });
					bool pendingConsumedE = !(bool)GetE("leaderEscapedPending");
					raidE.NoteLeaderEscaped();
					bool noRearmE = !(bool)GetE("leaderEscapedPending");
					passE = minDistE >= distE0 - 0.01f
						&& leaderOffCountE == 1 && followerOffCountE == 1
						&& pendingRecordedE && pendingConsumedE && noRearmE
						&& !(bool)GetE("raidActive") && !RaidSystem.IsRaidActive
						&& memE.Leader.Alive
						&& memE.Leader.Scars == scarsBeforeE + 1
						&& memE.Leader.RaidsSurvived == survivedBeforeE + 1
						&& RaidSystem.LastSpawned == 2
						&& RaidSystem.LastKilled == 0;
					Log($"retreat72 E RESULT pass={passE} minLeaderDist={minDistE:F0} startDist={distE0:F0} leaderOffCount={leaderOffCountE} followerOffCount={followerOffCountE} pendingRecorded={pendingRecordedE} pendingConsumed={pendingConsumedE} noRearm={noRearmE} scars={scarsBeforeE}->{memE.Leader.Scars} survived={survivedBeforeE}->{memE.Leader.RaidsSurvived}");
				}
				finally
				{
					SetE("raidActive", raidActiveBeforeE);
					SetE("leaderEscapedPending", pendingBeforeE);
					SetE("leaderNpc", leaderNpcBeforeE);
					SetE("activeFaction", factionBeforeE);
					SetE("anchor", anchorBeforeE);
					SetE("squadSpawned", spawnedBeforeE);
					SetE("squadKilled", killedBeforeE);
					SetE("boughtOff", boughtOffBeforeE);
					SetE("markedAtStart", markedBeforeE);
					SetStaticE("IsRaidActive", isActiveBeforeE);
					SetStaticE("LastSpawned", lastSpawnedBeforeE);
					SetStaticE("LastKilled", lastKilledBeforeE);
					SetStaticE("LastBoughtOff", lastBoughtOffBeforeE);
					squadE.Clear();
					squadE.AddRange(squadBeforeE);
					memE.Leader.Alive = aliveBeforeE;
					memE.Leader.Scars = scarsBeforeE;
					memE.Leader.RaidsSurvived = survivedBeforeE;
					memE.Leader.GrudgePlayerKey = grudgeBeforeE;
					ledgerE.AddAttention(attentionBeforeE - ledgerE.Attention);
				}
			}
			else
				Log("retreat72 E RESULT pass=False raidOrLedgerNull=True");

			Log($"retreat72 OVERALL pass={passA && passB && passC && passD && passE} A={passA} B={passB} C={passC} D={passD} E={passE}");
			Log("HARNESS DONE");
		}

		// Controlled native decision/nightfall/settlement fixture; not human gameplay.
		private static bool raidWaveStarted, raidWaveEnded, raidWaveDone;
		private static int raidWaveStartTick, raidWaveEndTick, raidWaveId, raidWaveSpawned;
		private static long raidWaveCoins;
		private static string raidWaveOpenDoors;
		private static int raidNightPass, raidNightFail;
		private static void RaidNightCheck(string name, bool ok)
		{
			if(ok) raidNightPass++; else raidNightFail++;
			Log($"RAIDNIGHT {(ok ? "PASS" : "FAIL")} {name}");
		}
		private static void RunRaidNight()
		{
			const System.Reflection.BindingFlags inst = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
			const System.Reflection.BindingFlags stat = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
			var raid = ModContent.GetInstance<RaidSystem>();
			var cfg = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			var ledger = ThreatLedger.Instance;
			var rt = typeof(RaidSystem);
			var pools = (System.Collections.Generic.Dictionary<Faction,(short[] melee,short[] ranged,short[] flyer)>)rt.GetField("Pools",stat).GetValue(null);
			void Release(Faction f) { var p = pools[f]; foreach (var group in new[]{p.melee,p.ranged,p.flyer}) foreach(short id in group) AiSettingsSystem.SetSessionTypeRule(id, HostileSetting.Vanilla); }
			void SetBudget(float n) { cfg.RaidBudgetMultiplier=n; Presets.SyncCurrentFromConfig(Presets.CurrentPreset); }
			void Poll() { for(int i=0;i<30;i++) { raid.PostUpdateWorld(); ModContent.GetInstance<DefenceSystem>().PostUpdateWorld(); } }
			Faction? Scheduled() => (Faction?)rt.GetField("scheduledFaction",inst).GetValue(raid);
			(int,int,int,float,bool,int,int,long,string,bool,int,int) Read(Faction f) => (RaidSystem.RaidId,(int)rt.GetField("lastRaidDay",inst).GetValue(raid),ledger.Of(f).LastRaidDay,ledger.Attention,RaidSystem.IsRaidActive,(int)rt.GetField("squadSpawned",inst).GetValue(raid),RaidSystem.LastRaidNight,CoinTotal(),DoorStates(),ledger.Of(f).Leader.Alive,ledger.Of(f).Leader.Scars,ledger.Of(f).Leader.RaidsSurvived);
			void Prepare()
			{
				rt.GetMethod("ResetTransient",inst).Invoke(raid,null);
				AiSettingsSystem.ClearSession();
				SetBudget(1f);
				Main.dayTime=true; Main.time=48000;
				Poll();
			}
			try
			{
				cfg.Level=MoonlitNeighborsLevel.Stirring;
				cfg.RaidsEnabled=true;
				cfg.ProbesEnabled=false; cfg.TowerDefenceEnabled=true;
				foreach(var type in new[]{NPCID.Guide,NPCID.Merchant,NPCID.Nurse})
				{
					int i=NPC.NewNPC(new EntitySource_Misc("hystest-raid-night"),Main.spawnTileX*16,Main.spawnTileY*16,type);
					if(i>=0 && i<Main.maxNPCs) { Main.npc[i].homeless=false; Main.npc[i].homeTileX=Main.spawnTileX; Main.npc[i].homeTileY=Main.spawnTileY; }
				}
				TownAnchor.Refresh();
				DirectorSystem.AddAttention(200f);
				RaidNightCheck("positive-town-and-attention",TownAnchor.HasTown && ledger.Attention>=16f);
				TdDoors.Clear(); BuildDefences(Main.spawnTileX,Main.spawnTileY); raidWaveOpenDoors=DoorStates(); RaidNightCheck("open-door-fixture-present",raidWaveOpenDoors.Contains("open"));
				Prepare();
				var chosen=Scheduled();
				RaidNightCheck("dusk-schedules-positive",chosen.HasValue && RaidSystem.ScheduledTonight);
				if(!chosen.HasValue) throw new Exception("no positive dusk schedule");
				var before=Read(chosen.Value);
				SetBudget(0f);
				Main.dayTime=false; Main.time=1;
				Poll();
				RaidNightCheck("zero-at-nightfall-cancels-without-spend",!Scheduled().HasValue && !RaidSystem.ScheduledTonight && before.Equals(Read(chosen.Value)));

				Prepare();
				chosen=Scheduled();
				RaidNightCheck("dusk-reschedules-for-released-pool",chosen.HasValue && RaidSystem.ScheduledTonight);
				if(!chosen.HasValue) throw new Exception("no second positive dusk schedule");
				before=Read(chosen.Value);
				Release(chosen.Value);
				RaidNightCheck("scheduled-faction-now-empty",!RaidSystem.PoolHasEligible(chosen.Value));
				Main.dayTime=false; Main.time=1; Poll();
				RaidNightCheck("empty-at-nightfall-cancels-without-spend",!Scheduled().HasValue && !RaidSystem.ScheduledTonight && before.Equals(Read(chosen.Value)));

				Prepare();
				chosen=Scheduled();
				if(!chosen.HasValue) throw new Exception("no third positive dusk schedule");
				int priorId=RaidSystem.RaidId;
				Main.dayTime=false; Main.time=1; Poll();
				raidWaveSpawned=(int)rt.GetField("squadSpawned",inst).GetValue(raid); for(int i=0;i<30;i++) ModContent.GetInstance<DefenceSystem>().PostUpdateWorld(); Log($"RAIDNIGHT door control enabled={DefenceSystem.TowerDefenceActive} before={raidWaveOpenDoors} now={DoorStates()}"); RaidNightCheck("positive-wave-barricades-existing-doors",DefenceSystem.TowerDefenceActive && DoorStates() != raidWaveOpenDoors && DoorStates().Contains("closed"));
				RaidNightCheck("actual-positive-wave1",RaidSystem.IsRaidActive && RaidSystem.RaidId==priorId+1 && raidWaveSpawned>0);
				if(!RaidSystem.IsRaidActive || raidWaveSpawned<=0) throw new Exception("no actual positive wave1");
				raidWaveId=RaidSystem.RaidId;
				raidWaveCoins=CoinTotal();
				raidWaveStartTick=(int)Main.GameUpdateCount;
				Release(chosen.Value);
				raidWaveStarted=true;
				Log($"RAIDNIGHT WAVE recruited={raidWaveSpawned} id={raidWaveId} faction={chosen.Value}");
			}
			catch(Exception e) { raidNightFail++; Log("RAIDNIGHT EXCEPTION "+e); raidWaveDone=true; Log($"RAIDNIGHT DONE pass={raidNightPass} fail={raidNightFail}"); }
		}
		private static void RunRaidWaveCheck()
		{
			if(raidWaveDone || !raidWaveStarted) return;
			int now=(int)Main.GameUpdateCount;
			foreach(Player p in Main.player) if(p!=null && p.active && !p.dead) { p.immune=true; p.immuneTime=600; p.statLife=p.statLifeMax; }
			if(!raidWaveEnded && !RaidSystem.IsRaidActive)
			{
				raidWaveEnded=true; raidWaveEndTick=now;
				RaidNightCheck("released-wave-ends-without-reinforcements-or-kill-reward",RaidSystem.RaidId==raidWaveId && RaidSystem.LastSpawned==raidWaveSpawned && RaidSystem.LastKilled==0 && CoinTotal()==raidWaveCoins);
				Log($"RAIDNIGHT WAVE ended ticks={now-raidWaveStartTick} spawned={RaidSystem.LastSpawned} killed={RaidSystem.LastKilled} coins={CoinTotal()-raidWaveCoins}");
			}
			if(raidWaveEnded && now-raidWaveEndTick>=60)
			{
				RaidNightCheck("no-second-settlement-or-new-raid",!RaidSystem.IsRaidActive && RaidSystem.RaidId==raidWaveId && RaidSystem.LastKilled==0 && CoinTotal()==raidWaveCoins); RaidNightCheck("original-doors-restored", DoorStates()==raidWaveOpenDoors);
				raidWaveDone=true; Log($"RAIDNIGHT DONE pass={raidNightPass} fail={raidNightFail}");
			}
			else if(now-raidWaveStartTick>2400){raidWaveDone=true; raidNightFail++; Log("RAIDNIGHT FAIL released-wave-did-not-settle"); Log($"RAIDNIGHT DONE pass={raidNightPass} fail={raidNightFail}");}
		}

		private static void RunRaidGate()
		{
			const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
			const System.Reflection.BindingFlags stat = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
			int pass = 0, fail = 0;
			void Check(string name, bool ok) { if (ok) pass++; else fail++; Log($"RAIDGATE {(ok ? "PASS" : "FAIL")} {name}"); }
			var raid = ModContent.GetInstance<RaidSystem>();
			var ledger = ThreatLedger.Instance;
			var cfg = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			var rt = typeof(RaidSystem);
			var budget = rt.GetMethod("RaidBudget", instance);
			var launch = rt.GetMethod("StartRaid", instance);
			var decide = rt.GetMethod("FactionCanRaid", instance);
			var pools = (System.Collections.Generic.Dictionary<Faction,(short[] melee,short[] ranged,short[] flyer)>)rt.GetField("Pools", stat).GetValue(null);
			var arc = Enum.Parse(launch.GetParameters()[3].ParameterType, "West");
			float prior = cfg.RaidBudgetMultiplier;
			int Budget(Faction f) => (int)budget.Invoke(raid, new object[] {cfg,ledger,f});
			bool Decide(Faction f, out float score) { object[] args = {cfg,ledger,f,0f}; bool ret = (bool)decide.Invoke(raid,args); score = (float)args[3]; return ret; }
			bool Untouched(Faction f)
			{
				(int,int,int,float,bool,object,int,int) Read() => (RaidSystem.RaidId, (int)rt.GetField("lastRaidDay",instance).GetValue(raid), ledger.Of(f).LastRaidDay, ledger.Attention, RaidSystem.IsRaidActive, rt.GetField("leaderNpc",instance).GetValue(raid), (int)rt.GetField("squadSpawned",instance).GetValue(raid), RaidSystem.LastRaidNight);
				var before = Read();
				launch.Invoke(raid,new object[] {cfg,ledger,f,arc});
				return before.Equals(Read());
			}
			void SetBudget(float n) { cfg.RaidBudgetMultiplier = n; Presets.SyncCurrentFromConfig(Presets.CurrentPreset); }
			void Release(Faction f)
			{
				var p = pools[f];
				foreach (var group in new[] {p.melee,p.ranged,p.flyer})
					foreach (short id in group) AiSettingsSystem.SetSessionTypeRule(id, HostileSetting.Vanilla);
			}
			try
			{
				var a = Faction.Snow;
				var b = Faction.Wilds;
				SetBudget(1f);
				Check("positive-budget-eligible-control", Budget(b) >= 4 && RaidSystem.PoolHasEligible(a) && RaidSystem.PoolHasEligible(b));
				bool priorDecision = Decide(b, out float positiveScore);
				Check("positive-decision-control", priorDecision && positiveScore > 0f);
				SetBudget(0f);
				Check("zero-budget-with-recruits", Budget(b) == 0 && RaidSystem.PoolHasEligible(b));
				Check("zero-decision-veto", !Decide(b,out float zeroScore) && zeroScore == 0f);
				Check("zero-launch-untouched", Untouched(b));
				SetBudget(1f);
				Release(a);
				Check("mixed-empty-A-eligible-B", !RaidSystem.PoolHasEligible(a) && RaidSystem.PoolHasEligible(b) && Budget(b) >= 4 && Decide(b,out _));
				Check("empty-A-decision-veto", !Decide(a,out float emptyScore) && emptyScore == 0f);
				Check("empty-A-launch-untouched", Untouched(a));
				foreach (var f in pools.Keys) Release(f);
				bool allEmpty = true;
				foreach (var f in pools.Keys) allEmpty &= !RaidSystem.PoolHasEligible(f);
				Check("all-released-no-recruit-pools", allEmpty && Budget(b) >= 4);
				Check("all-released-launch-untouched", Untouched(b));
				// Empty first wave (#105): aborting an unstarted raid
				// restores every launch stamp and spends no attention,
				// where EndRaid would keep cooldowns/ID and spend 65%.
				{
					var abort = rt.GetMethod("AbortUnstartedRaid", instance);
					int stampDay = ledger.DayCount;
					rt.GetField("lastRaidDay",instance).SetValue(raid,stampDay);
					ledger.Of(b).LastRaidDay = stampDay;
					int priorId = RaidSystem.RaidId;
					rt.GetProperty("RaidId").GetSetMethod(true).Invoke(null,new object[] {priorId + 1});
					rt.GetProperty("LastRaidNight").GetSetMethod(true).Invoke(null,new object[] {stampDay + 1});
					rt.GetField("raidActive",instance).SetValue(raid,true);
					rt.GetProperty("IsRaidActive").GetSetMethod(true).Invoke(null,new object[] {true});
					float attentionBefore = ledger.Attention;
					int leaderScars = ledger.Of(b).Leader.Scars;
					abort.Invoke(raid,new object[] {ledger,b,stampDay - 9,stampDay - 8,priorId,stampDay - 7,false});
					Check("empty-first-wave-abort-restores-stamps",
						(int)rt.GetField("lastRaidDay",instance).GetValue(raid) == stampDay - 9
						&& ledger.Of(b).LastRaidDay == stampDay - 8
						&& RaidSystem.RaidId == priorId
						&& RaidSystem.LastRaidNight == stampDay - 7
						&& !RaidSystem.IsRaidActive
						&& !(bool)rt.GetField("raidActive",instance).GetValue(raid));
					Check("empty-first-wave-abort-spends-nothing",
						ledger.Attention == attentionBefore
						&& ledger.Of(b).Leader.Scars == leaderScars);
				}
			}
			catch (Exception e) { fail++; Log("RAIDGATE EXCEPTION " + e); }
			finally { AiSettingsSystem.ClearSession(); SetBudget(prior); }
			Log($"RAIDGATE DONE pass={pass} fail={fail}");
		}

		private static void Run()
		{
			if (!Enabled) return;
			if (RaidGateMode) return;
			if (HearingMode) { RunHearingFixtures(); return; }
			if (MiningNoiseMode) { RunMiningNoiseFixtures(); return; }
			if (ModCallMode) { RunModCallFixtures(); return; }
			if (PolicyMode) { RunPolicyFixtures(); return; }
			if (QuietGapMode) { RunQuietGapFixtures(); return; }
			if (PressureMode) { RunPressureFixtures(); return; }
			if (WoundMode) { RunWoundFixtures(); return; }
			if (LastStandMode) { RunLastStandFixtures(); return; }
			if (StrikeExitMode) { RunStrikeExitFixtures(); return; }
			if (ChargeMissMode) { RunChargeMissFixtures(); return; }
			if (RushGapMode) { RunRushGapFixtures(); return; }
			if (PhaseYieldMode) { RunPhaseYieldFixtures(); return; }
			if (StillnessMode) { RunStillnessFixtures(); return; }
			if (WatchExpiryMode) { RunWatchExpiryFixtures(); return; }
			if (WatchFacingMode) { RunWatchFacingFixtures(); return; }
			if (CatalogResetMode) { RunCatalogResetFixtures(); return; }
			if (SearchInputMode) { RunSearchInputFixtures(); return; }
			if (IdleLightMode) { RunIdleLightFixtures(); return; }
			if (DoorChoiceMode) { RunDoorChoiceFixtures(); return; }
			if (EventWeightMode) { RunEventWeightFixtures(); return; }
			if (LiveTrialMode) { RunLiveTrialFixtures(); return; }
			if (BrowserPerfMode) { RunBrowserPerfFixtures(); return; }
			if (WinningRuleMode) { RunWinningRuleFixtures(); return; }
			if (CatalogStartMode) { RunCatalogStartFixtures(); return; }
			if (DoorstepMode) { RunDoorstepFixtures(); return; }
			if (GrazeMode) { RunGrazeFixtures(); return; }
			if (PetOutingMode) { RunPetOutingFixtures(); return; }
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
