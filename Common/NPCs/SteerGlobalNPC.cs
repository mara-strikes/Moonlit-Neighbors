using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	public enum SteerPriority
	{
		Ambient = 0, // skirmish, far-pressure: first to be overwritten
		Normal = 1,  // behaviour spacing/stalking
		High = 2,    // raid cohesion, repositioning
		Critical = 3 // flee, panic, scout/leader retreat
	}

	// Who issued the live steer. Priority alone cannot tell a
	// refresh of your own order from a rival order at the same
	// priority (panic frenzy vs morale flee are both Critical and
	// opposite; skirmish vs far-pressure are both Ambient), so
	// ownership is part of the arbitration: an equal-priority
	// order only overwrites a live steer from the same owner.
	// None is the legacy/unowned lane (morale flee, test harness);
	// it is still protected from equal-priority takeover, and the
	// parameterless ClearSteer only clears None-owned steers.
	public enum SteerOwner
	{
		None,
		Behaviour,   // tactics, reposition, panic, cohesion
		Skirmish,    // ambient faction theatre
		FarPressure, // async-multiplayer local pressure
		Sauce,       // ambient watcher presence (Sauce.cs)
		Affinity,    // environmental taste / mutual darkness (Affinities.cs)
		Scent,       // pheromone gradient drift (Scent.cs)
		Hearing,     // noise investigation, coarse anchor (Hearing.cs)
		MoraleCower, // morale cover-seeking (MoraleSystem.cs)
		Territory,   // home-range leash (TerritorySystem.cs)
		IdleLight    // idle light seeking (IdleLight.cs, #149)
	}

	public enum SteerMode
	{
		None,
		BiasToward, // drift toward a point (entry arc, regroup, scout path)
		BiasAway,   // drift away from a point (retreat, flee, scatter)
		HoldRange   // keep roughly this distance from a point (spitters)
	}

	// Steer, don't drive. We never replace enemy AI and never write
	// npc.ai[]. PostAI applies a capped velocity bias on top of whatever
	// the enemy's own AI (vanilla or modded) already decided. If the bias
	// and the AI disagree, the AI mostly wins; that is the point. This is
	// what lets Moonlit Neighbors sit in a 100+ mod stack without fighting it.
	public class SteerGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		// Hard caps from the planning consensus. Do not raise casually:
		// w <= 0.35 of cruise speed as bias authority, speed stays near
		// the enemy's own cruise.
		public const float MaxWeight = 0.35f;
		private const float MaxAccelPerTick = 0.14f;

		private SteerMode mode = SteerMode.None;
		private Vector2 anchor;
		private float weight;
		private float holdDistance;
		private int expiryTick;
		private SteerPriority priority;
		private SteerOwner owner;
		private float cruiseSpeed; // observed, smoothed
		// Cached nearest-player-idle verdict (#50): idle is an
		// 8-second state, re-asking every tick per ambient NPC
		// was the hot path. Rechecked on a stagger, 30 ticks.
		private bool idleCached;
		private int idleRecheckTick;
		private bool policyReleased;
		private int releaseCheckTick = -1000;
		private int releaseRevision = -1;
		private int yieldUntilTick;

		// Slot reuse must never inherit steer/cruise state (#37).
		private void ResetState()
		{
			mode = SteerMode.None;
			anchor = Vector2.Zero;
			weight = 0f;
			holdDistance = 0f;
			expiryTick = 0;
			priority = SteerPriority.Ambient;
			owner = SteerOwner.None;
			cruiseSpeed = 0f;
			idleCached = false;
			idleRecheckTick = 0;
			policyReleased = false;
			releaseCheckTick = -1000;
			releaseRevision = -1;
			yieldUntilTick = 0;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		// Live means unexpired: an expired steer that PostAI has
		// not swept yet must not count as steering for exclusions
		// or caps in other systems.
		public bool IsSteering =>
			mode != SteerMode.None &&
			(int)Main.GameUpdateCount < expiryTick;
		public SteerMode Mode => IsSteering ? mode : SteerMode.None;
		public SteerPriority Priority =>
			IsSteering ? priority : SteerPriority.Ambient;
		public SteerOwner Owner => IsSteering ? owner : SteerOwner.None;

		// Director/morale entry point. Weight is clamped; duration
		// in ticks. Returns whether the order was accepted, so
		// callers counting pairs/caps only count steers that
		// actually landed.
		//
		// Arbitration against a live steer:
		//  - lower priority never overwrites, even its own owner;
		//  - equal priority overwrites only the same owner's steer
		//    (a refresh), never a rival's. First order wins until
		//    it expires, which is what stops panic-vs-flee and
		//    skirmish-vs-far-pressure flip-flopping every think;
		//  - higher priority preempts regardless of owner.
		// Scripted-phase yield (#174): a registered modded
		// enemy in a phase its own AI must fully own can ask
		// Moonlit to stand down for a bounded window
		// (PhaseYield: 1..600 ticks, 0 releases early, a
		// second request only extends). While yielded, no
		// new steer lands, PostAI applies no bias or homing
		// damp, and the targeting/ecology gates that read
		// IsYielded (BehaviourSystem.Usable, RaidSystem,
		// Defence, Appetite, PreyMatrix, ProbeSystem) make
		// no new decisions for this instance. A same-type
		// sibling keeps its own state; slot reuse resets
		// it (ResetState). Resume after expiry goes through
		// the ordinary fresh-eligibility gates, so a
		// permanent OptOut or player Vanilla release that
		// landed during the pause stays stronger.
		public static bool IsYielded(NPC npc) =>
			npc != null && npc.active &&
			PhaseYield.IsYieldedAt(
				npc.GetGlobalNPC<SteerGlobalNPC>().yieldUntilTick,
				(int)Main.GameUpdateCount);

		public static bool RequestPhaseYield(ModNPC actor, int ticks)
		{
			// Server/singleplayer only: steering is
			// authoritative there, and a client request must
			// not suspend anything locally either.
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return false;
			NPC npc = actor?.NPC;
			// Instance identity, not type identity: the
			// caller must still be the ModNPC living in this
			// slot. A stale actor whose slot was reused by
			// a replacement (same type or not) is refused,
			// so it can never yield its successor.
			if (npc == null || !npc.active || npc.life <= 0 ||
				npc.ModNPC != actor || actor.Type != npc.type)
				return false;
			// Registered opt-in only: unknown content stays
			// on the conservative ambient fallback and cannot
			// suspend decisions it never joined. (An author
			// who wants hands-off entirely uses OptOut,
			// which needs no yield and always wins.)
			if (!TraitClassifier.Classify(npc).IsRegistered)
				return false;
			var steer = npc.GetGlobalNPC<SteerGlobalNPC>();
			if (!PhaseYield.TryApply(steer.yieldUntilTick,
				(int)Main.GameUpdateCount, ticks,
				out int until))
				return false;
			steer.yieldUntilTick = until;
			ClearAllSteers(npc);
			return true;
		}

		public static bool SetSteer(NPC npc, SteerMode mode, Vector2 anchor,
			float weight, int durationTicks, float holdDistance = 0f,
			SteerPriority priority = SteerPriority.Normal,
			SteerOwner owner = SteerOwner.None,
			Player perceivedTarget = null)
		{
			if (npc == null || !npc.active || mode == SteerMode.None)
				return false;
			if (IsYielded(npc))
				return false;
			if (float.IsNaN(anchor.X) || float.IsNaN(anchor.Y) ||
				float.IsInfinity(anchor.X) || float.IsInfinity(anchor.Y) ||
				float.IsNaN(weight) || float.IsInfinity(weight))
				return false;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling == Handling.Exempt || traits.IsSegment ||
				traits.IsEventEnemy)
				return false;
			// Policy release (#75): a type set to Vanilla (or
			// otherwise released by the resolver) accepts no
			// steer from any system: behaviour, morale, scent,
			// affinities, sauce, skirmishes and far pressure all
			// issue through here, so this one gate releases them
			// all at the next order after an accepted revision.
			if (AiPolicy.Resolve(npc, traits).Released)
				return false;
			// Hearing orders are exempt by design: their anchor is a
			// coarse cell the NPC itself detected by ear, never an
			// exact player position, so they cannot reveal anyone.
			// Central perception gate (defence in depth): an
			// order anchored on a player this enemy cannot
			// perceive is rejected, whoever issued it. BiasAway
			// (flee/panic) and Affinity/Sauce lost-track orders
			// are exempt: leaving and walking to last-seen are
			// always legitimate. LostTrack orders must anchor
			// near last-seen, not on exact position.
			if ((owner == SteerOwner.Behaviour ||
				 owner == SteerOwner.FarPressure) &&
				mode != SteerMode.BiasAway && Perception.Enabled)
			{
				for (int i = 0; i < Main.maxPlayers; i++)
				{
					Player pl = Main.player[i];
					if (pl == null || !pl.active || pl.dead)
						continue;
					if (Vector2.DistanceSquared(anchor, pl.Center) >
						260f * 260f)
						continue;
					PerceptionVerdict pv = Perception.Evaluate(npc, pl);
					if (pv.State == PerceptionState.Unperceived)
						return false;
					if (pv.State == PerceptionState.LostTrack &&
						Vector2.DistanceSquared(anchor, pv.LastSeenCenter) >
						260f * 260f)
						return false;
				}
			}
			var steer = npc.GetGlobalNPC<SteerGlobalNPC>();
			if (steer.IsSteering &&
				(priority < steer.priority ||
				 (priority == steer.priority && owner != steer.owner)))
				return false;
			// Unknown/ambient enemies only ever get the gentlest bias,
			// and never a flee order (morale enforces that too).
			float cap = traits.Handling == Handling.AmbientOnly ? 0.12f : MaxWeight;

			steer.priority = priority;
			steer.owner = owner;
			steer.mode = mode;
			steer.anchor = anchor;
			steer.weight = MathHelper.Clamp(weight, 0f, cap);
			steer.holdDistance = float.IsNaN(holdDistance) ||
				float.IsInfinity(holdDistance)
				? 0f
				: Math.Max(0f, holdDistance);
			steer.expiryTick = (int)Main.GameUpdateCount + Math.Max(1, durationTicks);
			return true;
		}

		// Owned clear: a system may only cancel its own steer.
		// Morale expiry, for example, must not cancel a panic
		// steer that legitimately replaced its flee order.
		public static void ClearSteer(NPC npc, SteerOwner owner)
		{
			if (npc == null)
				return;
			var steer = npc.GetGlobalNPC<SteerGlobalNPC>();
			if (steer.owner != owner)
				return;
			steer.mode = SteerMode.None;
			steer.priority = SteerPriority.Ambient;
			steer.owner = SteerOwner.None;
		}

		// Legacy parameterless clear, kept for existing callers
		// (morale flee expiry): clears only unowned steers, which
		// is exactly the lane those callers issue in. It can no
		// longer cancel another system's order.
		public static void ClearSteer(NPC npc) =>
			ClearSteer(npc, SteerOwner.None);

		// Release sweep (#75): policy release overrides ownership.
		// A Vanilla type must stop being steered at its next AI
		// update even if the live order belongs to another
		// system; ownership arbitration exists to stop rival
		// systems fighting, not to keep a released NPC steered.
		public static void ClearAllSteers(NPC npc)
		{
			if (npc == null)
				return;
			var steer = npc.GetGlobalNPC<SteerGlobalNPC>();
			steer.mode = SteerMode.None;
			steer.priority = SteerPriority.Ambient;
			steer.owner = SteerOwner.None;
		}

		public override void PostAI(NPC npc)
		{
			// Steering is authoritative. Clients see synced velocity.
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			// Policy release (#75): a released NPC is entirely
			// vanilla, including its homing. The verdict is
			// cached and rechecked on a 20-tick stagger (and on
			// any policy revision), so the per-tick cost for a
			// normal NPC stays a field read.
			if ((int)Main.GameUpdateCount - releaseCheckTick >= 20 ||
				releaseRevision != AiPolicy.Revision)
			{
				releaseCheckTick = (int)Main.GameUpdateCount;
				releaseRevision = AiPolicy.Revision;
				policyReleased = AiPolicy.Resolve(npc,
					TraitClassifier.Classify(npc)).Released;
			}
			if (policyReleased)
			{
				if (mode != SteerMode.None)
					ClearAllSteers(npc);
				return;
			}
			if ((int)Main.GameUpdateCount < yieldUntilTick)
				return; // scripted phase owns this NPC entirely
			if (mode == SteerMode.None)
			{
				// No steer order: vanilla homing still gets
				// damped against an unperceived player. This
				// is the enforcement half of mutual darkness.
				Perception.DampVanillaHoming(npc);
				return;
			}
			if ((int)Main.GameUpdateCount >= expiryTick || !npc.active)
			{
				mode = SteerMode.None;
				Perception.DampVanillaHoming(npc);
				return;
			}

			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling == Handling.Exempt)
			{
				mode = SteerMode.None;
				return;
			}

			// AFK farm friendly: ambient steering does not apply while
			// the nearest player is idle/stationary. Fleeing scouts and
			// leaders (BiasAway at high weight) are exempt from this;
			// morale only issues those in raid/probe contexts anyway.
			if (traits.Handling == Handling.AmbientOnly)
			{
				int now = (int)Main.GameUpdateCount;
				if (now >= idleRecheckTick)
				{
					idleCached = MoraleSystem.NearestPlayerIdle(npc.Center);
					// Stagger rechecks across NPCs so a screen
					// of ambient enemies does not all re-ask on
					// the same tick.
					idleRecheckTick = now + 30 + npc.whoAmI % 30;
				}
				if (idleCached)
					return;
			}

			// Track the enemy's own cruise speed so bias authority and
			// final speed stay proportional to what it already does.
			// Horizontal only, and spike-rejecting (#51): total
			// velocity includes knockback, dashes, and falls, and
			// the old ratchet (never sample below 0.995x cruise)
			// licensed flee speeds no vanilla enemy has. A sample
			// far above the established cruise is somebody else's
			// physics, not this enemy's legs; ignore it. Samples
			// below cruise pull it back down, so an inflated
			// estimate decays instead of sticking.
			float speed = Math.Abs(npc.velocity.X);
			if (traits.Movement != MovementFamily.Ground)
				speed = Math.Min(npc.velocity.Length(),
					Math.Abs(npc.velocity.X) + Math.Abs(npc.velocity.Y) * 0.5f);
			if (speed > 0.1f)
			{
				if (cruiseSpeed <= 0f)
					// First sample could still be a knockback;
					// cap the seed at a plausible cruise and let
					// honest samples move it from there.
					cruiseSpeed = Math.Min(speed, 5f);
				else if (speed <= cruiseSpeed * 1.5f + 0.5f)
					cruiseSpeed = MathHelper.Lerp(cruiseSpeed, speed, 0.05f);
			}
			float cruise = MathHelper.Clamp(cruiseSpeed, 1.5f, 7f);

			Vector2 toAnchor = anchor - npc.Center;
			float dist = toAnchor.Length();
			if (dist < 8f && mode == SteerMode.BiasToward)
			{
				mode = SteerMode.None;
				// Arriving at an investigation anchor must not restore vanilla homing.
				Perception.DampVanillaHoming(npc);
				return;
			}
			Vector2 dir = dist > 0.01f ? toAnchor / dist : Vector2.Zero;

			Vector2 desired;
			// Ground types: horizontal bias only. A 2D desired
			// velocity pushed fleeing ground enemies up/down
			// slopes with vertical authority vanilla never gave
			// them (#51); gravity and jumping stay vanilla's.
			if (traits.Movement == MovementFamily.Ground)
				dir = Math.Abs(dir.X) > 0.01f
					? new Vector2(Math.Sign(dir.X), 0f) : Vector2.Zero;
			switch (mode)
			{
				case SteerMode.BiasToward:
					desired = dir * cruise;
					break;
				case SteerMode.BiasAway:
					desired = -dir * cruise;
					break;
				case SteerMode.HoldRange:
					float err = dist - holdDistance;
					desired = dir * MathHelper.Clamp(err / 160f, -1f, 1f) * cruise;
					break;
				default:
					return;
			}

			// Coarse sensory anchors are legitimate even without visual contact.
			// Damp vanilla homing before their bounded bias, not the bias itself.
			bool investigation = mode == SteerMode.BiasToward &&
				(owner == SteerOwner.Hearing || owner == SteerOwner.Scent);
			if (investigation)
				Perception.DampVanillaHoming(npc);

			// Capped bias: nudge velocity toward desired, never set it.
			Vector2 delta = (desired - npc.velocity) * weight * 0.10f;
			if (traits.Movement == MovementFamily.Ground)
				delta.Y = 0f; // never brake a fall or a jump
			float maxDelta = MaxAccelPerTick * (0.35f + weight);
			if (delta.Length() > maxDelta)
				delta = Vector2.Normalize(delta) * maxDelta;
			npc.velocity += delta;

			// Speed cap near own cruise, horizontal only for ground
			// types and never truncating a fall, knockback, or dash:
			// if vanilla already had it moving faster than the cap
			// before our bias, that speed is vanilla's business.
			float cap = cruise * (mode == SteerMode.BiasAway ? 1.25f : 1.10f);
			if (traits.Movement == MovementFamily.Ground)
			{
				if (Math.Abs(npc.velocity.X) > cap &&
					Math.Abs(npc.velocity.X) <= cap + MaxAccelPerTick)
					npc.velocity.X = Math.Sign(npc.velocity.X) * cap;
			}
			else if (npc.velocity.Y >= -cap)
			{
				// Flyers/swimmers: cap total only when not in a
				// knockback/dash spike (pre-bias speed near cruise).
				float newSpeed = npc.velocity.Length();
				if (newSpeed > cap && newSpeed <= cap + MaxAccelPerTick * 2f)
					npc.velocity *= cap / newSpeed;
			}

			// After our bias: vanilla's own homing component
			// toward an unperceived player does not survive
			// the tick either. Flee/away velocity is untouched
			// (damp only removes toward-player component).
			if (!investigation)
				Perception.DampVanillaHoming(npc);

			// Face travel direction for ground humanoids so fleeing
			// does not moonwalk. Direction only, never ai[].
			if (traits.Movement == MovementFamily.Ground && Math.Abs(npc.velocity.X) > 0.4f)
				npc.direction = npc.velocity.X > 0f ? 1 : -1;
		}
	}
}
