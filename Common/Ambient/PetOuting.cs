using System;
using Microsoft.Xna.Framework;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Features;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Ambient
{
	// Pet outing phases (#163). None is vanilla pet AI;
	// the other three are the whole experiment: walk to
	// one nearby spot, pause there, walk back, hand back.
	public enum PetOutingPhase
	{
		None,
		Outbound,
		Pausing,
		Returning
	}

	// Why a candidate spot (or the path to it) refuses.
	// The caller samples a bounded row of tiles and
	// reports the first refusal it meets; anything but
	// None keeps the pet home.
	public enum PetSpotRefusal
	{
		None,
		Ledge,      // ground ends before the spot
		ClosedDoor, // a closed door blocks the row
		Lava,       // lava at feet or body height
		Blocked,    // solid tile in the body row
		TooFar      // beyond the bounded distance
	}

	// Pet outing (#163): pilot one supported vanilla
	// ground vanity pet. While its owner remains still
	// and safe (chest sorting is the canonical case --
	// stillness is a cue, never a label), the pet may
	// investigate one nearby reachable spot, pause, then
	// return. Owner movement, combat, mounting, recall
	// or teleport ends the outing the same tick, with
	// immediate handback to vanilla pet AI.
	//
	// Exclusions are by construction: minions, sentries,
	// light pets and unknown modded projectiles (any
	// type at or past the vanilla count) never qualify,
	// and only a grounded vanity pet may start, so
	// flying/floating pets stay vanilla. Buff, damage,
	// pickup, collision and projectile count are proof
	// fields on the decision, always zero: the outing
	// writes position, velocity and facing of the one
	// existing pet projectile, and nothing else.
	// Ownership is never touched.
	//
	// Ships disabled (PetOutingEnabled, default off)
	// with per-type Inherit / Enabled / Disabled rules,
	// same layering as rabbit grazing (#165). Calm
	// level, the Vanilla preset and an active safety
	// response stand it down. Presentation is owner-side
	// cosmetic (the owner's client drives its own pet
	// projectile, as vanilla does; a second client only
	// receives the synced position), and the decision
	// itself is this pure function, so the fixture can
	// prove every named case without a live scene. No
	// population scan: the hook runs per projectile,
	// early-outs on type, and samples at most MaxChecks
	// tiles when an outing is considered.
	public struct PetOutingInput
	{
		public bool Enabled;       // config allows this type
		public bool OwnerSide;     // owner client / singleplayer
		public bool CalmLevel;     // Level == Calm stands down
		public bool VanillaPreset; // Vanilla preset stands down
		public bool SafetyActive;  // active safety response
		public bool SupportedPet;  // vanilla vanity, grounded
		public bool IsMinion;
		public bool IsSentry;
		public bool IsLightPet;
		public bool IsModded;      // unknown modded projectile
		public bool OwnerStill;    // still for StillTicks
		public bool OwnerSafe;     // no combat around owner
		public bool OwnerMoving;   // movement ends it now
		public bool CombatActive;  // owner fighting / tool out
		public bool Mounted;
		public bool RecalledOrTeleported;
		public bool PetSwapped;    // identity changed mid-outing
		public PetSpotRefusal SpotRefusal;
		public float SpotDistancePx;
		public int ChecksUsed;     // tiles sampled, <= MaxChecks
	}

	public struct PetOutingDecision
	{
		public bool Active;
		public float MaxDistancePx;
		public int PauseTicks;
		// Proof fields: an outing writes nothing but the
		// one pet's position/velocity/facing.
		public int BuffDelta;            // always 0
		public int DamageDelta;          // always 0
		public int PickupDelta;          // always 0
		public int CollisionDelta;       // always 0
		public int ProjectileCountDelta; // always 0
		public int HandbackDelayTicks;   // always 0
		public int ChecksUsed;           // echoed, <= MaxChecks
	}

	// Per-pet outing state. One instance lives on each
	// pet projectile, keyed by (owner, type): a swap or
	// a reused slot inherits nothing, and two owners'
	// pets advance fully independently.
	public struct PetOutingState
	{
		public PetOutingPhase Phase;
		public int ElapsedTicks;
		public int OwnerWhoAmI;
		public int PetType;

		public bool Matches(int ownerWhoAmI, int petType) =>
			Phase == PetOutingPhase.None ||
			(OwnerWhoAmI == ownerWhoAmI && PetType == petType);

		public void Reset()
		{
			Phase = PetOutingPhase.None;
			ElapsedTicks = 0;
			OwnerWhoAmI = -1;
			PetType = 0;
		}
	}

	public static class PetOuting
	{
		// Presentation belongs to the owning client (or single-player), not the server.
		internal static bool CanPresent(int mode, int owner, int localPlayer, int type,
			bool[] vanityPets, bool[] lightPets) =>
			(mode == NetmodeID.SinglePlayer ||
			 (mode == NetmodeID.MultiplayerClient && owner == localPlayer)) &&
			type >= 0 && type < ProjectileID.Count &&
			vanityPets != null && lightPets != null &&
			type < vanityPets.Length && type < lightPets.Length &&
			vanityPets[type] && !lightPets[type];

		// Owner still and safe this long before an outing
		// may start (10 seconds at 60 ticks).
		public const int StillTicks = 600;
		// Pause at the spot, then return.
		public const int PauseTicks = 90;
		// Bounded distance from the owner, in pixels
		// (8 tiles); the spot itself is at most 6 tiles
		// from where the pet stands.
		public const float MaxDistancePx = 8f * 16f;
		public const int MaxSpotTiles = 6;
		// Tile samples per spot search: 4 candidate
		// offsets, each walking at most MaxSpotTiles + 1
		// columns. Bounded, never a population scan.
		public const int MaxChecks = 4 * (MaxSpotTiles + 1);
		// Rest between outings for one pet.
		public const int CooldownTicks = 60 * 30;
		// Walk speed while outbound/returning, px/tick.
		public const float WalkSpeedPx = 1.2f;

		// Per-type resolution, same shape as rabbit
		// grazing (#165): the global switch is the kill
		// switch; a per-type Disabled opts one type out;
		// a per-type Enabled is the one-type exception
		// under an all-types Disabled; Inherit follows
		// the all-types choice.
		public static bool Allows(bool enabled,
			OverrideTriState all, OverrideTriState perType)
		{
			if (!enabled)
				return false;
			if (perType == OverrideTriState.Disabled)
				return false;
			if (perType == OverrideTriState.Enabled)
				return true;
			return all != OverrideTriState.Disabled;
		}

		public static PetOutingDecision Evaluate(
			PetOutingInput input)
		{
			var decision = new PetOutingDecision
			{
				Active = false,
				MaxDistancePx = MaxDistancePx,
				PauseTicks = PauseTicks,
				BuffDelta = 0,
				DamageDelta = 0,
				PickupDelta = 0,
				CollisionDelta = 0,
				ProjectileCountDelta = 0,
				HandbackDelayTicks = 0,
				ChecksUsed = input.ChecksUsed < 0
					? 0 : Math.Min(input.ChecksUsed, MaxChecks),
			};
			// Off path is exactly vanilla. Every yield is
			// checked here: Calm, Vanilla and an active
			// safety response stand down; only a supported
			// grounded vanilla vanity pet qualifies, never
			// a minion, sentry, light pet or modded
			// projectile; the owner must be still and
			// safe, and movement, combat, mounting,
			// recall/teleport or a pet swap ends it now.
			if (!input.Enabled || !input.OwnerSide ||
				input.CalmLevel || input.VanillaPreset ||
				input.SafetyActive || !input.SupportedPet ||
				input.IsMinion || input.IsSentry ||
				input.IsLightPet || input.IsModded ||
				!input.OwnerStill || !input.OwnerSafe ||
				input.OwnerMoving || input.CombatActive ||
				input.Mounted || input.RecalledOrTeleported ||
				input.PetSwapped)
				return decision;
			// One nearby reachable spot only: a ledge, a
			// closed door, lava, a blocked body row, an
			// over-distance spot, or an over-budget tile
			// sample all refuse whole.
			if (input.SpotRefusal != PetSpotRefusal.None ||
				float.IsNaN(input.SpotDistancePx) ||
				input.SpotDistancePx < 0f ||
				input.SpotDistancePx > MaxDistancePx ||
				input.ChecksUsed < 0 ||
				input.ChecksUsed > MaxChecks)
				return decision;
			decision.Active = true;
			return decision;
		}

		// Advance one outing by a tick. Interruption wins
		// in every phase and hands back the same tick
		// (phase None, no delay). Outbound reaches the
		// spot and pauses; the pause expires into the
		// return; the return arrives home and ends.
		public static PetOutingPhase Advance(
			ref PetOutingState state, bool atSpot,
			bool backHome, bool interrupted)
		{
			if (state.Phase == PetOutingPhase.None)
				return state.Phase;
			if (interrupted)
			{
				state.Reset();
				return state.Phase;
			}
			state.ElapsedTicks++;
			switch (state.Phase)
			{
				case PetOutingPhase.Outbound:
					if (atSpot)
					{
						state.Phase = PetOutingPhase.Pausing;
						state.ElapsedTicks = 0;
					}
					break;
				case PetOutingPhase.Pausing:
					if (state.ElapsedTicks >= PauseTicks)
					{
						state.Phase = PetOutingPhase.Returning;
						state.ElapsedTicks = 0;
					}
					break;
				case PetOutingPhase.Returning:
					if (backHome)
						state.Reset();
					break;
			}
			return state.Phase;
		}
	}

	// Wiring: one instance per projectile, early-out on
	// type so non-pets cost a bounds check. While an
	// outing runs, PreAI returns false and vanilla pet
	// AI is suspended; ending the outing returns true
	// from the next tick, which is the immediate
	// handback. Only the owner's side drives (single-
	// player, or the owning client); other clients and
	// the server leave the projectile to vanilla sync,
	// so a second client sees the synced position and
	// nothing else changes for it.
	public class PetOutingProjectile : GlobalProjectile
	{
		public override bool InstancePerEntity => true;

		private PetOutingState _state;
		private int _stillTicks;
		private long _cooldownUntilTick;
		private float _startCenterX;
		private float _targetCenterX;
		private Vector2 _lastOwnerCenter;
		private bool _hasLastOwnerCenter;

		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??=
				ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		private void ResetState()
		{
			_state.Reset();
			_stillTicks = 0;
			_cooldownUntilTick = 0;
			_hasLastOwnerCenter = false;
		}

		// Slot reuse inherits nothing (#163 cleanup).
		public override void SetDefaults(Projectile projectile) =>
			ResetState();

		public override void OnSpawn(Projectile projectile,
			IEntitySource source) => ResetState();

		private void EndOuting(Projectile projectile, long now)
		{
			_state.Reset();
			_stillTicks = 0;
			_cooldownUntilTick = now + PetOuting.CooldownTicks;
			projectile.velocity = Vector2.Zero;
			projectile.netUpdate = true;
		}

		public override bool PreAI(Projectile projectile)
		{
			// Exclusions first, cheapest first: modded
			// types, non-vanity, light pets, minions and
			// sentries are never ours.
			if (!PetOuting.CanPresent(Main.netMode, projectile.owner, Main.myPlayer,
				projectile.type, Main.vanityPet, Main.lightPet) ||
				projectile.minion || projectile.sentry)
				return true;
			long now = (long)Main.GameUpdateCount;
			var config = Config;
			// Live disable (or no config) ends any outing
			// now and leaves vanilla exactly as it was.
			if (config == null ||
				!config.AllowsPetOuting(projectile.type))
			{
				if (_state.Phase != PetOutingPhase.None)
					EndOuting(projectile, now);
				_stillTicks = 0;
				return true;
			}
			int ownerWho = projectile.owner;
			Player owner = ownerWho >= 0 &&
				ownerWho < Main.maxPlayers
				? Main.player[ownerWho] : null;
			if (owner == null || !owner.active || owner.dead)
			{
				if (_state.Phase != PetOutingPhase.None)
					EndOuting(projectile, now);
				_stillTicks = 0;
				_hasLastOwnerCenter = false;
				return true;
			}
			// Pet swap / slot reuse: identity mismatch
			// resets instead of inheriting an outing.
			if (!_state.Matches(ownerWho, projectile.type))
				ResetState();
			bool teleported = _hasLastOwnerCenter &&
				Vector2.Distance(owner.Center,
					_lastOwnerCenter) > PetOuting.MaxDistancePx;
			_lastOwnerCenter = owner.Center;
			_hasLastOwnerCenter = true;
			bool ownerMoving =
				Math.Abs(owner.velocity.X) > 0.1f ||
				Math.Abs(owner.velocity.Y) > 0.1f;
			bool combat = owner.itemAnimation > 0;
			bool interrupted = ownerMoving || combat ||
				owner.mount.Active || teleported ||
				config.Level == MoonlitNeighborsLevel.Calm ||
				config.Preset == MoonlitNeighborsPreset.Vanilla ||
				TownLifeSystem.IsAlert ||
				Vector2.Distance(projectile.Center,
					owner.Center) > PetOuting.MaxDistancePx;
			if (_state.Phase != PetOutingPhase.None)
				return DriveOuting(projectile, owner, now,
					interrupted);
			// Idle: count stillness. Chest sorting counts
			// as still (the owner is standing at a chest);
			// any movement, combat or mount resets it.
			if (interrupted)
			{
				_stillTicks = 0;
				return true;
			}
			_stillTicks++;
			if (_stillTicks < PetOuting.StillTicks ||
				now < _cooldownUntilTick)
				return true;
			if (!TryFindSpot(projectile, out float targetX,
					out PetSpotRefusal refusal,
					out int checksUsed))
			{
				// No reachable spot: rest a little before
				// sampling tiles again.
				_cooldownUntilTick = now + 300;
				return true;
			}
			var decision = PetOuting.Evaluate(
				new PetOutingInput
				{
					Enabled = true,
					OwnerSide = true,
					CalmLevel =
						config.Level ==
							MoonlitNeighborsLevel.Calm,
					VanillaPreset =
						config.Preset ==
							MoonlitNeighborsPreset.Vanilla,
					SafetyActive = TownLifeSystem.IsAlert,
					SupportedPet = true,
					OwnerStill = true,
					OwnerSafe = !combat,
					SpotRefusal = refusal,
					SpotDistancePx = Math.Abs(
						targetX - owner.Center.X),
					ChecksUsed = checksUsed,
				});
			if (!decision.Active)
			{
				_cooldownUntilTick = now + 300;
				return true;
			}
			_state.Phase = PetOutingPhase.Outbound;
			_state.ElapsedTicks = 0;
			_state.OwnerWhoAmI = ownerWho;
			_state.PetType = projectile.type;
			_startCenterX = projectile.Center.X;
			_targetCenterX = targetX;
			projectile.netUpdate = true;
			return DriveOuting(projectile, owner, now, false);
		}

		// One tick of an active outing. Returns false to
		// suspend vanilla pet AI while we drive, true on
		// the handback tick.
		private bool DriveOuting(Projectile projectile,
			Player owner, long now, bool interrupted)
		{
			float goalX = _state.Phase ==
				PetOutingPhase.Returning
				? _startCenterX : _targetCenterX;
			float dx = goalX - projectile.Center.X;
			bool atSpot = _state.Phase ==
					PetOutingPhase.Outbound &&
				Math.Abs(dx) <= PetOuting.WalkSpeedPx;
			bool backHome = _state.Phase ==
					PetOutingPhase.Returning &&
				Math.Abs(dx) <= PetOuting.WalkSpeedPx;
			PetOutingPhase before = _state.Phase;
			PetOuting.Advance(ref _state, atSpot, backHome,
				interrupted);
			if (_state.Phase == PetOutingPhase.None)
			{
				EndOuting(projectile, now);
				return true; // immediate handback
			}
			if (_state.Phase != before)
				projectile.netUpdate = true;
			if (_state.Phase == PetOutingPhase.Pausing)
			{
				projectile.velocity = Vector2.Zero;
				return false;
			}
			goalX = _state.Phase == PetOutingPhase.Returning
				? _startCenterX : _targetCenterX;
			dx = goalX - projectile.Center.X;
			float step = Math.Clamp(dx,
				-PetOuting.WalkSpeedPx, PetOuting.WalkSpeedPx);
			projectile.position.X += step;
			projectile.velocity = new Vector2(step, 0f);
			if (step != 0f)
			{
				projectile.direction = step > 0f ? 1 : -1;
				projectile.spriteDirection =
					projectile.direction;
			}
			return false;
		}

		// Bounded spot search: four candidate offsets
		// along the pet's ground row. Each column walked
		// must have solid ground, a clear body row, no
		// closed door and no lava; the first refusal
		// kills that candidate (ledge, door and lava
		// included). Grounded is required to start, so
		// flying pets never qualify.
		private bool TryFindSpot(Projectile projectile,
			out float targetCenterX,
			out PetSpotRefusal refusal, out int checksUsed)
		{
			targetCenterX = projectile.Center.X;
			refusal = PetSpotRefusal.Blocked;
			checksUsed = 0;
			int petTileX = (int)(projectile.Center.X / 16f);
			int groundTileY = (int)((projectile.position.Y +
				projectile.height) / 16f);
			if (!IsSolid(petTileX, groundTileY))
			{
				refusal = PetSpotRefusal.Ledge;
				return false;
			}
			int[] offsets = { 6, -6, 4, -4 };
			foreach (int offset in offsets)
			{
				int dir = offset > 0 ? 1 : -1;
				PetSpotRefusal candidate = PetSpotRefusal.None;
				for (int step = 1;
					step <= Math.Abs(offset); step++)
				{
					int x = petTileX + dir * step;
					checksUsed++;
					candidate = ColumnRefusal(x, groundTileY);
					if (candidate != PetSpotRefusal.None)
						break;
				}
				refusal = candidate;
				if (candidate == PetSpotRefusal.None)
				{
					targetCenterX =
						(petTileX + offset) * 16f + 8f;
					return true;
				}
			}
			return false;
		}

		private PetSpotRefusal ColumnRefusal(int tileX,
			int groundTileY)
		{
			if (tileX < 0 || tileX >= Main.maxTilesX ||
				groundTileY < 1 ||
				groundTileY >= Main.maxTilesY)
				return PetSpotRefusal.Ledge;
			Tile ground = Main.tile[tileX, groundTileY];
			Tile body = Main.tile[tileX, groundTileY - 1];
			if (HasLava(ground) || HasLava(body))
				return PetSpotRefusal.Lava;
			if (IsClosedDoor(body) || IsClosedDoor(ground))
				return PetSpotRefusal.ClosedDoor;
			if (!IsSolid(tileX, groundTileY))
				return PetSpotRefusal.Ledge;
			if (IsSolid(tileX, groundTileY - 1))
				return PetSpotRefusal.Blocked;
			return PetSpotRefusal.None;
		}

		private static bool IsSolid(int tileX, int tileY)
		{
			if (tileX < 0 || tileX >= Main.maxTilesX ||
				tileY < 0 || tileY >= Main.maxTilesY)
				return false;
			Tile tile = Main.tile[tileX, tileY];
			return tile != null && tile.HasTile &&
				Main.tileSolid[tile.TileType];
		}

		private static bool IsClosedDoor(Tile tile) =>
			tile != null && tile.HasTile &&
			tile.TileType == TileID.ClosedDoor;

		private static bool HasLava(Tile tile) =>
			tile != null && tile.LiquidAmount > 0 &&
			tile.LiquidType == LiquidID.Lava;
	}
}
