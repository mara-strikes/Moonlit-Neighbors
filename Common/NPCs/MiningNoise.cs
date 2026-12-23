using System;
using Microsoft.Xna.Framework;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.NPCs
{
	// Mining noise (#147): successfully completed, server-observed
	// mining as a second, independently optional hearing stimulus.
	//
	// The generic hearing path (#130) raises noise on a tool swing,
	// so a pick swung at air is as loud as a pick that breaks stone.
	// This evaluator is stricter: a break is accepted only when the
	// server watched one specific tile (or wall, for a hammer) present
	// under one specific player's tool, in reach, and then watched
	// that same cell become absent within a short window while the
	// tool was still in use (or just released). Everything else is
	// rejected by construction:
	//   - placement: a placement item is not a mining tool, and a
	//     cell that gains a tile was never absent;
	//   - failed swings: the watched cell is still present;
	//   - terrain generation / mass tile changes: cells nobody was
	//     watching are never examined, and one watch yields at most
	//     one break however many cells changed around it;
	//   - distant events: a target outside reach never starts a
	//     watch, and the player must still be in reach of the
	//     watched cell when it vanishes.
	// The accepted break carries only the tile centre; Hearing
	// coarsens it to a 128px cell before any enemy can read it, so
	// no exact player or tile position is ever handed to a listener.
	// Pure: the caller supplies every observation, so the fixture
	// can replay accepted and rejected breaks without a live world.

	public enum MiningTool
	{
		None,
		Pick,
		Axe,
		Hammer
	}

	public enum MiningTargetKind
	{
		None,
		Tile,
		Wall
	}

	// One player's watched cell. Owned by that player's ModPlayer;
	// cleared on disable, slot reuse and world entry/exit.
	public struct MiningWatch
	{
		public bool Active;
		public int X;
		public int Y;
		public MiningTargetKind Kind;
		public int Type;
		public int LastSeenTick;
	}

	// Everything the server observed this tick for one player.
	public struct MiningObservation
	{
		public int Now;
		public bool Server;
		public bool Enabled;
		public bool Calm;
		public bool PlayerActive;
		public bool PlayerDead;
		public MiningTool Tool;
		public bool UsingTool;
		public Vector2 PlayerCenter;
		// The cell the player's tool is aimed at, and what is in it.
		public int TargetX;
		public int TargetY;
		public bool TargetTilePresent;
		public int TargetTileType;
		public bool TargetWallPresent;
		public int TargetWallType;
		// What is in the previously watched cell right now, so a
		// break is still seen if the player already retargeted.
		public bool WatchPresent;
		public int WatchType;
	}

	public static class MiningNoise
	{
		// A break must follow the last present observation closely;
		// an old watch proves nothing about who removed the cell.
		public const int BreakWindowTicks = 30;
		// Releasing the button on the breaking swing still counts,
		// but only just: idle standing near a vanishing cell does not.
		public const int ReleaseGraceTicks = 15;
		// Generous tool reach (vanilla is ~5 tiles plus bonuses);
		// anything farther is not this player's mining.
		public const float MaxReachPx = 192f;
		// Completed pick work: louder than a swing (0.85), quieter
		// than gunfire (1.15). Coalescing may raise it to the cap.
		public const float BreakLoudness = 0.95f;

		// Per-type resolution (#147): the global switch is the
		// kill switch; a per-type Disabled opts one type out of
		// investigating mining, a per-type Enabled is the
		// one-type exception under an all-types Disabled, and
		// Inherit follows the all-types choice.
		public static bool Allows(bool enabled, OverrideTriState all,
			OverrideTriState perType)
		{
			if (!enabled) return false;
			if (perType == OverrideTriState.Disabled) return false;
			if (perType == OverrideTriState.Enabled) return true;
			return all != OverrideTriState.Disabled;
		}

		public static MiningTargetKind KindFor(MiningTool tool) => tool switch
		{
			MiningTool.Pick => MiningTargetKind.Tile,
			MiningTool.Axe => MiningTargetKind.Tile,
			MiningTool.Hammer => MiningTargetKind.Wall,
			_ => MiningTargetKind.None,
		};

		private static Vector2 CellCenter(int x, int y) =>
			new Vector2(x * 16f + 8f, y * 16f + 8f);

		private static bool InReach(Vector2 playerCenter, int x, int y) =>
			Vector2.DistanceSquared(playerCenter, CellCenter(x, y)) <=
				MaxReachPx * MaxReachPx;

		// Advance one player's watch by one observation. Returns
		// true exactly once per accepted completed break, with the
		// broken cell's centre in breakPos (coarsened downstream).
		public static bool Evaluate(ref MiningWatch watch,
			in MiningObservation obs, out Vector2 breakPos)
		{
			breakPos = Vector2.Zero;
			MiningTargetKind kind = KindFor(obs.Tool);
			if (!obs.Server || !obs.Enabled || obs.Calm ||
				!obs.PlayerActive || obs.PlayerDead ||
				kind == MiningTargetKind.None ||
				float.IsNaN(obs.PlayerCenter.X) ||
				float.IsNaN(obs.PlayerCenter.Y))
			{
				// Disable / Calm / death / placement item / client:
				// owned state clears, nothing is attributed.
				watch = default;
				return false;
			}

			// A watched cell that just vanished is a completed break,
			// even if the player already aimed at the next cell.
			// A cell still present (failed swing) or replaced by a
			// different type (placement / generation) is not.
			// Any mining tool still in hand counts: a multi-tool
			// re-aimed at a wall the tick after its tile broke
			// must not void the completed break.
			if (watch.Active && !obs.WatchPresent)
			{
				int age = obs.Now - watch.LastSeenTick;
				bool fresh = age >= 0 && age <= BreakWindowTicks &&
					(obs.UsingTool || age <= ReleaseGraceTicks);
				if (fresh && InReach(obs.PlayerCenter, watch.X, watch.Y))
				{
					breakPos = CellCenter(watch.X, watch.Y);
					watch = default;
					return true;
				}
				watch = default;
			}

			// (Re)arm the watch on the currently aimed cell, but
			// only while the tool is actually being used on a
			// present cell of the right kind, in reach. Aiming at
			// air, at a wall with a pick, or across the map arms
			// nothing, so its later disappearance means nothing.
			bool present = kind == MiningTargetKind.Tile
				? obs.TargetTilePresent
				: obs.TargetWallPresent;
			if (!obs.UsingTool || !present ||
				!InReach(obs.PlayerCenter, obs.TargetX, obs.TargetY))
			{
				if (!obs.UsingTool)
					watch = default;
				return false;
			}
			watch = new MiningWatch {
				Active = true,
				X = obs.TargetX,
				Y = obs.TargetY,
				Kind = kind,
				Type = kind == MiningTargetKind.Tile
					? obs.TargetTileType
					: obs.TargetWallType,
				LastSeenTick = obs.Now,
			};
			return false;
		}
	}
}
