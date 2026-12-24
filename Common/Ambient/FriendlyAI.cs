using System;
using MoonlitNeighbors.Common.Config;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Ambient
{
	// Friendly AI lite: town NPCs who would rather not die.
	//
	// Steer, don't drive. Vanilla town NPC AI (housing, doors, weapons,
	// happiness) runs untouched; in PostAI we add a small capped velocity
	// bias so that during an alert NPCs drift toward shelter and cluster
	// indoors instead of wandering into the fight, keep a little spacing
	// so they do not stack on one tile, and badly hurt NPCs head home
	// harder. Town pets get the same shelter bias and nothing else.
	//
	// Deliberately not here: dialogue (restraint is the default voice;
	// behaviour carries it), door manipulation (vanilla owns doors and
	// other mods hook them), weapon/aim changes (vanilla town NPCs
	// already defend themselves), npc.ai[] writes, pathfinding.
	// If an NPC cannot reach shelter by walking, it stays and fights,
	// which is vanilla behaviour and fine.
	public class FriendlyAI : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		// Shelter bias caps, pixels/tick. Below vanilla walk speed so the
		// nudge reads as intent, not possession.
		private const float ShelterCap = 1.6f;
		private const float HurtShelterCap = 2.4f;
		private const float ShelterDeadzone = 3f * 16f; // close enough: stop pushing
		private const float SpacingRadius = 28f;
		// Shelter latch (playtest night 1): once night or danger sends
		// an NPC home, it stays settled until a calm dawn. Without
		// hysteresis, shelter steering and vanilla wandering took
		// turns at the doorway and doors clattered all night.
		private const int CalmReleaseTicks = 600;
		private int _shelterLatched;
		private int _calmTicks;
		// Doorstep watch (#169) instance state: deadline and
		// the critter being faced, identity-checked so slot
		// reuse (either side) ends the watch instead of
		// inheriting it.
		private long _watchUntilTick;
		private int _watchWhoAmI = -1;
		private int _watchType;
		private int _critterWhoAmI = -1;
		private int _critterType;

		private void ResetState()
		{
			_shelterLatched = 0;
			_calmTicks = 0;
			if (_watchWhoAmI >= 0)
				DoorstepWatch.Release(_watchWhoAmI, _watchType,
					(long)Main.GameUpdateCount);
			_watchUntilTick = 0;
			_watchWhoAmI = -1;
			_critterWhoAmI = -1;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) =>
			ResetState();

		// Config instance cached once (#50), same reasoning as
		// CritterWarnings: fields read live, instance stable.
		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??= ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (!npc.townNPC || !npc.friendly)
				return;
			// Stagger first (#50): off-tick NPCs should cost a
			// modulo, not a config lookup. Town NPCs are few,
			// but there is no reason to steer every one of them
			// every tick either.
			bool thinkTick = (Main.GameUpdateCount + (uint)npc.whoAmI) % 10 == 0;
			// Settled latch runs every tick: damping only on the
			// 10-tick think let vanilla AI re-accelerate through
			// doors between thinks.
			if (!thinkTick)
			{
				if (_shelterLatched > 0 && TownLifeSystem.IsIndoors(npc))
					SettleIndoors(npc);
				// Doorstep watch yields the same tick an alert
				// rises or the experiment is switched off live
				// (#169); danger/player checks run on the
				// think tick below, at most 10 ticks out.
				if (_watchUntilTick > (long)Main.GameUpdateCount &&
					(TownLifeSystem.IsAlert ||
					Config == null || !Config.DoorstepWatchEnabled))
					EndWatch(npc);
				return;
			}
			var config = Config;
			if (config != null && !config.FriendlyAIEnabled)
				return; // kill switch
			// Per-type town policy (#76): Vanilla releases this
			// NPC entirely; ShelterOnly keeps the response to
			// local danger and drops alert-only shelter, spacing
			// and theatrics below.
			TownSetting townSetting = FriendlyPolicy.EffectiveTownFor(npc.type);
			if (townSetting == TownSetting.Vanilla)
				return;
			bool shelterOnly = townSetting == TownSetting.ShelterOnly;
			bool calm = config != null && config.Level == MoonlitNeighborsLevel.Calm;

			bool hurt = npc.life < npc.lifeMax * 0.35f;
			bool night = !Main.dayTime;
			// Local danger sense: a hostile actually near this NPC
			// matters even when no global alert is up (a zombie
			// that wandered in at noon, a scout at the door).
			// Before this, town NPCs only reacted to director
			// alerts and their own health bar.
			NPC threat = NearestThreat(npc);
			bool localDanger = threat != null;
			// Calm: no ambient steering; hurt or locally
			// threatened NPCs still head home. Calm is about
			// the director, not about standing in a zombie.
			bool wantShelter = hurt || localDanger
				|| (!shelterOnly && !calm
					&& (TownLifeSystem.IsAlert || night));
			if (wantShelter)
			{
				_shelterLatched = 1;
				_calmTicks = 0;
			}
			else if (_shelterLatched > 0)
			{
				// Release only on a calm dawn, after a delay, so
				// a brief lull at 3am does not empty the house.
				_calmTicks += 10;
				if (Main.dayTime && _calmTicks >= CalmReleaseTicks)
				{
					_shelterLatched = 0;
					_calmTicks = 0;
				}
			}
			if (wantShelter || _shelterLatched > 0)
				SteerToShelter(npc, hurt || localDanger);

			// Indoors with danger outside: face it and settle
			// instead of pacing. Reads as watching the door.
			if (localDanger && TownLifeSystem.IsIndoors(npc)
				&& Vector2.Distance(npc.Center, TownLifeSystem.ShelterFor(npc)) < ShelterDeadzone * 2f)
			{
				npc.velocity.X *= 0.6f;
				npc.direction = threat.Center.X > npc.Center.X ? 1 : -1;
				npc.spriteDirection = npc.direction;
			}

			// No spacing while latched indoors: separation pushes
			// were one more force shoving NPCs toward doorways.
			if (!shelterOnly && !calm && TownLifeSystem.IsAlert
				&& _shelterLatched == 0)
				ApplySpacing(npc);

			// Doorstep watch (#169): facing only, and only
			// when nothing above wants this NPC: no shelter,
			// no latch, no alert, no local danger, daytime.
			// ShelterOnly/Vanilla and Calm never reach the
			// lookup; the pure decision re-checks every yield.
			bool watchEligible = !shelterOnly && !calm &&
				!wantShelter && _shelterLatched == 0 &&
				!TownLifeSystem.IsAlert && !localDanger &&
				Main.dayTime && config != null &&
				config.AllowsDoorstepWatch(npc.type);
			if (watchEligible)
				UpdateDoorstepWatch(npc);
			else if (_watchUntilTick > 0)
				EndWatch(npc);
		}

		private void EndWatch(NPC npc)
		{
			if (_watchWhoAmI >= 0)
				DoorstepWatch.Release(_watchWhoAmI, _watchType,
					(long)Main.GameUpdateCount);
			_watchUntilTick = 0;
			_watchWhoAmI = -1;
			_critterWhoAmI = -1;
		}

		// One think of doorstep watch. While a watch runs,
		// re-validate the same critter (identity + range)
		// and keep facing it; position and velocity are
		// never written, doors are never touched, so
		// housing, path, shop access, conversation and
		// schedules stay vanilla's. Starting a watch needs
		// the town-wide one-watcher gate, so a crowded
		// town never turns in sync.
		private void UpdateDoorstepWatch(NPC npc)
		{
			long now = (long)Main.GameUpdateCount;
			bool playerNear = PlayerInteracting(npc);
			if (_watchUntilTick > now)
			{
				NPC critter = _critterWhoAmI >= 0 &&
					_critterWhoAmI < Main.maxNPCs
					? Main.npc[_critterWhoAmI] : null;
				bool stillThere = critter != null &&
					critter.active &&
					critter.type == _critterType;
				var held = DoorstepWatch.Evaluate(
					new DoorstepWatchInput
					{
						Enabled = true, Server = true,
						Housed = !npc.homeless,
					Idle = Math.Abs(npc.velocity.X) < 0.5f,
						PlayerInteracting = playerNear,
						CritterPresent = stillThere,
						CritterDx = stillThere
							? critter.Center.X - npc.Center.X : 0f,
						CritterDy = stillThere
							? critter.Center.Y - npc.Center.Y : 0f,
						ChecksUsed = 1,
					});
				if (!held.Active ||
					!DoorstepWatch.IsHolder(npc.whoAmI,
						npc.type, now))
				{
					EndWatch(npc);
					return;
				}
				npc.direction = held.FaceDirection;
				npc.spriteDirection = held.FaceDirection;
				return;
			}
			if (_watchUntilTick > 0)
				EndWatch(npc); // expired: start the cooldown
			bool idle = npc.collideY &&
				Math.Abs(npc.velocity.X) < 0.5f &&
				Math.Abs(npc.velocity.Y) < 0.5f;
			int checksUsed = 0;
			NPC found = idle && !npc.homeless && !playerNear
				? NearestDoorstepCritter(npc, out checksUsed)
				: null;
			var decision = DoorstepWatch.Evaluate(
				new DoorstepWatchInput
				{
					Enabled = true, Server = true,
					Housed = !npc.homeless, Idle = idle,
					PlayerInteracting = playerNear,
					CritterPresent = found != null,
					CritterDx = found != null
						? found.Center.X - npc.Center.X : 0f,
					CritterDy = found != null
						? found.Center.Y - npc.Center.Y : 0f,
					ChecksUsed = checksUsed,
				});
			if (!decision.Active ||
				!DoorstepWatch.TryBegin(npc.whoAmI, npc.type,
					now, decision.DurationTicks))
				return;
			_watchUntilTick = now + decision.DurationTicks;
			_watchWhoAmI = npc.whoAmI;
			_watchType = npc.type;
			_critterWhoAmI = found.whoAmI;
			_critterType = found.type;
			npc.direction = decision.FaceDirection;
			npc.spriteDirection = decision.FaceDirection;
		}

		// A player at the NPC is interacting with it: shop,
		// conversation or just standing in the doorway. Any
		// of those preempts the watch whole. Bounded by the
		// player list, early-out on the first near player.
		private static bool PlayerInteracting(NPC npc)
		{
			const float rangeSq = 6f * 16f * 6f * 16f;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				if (Vector2.DistanceSquared(player.Center,
					npc.Center) < rangeSq)
					return true;
			}
			return false;
		}

		// Capped critter lookup: at most DoorstepWatch.
		// MaxChecks slots examined per think, starting from
		// a rotating offset so no fixed slice of the NPC
		// list is privileged and no think ever walks the
		// whole population. Ground critters only (grazing
		// or passing at the door); unknown/modded types,
		// town pets and statue-spawned decor are left
		// alone, matching CritterWarnings' allowlist rule.
		private static NPC NearestDoorstepCritter(NPC npc,
			out int checksUsed)
		{
			checksUsed = 0;
			NPC best = null;
			float bestSq = float.MaxValue;
			int start = (int)(((long)Main.GameUpdateCount / 10 +
				npc.whoAmI * 31L) % Main.maxNPCs);
			for (int n = 0; n < DoorstepWatch.MaxChecks; n++)
			{
				NPC other = Main.npc[(start + n) % Main.maxNPCs];
				checksUsed++;
				if (!other.active || other.townNPC ||
					other.life <= 0 || !IsDoorstepCritter(other.type))
					continue;
				float dx = other.Center.X - npc.Center.X;
				float dy = other.Center.Y - npc.Center.Y;
				if (Math.Abs(dx) > DoorstepWatch.MaxDxPx ||
					Math.Abs(dy) > DoorstepWatch.MaxDyPx)
					continue;
				float distSq = dx * dx + dy * dy;
				if (distSq < bestSq)
				{
					bestSq = distSq;
					best = other;
				}
			}
			return best;
		}

		private static bool IsDoorstepCritter(int type)
		{
			switch (type)
			{
				case NPCID.Bunny:
				case NPCID.Squirrel:
				case NPCID.Mouse:
				case NPCID.Frog:
				case NPCID.Duck:
				case NPCID.Penguin:
				case NPCID.Crab:
				case NPCID.Grasshopper:
				case NPCID.LadyBug:
				case NPCID.Turtle:
					return true;
				default:
					return false;
			}
		}

		// Nearest hostile close enough to be this NPC's problem.
		// Runs on the 10-tick stagger, town NPCs are few, and the
		// scan breaks early on anything very close. Critters and
		// harmless ambient life never count.
		private static NPC NearestThreat(NPC npc)
		{
			const float range = 18f * 16f;
			NPC best = null;
			float bestSq = range * range;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (!other.active || other.friendly || other.townNPC
					|| other.life <= 0 || other.damage <= 0)
					continue;
				float dSq = Vector2.DistanceSquared(other.Center, npc.Center);
				if (dSq < bestSq)
				{
					bestSq = dSq;
					best = other;
					if (dSq < 6f * 16f * 6f * 16f)
						break; // close enough, stop scanning
				}
			}
			return best;
		}

		// Every-tick settle for a latched NPC already indoors: bleed
		// horizontal velocity, and never let vanilla wander carry it
		// out through a door. Entering is untouched (outdoors branch
		// never calls this), so coming home still works.
		private static void SettleIndoors(NPC npc)
		{
			if (Vector2.Distance(npc.Center, TownLifeSystem.ShelterFor(npc))
				> ShelterDeadzone * 3f)
				return; // wrong room: think-tick steering handles it
			npc.velocity.X *= 0.55f;
			if (Math.Abs(npc.velocity.X) < 0.15f)
				npc.velocity.X = 0f;
			int dir = Math.Sign(npc.velocity.X);
			if (dir != 0 && DoorAhead(npc, dir))
				npc.velocity.X = 0f;
		}

		private static bool DoorAhead(NPC npc, int dir)
		{
			int feetY = (int)((npc.Center.Y + npc.height / 2f - 4f) / 16f);
			int bodyY = (int)(npc.Center.Y / 16f);
			for (int step = 1; step <= 2; step++)
			{
				int x = (int)((npc.Center.X
					+ dir * (npc.width / 2f + step * 12f)) / 16f);
				if (IsDoor(x, feetY) || IsDoor(x, bodyY))
					return true;
			}
			return false;
		}

		private static void SteerToShelter(NPC npc, bool hurt)
		{
			// Already indoors and not badly hurt: cluster, don't pace.
			// Damp horizontal drift so NPCs settle instead of milling
			// around the doorway.
			if (!hurt && TownLifeSystem.IsIndoors(npc)
				&& Vector2.Distance(npc.Center, TownLifeSystem.ShelterFor(npc)) < ShelterDeadzone * 2f)
			{
				npc.velocity.X *= 0.7f;
				return;
			}

			Vector2 shelter = TownLifeSystem.ShelterFor(npc);
			// Never steer unlimited distance or across floors/hazards:
			// far or vertically separated shelter is vanilla's problem.
			if (Vector2.Distance(shelter, npc.Center) > 80f * 16f)
				return;
			if (Math.Abs(shelter.Y - npc.Center.Y) > 20f * 16f)
				return;
			float dx = shelter.X - npc.Center.X;
			// Never bias an NPC off a skybase edge, into lava, into a
			// closed door, or against a wall. Vanilla AI owns doors,
			// jumping, and platform drops; our nudge stopping is what
			// lets it do that job instead of fighting it.
			if (dx != 0f && BlockedAhead(npc, Math.Sign(dx)))
				return;
			if (Math.Abs(dx) < ShelterDeadzone && TownLifeSystem.IsIndoors(npc))
				return;

			float cap = hurt ? HurtShelterCap : ShelterCap;
			float targetX = MathHelper.Clamp(dx * 0.05f, -cap, cap);
			npc.velocity.X = MathHelper.Lerp(npc.velocity.X, targetX, 0.3f);
			if (Math.Abs(targetX) > 0.2f)
			{
				npc.direction = targetX > 0f ? 1 : -1;
				npc.spriteDirection = npc.direction;
			}
			// Y is vanilla's business: gravity, platforms, and stairs
			// already work. We never add vertical velocity to town NPCs.
		}

		private static void ApplySpacing(NPC npc)
		{
			// Pets and airborne NPCs are never spacing-pushed, and
			// nobody gets pushed off a platform/skybase edge.
			if (npc.type == NPCID.TownCat || npc.type == NPCID.TownDog ||
				npc.type == NPCID.TownBunny || !npc.collideY)
				return;
			// Gentle separation from the nearest other town NPC so a
			// sheltering crowd spreads across the room instead of
			// stacking into one sprite. Nearest only, capped, cheap.
			float bestDistSq = SpacingRadius * SpacingRadius;
			float pushX = 0f;

			bool indoors = TownLifeSystem.IsIndoors(npc);
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (other.whoAmI == npc.whoAmI || !other.active || !other.townNPC)
					continue;
				// No spacing through a wall: an indoor NPC crowded by
				// someone outdoors (or the reverse) must not be pushed
				// out of shelter to make room.
				if (TownLifeSystem.IsIndoors(other) != indoors)
					continue;
				float dx = npc.Center.X - other.Center.X;
				float dy = npc.Center.Y - other.Center.Y;
				float distSq = dx * dx + dy * dy;
				if (distSq < bestDistSq && distSq > 0.01f)
				{
					bestDistSq = distSq;
					pushX = dx > 0f ? 0.35f : -0.35f;
				}
			}

			if (pushX != 0f)
			{
				// Same edge/hazard/door rules as shelter steering:
				// spacing never pushes anyone off a platform, into
				// lava, or through a doorway.
				if (BlockedAhead(npc, Math.Sign(pushX)))
					return;
				npc.velocity.X = MathHelper.Clamp(npc.velocity.X + pushX, -2.6f, 2.6f);
			}
		}

		// Is a horizontal nudge in this direction unsafe or futile?
		// Checks the tile column just ahead of the NPC's body:
		// lava at/below feet, a closed door or 2-high wall at body
		// height, and (when grounded) no floor ahead within a
		// 1-tile step down. The floor check is the skybase rule:
		// shelter across a gap is vanilla's problem, not a shove.
		private static bool BlockedAhead(NPC npc, int dir)
		{
			int aheadX = (int)((npc.Center.X + dir * (npc.width / 2f + 8f)) / 16f);
			int feetY = (int)((npc.Center.Y + npc.height / 2f - 4f) / 16f);
			int bodyY = (int)(npc.Center.Y / 16f);
			if (aheadX < 0 || aheadX >= Main.maxTilesX)
				return true;

			if (IsLava(aheadX, feetY) || IsLava(aheadX, bodyY)
				|| IsLava(aheadX, feetY + 1))
				return true;

			// Doors: vanilla town AI opens them; pushing into one
			// pins the NPC in the doorway. Open doors count too:
			// the swing column is not a corridor we shove people
			// through during an alert.
			if (IsDoor(aheadX, feetY) || IsDoor(aheadX, bodyY))
				return true;

			// 2-high wall ahead: futile push. A 1-high step is
			// vanilla's hop, allowed.
			if (IsSolid(aheadX, feetY) && IsSolid(aheadX, bodyY))
				return true;

			if (npc.collideY)
			{
				// Floor ahead at feet level (step up/level) or one
				// tile below (step down). Anything deeper is an
				// edge, and we never nudge anyone off it.
				bool floor = IsSolid(aheadX, feetY) || IsSolidTop(aheadX, feetY)
					|| IsSolid(aheadX, feetY + 1) || IsSolidTop(aheadX, feetY + 1)
					|| IsSolid(aheadX, feetY + 2) || IsSolidTop(aheadX, feetY + 2);
				if (!floor)
					return true;
			}
			return false;
		}

		private static Tile? TileAt(int x, int y)
		{
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
				return null;
			return Main.tile[x, y];
		}

		private static bool IsLava(int x, int y)
		{
			Tile? tile = TileAt(x, y);
			return tile.HasValue && tile.Value.LiquidAmount > 0
				&& tile.Value.LiquidType == LiquidID.Lava;
		}

		private static bool IsDoor(int x, int y)
		{
			Tile? tile = TileAt(x, y);
			return tile.HasValue && tile.Value.HasTile
				&& (tile.Value.TileType == TileID.ClosedDoor
					|| tile.Value.TileType == TileID.OpenDoor);
		}

		private static bool IsSolid(int x, int y)
		{
			Tile? tile = TileAt(x, y);
			return tile.HasValue && tile.Value.HasTile && Main.tileSolid[tile.Value.TileType];
		}

		private static bool IsSolidTop(int x, int y)
		{
			Tile? tile = TileAt(x, y);
			return tile.HasValue && tile.Value.HasTile && Main.tileSolidTop[tile.Value.TileType];
		}
	}
}
