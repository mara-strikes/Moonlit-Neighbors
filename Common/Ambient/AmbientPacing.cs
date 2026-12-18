using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Ambient
{
	// Which cosmetic ambient interruption is asking (#170).
	// Keep KindCount below in sync with this list.
	public enum AmbientVignetteKind
	{
		CritterFreeze,
		CritterDrift,
		DawnCluster,
		DawnCritters,
		DawnLine
	}

	// Per-family pacing choice (#170): Inherit follows the
	// master AmbientPacingEnabled switch, Off never paces
	// (original behaviour always), On paces even when the
	// master switch is off.
	public enum AmbientPacingSetting
	{
		Inherit,
		Off,
		On
	}

	// Quiet gaps (#170): one shared, optional cooldown for
	// cosmetic ambient interruptions in a locality. At most
	// one new vignette is admitted per locality per cooldown;
	// when several kinds could show, the least recently shown
	// eligible kind goes first, so one kind does not crowd
	// out the others.
	//
	// Rules that keep this safe:
	//  - Off by default (server config). Disabled resolves to
	//    "admit everything, record nothing", which is exactly
	//    the pre-existing behaviour at every call site.
	//  - Safety-critical callers (panic scatter, feeding,
	//    escape) pass safetyCritical and are never delayed,
	//    never recorded, and never extend a cooldown.
	//  - Server/singleplayer paths only, like the systems
	//    that consult it: gameplay decisions stay with the
	//    server, clients never decide pacing.
	//  - Bounded by construction: fixed-size locality cells
	//    (camera size never enters into it) capped at
	//    MaxCells, one fixed last-shown slot per kind, and
	//    no per-NPC or per-slot state, so slot reuse cannot
	//    inherit anything. Cleared on world exit and when
	//    pacing is switched off live.
	//  - Steer, don't drive: this only admits or defers a
	//    cosmetic bias a caller was about to apply itself.
	//    It never writes npc.ai[], never replaces AI, and
	//    never touches real danger, feeding, escape, normal
	//    AI, or player input.
	public class AmbientPacing : ModSystem
	{
		public const int KindCount = 5;
		public const int CellTiles = 48; // locality size, fixed
		public const int CooldownTicks = 60 * 30; // 30 quiet seconds
		public const int MaxCells = 256;

		private struct CellState
		{
			public long CooldownUntil;
			public long LastTick;
		}

		private static readonly Dictionary<long, CellState> Cells =
			new Dictionary<long, CellState>();

		private static readonly long[] LastShown = FreshLastShown();

		private static long[] FreshLastShown()
		{
			var shown = new long[KindCount];
			for (int i = 0; i < shown.Length; i++)
				shown[i] = long.MinValue; // never shown wins LRU
			return shown;
		}

		public static int CellCount => Cells.Count;

		public static void Clear()
		{
			Cells.Clear();
			for (int i = 0; i < LastShown.Length; i++)
				LastShown[i] = long.MinValue;
		}

		public override void OnWorldUnload() => Clear();

		public override void ClearWorld() => Clear();

		// Config instance cached once, same reasoning as the
		// other ambient systems. Fields are read live, so
		// toggles apply the tick they change; null (too
		// early) is never cached.
		private static MoonlitNeighborsServerConfig _cachedConfig;
		private static MoonlitNeighborsServerConfig Config =>
			_cachedConfig ??= ModContent.GetInstance<MoonlitNeighborsServerConfig>();

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			var config = Config;
			if (config == null)
				return;
			// Live disable cleanup: once no family resolves
			// to paced, recorded state is dropped so a later
			// re-enable starts from a fresh, quiet locality
			// instead of a stale cooldown from before.
			if (Cells.Count > 0
				&& !EnabledFor(config.CritterPacing, config)
				&& !EnabledFor(config.DawnPacing, config))
				Clear();
		}

		/// <summary>Does this family pace right now? Off never
		/// paces, On always paces, Inherit follows the master
		/// switch. A missing config resolves to unpaced, which
		/// preserves existing behaviour.</summary>
		public static bool EnabledFor(AmbientPacingSetting setting,
			MoonlitNeighborsServerConfig config)
		{
			if (setting == AmbientPacingSetting.Off)
				return false;
			if (setting == AmbientPacingSetting.On)
				return true;
			return config != null && config.AmbientPacingEnabled;
		}

		/// <summary>Game-facing admission: resolves the family
		/// setting first. Unpaced and safety-critical requests
		/// are admitted without recording anything.</summary>
		public static bool Admit(AmbientVignetteKind kind, Vector2 position,
			long tick, MoonlitNeighborsServerConfig config,
			AmbientPacingSetting setting, bool safetyCritical = false)
		{
			if (safetyCritical)
				return true;
			if (!EnabledFor(setting, config))
				return true;
			return TryAdmit(kind, position, tick);
		}

		/// <summary>Core admission for one kind at one tick.
		/// Pure of config and netmode so fixtures can drive
		/// simulated minutes directly.</summary>
		public static bool TryAdmit(AmbientVignetteKind kind,
			Vector2 position, long tick, bool safetyCritical = false)
		{
			if (safetyCritical)
				return true;
			if (!ValidKind(kind))
				return true; // unknown kind: never break a caller
			long key = CellKey(position);
			if (Cells.TryGetValue(key, out CellState cell)
				&& tick < cell.CooldownUntil)
				return false;
			Record(key, kind, tick);
			return true;
		}

		/// <summary>Choose the least recently shown eligible
		/// kind and admit it, or null when the locality is in
		/// cooldown (or no candidate is valid). Records the
		/// pick exactly like a successful TryAdmit.</summary>
		public static AmbientVignetteKind? PickKind(
			AmbientVignetteKind[] candidates, Vector2 position, long tick)
		{
			if (candidates == null || candidates.Length == 0)
				return null;
			long key = CellKey(position);
			if (Cells.TryGetValue(key, out CellState cell)
				&& tick < cell.CooldownUntil)
				return null;
			AmbientVignetteKind best = candidates[0];
			bool found = false;
			long bestShown = 0;
			for (int i = 0; i < candidates.Length; i++)
			{
				if (!ValidKind(candidates[i]))
					continue;
				long shown = LastShown[(int)candidates[i]];
				if (!found || shown < bestShown)
				{
					best = candidates[i];
					bestShown = shown;
					found = true;
				}
			}
			if (!found)
				return null;
			Record(key, best, tick);
			return best;
		}

		private static bool ValidKind(AmbientVignetteKind kind) =>
			(int)kind >= 0 && (int)kind < KindCount;

		private static void Record(long key, AmbientVignetteKind kind, long tick)
		{
			if (!Cells.ContainsKey(key) && Cells.Count >= MaxCells)
				EvictOne(tick);
			Cells[key] = new CellState
			{
				CooldownUntil = tick + CooldownTicks,
				LastTick = tick
			};
			LastShown[(int)kind] = tick;
		}

		// Bounded-memory eviction, only on inserting a new
		// cell into a full table: expired cells go first,
		// then the least recently active one. The scan is
		// capped at MaxCells and happens on inserts only,
		// never per frame over the world.
		private static void EvictOne(long tick)
		{
			long victimKey = 0;
			bool found = false;
			foreach (KeyValuePair<long, CellState> kv in Cells)
			{
				if (kv.Value.CooldownUntil <= tick)
				{
					victimKey = kv.Key;
					found = true;
					break;
				}
			}
			if (!found)
			{
				long oldest = long.MaxValue;
				foreach (KeyValuePair<long, CellState> kv in Cells)
				{
					if (kv.Value.LastTick < oldest)
					{
						oldest = kv.Value.LastTick;
						victimKey = kv.Key;
						found = true;
					}
				}
			}
			if (found)
				Cells.Remove(victimKey);
		}

		private static long CellKey(Vector2 position)
		{
			int tileX = (int)Math.Floor(position.X / 16f);
			int tileY = (int)Math.Floor(position.Y / 16f);
			long cellX = FloorDiv(tileX, CellTiles);
			long cellY = FloorDiv(tileY, CellTiles);
			return ((cellX & 0xffffffffL) << 32) | (cellY & 0xffffffffL);
		}

		private static long FloorDiv(int value, int divisor)
		{
			long q = value / divisor;
			if (value % divisor != 0 && value < 0)
				q--;
			return q;
		}
	}
}
