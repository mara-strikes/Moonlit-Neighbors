using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;

namespace MoonlitNeighbors.Common.NPCs
{
	internal sealed class DodgeEvidenceWindow
	{
		internal const int WindowTicks = 60 * 8;

		private int playerIndex = -1;
		private string playerKey = "";
		private int olderTick;
		private int newerTick;

		internal int Count { get; private set; }
		internal int PlayerIndex => playerIndex;
		internal string PlayerKey => playerKey;
		internal int LatestTick => Count == 2 ? newerTick : olderTick;

		internal void Reset()
		{
			playerIndex = -1;
			playerKey = "";
			olderTick = 0;
			newerTick = 0;
			Count = 0;
		}

		internal void Prune(int now)
		{
			if (Count == 2 && now - olderTick > WindowTicks)
			{
				olderTick = newerTick;
				newerTick = 0;
				Count = 1;
			}
			if (Count > 0 && now - LatestTick > WindowTicks)
				Reset();
		}

		internal bool Record(int targetIndex, string targetKey, int now)
		{
			Prune(now);
			if (playerIndex != targetIndex || playerKey != targetKey)
			{
				Reset();
				playerIndex = targetIndex;
				playerKey = targetKey ?? "";
			}
			if (Count > 0 && LatestTick == now)
				return false;

			if (Count == 0)
			{
				olderTick = now;
				Count = 1;
			}
			else if (Count == 1)
			{
				newerTick = now;
				Count = 2;
			}
			else
			{
				olderTick = newerTick;
				newerTick = now;
			}
			return true;
		}
	}

	internal static class DodgeEvidenceRules
	{
		internal static bool CountsAsJumpDodge(bool groundedAtShot,
			bool jumpedUpward, bool airborneAtPass, bool plausibleShot,
			bool blocked, bool hit, bool teleported, bool inFlight) =>
			groundedAtShot && jumpedUpward && airborneAtPass &&
			plausibleShot && !blocked && !hit && !teleported && !inFlight;

		internal static Rectangle GroundedCounterfactual(
			Rectangle shotHitbox, Rectangle currentHitbox) =>
			new Rectangle(currentHitbox.X,
				shotHitbox.Bottom - currentHitbox.Height,
				currentHitbox.Width, currentHitbox.Height);

		internal static bool SegmentIntersectsRectangle(Vector2 start,
			Vector2 end, Rectangle rectangle)
		{
			float tMin = 0f;
			float tMax = 1f;
			float dx = end.X - start.X;
			float dy = end.Y - start.Y;
			return Clip(-dx, start.X - rectangle.Left, ref tMin, ref tMax) &&
				Clip(dx, rectangle.Right - start.X, ref tMin, ref tMax) &&
				Clip(-dy, start.Y - rectangle.Top, ref tMin, ref tMax) &&
				Clip(dy, rectangle.Bottom - start.Y, ref tMin, ref tMax);
		}

		private static bool Clip(float p, float q, ref float tMin,
			ref float tMax)
		{
			if (Math.Abs(p) < 0.0001f)
				return q >= 0f;
			float ratio = q / p;
			if (p < 0f)
			{
				if (ratio > tMax)
					return false;
				if (ratio > tMin)
					tMin = ratio;
			}
			else
			{
				if (ratio < tMin)
					return false;
				if (ratio < tMax)
					tMax = ratio;
			}
			return true;
		}
	}

	public class DodgeEvidenceGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		private static long nextSpawnId;
		private long spawnId;
		private DodgeEvidenceWindow window;

		internal long SpawnId => spawnId;
		internal int ObservationCount => window?.Count ?? 0;

		private void ResetState()
		{
			spawnId = 0;
			window?.Reset();
			window = null;
		}

		internal void ResetEvidence()
		{
			window?.Reset();
			window = null;
		}

		internal void ResetWorldState() => ResetState();

		internal bool RecordObservation(NPC npc, Player target, int now)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient ||
				!DodgeEvidenceGlobalProjectile.IsEligibleShooter(npc) ||
				target == null || !target.active || target.dead ||
				npc.target != target.whoAmI ||
				!DodgeEvidenceGlobalProjectile.IsVisibleTarget(npc, target))
				return false;
			if (window == null)
				window = new DodgeEvidenceWindow();
			return window.Record(target.whoAmI,
				target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey, now);
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source)
		{
			ResetState();
			if (npc.type == NPCID.SkeletonArcher)
				spawnId = ++nextSpawnId;
		}

		public override void OnKill(NPC npc) => ResetEvidence();

		public override void PostAI(NPC npc)
		{
			if (window == null || window.Count == 0)
				return;
			int now = (int)Main.GameUpdateCount;
			window.Prune(now);
			if (window.Count == 0)
				return;

			int targetIndex = window.PlayerIndex;
			if (npc.type != NPCID.SkeletonArcher ||
				targetIndex < 0 || targetIndex >= Main.maxPlayers ||
				npc.target != targetIndex)
			{
				ResetEvidence();
				return;
			}

			Player target = Main.player[targetIndex];
			if (target == null || !target.active || target.dead ||
				target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey !=
					window.PlayerKey ||
				!DodgeEvidenceGlobalProjectile.IsEligibleShooter(npc) ||
				!DodgeEvidenceGlobalProjectile.IsVisibleTarget(npc, target))
				ResetEvidence();
		}

		internal static void ResetSpawnSequence() => nextSpawnId = 0;
	}

	public class DodgeEvidenceGlobalProjectile : GlobalProjectile
	{
		private const int MaxFlightTicks = 60 * 3;
		private const float MinJumpClearance = 12f;
		private const float MaxTeleportStep = 64f;

		public override bool InstancePerEntity => true;

		public override bool AppliesToEntity(Projectile projectile,
			bool lateInstantiation) =>
			projectile.hostile && !projectile.friendly && projectile.damage > 0;

		private bool tracking;
		private bool jumpedUpward;
		private bool blocked;
		private bool teleported;
		private int shooterIndex = -1;
		private long shooterSpawnId;
		private int targetIndex = -1;
		private string targetKey = "";
		private int shotTick;
		private Rectangle targetHitboxAtShot;
		private Vector2 targetCenterAtShot;
		private Vector2 previousTargetCenter;
		private Vector2 previousProjectileCenter;
		private Vector2 initialDirection;

		private void ResetState()
		{
			tracking = false;
			jumpedUpward = false;
			blocked = false;
			teleported = false;
			shooterIndex = -1;
			shooterSpawnId = 0;
			targetIndex = -1;
			targetKey = "";
			shotTick = 0;
			targetHitboxAtShot = Rectangle.Empty;
			targetCenterAtShot = Vector2.Zero;
			previousTargetCenter = Vector2.Zero;
			previousProjectileCenter = Vector2.Zero;
			initialDirection = Vector2.Zero;
		}

		public override void SetDefaults(Projectile projectile) => ResetState();

		public override void OnSpawn(Projectile projectile, IEntitySource source)
		{
			ResetState();
			if (Main.netMode == NetmodeID.MultiplayerClient ||
				!(source is EntitySource_Parent parent) ||
				!(parent.Entity is NPC shooter) ||
				!IsEligibleShooter(shooter) ||
				!projectile.hostile || projectile.friendly ||
				projectile.trap || projectile.damage <= 0 ||
				projectile.velocity.LengthSquared() < 1f)
				return;

			int index = shooter.target;
			if (index < 0 || index >= Main.maxPlayers)
				return;
			Player target = Main.player[index];
			if (!IsValidGroundTarget(shooter, target) ||
				!ShotCouldReachTarget(projectile, target))
				return;

			DodgeEvidenceGlobalNPC shooterState =
				shooter.GetGlobalNPC<DodgeEvidenceGlobalNPC>();
			if (shooterState.SpawnId == 0)
				return;

			tracking = true;
			shooterIndex = shooter.whoAmI;
			shooterSpawnId = shooterState.SpawnId;
			targetIndex = target.whoAmI;
			targetKey = target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
			shotTick = (int)Main.GameUpdateCount;
			targetHitboxAtShot = target.Hitbox;
			targetCenterAtShot = target.Center;
			previousTargetCenter = target.Center;
			previousProjectileCenter = projectile.Center;
			initialDirection = Vector2.Normalize(projectile.velocity);
		}

		public override void PostAI(Projectile projectile)
		{
			if (!tracking)
				return;
			if (Main.netMode == NetmodeID.MultiplayerClient ||
				!projectile.active)
			{
				ResetState();
				return;
			}

			int now = (int)Main.GameUpdateCount;
			if (now - shotTick > MaxFlightTicks ||
				shooterIndex < 0 || shooterIndex >= Main.maxNPCs ||
				targetIndex < 0 || targetIndex >= Main.maxPlayers)
			{
				ResetState();
				return;
			}

			NPC shooter = Main.npc[shooterIndex];
			Player target = Main.player[targetIndex];
			if (shooter == null || !shooter.active ||
				shooter.whoAmI != shooterIndex ||
				shooter.target != targetIndex ||
				shooter.GetGlobalNPC<DodgeEvidenceGlobalNPC>().SpawnId !=
					shooterSpawnId ||
				!IsEligibleShooter(shooter) ||
				target == null || !target.active || target.dead ||
				target.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey !=
					targetKey ||
				target.wingsLogic > 0 || target.mount.Active ||
				!IsVisibleTarget(shooter, target))
			{
				ResetState();
				return;
			}

			if (Vector2.DistanceSquared(target.Center, previousTargetCenter) >
				MaxTeleportStep * MaxTeleportStep)
				teleported = true;
			previousTargetCenter = target.Center;

			bool airborne = !IsGrounded(target);
			if (target.velocity.Y < -1f &&
				target.Center.Y <= targetCenterAtShot.Y - MinJumpClearance)
				jumpedUpward = true;

			// A contact during flight is not a dodge, even if immunity
			// or another mod prevented damage.
			Rectangle projectileSweep = Expand(target.Hitbox,
				projectile.width / 2 + 2, projectile.height / 2 + 2);
			if (DodgeEvidenceRules.SegmentIntersectsRectangle(
				previousProjectileCenter, projectile.Center, projectileSweep))
			{
				ResetState();
				return;
			}

			Rectangle groundedCounterfactual =
				DodgeEvidenceRules.GroundedCounterfactual(
					targetHitboxAtShot, target.Hitbox);
			bool plausibleAtCurrentX =
				DodgeEvidenceRules.SegmentIntersectsRectangle(
					previousProjectileCenter, projectile.Center,
					Expand(groundedCounterfactual,
						projectile.width / 2 + 2, projectile.height / 2 + 2));
			if (now > shotTick && plausibleAtCurrentX)
			{
				Vector2 direction = projectile.velocity;
				bool deflected = direction.LengthSquared() < 1f ||
					Vector2.Dot(Vector2.Normalize(direction), initialDirection) < 0.75f;
				blocked = blocked || deflected;
				bool counts = DodgeEvidenceRules.CountsAsJumpDodge(
					groundedAtShot: true,
					jumpedUpward: jumpedUpward,
					airborneAtPass: airborne,
					plausibleShot: true,
					blocked: blocked,
					hit: false,
					teleported: teleported,
					inFlight: target.wingsLogic > 0);
				if (counts)
					shooter.GetGlobalNPC<DodgeEvidenceGlobalNPC>()
						.RecordObservation(shooter, target, now);
				ResetState();
				return;
			}

			previousProjectileCenter = projectile.Center;
		}

		public override void OnHitNPC(Projectile projectile, NPC target,
			NPC.HitInfo hitInfo, int damageDone)
		{
			if (tracking)
				ResetState();
		}

		public override void OnHitPlayer(Projectile projectile, Player target,
			Player.HurtInfo info)
		{
			if (tracking)
				ResetState();
		}

		public override void OnKill(Projectile projectile, int timeLeft) =>
			ResetState();

		internal static bool IsSupportedShooterType(int npcType) =>
			npcType == NPCID.SkeletonArcher;

		internal static bool IsEligibleShooter(NPC shooter)
		{
			if (shooter == null || !shooter.active ||
				!IsSupportedShooterType(shooter.type) ||
				!BehaviourSystem.Usable(shooter) ||
				TraitClassifier.EventActive())
				return false;
			MoonlitNeighborsServerConfig config =
				ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (config == null || config.Level == MoonlitNeighborsLevel.Calm)
				return false;

			EnemyTraits traits = TraitClassifier.Classify(shooter);
			if (traits.Handling != Handling.Steerable ||
				traits.IsEventEnemy || traits.IsSegment)
				return false;
			bool leader = shooter.GetGlobalNPC<MoraleGlobalNPC>().IsLeader ||
				shooter.GetGlobalNPC<RaidNPC>().IsLeader;
			return !AiPolicy.Resolve(shooter, traits, leader,
				HostileSetting.Inherit).Released;
		}

		internal static bool IsVisibleTarget(NPC shooter, Player target)
		{
			if (shooter == null || target == null || !target.active ||
				target.dead)
				return false;
			if (!Collision.CanHitLine(shooter.position, shooter.width,
				shooter.height, target.position, target.width, target.height))
				return false;
			if (!Perception.Enabled)
				return true;
			PerceptionState state = Perception.Evaluate(shooter, target).State;
			return state == PerceptionState.Perceived ||
				state == PerceptionState.Disabled;
		}

		private static bool IsValidGroundTarget(NPC shooter, Player target) =>
			target != null && target.active && !target.dead &&
			target.wingsLogic <= 0 && !target.mount.Active &&
			IsGrounded(target) &&
			IsVisibleTarget(shooter, target);

		private static bool IsGrounded(Player target) =>
			Math.Abs(target.velocity.Y) < 0.01f;

		private static bool ShotCouldReachTarget(Projectile projectile,
			Player target)
		{
			float speed = projectile.velocity.Length();
			float distance = Vector2.Distance(projectile.Center, target.Center);
			if (speed < 1f || distance < 1f)
				return false;
			float ticks = MathHelper.Clamp(distance / speed + 2f,
				1f, MaxFlightTicks);
			Vector2 end = projectile.Center + projectile.velocity * ticks;
			Rectangle targetBox = Expand(target.Hitbox,
				projectile.width / 2 + 2, projectile.height / 2 + 2);
			return DodgeEvidenceRules.SegmentIntersectsRectangle(
				projectile.Center, end, targetBox);
		}

		private static Rectangle Expand(Rectangle rectangle,
			int horizontal, int vertical) =>
			new Rectangle(rectangle.X - horizontal,
				rectangle.Y - vertical,
				rectangle.Width + horizontal * 2,
				rectangle.Height + vertical * 2);
	}

	public class DodgeEvidenceSystem : ModSystem
	{
		public override void OnWorldUnload()
		{
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				// Globals may already be unregistered during
				// unload; a missing instance has nothing to reset.
				if (npc != null && npc.TryGetGlobalNPC(
					out DodgeEvidenceGlobalNPC state))
					state.ResetWorldState();
			}
			DodgeEvidenceGlobalNPC.ResetSpawnSequence();
		}
	}
}
