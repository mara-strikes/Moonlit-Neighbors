using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Ambient
{
	// Critters as a warning language, not a simulation.
	//
	// Vanilla critters keep their vanilla AI. In PostAI we add a small,
	// capped velocity bias away from a cached threat point, so birds burst
	// up, bunnies freeze then bolt, and fireflies drop low before trouble
	// arrives. Ignoring them costs nothing; they are telegraphs only.
	//
	// Hard rules (SPEC.md, planning/round3/02-critter-behaviour.md):
	//  - Allowlist of vanilla critter types only. Unknown/modded critters
	//    are never touched, whatever their catchItem says.
	//  - Never write npc.ai[], never set npc.target, never teleport.
	//  - Stagger-ticked and capped per tick; threat scan is cached.
	//  - Server/singleplayer only: clients receive synced NPCs, so biasing
	//    on the client would just fight the server.
	//  - No text, no sounds. The behaviour is the message.
	public class CritterWarnings : GlobalNPC
	{
		// Per-entity state: which alert tier we last applied, so the freeze
		// reads as a deliberate stop instead of jitter.
		public override bool InstancePerEntity => true;

		private int _freezeTicks;
		private int _freezeCooldownUntilTick;
		// Rabbit graze (#165): ticks left in a nibble pause,
		// the patch tile it started on, and this bunny's own
		// re-graze cooldown. The patch itself cools down in
		// RabbitGraze's transient memory, shared town-wide.
		private int _grazeTicks;
		private int _grazePatchX;
		private int _grazePatchY;
		private int _grazeCooldownUntilTick;
		// Home point for drift-back after a scatter, so a panic
		// does not permanently empty an area of its critters.
		private Vector2 _home;
		private bool _hasHome;

		// Slot reuse must never inherit freeze state (#37).
		private void ResetState()
		{
			_freezeTicks = 0;
			_freezeCooldownUntilTick = 0;
			_grazeTicks = 0;
			_grazeCooldownUntilTick = 0;
			_home = Vector2.Zero;
			_hasHome = false;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		private enum CritterClass
		{
			None,
			Ground,
			Flyer,
			Firefly, // flyer that drops low instead of bursting up
			Swimmer,
			Crawler
		}

		// Vanilla types only. Anything not listed here is left completely
		// alone, including modded critters that look identical.
		private static readonly Dictionary<int, CritterClass> Allowlist = new()
		{
			// Ground
			[NPCID.Bunny] = CritterClass.Ground,
			[NPCID.Squirrel] = CritterClass.Ground,
			[NPCID.Mouse] = CritterClass.Ground,
			[NPCID.Frog] = CritterClass.Ground,
			[NPCID.Duck] = CritterClass.Ground,
			[NPCID.Penguin] = CritterClass.Ground,
			[NPCID.Crab] = CritterClass.Ground,
			[NPCID.Grasshopper] = CritterClass.Ground,
			[NPCID.LadyBug] = CritterClass.Ground,
			[NPCID.Turtle] = CritterClass.Ground,
			[NPCID.Seahorse] = CritterClass.Swimmer,
			// Flyers
			[NPCID.Bird] = CritterClass.Flyer,
			[NPCID.BirdBlue] = CritterClass.Flyer,
			[NPCID.BirdRed] = CritterClass.Flyer,
			[NPCID.GoldBird] = CritterClass.Flyer,
			[NPCID.Butterfly] = CritterClass.Flyer,
			[NPCID.Owl] = CritterClass.Flyer,
			// Fireflies drop and dim instead of scattering upward.
			[NPCID.Firefly] = CritterClass.Firefly,
			[NPCID.LightningBug] = CritterClass.Firefly,
			// Swimmers
			[NPCID.Goldfish] = CritterClass.Swimmer,
			// Crawlers
			[NPCID.Worm] = CritterClass.Crawler,
			[NPCID.Snail] = CritterClass.Crawler,
			[NPCID.GlowingSnail] = CritterClass.Crawler,
		};

		// How many critters we may bias in one tick. With the stagger gate
		// below this is a backstop, not the main limiter.
		private const int MaxTouchedPerTick = 24;
		private static uint _budgetTick;
		private static int _touchedThisTick;

		// Config instance cached once (#50): GetInstance per
		// critter per tick, before the stagger gate, was pure
		// overhead. The instance is stable for the mod's
		// lifetime and its fields are read live, so toggles
		// still apply the tick they change. Null (too early)
		// is never cached.
		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??= ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		private static bool TrySpendBudget()
		{
			if (_budgetTick != Main.GameUpdateCount)
			{
				_budgetTick = Main.GameUpdateCount;
				_touchedThisTick = 0;
			}
			return _touchedThisTick++ < MaxTouchedPerTick;
		}

		private void ClearAmbientPose()
		{
			_freezeTicks = 0;
			_grazeTicks = 0;
		}

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (!Allowlist.TryGetValue(npc.type, out CritterClass cls))
				return;
			var config = Config;
			if (config == null || !config.CritterWarningsEnabled)
			{
				ClearAmbientPose(); // live disable releases both poses
				return;
			}
			// Per-type critter policy (#76): Vanilla releases
			// this critter entirely (an in-flight freeze stops
			// too); WarningsOnly keeps the genuine warnings and
			// drops the homeward drift below.
			CritterSetting critterSetting =
				FriendlyPolicy.EffectiveCritterFor(npc.type);
			if (critterSetting == CritterSetting.Vanilla)
			{
				ClearAmbientPose();
				return;
			}
			bool warningsOnly = critterSetting == CritterSetting.WarningsOnly;
			// Grazing is ambient, not a warning: WarningsOnly
			// releases it along with the homeward drift.
			if (warningsOnly)
				_grazeTicks = 0;
			// Calm means calm: no freeze, no panic scatter, and an
			// in-flight freeze stops instead of playing out. The
			// threat may be real (boss, blood moon); on Calm the
			// critters just do not perform it.
			if (config.Level == MoonlitNeighborsLevel.Calm)
			{
				// Safe visible ambient (#57): no freeze/panic
				// (#49), critters just turn to face nearby
				// trouble. No velocity, no fake warning.
				// Grazing stands down on Calm too (#165).
				ClearAmbientPose();
				if ((Main.GameUpdateCount + (uint)npc.whoAmI) % 30 != 0)
					return;
				if (npc.SpawnedFromStatue || IsPenned(npc))
					return;
				if (ThreatCache.TrySample(npc.Center, out Vector2 away, out float _))
				{
					npc.direction = away.X > 0f ? -1 : 1;
					npc.spriteDirection = npc.direction;
				}
				return;
			}

			// Rabbit graze in flight (#165): threat is sampled
			// every tick, not on the stagger below, so danger
			// interrupts the first bite and the last alike and
			// the existing freeze/panic response runs this same
			// tick -- no delayed scatter. Live disable, leaving
			// the patch, or losing the grass ends it just as
			// fast. The pause itself is the posture cue:
			// velocity damped, facing held, no frame writes
			// (frames are client-owned FindFrame territory and
			// would fight vanilla), no tile/item/crop writes.
			bool grazePreempted = false;
			if (_grazeTicks > 0)
			{
				if (!config.AllowsRabbitGraze(npc.type) ||
					npc.SpawnedFromStatue || !npc.collideY ||
					SampleFeetSurface(npc, out int patchX,
						out int patchY) != GrazeSurface.Grass ||
					patchX != _grazePatchX || patchY != _grazePatchY)
				{
					_grazeTicks = 0;
					return; // vanilla resumes this tick
				}
				if (ThreatCache.TrySample(npc.Center,
						out Vector2 _, out float _))
				{
					_grazeTicks = 0;
					grazePreempted = true; // fall through now
				}
				else
				{
					_grazeTicks--;
					npc.velocity.X *= 0.8f;
					// Reuse the home state: a settled graze
					// recentres territory exactly like a
					// settled drift-home, no new anchor.
					if (_hasHome)
						_home = Vector2.Lerp(_home, npc.Center, 0.02f);
					return;
				}
			}

			// Stagger: each critter is considered every 15 ticks, spread
			// across frames by whoAmI. Freeze countdown runs every tick so
			// the stop does not stutter. A graze preempted above
			// skips the stagger so the scatter is never delayed.
			if (_freezeTicks > 0)
			{
				// A warning pose must yield to escalating danger.
				// Recheck on the existing stagger, not every frame.
				bool dangerEscalated =
					(Main.GameUpdateCount + (uint)npc.whoAmI) % 15 == 0 &&
					ThreatCache.TrySample(npc.Center, out Vector2 _, out float alertStrength) &&
					alertStrength >= 0.45f;
				if (!dangerEscalated)
				{
					_freezeTicks--;
					npc.velocity.X *= 0.8f;
					return;
				}
				_freezeTicks = 0;
			}
			if (!grazePreempted &&
				(Main.GameUpdateCount + (uint)npc.whoAmI) % 15 != 0)
				return;
			// Statue-spawned and penned critters are decor/farm,
			// not a warning language. Never panic them out.
			if (npc.SpawnedFromStatue || IsPenned(npc))
			{
				ClearAmbientPose();
				_hasHome = false;
				return;
			}
			if (!_hasHome)
			{
				_home = npc.Center;
				_hasHome = true;
			}
			// Sample before spending budget: calm critters are free.
			if (!ThreatCache.TrySample(npc.Center, out Vector2 awayFromThreat, out float strength))
			{
				if (!warningsOnly && (int)Main.GameUpdateCount >= _freezeCooldownUntilTick &&
					TryStartGraze(npc, config))
					return;
				// Quiet gaps (#170): homeward drift is cosmetic,
				// so one admitted drift per locality per cooldown.
				// Only a critter actually drifting spends the
				// admission: settled recentring and too-far home
				// resets inside DriftHome are housekeeping, not a
				// vignette, and must not starve real drifters.
				// Off/Inherit-resolved-off admits everything.
				float driftDist = Vector2.Distance(_home, npc.Center);
				bool drifting = driftDist >= 8f * 16f && driftDist <= 90f * 16f;
				if (!warningsOnly && (int)Main.GameUpdateCount >= _freezeCooldownUntilTick &&
					(!drifting || AmbientPacing.Admit(
					AmbientVignetteKind.CritterDrift, npc.Center,
					(long)Main.GameUpdateCount, config, config.CritterPacing)))
					DriftHome(npc, cls);
				return;
			}
			_grazeTicks = 0; // threat owns this tick whole
			if (!TrySpendBudget())
				return;

			// Alert tier: stop and face the threat. This freeze is the
			// tell players learn first.
			if (strength < 0.45f)
			{
				// Freeze once, then a long cooldown: directionless
				// nights must not freeze-loop critters all night.
				if ((int)Main.GameUpdateCount < _freezeCooldownUntilTick)
					return;
				// Quiet gaps (#170): the alert freeze is the
				// cosmetic tell; panic below stays safety.
				if (!AmbientPacing.Admit(
					AmbientVignetteKind.CritterFreeze, npc.Center,
					(long)Main.GameUpdateCount, config, config.CritterPacing))
					return;
				npc.direction = awayFromThreat.X > 0f ? -1 : 1;
				npc.spriteDirection = npc.direction;
				_freezeTicks = 20 + Main.rand.Next(20);
				_freezeCooldownUntilTick =
					(int)Main.GameUpdateCount + 60 * 12;
				npc.velocity.X *= 0.5f;
				return;
			}

			// Keep the existing warning cooldown as a short settling window:
			// do not pull fleeing wildlife straight back into its old territory.
			_freezeCooldownUntilTick = Math.Max(_freezeCooldownUntilTick,
				(int)Main.GameUpdateCount + 60 * 3);

			// Panic tier: capped flee bias. Horizontal for ground types
			// (vanilla hop AI owns Y), full 2D for flyers, down for
			// fireflies, sideways-and-down for swimmers in water.
			float cap = cls switch
			{
				CritterClass.Ground => 3.2f,
				CritterClass.Flyer => 4.0f,
				CritterClass.Firefly => 1.6f,
				CritterClass.Swimmer => 2.4f,
				CritterClass.Crawler => 0.8f,
				_ => 0f
			};
			float targetX = MathHelper.Clamp(awayFromThreat.X * cap * strength, -cap, cap);
			// Panic must not flee a critter into lava, a wall, or off a
			// cliff: a warning language that kills the messenger (or
			// empties the pen) teaches players to ignore it. Blocked
			// flee direction reads as a freeze instead.
			if (targetX != 0f && HazardAhead(npc, Math.Sign(targetX), cls))
			{
				npc.velocity.X *= 0.6f;
				return;
			}
			npc.velocity.X = MathHelper.Lerp(npc.velocity.X, targetX, 0.35f);
			if (targetX != 0f)
			{
				npc.direction = targetX > 0f ? 1 : -1;
				npc.spriteDirection = npc.direction;
			}

			switch (cls)
			{
				case CritterClass.Flyer when !npc.collideY:
					// Burst upward and away.
					npc.velocity.Y = MathHelper.Lerp(npc.velocity.Y, -2.2f * strength, 0.3f);
					break;
				case CritterClass.Firefly:
					// Drop toward the ground and go quiet, unless the
					// ground below is lava.
					if (!LavaBelow(npc))
						npc.velocity.Y = MathHelper.Lerp(npc.velocity.Y, 1.2f, 0.2f);
					break;
				case CritterClass.Swimmer when npc.wet:
					npc.velocity.Y = MathHelper.Lerp(npc.velocity.Y, 0.8f, 0.2f);
					break;
			}
		}

		// Start a rabbit graze (#165) if every gate passes.
		// Called only on a threat-free stagger tick, after the
		// statue/pen checks above; the decision re-checks the
		// yields so a flipped switch cannot slip through.
		// Starting cools the patch in transient memory and
		// this bunny's own re-graze cooldown, so neither the
		// tile nor the bunny metronomes.
		private bool TryStartGraze(NPC npc,
			MoonlitNeighborsServerConfig config)
		{
			// Config first: disabled grazing must not even
			// consume randomness, so off is exactly vanilla.
			if (!config.AllowsRabbitGraze(npc.type) ||
				npc.type != NPCID.Bunny || !npc.collideY ||
				npc.wet || Math.Abs(npc.velocity.X) > 0.5f ||
				(int)Main.GameUpdateCount < _grazeCooldownUntilTick)
				return false;
			// Occasional, not constant: about one eligible
			// think in eight starts a nibble.
			if (Main.rand.Next(8) != 0)
				return false;
			GrazeSurface surface = SampleFeetSurface(npc,
				out int patchX, out int patchY);
			var decision = RabbitGraze.Evaluate(
				new RabbitGrazeInput
				{
					Enabled = config.AllowsRabbitGraze(npc.type),
					Server = true,
					CalmLevel = false, // Calm returned above
					CritterReleased = false, // checked above
					OrdinaryBunny = true,
					Wild = true, // statue/pen checked above
					Grounded = npc.collideY,
					Idle = Math.Abs(npc.velocity.X) <= 0.5f,
					ThreatPresent = false, // sampled above
					SafetyActive = _freezeTicks > 0,
					Surface = surface,
					PatchCoolingDown = RabbitGraze
						.IsPatchCoolingDown(patchX, patchY,
							(long)Main.GameUpdateCount),
					BiteElapsedTicks = 0,
					ChecksUsed = RabbitGraze.MaxChecks,
				});
			if (!decision.Active)
				return false;
			if (!RabbitGraze.CoolPatch(patchX, patchY,
					(long)Main.GameUpdateCount))
				return false;
			_grazePatchX = patchX;
			_grazePatchY = patchY;
			_grazeTicks = 60 + Main.rand.Next(
				RabbitGraze.MaxDurationTicks - 60 + 1);
			_grazeCooldownUntilTick =
				(int)Main.GameUpdateCount + 60 * 10;
			// Home was anchored by the caller above; grazing
			// reuses that state instead of minting its own.
			npc.velocity.X *= 0.5f;
			return true;
		}

		// Classify exactly one tile: the tile the critter
		// stands on (the sampled feet tile, #165). Nothing
		// around it is read. Ordinary grass only counts as
		// grazeable; planter/pot/herb tiles are a player
		// garden, platforms and bare stone refuse, and any
		// liquid or non-solid tile is not safe grass.
		private static GrazeSurface SampleFeetSurface(NPC npc,
			out int tileX, out int tileY)
		{
			tileX = (int)(npc.Center.X / 16f);
			tileY = (int)((npc.Bottom.Y + 1f) / 16f);
			if (tileX < 0 || tileY < 0 ||
				tileX >= Main.maxTilesX || tileY >= Main.maxTilesY)
				return GrazeSurface.None;
			Tile tile = Main.tile[tileX, tileY];
			if (tile == null || !tile.HasTile ||
				tile.LiquidAmount > 0)
				return GrazeSurface.None;
			switch (tile.TileType)
			{
				case TileID.Grass:
					return Main.tileSolid[tile.TileType] &&
						!Main.tileSolidTop[tile.TileType]
						? GrazeSurface.Grass : GrazeSurface.Other;
				case TileID.Platforms:
					return GrazeSurface.Platform;
				case TileID.ClayPot:
				case TileID.PlanterBox:
				case TileID.Plants:
				case TileID.Plants2:
				case TileID.ImmatureHerbs:
				case TileID.MatureHerbs:
				case TileID.BloomingHerbs:
					return GrazeSurface.PlayerGarden;
				case TileID.Stone:
				case TileID.GrayBrick:
					return GrazeSurface.BareStone;
				default:
					return GrazeSurface.Other;
			}
		}

		// After a scatter, drift back toward where this critter
		// lives. Gentle, capped, hazard-checked like fleeing:
		// homing must never walk a bunny into lava or off a cliff
		// either. Home updates when the critter settles somewhere
		// new for a while, so this is a territory, not a leash.
		private void DriftHome(NPC npc, CritterClass cls)
		{
			// Ambient homeward movement must yield to native landing and
			// terrain contact. Genuine threat responses use their own path.
			if (cls == CritterClass.Flyer && (npc.collideY || npc.collideX))
				return;
			Vector2 toHome = _home - npc.Center;
			float dist = toHome.Length();
			if (dist < 8f * 16f)
			{
				// Settled: territory recentres slowly.
				_home = Vector2.Lerp(_home, npc.Center, 0.02f);
				return;
			}
			if (dist > 90f * 16f)
			{
				_home = npc.Center; // too far; this is home now
				return;
			}
			float cap = cls == CritterClass.Flyer ? 1.4f
				: cls == CritterClass.Crawler ? 0.3f : 0.9f;
			float targetX = MathHelper.Clamp(toHome.X * 0.02f, -cap, cap);
			if (targetX != 0f && HazardAhead(npc, Math.Sign(targetX), cls))
				return;
			npc.velocity.X = MathHelper.Lerp(npc.velocity.X, targetX, 0.15f);
			if (cls == CritterClass.Flyer && Math.Abs(toHome.Y) > 3f * 16f)
				npc.velocity.Y = MathHelper.Lerp(npc.velocity.Y,
					MathHelper.Clamp(toHome.Y * 0.02f, -1f, 1f), 0.1f);
		}

		// A pen is an enclosure, not a 1-tile hole: scan outward in the
		// four cardinal directions for a barrier within pen range.
		// Fences are walls in Terraria, not tiles, so a fence pen has no
		// solid tile and no wall behind the critter standing in the
		// middle of it; the old adjacent-solid test missed it entirely
		// and panicked penned critters against (and out of) the fence.
		// Ground critters only need left/right barriers plus a floor;
		// flyers need a roof as well or the pen is open sky.
		internal static bool IsWildPrey(NPC npc) =>
			Allowlist.ContainsKey(npc.type) && !npc.SpawnedFromStatue &&
			FriendlyPolicy.EffectiveCritterFor(npc.type) == CritterSetting.FullReactions &&
			!IsPenned(npc);

		private static bool IsPenned(NPC npc)
		{
			int x = (int)(npc.Center.X / 16f);
			int feetY = (int)((npc.Center.Y + npc.height / 2f - 4f) / 16f);
			const int range = 12; // tiles; bigger than this is a field

			bool left = BarrierWithin(x, feetY, -1, 0, range);
			bool right = BarrierWithin(x, feetY, 1, 0, range);
			if (!left || !right)
				return false;
			// Floor within a short drop, or it is a pit/shaft, and
			// falling critters are not penned decor.
			if (!BarrierWithin(x, feetY, 0, 1, 4))
				return false;
			// Flyers/fireflies escape upward: require a ceiling too.
			if (npc.noGravity && !BarrierWithin(x, feetY, 0, -1, range))
				return false;
			return true;
		}

		private static bool BarrierWithin(int x, int y, int dx, int dy, int range)
		{
			for (int step = 1; step <= range; step++)
			{
				int tx = x + dx * step;
				int ty = y + dy * step;
				if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
					return true; // world edge is a barrier
				if (dx != 0)
				{
					// Horizontal barrier: a fence at feet height, or
					// a wall/door spanning feet and body rows. A lone
					// 1-high step or hillside at feet height is
					// hop-over terrain, not a pen wall.
					Tile feet = Main.tile[tx, ty];
					if (feet != null && IsFenceWall(feet.WallType))
						return true;
					if (IsBarrier(tx, ty) && IsBarrier(tx, ty - 1))
						return true;
				}
				else if (IsBarrier(tx, ty))
					return true;
			}
			return false;
		}

		private static bool IsBarrier(int x, int y)
		{
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
				return true;
			Tile tile = Main.tile[x, y];
			if (tile == null)
				return false;
			if (tile.HasTile && (Main.tileSolid[tile.TileType]
				|| Main.tileSolidTop[tile.TileType]
				|| tile.TileType == TileID.ClosedDoor))
				return true;
			return IsFenceWall(tile.WallType);
		}

		private static bool IsFenceWall(int wallType)
		{
			switch (wallType)
			{
				case WallID.WoodenFence:
				case WallID.MetalFence:
				case WallID.EbonwoodFence:
				case WallID.RichMahoganyFence:
				case WallID.PearlwoodFence:
				case WallID.ShadewoodFence:
				case WallID.IronFence:
				case WallID.BorealWoodFence:
				case WallID.PalmWoodFence:
					return true;
				default:
					return false;
			}
		}

		// Lava, a 2-high wall, or (for ground types) a cliff with no
		// floor within a short drop ahead. Flyers only fear lava/walls
		// at their own height; swimmers fear fleeing into lava.
		private static bool HazardAhead(NPC npc, int dir, CritterClass cls)
		{
			int aheadX = (int)((npc.Center.X + dir * (npc.width / 2f + 10f)) / 16f);
			int feetY = (int)((npc.Center.Y + npc.height / 2f - 4f) / 16f);
			int bodyY = (int)(npc.Center.Y / 16f);
			if (aheadX < 0 || aheadX >= Main.maxTilesX)
				return true;

			if (IsLava(aheadX, feetY) || IsLava(aheadX, bodyY)
				|| IsLava(aheadX, feetY + 1))
				return true;

			bool ground = cls == CritterClass.Ground || cls == CritterClass.Crawler;
			if (ground)
			{
				// Wall at feet and body height: fleeing just pins the
				// critter against it. A 1-high step it can hop.
				if (IsSolid(aheadX, feetY) && IsSolid(aheadX, bodyY))
					return true;
				// Cliff: no floor within 4 tiles below the tile ahead.
				// Only when grounded; a hopping bunny is already
				// committed to its arc.
				if (npc.collideY)
				{
					bool floor = false;
					for (int dy = 1; dy <= 4; dy++)
					{
						if (IsSolid(aheadX, feetY + dy)
							|| IsSolidTop(aheadX, feetY + dy))
						{
							floor = true;
							break;
						}
						if (IsLava(aheadX, feetY + dy))
							return true;
					}
					if (!floor)
						return true;
				}
			}
			return false;
		}

		private static bool LavaBelow(NPC npc)
		{
			int x = (int)(npc.Center.X / 16f);
			int y = (int)((npc.Center.Y + npc.height / 2f) / 16f);
			for (int dy = 0; dy <= 3; dy++)
				if (IsLava(x, y + dy))
					return true;
			return false;
		}

		private static bool IsLava(int x, int y)
		{
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
				return false;
			Tile tile = Main.tile[x, y];
			return tile != null && tile.LiquidAmount > 0
				&& tile.LiquidType == LiquidID.Lava;
		}

		private static bool IsSolid(int x, int y)
		{
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
				return true;
			Tile tile = Main.tile[x, y];
			return tile != null && tile.HasTile && Main.tileSolid[tile.TileType];
		}

		private static bool IsSolidTop(int x, int y)
		{
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
				return false;
			Tile tile = Main.tile[x, y];
			return tile != null && tile.HasTile && Main.tileSolidTop[tile.TileType];
		}
	}

	// Cached threat point, refreshed on a timer instead of per critter.
	// Sources: active bosses, invasions/events, blood moon / eclipse
	// (directionless skittishness), plus anything the director registers
	// through SetExternalThreat (probes/raids) without this file needing
	// to know the director exists.
	public class ThreatCache : ModSystem
	{
		private const float ThreatRadius = 75f * 16f; // 75 tiles
		private const int RefreshInterval = 30;        // ticks

		private static readonly System.Collections.Generic.List<Vector2> _threatCenters =
			new System.Collections.Generic.List<Vector2>();
		private static bool _hasThreat;
		private static bool _directionless; // blood moon / eclipse: no safe direction
		private static Vector2 _externalCenter;
		private static float _externalStrength;
		private static int _externalTicks;

		// Chunked-scan pending state (issue #135). One flattened
		// scan: slots for bosses, then one slot band per player
		// for the invasion nearest search. Pending centres and
		// the directionless flag publish only when the completing
		// chunk lands; TrySample keeps reading the previous
		// complete list until then. The scan start snapshots the
		// invasion switch and usable players, so a mid-scan
		// change cannot reshape the bands.
		private static readonly System.Collections.Generic.List<Vector2>
			_PendingCenters = new System.Collections.Generic.List<Vector2>();
		private static bool _pendingDirectionless;
		private static bool _scanInvasion;
		private static int _scanPlayers;
		private static readonly Vector2[] _scanPlayerCenters =
			new Vector2[Main.maxPlayers];
		private static readonly float[] _scanBestDist =
			new float[Main.maxPlayers];
		private static readonly Vector2[] _scanBestCenter =
			new Vector2[Main.maxPlayers];
		private static readonly bool[] _scanHasBest =
			new bool[Main.maxPlayers];

		/// <summary>
		/// Director hook: register a probe/raid position critters should
		/// react to. Strength 0..1, lasts <paramref name="ticks"/> ticks.
		/// Safe to call every director tick; latest call wins.
		/// </summary>
		public static void SetExternalThreat(Vector2 center, float strength, int ticks)
		{
			_externalCenter = center;
			_externalStrength = MathHelper.Clamp(strength, 0f, 1f);
			// Capped + refresh-based, same as town alert (#39).
			_externalTicks = Math.Min(Math.Max(_externalTicks, ticks), 900);
		}

		public static void ClearExternalThreat()
		{
			_externalTicks = 0;
			_externalStrength = 0f;
		}

		public override void PostUpdateNPCs()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (_externalTicks > 0)
				_externalTicks--;
			// Continuation chunks run every tick (issue #135);
			// only scan starts wait for the refresh cadence.
			bool continuing = EcologyScheduler.InProgress(
				EcologyScheduler.LaneThreat);
			if (!continuing && !PerfSystem.AmbientDue(
					RefreshInterval, phase: 15))
				return;
			if (StepScan())
				PublishScan();
		}

		// Scan shape: band 0 is the boss pass over all slots.
		// Each usable player then owns one band of the same slot
		// range for the invasion nearest search. Unusable players
		// are snapshotted out at scan start, so the scheduler
		// SkipTo below is only a guard, never the plan.
		private static int ScanTotal =>
			Main.maxNPCs * (1 + _scanPlayers);

		private static void BeginScan()
		{
			_PendingCenters.Clear();
			_pendingDirectionless = Main.bloodMoon || Main.eclipse;
			_scanInvasion = Main.invasionType > 0;
			_scanPlayers = 0;
			if (_scanInvasion)
			{
				for (int pi = 0; pi < Main.maxPlayers; pi++)
				{
					Player player = Main.player[pi];
					if (player == null || !player.active || player.dead)
						continue;
					_scanPlayerCenters[_scanPlayers] = player.Center;
					_scanBestDist[_scanPlayers] = float.MaxValue;
					_scanBestCenter[_scanPlayers] = Vector2.Zero;
					_scanHasBest[_scanPlayers] = false;
					_scanPlayers++;
				}
			}
		}

		private static bool StepScan()
		{
			bool starting = !EcologyScheduler.InProgress(
				EcologyScheduler.LaneThreat);
			if (starting)
				BeginScan();
			bool completed = EcologyScheduler.Step(
				EcologyScheduler.LaneThreat, ScanTotal,
				out int start, out int end);
			for (int idx = start; idx < end; idx++)
			{
				NPC npc = Main.npc[idx % Main.maxNPCs];
				// Bosses first, then invasion hostiles nearest a
				// player. First-hostile-anywhere gave critters a
				// threat centre across the map. Capped list,
				// sampled nearest. Cap is checked per pending add.
				int band = idx / Main.maxNPCs;
				if (band == 0)
				{
					if (npc.active && npc.boss && !npc.friendly
						&& _PendingCenters.Count < 8)
						_PendingCenters.Add(npc.Center);
				}
				else if (_scanInvasion)
				{
					int pi = band - 1;
					if (pi >= _scanPlayers || !npc.active
						|| npc.friendly || npc.townNPC || npc.boss)
						continue;
					float d = Vector2.DistanceSquared(
						npc.Center, _scanPlayerCenters[pi]);
					if (d < _scanBestDist[pi])
					{
						_scanBestDist[pi] = d;
						_scanBestCenter[pi] = npc.Center;
						_scanHasBest[pi] = true;
					}
				}
			}
			return completed;
		}

		// The completing chunk's one publish point. Collection
		// order matches the old scan: boss centres in slot order,
		// then each player's nearest invasion hostile, stopping
		// at the same 8-centre cap. Directionless arrives with
		// the same publish, so one refresh is never half-visible.
		private static void PublishScan()
		{
			_threatCenters.Clear();
			_threatCenters.AddRange(_PendingCenters);
			if (_scanInvasion)
			{
				for (int pi = 0; pi < _scanPlayers
					&& _threatCenters.Count < 8; pi++)
				{
					if (_scanHasBest[pi])
						_threatCenters.Add(_scanBestCenter[pi]);
				}
			}
			_directionless = _pendingDirectionless;
			_hasThreat = _threatCenters.Count > 0;
			_PendingCenters.Clear();
		}

		/// <summary>
		/// Sample threat at a position. Returns false when calm.
		/// <paramref name="awayFromThreat"/> is a unit-ish direction to flee;
		/// <paramref name="strength"/> is 0..1, 1 at the threat itself.
		/// </summary>
		public static bool TrySample(Vector2 position, out Vector2 awayFromThreat, out float strength)
		{
			awayFromThreat = Vector2.Zero;
			strength = 0f;

			// Nearest directional threat wins; external (probe/raid)
			// is its own centre with its own strength scaling, not
			// a no-op multiplier on someone else's.
			Vector2 bestAway = Vector2.Zero;
			float best = 0f;
			for (int i = 0; i < _threatCenters.Count; i++)
			{
				Vector2 delta = position - _threatCenters[i];
				float dist = delta.Length();
				if (dist >= ThreatRadius)
					continue;
				float str = 1f - dist / ThreatRadius;
				if (str > best)
				{
					best = str;
					bestAway = dist > 1f ? delta / dist : new Vector2(1f, 0f);
				}
			}
			if (_externalTicks > 0)
			{
				Vector2 delta = position - _externalCenter;
				float dist = delta.Length();
				if (dist < ThreatRadius)
				{
					float str = _externalStrength * (1f - dist / ThreatRadius);
					// External strength also floors nearby strength:
					// a raid at the town edge is panic-tier close in.
					str = Math.Max(str, _externalStrength * 0.6f *
						Math.Max(0f, 1f - dist / (ThreatRadius * 0.5f)));
					if (str > best)
					{
						best = str;
						bestAway = dist > 1f ? delta / dist : new Vector2(1f, 0f);
					}
				}
			}
			if (best > 0.05f)
			{
				strength = Math.Min(best, 1f);
				awayFromThreat = bestAway;
				return true;
			}

			if (_directionless)
			{
				// A far boss does not mask directionless skittishness.
				strength = 0.3f;
				awayFromThreat = new Vector2(position.X % 2f < 1f ? 1f : -1f, 0f);
				return true;
			}
			return false;
		}

		public override void OnWorldUnload()
		{
			// Grazed-patch memory is transient only (#165):
			// it never survives the world it was grazed in.
			RabbitGraze.Reset();
			_hasThreat = false;
			_threatCenters.Clear();
			_directionless = false;
			_externalTicks = 0;
			ExternalResetPendingState();
		}

		// A half-walked scan must never publish into the next
		// world (issue #135): drop the lane and every pending
		// centre with it, on unload and only there.
		private static void ExternalResetPendingState()
		{
			EcologyScheduler.Reset(EcologyScheduler.LaneThreat);
			_PendingCenters.Clear();
			_pendingDirectionless = false;
			_scanInvasion = false;
			_scanPlayers = 0;
			for (int pi = 0; pi < Main.maxPlayers; pi++)
			{
				_scanBestCenter[pi] = Vector2.Zero;
				_scanBestDist[pi] = float.MaxValue;
				_scanHasBest[pi] = false;
			}
		}
	}
}
