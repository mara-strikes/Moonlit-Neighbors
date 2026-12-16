using System;
using MoonlitNeighbors.Common.Config;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Ambient
{
	// A town cat nap (#180): at an ordinary idle stop during calm
	// daytime, a housed town cat settles where it already stopped
	// on sunny ground and stays settled for a little while.
	//
	// Steer, don't drive, at its smallest: this never travels
	// anywhere (no furniture trips, no pathfinding, no shops
	// blocked), never writes npc.ai[], never touches housing,
	// and while napping it only damps horizontal velocity the
	// way CritterWarnings freeze does. Any real vanilla motion
	// (velocity over the wake threshold) ends the nap untouched,
	// so there is no movement lock to fight: vanilla AI always
	// wins, we just hold still stops a little longer. No native
	// sleeping frame could be verified without an in-game run,
	// so no frame is forced and no art is added; vanilla's own
	// idle pose at the stop is the resting pose this ships with
	// (the #180 report-back: verify a pose in game before art).
	//
	// Gates, all server-side: the CatNapEnabled kill switch
	// (default off), the per-type town policy (Vanilla and
	// ShelterOnly both release the cat; FullReactions is the
	// only setting that naps, so a per-type Vanilla rule is the
	// per-type Off), Calm, town alert, nearby danger, hurt,
	// rain, night, indoors, not housed, and a player close
	// enough to pet (interaction always wakes it first).
	// Per-entity state only: live disable wakes on the next
	// PostAI, SetDefaults/OnSpawn reset covers slot reuse, and
	// instances die with the world on unload. No full scans:
	// danger and player checks run only on the wake-recheck
	// interval (every NapRecheckTicks of a nap, on an idle tick
	// otherwise), the same shape as FriendlyAI.
	public class CatNap : GlobalNPC
	{
		public override bool InstancePerEntity => true;

		// Idle polls stagger on whoAmI; wake rechecks use this
		// interval so petting/danger costs stay bounded either way.
		private const int RecheckInterval = 10;
		private const int NapRecheckTicks = 10;
		private const float DangerRange = 12f * 16f;
		private const float PetRange = 10f * 16f;
		private const float IdleSpeed = 0.05f;    // below this counts as an idle stop
		private const float WakeSpeed = 0.35f;    // vanilla clearly moving: nap is over
		private const int WakeCooldown = 60 * 8;  // settle again no sooner than this
		private const int MinNapSeconds = 8;
		private const int MaxNapSeconds = 20;

		private int _tick;
		private bool _napping;
		private int _napUntilTick;
		private int _cooldownUntilTick;
		private int _recheckTick;

		/// <summary>True while this cat is holding its nap stop.</summary>
		public bool IsNapping => _napping;

		/// <summary>Ticks remaining in the current nap; 0 when awake.
		/// Per-cat fixture/log read (#180: no synchronized naps).</summary>
		public int NapTicksLeft => _napping
			? Math.Max(_napUntilTick - _tick, 0) : 0;

		private void ResetState()
		{
			_tick = 0;
			_napping = false;
			_napUntilTick = 0;
			_cooldownUntilTick = 0;
			_recheckTick = 0;
		}

		public override void SetDefaults(NPC npc) => ResetState();

		public override void OnSpawn(NPC npc, IEntitySource source) => ResetState();

		private void Wake()
		{
			_napping = false;
			_cooldownUntilTick = _tick + WakeCooldown;
		}

		// Config instance cached once (#50), same reasoning as
		// FriendlyAI: fields read live, instance stable.
		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??= ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		public override void PostAI(NPC npc)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (npc.type != NPCID.TownCat)
				return;
			// Per-entity tick: PostAI runs once per tick, so this
			// is the game clock for this cat and lets fixtures
			// drive PostAI directly (CritterWarnings freeze
			// countdown already assumes one call per tick).
			_tick++;
			var config = Config;
			// Live disable (CritterWarnings pattern): kill
			// switch off, town policy not FullReactions, or
			// Calm ends any nap and releases the cat entirely.
			if (config == null || !config.CatNapEnabled
				|| config.Level == MoonlitNeighborsLevel.Calm
				|| FriendlyPolicy.EffectiveTownFor(npc.type)
					!= TownSetting.FullReactions)
			{
				if (_napping)
					Wake();
				return;
			}
			if (_napping)
			{
				// Cheap every-tick wakes first: town alert
				// (cached by TownLifeSystem), hurt, and vanilla
				// clearly moving again. The last one is the
				// no-lock rule: a cat vanilla decides to walk
				// is walked, nap or no nap, and the velocity is
				// left exactly alone. Waking here also hands the
				// cat straight back to FriendlyAI shelter logic.
				if (TownLifeSystem.IsAlert || Hurt(npc)
					|| Math.Abs(npc.velocity.X) > WakeSpeed
					|| !npc.collideY)
				{
					Wake();
					return;
				}
				if (_tick >= _napUntilTick)
				{
					Wake();
					return;
				}
				if (_tick >= _recheckTick)
				{
					_recheckTick = _tick + NapRecheckTicks;
					if (!NapConditionsLive(npc, config))
					{
						Wake();
						return;
					}
				}
				// Hold the stop: damp only, never push. Vanilla
				// keeps gravity, doors and floors; we keep the
				// cat from drifting off its sunny square.
				npc.velocity.X *= 0.8f;
				return;
			}
			// Not napping: consider starting only on the stagger,
			// and only after the wake cooldown has passed.
			if (_tick < _cooldownUntilTick)
				return;
			if ((_tick + npc.whoAmI) % RecheckInterval != 0)
				return;
			if (NapConditionsLive(npc, config))
			{
				_napping = true;
				// Per-cat duration roll: two cats stopped in the
				// same sun do not nap in perfect sync.
				_napUntilTick = _tick + 60 * Main.rand.Next(
					MinNapSeconds, MaxNapSeconds + 1);
				_recheckTick = _tick + NapRecheckTicks;
			}
		}

		// Live nap conditions from world state. Danger and player
		// proximity are bounded local checks (same filters as
		// FriendlyAI); the rest are single-tile or cached reads.
		private static bool NapConditionsLive(NPC npc,
			MoonlitNeighborsServerConfig config)
		{
			int tx = (int)(npc.Center.X / 16f);
			int feetY = (int)((npc.Center.Y + npc.height / 2f - 4f) / 16f);
			return CanNap(
				enabled: config.CatNapEnabled,
				fullTown: FriendlyPolicy.EffectiveTownFor(npc.type)
					== TownSetting.FullReactions,
				calm: config.Level == MoonlitNeighborsLevel.Calm,
				housed: !npc.homeless,
				dayTime: Main.dayTime,
				raining: Main.raining,
				sunlit: IsSunlitSquare(tx, feetY),
				alert: TownLifeSystem.IsAlert,
				dangerNear: DangerNear(npc),
				hurt: Hurt(npc),
				indoors: TownLifeSystem.IsIndoors(npc),
				idleStop: Math.Abs(npc.velocity.X) < IdleSpeed
					&& npc.collideY,
				playerBusy: PlayerBusy(npc));
		}

		// Pure nap decision (#180 fixture matrix): every input is
		// explicit so sun/rain/night/alert/petting can be compared
		// without a live world. PostAI gathers the same inputs live.
		public static bool CanNap(bool enabled, bool fullTown, bool calm,
			bool housed, bool dayTime, bool raining, bool sunlit,
			bool alert, bool dangerNear, bool hurt, bool indoors,
			bool idleStop, bool playerBusy)
		{
			return enabled && fullTown && !calm && housed && dayTime
				&& !raining && sunlit && !alert && !dangerNear && !hurt
				&& !indoors && idleStop && !playerBusy;
		}

		// A sunny square to nap on: above the surface line, a
		// solid floor at/below the feet tile, and open sky (no
		// solid top, no wall) six tiles up. One tile column only;
		// the cat is already standing there, this never travels
		// to find one.
		public static bool IsSunlitSquare(int tx, int ty)
		{
			if (tx < 1 || tx >= Main.maxTilesX - 1
				|| ty < 8 || ty >= Main.maxTilesY - 4)
				return false;
			if (ty >= Main.worldSurface)
				return false; // underground is not a sunny place
			if (!IsFloor(tx, ty + 1) && !IsFloor(tx, ty + 2))
				return false;
			for (int y = ty - 6; y <= ty; y++)
			{
				Tile tile = Main.tile[tx, y];
				if (tile == null)
					continue;
				if (tile.WallType != WallID.None)
					return false;
				if (tile.HasTile && (Main.tileSolid[tile.TileType]
					|| Main.tileSolidTop[tile.TileType]))
					return false;
			}
			return true;
		}

		private static bool IsFloor(int x, int y)
		{
			if (x < 0 || x >= Main.maxTilesX
				|| y < 0 || y >= Main.maxTilesY)
				return false;
			Tile tile = Main.tile[x, y];
			return tile != null && tile.HasTile
				&& (Main.tileSolid[tile.TileType]
					|| Main.tileSolidTop[tile.TileType]);
		}

		private static bool Hurt(NPC npc) =>
			npc.life < npc.lifeMax * 0.35f;

		// Hostile close enough to be this cat's problem. Same
		// filter as FriendlyAI.NearestThreat, bounded to the
		// wake range and early-out on the first hit.
		private static bool DangerNear(NPC npc)
		{
			float rangeSq = DangerRange * DangerRange;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (!other.active || other.friendly || other.townNPC
					|| other.life <= 0 || other.damage <= 0)
					continue;
				if (Vector2.DistanceSquared(other.Center, npc.Center)
					< rangeSq)
					return true;
			}
			return false;
		}

		// A player close enough to pet: interaction always wins,
		// so a napping cat is awake before the chat could open.
		private static bool PlayerBusy(NPC npc)
		{
			float rangeSq = PetRange * PetRange;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				if (Vector2.DistanceSquared(player.Center, npc.Center)
					< rangeSq)
					return true;
			}
			return false;
		}
	}
}
