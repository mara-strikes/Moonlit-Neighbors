using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace MoonlitNeighbors.Common.Systems
{
	public enum EntryArc
	{
		West,
		East,
		Above,
		Below
	}

	// Where the town is, as far as the director cares. We never judge
	// architecture: if town NPCs live somewhere, that somewhere is a town,
	// shoebox prisons and sky bases included. Block types are irrelevant.
	//
	// Multi-town worlds: homes are clustered (single-linkage, so a town
	// spread along a street still chains into one cluster) and the anchor
	// is the largest cluster's centre. Averaging every home in the world
	// put the anchor in empty wilderness between two towns, and raids,
	// probes, and far-player pressure all aimed at nowhere.
	public static class TownAnchor
	{
		public static Vector2 AnchorWorld { get; private set; }
		public static bool HasTown { get; private set; }
		// Every housed town NPC in the world (attention input).
		public static int HousedNpcCount { get; private set; }
		// Housed NPCs in the anchored cluster only.
		public static int ClusterNpcCount { get; private set; }

		// Homes within this of another home in the cluster belong to the
		// same town. Generous enough for spaced-out housing, far smaller
		// than the gap between separate towns.
		private const float ClusterLinkPixels = 60f * 16f;

		// Unload/clear reset: a stale anchor from world A must never aim
		// world B's first probe before its first Refresh.
		public static void Reset()
		{
			AnchorWorld = Vector2.Zero;
			HasTown = false;
			HousedNpcCount = 0;
			ClusterNpcCount = 0;
		}

		// Recompute from housed town NPCs. Cheap enough to call on a timer,
		// never per tick. Falls back to world spawn when nobody has moved in.
		public static void Refresh()
		{
			var homes = new List<Vector2>();
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (!npc.active || !npc.townNPC || npc.homeless)
					continue;
				homes.Add(new Vector2(npc.homeTileX * 16f + 8f,
					npc.homeTileY * 16f + 8f));
			}

			HousedNpcCount = homes.Count;
			HasTown = homes.Count > 0;
			if (!HasTown)
			{
				ClusterNpcCount = 0;
				AnchorWorld = new Vector2(Main.spawnTileX * 16f,
					Main.spawnTileY * 16f);
				return;
			}

			// Single-linkage clustering over at most a few dozen homes.
			var assigned = new bool[homes.Count];
			Vector2 bestCentre = homes[0];
			int bestCount = 0;
			// Tie-break toward the previous anchor (no flip-flopping
			// between equal towns on every refresh), else world spawn.
			Vector2 tieReference = ClusterNpcCount > 0
				? AnchorWorld
				: new Vector2(Main.spawnTileX * 16f, Main.spawnTileY * 16f);
			float bestTieDist = float.MaxValue;

			for (int start = 0; start < homes.Count; start++)
			{
				if (assigned[start])
					continue;
				var cluster = new List<int> { start };
				assigned[start] = true;
				for (int head = 0; head < cluster.Count; head++)
				{
					for (int i = 0; i < homes.Count; i++)
					{
						if (assigned[i])
							continue;
						if (Vector2.DistanceSquared(homes[cluster[head]], homes[i])
							<= ClusterLinkPixels * ClusterLinkPixels)
						{
							assigned[i] = true;
							cluster.Add(i);
						}
					}
				}

				Vector2 sum = Vector2.Zero;
				foreach (int i in cluster)
					sum += homes[i];
				Vector2 centre = sum / cluster.Count;
				float tieDist = Vector2.DistanceSquared(centre, tieReference);
				if (cluster.Count > bestCount
					|| (cluster.Count == bestCount && tieDist < bestTieDist))
				{
					bestCount = cluster.Count;
					bestCentre = centre;
					bestTieDist = tieDist;
				}
			}

			ClusterNpcCount = bestCount;
			AnchorWorld = bestCentre;
		}

		// Spawn point for a probe arriving from the given arc, relative to
		// the anchor rather than the building shape. Roughly 70 tiles out:
		// off-screen for most players, close enough to arrive promptly.
		// Clamped inside the world: a town near the ocean or the sky
		// ceiling must not spawn its scout outside the map.
		public static Vector2 ArcSpawnPoint(EntryArc arc)
		{
			const float distance = 70f * 16f;
			Vector2 pos = arc switch
			{
				EntryArc.East => AnchorWorld + new Vector2(distance, -32f),
				EntryArc.Above => AnchorWorld + new Vector2(0f, -distance * 0.6f),
				EntryArc.Below => AnchorWorld + new Vector2(distance * 0.5f, distance * 0.4f),
				_ => AnchorWorld + new Vector2(-distance, -32f)
			};
			return ClampToWorld(pos);
		}

		public static Vector2 ClampToWorld(Vector2 pos)
		{
			const float margin = 10f * 16f;
			pos.X = MathHelper.Clamp(pos.X, margin,
				Math.Max(margin, Main.maxTilesX * 16f - margin));
			pos.Y = MathHelper.Clamp(pos.Y, margin,
				Math.Max(margin, Main.maxTilesY * 16f - margin));
			return pos;
		}
	}
}
