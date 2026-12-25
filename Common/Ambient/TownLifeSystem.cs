using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Systems;

namespace MoonlitNeighbors.Common.Ambient
{
	// Town life: where the town is, and whether it should be scared.
	//
	// This system only *observes*. It finds the town anchor from signals
	// vanilla already trusts (housed town NPCs and their home tiles, per
	// the nonsense-layout rule in SPEC.md: shoebox towers and sky bases
	// count, block types are never judged) and tracks a simple alert
	// state. FriendlyAI reads this and steers NPCs; nothing here moves
	// anyone, spawns anything, or prints dialogue.
	//
	// Alert sources: active boss, blood moon, eclipse, invasion, or the
	// director calling SetAlert for probes/raids. Alert lingers briefly
	// after the source ends so NPCs do not yo-yo in and out of doors.
	public class TownLifeSystem : ModSystem
	{
		private const int ScanInterval = 60;    // ticks between town scans
		private const int AlertLinger = 1800;   // 30s after danger: door hysteresis, no yo-yo
		private const float BossAlertRadius = 120f * 16f;

		/// <summary>True while the town should shelter. Server-authoritative;
		/// clients mirror it only for local flavour checks, never movement.</summary>
		public static bool IsAlert { get; private set; }

		/// <summary>Average home position of housed town NPCs, in pixels.
		/// Valid only when <see cref="HasTown"/> is true.</summary>
		public static Vector2 TownAnchor { get; private set; }

		public static bool HasTown { get; private set; }

		/// <summary>Housed town NPC count at last scan. Cheap town-size signal
		/// for other systems; do not treat as exact between scans.</summary>
		public static int HousedNpcCount { get; private set; }

		private static int _externalAlertTicks;
		private static int _lingerTicks;
		private static long _lastScanTick = -1;

		// Chunked-scan pending state (issue #135). The town scan walks
		// NPC slots on the EcologyScheduler budget: partial chunks
		// only accumulate here, and HousedNpcCount / HasTown /
		// TownAnchor / the alert decision publish together, only
		// when the completing chunk lands. A scan abandoned by a
		// world change is Reset and its pending state dropped with
		// it, so a stale average can never publish into a new world.
		private static Vector2 _pendingSum;
		private static int _pendingCount;
		private static bool _pendingBossNear;
		// Cached housed homes from the last completed scan, in
		// slot order. ShelterFor reads this instead of rescanning:
		// it was called per town NPC per FriendlyAI think, each
		// call a full maxNPCs walk, for homeless NPCs only.
		private static readonly System.Collections.Generic.List<Vector2>
			_HousedHomes = new System.Collections.Generic.List<Vector2>();
		private static readonly System.Collections.Generic.List<Vector2>
			_PendingHomes = new System.Collections.Generic.List<Vector2>();

		/// <summary>
		/// Director hook: raise the town alert for probes/raids.
		/// Safe to call repeatedly; the longest remaining duration wins.
		/// </summary>
		public static void SetAlert(int ticks)
		{
			// Capped + refresh-based (issue #39): callers refresh
			// every poll while danger is live, so a 30-minute
			// max-only duration just meant 28 stale minutes of
			// sheltering after a 2-minute raid.
			_externalAlertTicks = Math.Min(
				Math.Max(_externalAlertTicks, ticks), 900);
		}

		public static void ClearAlert()
		{
			_externalAlertTicks = 0;
			_lingerTicks = Math.Min(_lingerTicks, AlertLinger);
		}

		public override void PostUpdateNPCs()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;

			if (_externalAlertTicks > 0)
				_externalAlertTicks--;

			// An in-progress scan continues every tick until it
			// completes, whatever the start cadence says this tick
			// (issue #135): gating a continuation on AmbientDue
			// could postpone publishing past the next scan start.
			bool continuing = EcologyScheduler.InProgress(
				EcologyScheduler.LaneTown);
			if (!continuing && !PerfSystem.AmbientDue(ScanInterval, phase: 0))
			{
				// Alert state still needs its linger countdown between scans.
				if (!IsAlert && _externalAlertTicks > 0)
					IsAlert = true;
				return;
			}

			// Real elapsed ticks since the last scan (#50):
			// degraded mode scans half as often, and charging
			// linger a flat ScanInterval per scan doubled the
			// alert tail exactly when frames were already long.
			long now = (long)Main.GameUpdateCount;
			int elapsed = _lastScanTick < 0
				? ScanInterval
				: (int)Math.Min(now - _lastScanTick, 60 * 10);
			_lastScanTick = now;
			// Chunked scan (issue #135): one budget-limited slice
			// per tick. Only the completing chunk publishes, and
			// the alert decision below runs then, once, against
			// the fresh pending boss test.
			if (StepScan())
			{
				PublishScan();
				UpdateAlert(elapsed);
			}
		}

		// One budget-limited slice of the town scan. Non-completing
		// chunks only accumulate into pending state. Started from
		// a fresh scan, pending is cleared first; a continuation
		// chunk keeps accumulating. The boss-near test folded in
		// here replaces UpdateAlert's second full walk, against
		// the published anchor, which is at most one scan old.
		private static bool StepScan()
		{
			if (!EcologyScheduler.InProgress(EcologyScheduler.LaneTown))
			{
				_pendingSum = Vector2.Zero;
				_pendingCount = 0;
				_pendingBossNear = false;
				_PendingHomes.Clear();
			}
			bool completed = EcologyScheduler.Step(
				EcologyScheduler.LaneTown, Main.maxNPCs,
				out int start, out int end);
			for (int i = start; i < end; i++)
			{
				NPC npc = Main.npc[i];
				if (!npc.active)
					continue;
				if (npc.townNPC && !npc.homeless)
				{
					// Home tile centre. Layout-agnostic on purpose: wherever
					// vanilla let them live is home, whatever it looks like.
					var home = new Vector2(
						npc.homeTileX * 16f + 8f, npc.homeTileY * 16f + 8f);
					_pendingSum += home;
					_pendingCount++;
					_PendingHomes.Add(home);
				}
				if (npc.boss && !npc.friendly && HasTown
					&& Vector2.DistanceSquared(npc.Center, TownAnchor)
						< BossAlertRadius * BossAlertRadius)
					_pendingBossNear = true;
			}
			return completed;
		}

		// The completing chunk's one publish point: count, anchor
		// and cached homes change together. An empty pending
		// scan clears the town (and its stale anchor) honestly.
		private static void PublishScan()
		{
			HousedNpcCount = _pendingCount;
			HasTown = _pendingCount > 0;
			TownAnchor = HasTown ? _pendingSum / _pendingCount : Vector2.Zero;
			_HousedHomes.Clear();
			_HousedHomes.AddRange(_PendingHomes);
			_PendingHomes.Clear();
		}

		private static void UpdateAlert(int elapsedTicks)
		{
			bool danger = _externalAlertTicks > 0
				|| Main.bloodMoon
				|| Main.eclipse
				|| Main.invasionType > 0;

			// A boss only scares the town if it is actually near it;
			// a boss fight across the map should not empty the streets.
			// The pending test was folded into this scan's chunks
			// (issue #135), so no second walk is needed here.
			if (!danger && _pendingBossNear)
				danger = true;

			if (danger)
			{
				IsAlert = true;
				_lingerTicks = AlertLinger;
			}
			else if (_lingerTicks > 0)
			{
				_lingerTicks -= elapsedTicks;
				IsAlert = _lingerTicks > 0;
			}
			else
			{
				IsAlert = false;
			}
		}

		/// <summary>
		/// Shelter point for one NPC: its own home tile if housed, else the
		/// town anchor, else its current position (nowhere better to go).
		/// </summary>
		public static Vector2 ShelterFor(NPC npc)
		{
			if (!npc.homeless)
				return new Vector2(npc.homeTileX * 16f + 8f, npc.homeTileY * 16f + 8f);
			// Homeless: nearest housed home from the last completed
			// scan's cache (issue #135), never the multi-town
			// average midpoint in the wilderness, and never a fresh
			// maxNPCs walk per caller. The cache holds at most the
			// housed population. No completed scan yet: nowhere
			// better than here.
			Vector2 best = npc.Center;
			float bestDist = float.MaxValue;
			for (int i = 0; i < _HousedHomes.Count; i++)
			{
				float d = Vector2.DistanceSquared(_HousedHomes[i], npc.Center);
				if (d < bestDist) { bestDist = d; best = _HousedHomes[i]; }
			}
			return best;
		}

		/// <summary>
		/// Rough "indoors" test: background wall behind the NPC. Works for
		/// any wall type including modded ones; no architecture judgement.
		/// </summary>
		public static bool IsIndoors(NPC npc)
		{
			int x = (int)(npc.Center.X / 16f);
			int y = (int)(npc.Center.Y / 16f);
			if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
				return false;
			return Main.tile[x, y].WallType != WallID.None;
		}

		public override void OnWorldUnload()
		{
			IsAlert = false;
			HasTown = false;
			TownAnchor = Vector2.Zero;
			HousedNpcCount = 0;
			_externalAlertTicks = 0;
			_lingerTicks = 0;
			_lastScanTick = -1;
			// Abandon any half-walked scan and drop its pending
			// state: it must never publish into the next world.
			EcologyScheduler.Reset(EcologyScheduler.LaneTown);
			_pendingSum = Vector2.Zero;
			_pendingCount = 0;
			_pendingBossNear = false;
			_PendingHomes.Clear();
			_HousedHomes.Clear();
			// Doorstep watch (#169) holder/cooldown are
			// world state: never carry them across worlds.
			DoorstepWatch.Reset();
		}
	}
}
