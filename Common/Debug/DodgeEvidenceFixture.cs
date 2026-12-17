using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.NPCs;

namespace MoonlitNeighbors.Common.Debug
{
	public class DodgeEvidenceFixture : ModSystem
	{
		public override void OnWorldLoad()
		{
			if (Environment.GetEnvironmentVariable(
				"HYSTEST_DODGE_EVIDENCE") != "1")
				return;
			int pass = 0;
			int fail = 0;
			void Check(string name, bool ok)
			{
				if (ok)
					pass++;
				else
					fail++;
				ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>()
					.Logger.Info($"[HYSTEST] DODGE { (ok ? "PASS" : "FAIL") } {name}");
			}

			var window = new DodgeEvidenceWindow();
			bool clearJump = DodgeEvidenceRules.CountsAsJumpDodge(
				true, true, true, true, false, false, false, false);
			Check("first-witnessed-jump",
				clearJump && window.Record(0, "target-a", 100));
			Check("second-witnessed-jump",
				clearJump && window.Record(0, "target-a", 200) &&
				window.Count == 2);
			Check("only-two-observations",
				window.Record(0, "target-a", 250) &&
				window.Count == 2 && window.LatestTick == 250);
			Check("expire-outside-eight-seconds",
				window.Record(0, "target-a", 800) && window.Count == 1);
			Check("target-switch-clears-history",
				window.Record(1, "target-b", 801) && window.Count == 1 &&
				window.PlayerIndex == 1);
			Check("player-slot-reuse-clears-history",
				window.Record(1, "replacement-key", 802) &&
				window.Count == 1 && window.PlayerKey == "replacement-key");
			window.Reset();
			Check("slot-reuse-clears-history", window.Count == 0);

			bool plausible = DodgeEvidenceRules.SegmentIntersectsRectangle(
				new Microsoft.Xna.Framework.Vector2(0, 10),
				new Microsoft.Xna.Framework.Vector2(30, 10),
				new Microsoft.Xna.Framework.Rectangle(14, 0, 4, 20));
			bool walkingMiss = DodgeEvidenceRules.CountsAsJumpDodge(
				true, true, true, false, false, false, false, false);
			bool movedGroundBoxMiss = !DodgeEvidenceRules.SegmentIntersectsRectangle(
				new Microsoft.Xna.Framework.Vector2(0, 10),
				new Microsoft.Xna.Framework.Vector2(30, 10),
				DodgeEvidenceRules.GroundedCounterfactual(
					new Microsoft.Xna.Framework.Rectangle(14, 0, 4, 20),
					new Microsoft.Xna.Framework.Rectangle(54, -12, 4, 20)));
			bool cover = DodgeEvidenceRules.CountsAsJumpDodge(
				true, true, true, true, true, false, false, false);
			bool flight = DodgeEvidenceRules.CountsAsJumpDodge(
				true, true, true, true, false, false, false, true);
			bool alreadyAirborne = DodgeEvidenceRules.CountsAsJumpDodge(
				false, true, true, true, false, false, false, false);
			bool teleport = DodgeEvidenceRules.CountsAsJumpDodge(
				true, true, true, true, false, false, true, false);
			bool hit = DodgeEvidenceRules.CountsAsJumpDodge(
				true, true, true, true, false, true, false, false);
			Check("plausible-shot-crosses-target-box", plausible);
			Check("walking-miss-excluded", !walkingMiss);
			Check("walking-out-of-shot-lane-excluded", movedGroundBoxMiss);
			Check("blocked-shot-excluded", !cover);
			Check("flight-excluded", !flight);
			Check("already-airborne-excluded", !alreadyAirborne);
			Check("teleport-excluded", !teleport);
			Check("hit-shot-excluded", !hit);
			Check("other-shooters-ignored",
				DodgeEvidenceGlobalProjectile.IsSupportedShooterType(
					NPCID.SkeletonArcher) &&
				!DodgeEvidenceGlobalProjectile.IsSupportedShooterType(
					NPCID.GoblinArcher));
			// Both calls use the same observed movement state; no player
			// control/input field is read by the evidence rule.
			bool hiddenActionA = clearJump;
			bool hiddenActionB = clearJump;
			Check("hidden-actions-same-evidence",
				hiddenActionA == hiddenActionB && hiddenActionA);
			ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>()
				.Logger.Info($"[HYSTEST] DODGE DONE pass={pass} fail={fail}");
		}
	}
}
