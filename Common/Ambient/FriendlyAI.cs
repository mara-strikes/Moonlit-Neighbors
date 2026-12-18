using System;
using MoonlitNeighbors.Common.Config;
using Microsoft.Xna.Framework;
using Terraria;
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
