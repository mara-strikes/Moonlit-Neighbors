using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.NPCs;

namespace MoonlitNeighbors.Common.Ambient
{
	// Territorial predators (#129): a suitable wild predator claims the
	// ground it spawned on as a home range. It may chase inside that
	// range, but a chase stops at the edge: past the leash the predator
	// is steered home instead of following the player across the map,
	// and once its target has been outside the territory for 60 seconds
	// it loses interest entirely, drops the chase, and walks home.
	// Leaving its territory is the de-aggro (Vintage Story lesson in
	// planning/round3/07-valheim-vintage-story.md), not a punishment
	// for the player: the predator is still there next time.
	//
	// Hard rules, same as the rest of the mod:
	//  - Vanilla predator types only. Unknown/modded predators are
	//    left alone until a mod registers traits for them; guessing
	//    at quadrupeds would steer boss pets and mounts.
	//  - Bosses, event enemies, segments, critters, town and
	//    friendly NPCs are never territorial (TraitClassifier gate).
	//  - Steer, don't drive: the edge stop is a capped velocity bias
	//    (SteerGlobalNPC) plus damping of outward velocity. The one
	//    hard action is clearing npc.target after the full 60
	//    seconds outside, when the de-aggro is the behaviour itself;
	//    CheckActive holds vanilla dawn/despawn off a claimed
	//    predator so a targetless territorial is not eaten by
	//    vanilla despawn the same tick (the reason Affinities.cs
	//    never clears targets opportunistically).
	//  - Server/singleplayer only, its own config kill switch, and
	//    Calm level leaves predators entirely vanilla.
	public class TerritoryGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		// ---- Territory constants (tiles, planning #129 spec) ----

		// Home range / leash radius around the claim point.
		public const float LeashTiles = 150f;
		// Player must be outside the territory this long before the
		// predator loses interest for good.
		public const int GiveUpTicks = 60 * 60;
		// Returning predators re-aggro sooner than they claimed:
		// a player back inside this radius of home is fair game again.
		public const float ReaggroTiles = 120f;
		// Home-arrival radius: inside this, the walk home is done
		// and the territory recentres on the settled spot.
		public const float HomeTiles = 24f;

		private enum TerritoryState
		{
			Unclaimed,
			Claimed,   // holding territory, free to chase inside it
			Returning  // gave up the chase, walking home
		}

		private TerritoryState _state;
		private Vector2 _home;
		private int _outsideTicks;

		public bool IsTerritorial => _state != TerritoryState.Unclaimed;
		public bool IsReturningHome => _state == TerritoryState.Returning;
		public Vector2 HomeCenter => _home;

		private void ResetState()
		{
			_state = TerritoryState.Unclaimed;
			_home = Vector2.Zero;
			_outsideTicks = 0;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		// Vanilla predator types only (see header). Exclusion by
		// identity is the same pattern TraitClassifier uses for
		// event enemies; role assignment stays narrow on purpose.
		private static readonly HashSet<int> PredatorTypes = new()
		{
			NPCID.Werewolf,
		};

		public static bool IsPredatorType(int type) =>
			PredatorTypes.Contains(type);

		// ---- Pure decision core (rig fixtures drive this) ----

		// Distance helpers in tiles so fixtures and gameplay share
		// one definition of "at the edge".
		public static float TilesBetween(Vector2 a, Vector2 b) =>
			Vector2.Distance(a, b) / 16f;

		// The chase stops at the edge: a predator past its leash
		// must not carry a chase further out, whoever it is after.
		public static bool PastEdge(float predatorHomeTiles) =>
			predatorHomeTiles > LeashTiles;

		// The player left the territory: outside the home range.
		public static bool PlayerOutside(float playerHomeTiles) =>
			playerHomeTiles > LeashTiles;

		// De-aggro earned: target outside for the full 60 seconds.
		public static bool ShouldGiveUp(int outsideTicks) =>
			outsideTicks >= GiveUpTicks;

		// Walk home finished: close enough to the claim point.
		public static bool ReachedHome(float predatorHomeTiles) =>
			predatorHomeTiles <= HomeTiles;

		// A returning predator may hunt again once the player is
		// back well inside the territory.
		public static bool PlayerBackInTerritory(float playerHomeTiles) =>
			playerHomeTiles <= ReaggroTiles;

		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??= ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		private static bool Suitable(NPC npc)
		{
			if (!PredatorTypes.Contains(npc.type))
				return false;
			EnemyTraits traits = TraitClassifier.Classify(npc);
			if (traits.Handling == Handling.Exempt ||
				traits.IsBoss || traits.IsFriendly || traits.IsTown ||
				traits.IsCritter || traits.IsSegment ||
				traits.IsEventEnemy)
				return false;
			// Policy release (#75) releases the whole mod's hand
			// off this type, territory included.
			if (AiPolicy.Resolve(npc, traits).Released)
				return false;
			return true;
		}

		// One territorial predator per home range: a second wolf
		// claiming the same den would double-claim and double-steer.
		// Scan is bounded by the NPC array and only runs when an
		// unclaimed predator is being considered on its stagger.
		private bool AnotherClaimNear(NPC self, Vector2 center)
		{
			float rangeSq = LeashTiles * 16f * LeashTiles * 16f;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (other == null || !other.active || other == self)
					continue;
				if (!PredatorTypes.Contains(other.type))
					continue;
				var territory = other.GetGlobalNPC<TerritoryGlobalNPC>();
				if (!territory.IsTerritorial)
					continue;
				if (Vector2.DistanceSquared(other.Center, center) < rangeSq)
					return true;
			}
			return false;
		}


		// Dawn-despawn immunity for a claimed predator (planning:
		// territorial predators do not politely vanish at dawn).
		// Unclaimed predators are pure vanilla, despawn included.
		public override bool CheckActive(NPC npc)
		{
			if (!IsTerritorial)
				return true;
			npc.despawnEncouraged = false;
			if (npc.timeLeft < 60 * 60)
				npc.timeLeft = 60 * 60 * 10;
			return false;
		}

		public override void PostAI(NPC npc)
		{
			if (!PredatorTypes.Contains(npc.type))
				return;
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			var config = Config;
			if (config == null || !config.TerritoryEnabled)
			{
				// Kill switch: a live claim is abandoned, not
				// half-held. Vanilla resumes next tick.
				if (_state == TerritoryState.Returning)
					SteerGlobalNPC.ClearSteer(npc, SteerOwner.Territory);
				ResetState();
				return;
			}
			if (config.Level == MoonlitNeighborsLevel.Calm)
			{
				if (_state == TerritoryState.Returning)
					SteerGlobalNPC.ClearSteer(npc, SteerOwner.Territory);
				ResetState();
				return;
			}
			if (!Suitable(npc))
				return;
			// Claimed predators never despawn under us.
			npc.despawnEncouraged = false;
			if (npc.timeLeft < 60 * 60)
				npc.timeLeft = 60 * 60 * 10;

			// Stagger like the critter warnings: per-predator think
			// every 15 ticks, spread by whoAmI. The return steer
			// itself lives in SteerGlobalNPC and applies per tick.
			if ((Main.GameUpdateCount + (uint)npc.whoAmI) % 15 != 0)
				return;

			if (!IsTerritorial)
			{
				// Claim the ground it spawned on. A predator that
				// somehow first thinks far from its spawn still
				// claims where it stands: home is where it lives now.
				if (AnotherClaimNear(npc, npc.Center))
					return;
				_home = npc.Center;
				_state = TerritoryState.Claimed;
				_outsideTicks = 0;
				// Mark claimed ground with a territory scent marker
				// so other creatures read this as held ground (#336).
				Scent.DepositTerritory(npc.Center, 1f);
				return;
			}

			float predatorHome = TilesBetween(npc.Center, _home);

			if (_state == TerritoryState.Returning)
			{
				if (ReachedHome(predatorHome))
				{
					SteerGlobalNPC.ClearSteer(npc, SteerOwner.Territory);
					_state = TerritoryState.Claimed;
					_outsideTicks = 0;
					// Settled predators recentre slowly, like the
					// critter territory in CritterWarnings: a home
					// that never moves becomes a leash to a tile
					// the predator left days ago.
					_home = Vector2.Lerp(_home, npc.Center, 0.05f);
					return;
				}
				// Player back inside: hunt again. Vanilla picks
				// its own target; we only stop steering home.
				Player back = TargetPlayer(npc);
				if (back != null &&
					PlayerBackInTerritory(TilesBetween(back.Center, _home)))
				{
					SteerGlobalNPC.ClearSteer(npc, SteerOwner.Territory);
					_state = TerritoryState.Claimed;
					_outsideTicks = 0;
					return;
				}
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward, _home,
					SteerGlobalNPC.MaxWeight, 30, 0f,
					SteerPriority.High, SteerOwner.Territory);
				return;
			}

			// Claimed: watch the edge and the target.
			Player target = TargetPlayer(npc);
			bool playerOutside = target != null &&
				PlayerOutside(TilesBetween(target.Center, _home));
			if (playerOutside)
				_outsideTicks += 15; // one think interval
			else
				_outsideTicks = 0;

			if (target != null && ShouldGiveUp(_outsideTicks))
			{
				// De-aggro: drop the chase and walk home. The
				// target clear is safe here (not opportunistic):
				// CheckActive above holds despawn off, and the
				// Returning state keeps steering home even if
				// vanilla re-acquires the same player.
				npc.target = -1;
				_state = TerritoryState.Returning;
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward, _home,
					SteerGlobalNPC.MaxWeight, 30, 0f,
					SteerPriority.High, SteerOwner.Territory);
				return;
			}

			if (PastEdge(predatorHome))
			{
				// Stop a chase at the edge even before the 60
				// seconds are up: no outward carry past the leash.
				// Bias toward home and damp outward velocity;
				// vanilla still owns the chase inside the range.
				Vector2 outward = npc.Center - _home;
				if (outward.LengthSquared() > 0f)
				{
					outward.Normalize();
					float along = Vector2.Dot(npc.velocity, outward);
					if (along > 0f)
						npc.velocity -= outward * along * 0.5f;
				}
				SteerGlobalNPC.SetSteer(npc, SteerMode.BiasToward, _home,
					SteerGlobalNPC.MaxWeight, 30, 0f,
					SteerPriority.High, SteerOwner.Territory);
			}
			else if (target != null)
			{
				// Back inside the range with a live chase: hand
				// the steering lane back to the other systems.
				SteerGlobalNPC.ClearSteer(npc, SteerOwner.Territory);
			}
		}

		private static Player TargetPlayer(NPC npc)
		{
			int t = npc.target;
			if (t < 0 || t >= Main.maxPlayers)
				return null;
			Player p = Main.player[t];
			return p != null && p.active && !p.dead ? p : null;
		}
	}
}
