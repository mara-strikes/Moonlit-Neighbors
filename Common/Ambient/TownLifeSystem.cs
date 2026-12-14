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
		private const int AlertLinger = 180;    // 3 seconds after danger ends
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

			if (!PerfSystem.AmbientDue(ScanInterval, phase: 0))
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
			ScanTown();
			UpdateAlert(elapsed);
		}

		private static void ScanTown()
		{
			Vector2 sum = Vector2.Zero;
			int count = 0;

			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (!npc.active || !npc.townNPC || npc.homeless)
					continue;
				// Home tile centre. Layout-agnostic on purpose: wherever
				// vanilla let them live is home, whatever it looks like.
				sum += new Vector2(npc.homeTileX * 16f + 8f, npc.homeTileY * 16f + 8f);
				count++;
			}

			HousedNpcCount = count;
			HasTown = count > 0;
			if (HasTown)
				TownAnchor = sum / count;
		}

		private static void UpdateAlert(int elapsedTicks)
		{
			bool danger = _externalAlertTicks > 0
				|| Main.bloodMoon
				|| Main.eclipse
				|| Main.invasionType > 0;

			if (!danger && HasTown)
			{
				// A boss only scares the town if it is actually near it;
				// a boss fight across the map should not empty the streets.
				for (int i = 0; i < Main.maxNPCs; i++)
				{
					NPC npc = Main.npc[i];
					if (npc.active && npc.boss
						&& Vector2.DistanceSquared(npc.Center, TownAnchor) < BossAlertRadius * BossAlertRadius)
					{
						danger = true;
						break;
					}
				}
			}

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
			// Homeless: nearest housed home, never the multi-town
			// average midpoint in the wilderness.
			Vector2 best = npc.Center;
			float bestDist = float.MaxValue;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC other = Main.npc[i];
				if (!other.active || !other.townNPC || other.homeless)
					continue;
				var home = new Vector2(other.homeTileX * 16f + 8f,
					other.homeTileY * 16f + 8f);
				float d = Vector2.DistanceSquared(home, npc.Center);
				if (d < bestDist) { bestDist = d; best = home; }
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
			HousedNpcCount = 0;
			_externalAlertTicks = 0;
			_lingerTicks = 0;
			_lastScanTick = -1;
		}
	}
}
