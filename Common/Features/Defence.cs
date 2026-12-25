using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using Microsoft.Xna.Framework;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.Chat;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Features
{
	// Tower defence layer (SPEC v0.9). Defence is delay and shaping,
	// never immunity and never grief: walls, doors, traps, lava, and
	// wiring slow and channel squads, and detected defence investment
	// is respected by the director instead of punished. Building well
	// is a strategy, not a loophole.
	//
	// What runs on every preset (ambient, builder protection):
	//   - Defence rating scan near the town anchor, throttled and
	//     block-agnostic. Any solid tile counts, any wall counts,
	//     modded blocks we do not recognise are neutral, never a
	//     penalty. Nonsense layouts are towns too.
	//   - BudgetMultiplier / PayoutMultiplier hooks for RaidSystem,
	//     and the payout bonus self-applied here when a raid ends,
	//     so a defended town sees the reward either way. These
	//     passive rewards are one switch
	//     (PassiveDefenceRewardsEnabled, default on): off, the
	//     rating still scans but buys nothing -- budgets and
	//     payout are unscaled and no bonus coin drops.
	//
	// What only runs on the Hold the Town preset (opt-in active play):
	//   - Alarm/ward beacons: lit campfires and lanterns near town.
	//     No new item, no new tile. During a raid they raise the
	//     town alert, scatter critters early, and slow raiders who
	//     push through their light. Delay, not damage.
	//   - Barricaded doors: open doors near town are closed when a
	//     raid starts and reopened when it ends. Nothing is placed,
	//     nothing is destroyed, and doors the player closes themselves
	//     are left exactly as they left them.
	//   - Mid-raid tribute: drop coins near town during a raid and
	//     the raiders take them and leave. Paid through
	//     ThreatLedger.OfferTribute, so it also buys standing.
	public class DefenceSystem : ModSystem
	{
		private int tickTimer;
		private int scanTimer;
		private int seenRaidId;
		private bool boughtOff;
		private float ratingAtRaidStart;
		private bool passiveRewardsAtRaidStart = true;
		// Copper actually paid by the defence bonus for the last
		// raid, so Fun's top-up subtracts reality, not a re-read
		// of a rating that may have moved since.
		public static int LastBonusPaidCopper { get; private set; }
		private struct BarricadedDoor
		{
			public Point Origin;
			// Exact original TileFrameX/Y for all six open-door
			// cells, row-major (x-major). Style and swing direction
			// live in these frames; reconstructing them from zero
			// loses both.
			public short[] FrameX;
			public short[] FrameY;
			// Per-cell paint / slope / actuation (#49).
			// ClearTile strips tile paint/slope/actuation and
			// ResetToType resets everything except WallType,
			// so wall paint, coatings, wires, and the actuator
			// itself went too: a painted, wired, actuated door
			// came back plain and dead. All of it is recorded
			// per cell and reapplied. Flags: bit0 IsActuated,
			// bit1 HasActuator, bit2 tile invisible coating,
			// bit3 tile fullbright coating, bit4 wall
			// invisible, bit5 wall fullbright, bits6-9 wires
			// (red/green/blue/yellow). Liquid is not recorded:
			// doorway liquid is transient and restoring a
			// stale amount could flood a drained room.
			public byte[] TileColor;
			public byte[] WallColor;
			public byte[] BlockType;
			public short[] Flags;
			public short ClosedFrameX;
			public short ClosedFrameYBase;
			public int ClosedColumn;
		}
		private readonly List<BarricadedDoor> barricadedDoors = new List<BarricadedDoor>();
		private readonly List<Point> beacons = new List<Point>();

		// Scan box around the anchor, in tiles. Generous, because
		// sky bases and shoebox towers are towns too.
		private const int ScanRadiusX = 60;
		private const int ScanRadiusY = 40;
		private const int ScanIntervalTicks = 300; // 5 seconds
		private const float BeaconSlowRadiusPixels = 18f * 16f;
		private const float TributeRadiusPixels = 60f * 16f;

		// 0 = open field, 1 = layered fortress. Log-scaled so the
		// first wall matters most and a solid brick cube does not
		// max the rating by volume alone.
		public static float DefenceRating { get; private set; }

		// Passive defence rewards switch (server config,
		// default on). Read live from config, not the preset
		// bundle, so presets never re-enable it.
		public static bool PassiveRewardsEnabled =>
			ModContent.GetInstance<MoonlitNeighborsServerConfig>()
				?.PassiveDefenceRewardsEnabled ?? true;

		// Pure gates, fixture-provable without a live world:
		// on = current behaviour, off = rewards absent whole
		// (multipliers exactly 1, bonus exactly 0), never
		// scaled down or quieted.
		internal static float BudgetMultiplierFor(
			bool rewardsEnabled, float rating) =>
			rewardsEnabled ? 1f - 0.25f * rating : 1f;

		internal static float PayoutMultiplierFor(
			bool rewardsEnabled, float rating) =>
			rewardsEnabled ? 1f + 0.5f * rating : 1f;

		internal static int BonusGoldFor(
			bool rewardsEnabled, float rating) =>
			rewardsEnabled && rating >= 0.25f
				? Math.Max(1, (int)(rating * 4f)) : 0;

		// Hooks for RaidSystem integration. Defence respected:
		// up to 25% smaller budgets, up to 50% better payout.
		// Never zero budget: no layout escapes trouble.
		public static float BudgetMultiplier =>
			BudgetMultiplierFor(PassiveRewardsEnabled, DefenceRating);
		public static float PayoutMultiplier =>
			PayoutMultiplierFor(PassiveRewardsEnabled, DefenceRating);

		public static bool TowerDefenceActive =>
			Presets.Current.TowerDefenceEnabled;

		public override void ClearWorld()
		{
			DefenceRating = 0f;
			seenRaidId = 0;
			boughtOff = false;
			barricadedDoors.Clear();
			beacons.Clear();
		}

		// Barricade records persist: exiting mid-raid saves closed
		// doors in the world file, so the record must survive too
		// or they never reopen. On load, no raid is running, so
		// restore immediately.
		public override void SaveWorldData(TagCompound tag)
		{
			var list = new System.Collections.Generic.List<TagCompound>();
			foreach (BarricadedDoor d in barricadedDoors)
			{
				list.Add(new TagCompound {
					["x"] = d.Origin.X, ["y"] = d.Origin.Y,
					["fx"] = d.FrameX, ["fy"] = d.FrameY,
					["tc"] = d.TileColor, ["wc"] = d.WallColor,
					["bt"] = d.BlockType, ["fl"] = d.Flags,
					["cfx"] = d.ClosedFrameX, ["cfy"] = d.ClosedFrameYBase,
					["col"] = d.ClosedColumn
				});
			}
			tag["barricadedDoors"] = list;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			barricadedDoors.Clear();
			if (!tag.ContainsKey("barricadedDoors"))
				return;
			// Validate every record, drop the corrupt ones
			// (#49). Unchecked coords/frame arrays used to
			// throw in RestoreDoors before the list cleared,
			// so one bad record crashed every load of the
			// world forever. A dropped record leaves its door
			// closed, which is recoverable by hand; a load
			// loop is not.
			try
			{
				foreach (TagCompound d in tag.GetList<TagCompound>("barricadedDoors"))
				{
					if (TryReadDoor(d, out BarricadedDoor door))
						barricadedDoors.Add(door);
				}
			}
			catch
			{
				// Wrong-typed list in a hand-edited/corrupt
				// save: no records is a safe state.
				barricadedDoors.Clear();
			}
		}

		private static bool TryReadDoor(TagCompound d, out BarricadedDoor door)
		{
			door = default;
			try
			{
				int x = d.GetInt("x"), y = d.GetInt("y");
				int col = d.GetInt("col");
				short[] fx = d.Get<short[]>("fx");
				short[] fy = d.Get<short[]>("fy");
				short cfx = d.GetShort("cfx");
				short cfy = d.GetShort("cfy");
				if (!DoorCellsInBounds(x, y))
					return false;
				if (col != x && col != x + 1)
					return false;
				if (fx == null || fy == null ||
					fx.Length != 6 || fy.Length != 6)
					return false;
				for (int i = 0; i < 6; i++)
				{
					if (!PlausibleFrame(fx[i], 108) ||
						!PlausibleFrame(fy[i], 54 * 64))
						return false;
				}
				if (!PlausibleFrame(cfx, 108) ||
					!PlausibleFrame(cfy, 54 * 64) || cfy % 54 != 0)
					return false;
				door = new BarricadedDoor {
					Origin = new Point(x, y),
					FrameX = fx, FrameY = fy,
					// Optional in pre-#49 saves: missing or
					// malformed paint/slope/flags default to
					// plain rather than rejecting the door.
					TileColor = ReadCells(d, "tc", 32),
					WallColor = ReadCells(d, "wc", 32),
					BlockType = ReadCells(d, "bt", 5),
					Flags = ReadFlags(d),
					ClosedFrameX = cfx,
					ClosedFrameYBase = cfy,
					ClosedColumn = col
				};
				return true;
			}
			catch
			{
				return false;
			}
		}

		private static byte[] ReadCells(TagCompound d, string key, byte max)
		{
			var cells = new byte[6];
			try
			{
				byte[] raw = d.Get<byte[]>(key);
				if (raw != null && raw.Length == 6)
					for (int i = 0; i < 6; i++)
						cells[i] = raw[i] <= max ? raw[i] : (byte)0;
			}
			catch
			{
				// defaults stand
			}
			return cells;
		}

		private static short[] ReadFlags(TagCompound d)
		{
			var flags = new short[6];
			try
			{
				short[] raw = d.Get<short[]>("fl");
				if (raw != null && raw.Length == 6)
					for (int i = 0; i < 6; i++)
						flags[i] = (short)(raw[i] & 0x3FF);
			}
			catch
			{
				// defaults stand
			}
			return flags;
		}

		private static bool PlausibleFrame(short frame, int limit) =>
			frame >= 0 && frame < limit && frame % 18 == 0;

		private static bool DoorCellsInBounds(int x, int y) =>
			x >= 0 && y >= 0 &&
			x + 1 < Main.maxTilesX && y + 2 < Main.maxTilesY;

		public override void OnWorldLoad()
		{
			if (barricadedDoors.Count > 0 && !RaidSystem.IsRaidActive)
				RestoreDoors();
		}

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			if (++tickTimer < 30)
				return;
			tickTimer = 0;

			Vector2 anchor = RaidSystem.TownAnchor();
			TributeCoins.Observe();

			scanTimer += 30;
			if (scanTimer >= ScanIntervalTicks)
			{
				scanTimer = 0;
				ScanDefence(anchor);
			}

			// Authoritative lifecycle: wave gaps and buy-off
			// despawn create zero-NPC windows that are not raid end.
			bool raidActive = RaidSystem.IsRaidActive;
			if (raidActive && RaidSystem.RaidId != seenRaidId)
			{
				seenRaidId = RaidSystem.RaidId;
				OnRaidStart(anchor);
			}
			else if (!raidActive && seenRaidId != 0
				&& seenRaidId == RaidSystem.RaidId)
			{
				seenRaidId = 0;
				OnRaidEnd(anchor);
			}

			if (raidActive)
			{
				// Town alert + critter threat refresh all raid long,
				// on every preset, not just Hold the Town beacons.
				TownLifeSystem.SetAlert(180);
				ThreatCache.SetExternalThreat(anchor, 1f, 180);
			}
			if (!raidActive || !TowerDefenceActive)
				return;

			BeaconField(anchor);
			if (!boughtOff)
				MaybeMidRaidTribute(anchor);
			else
				KeepRetreating();
		}

		// ---- defence scan -------------------------------------------

		private void ScanDefence(Vector2 anchor)
		{
			int cx = (int)(anchor.X / 16f);
			int cy = (int)(anchor.Y / 16f);
			int solid = 0, walls = 0, doors = 0, traps = 0;
			int wiring = 0, lava = 0, lights = 0;
			// Terrain baseline (#48): the scan box border samples
			// what the surrounding terrain looks like, so natural
			// stone/dirt walls filling the box are not credited as
			// defence investment. Underground shoeboxes rated ~0.55
			// on terrain alone while a sky base rated near zero.
			int cells = 0, borderCells = 0, borderSolid = 0, borderWalls = 0;
			beacons.Clear();

			for (int x = cx - ScanRadiusX; x <= cx + ScanRadiusX; x++)
			{
				if (x < 0 || x >= Main.maxTilesX)
					continue;
				for (int y = cy - ScanRadiusY; y <= cy + ScanRadiusY; y++)
				{
					if (y < 0 || y >= Main.maxTilesY)
						continue;
					Tile tile = Main.tile[x, y];
					if (tile == null)
						continue;
					cells++;
					bool border = x == cx - ScanRadiusX || x == cx + ScanRadiusX
						|| y == cy - ScanRadiusY || y == cy + ScanRadiusY;
					if (border)
					{
						borderCells++;
						if (tile.HasTile && Main.tileSolid[tile.TileType])
							borderSolid++;
						if (tile.WallType != WallID.None)
							borderWalls++;
					}

					if (tile.HasTile)
					{
						// Block-agnostic: solid is solid, whatever
						// mod it came from.
						if (Main.tileSolid[tile.TileType])
							solid++;
						if (tile.TileType == TileID.ClosedDoor
							|| tile.TileType == TileID.OpenDoor)
							doors++;
						else if (tile.TileType == TileID.Traps
							|| tile.TileType == TileID.PressurePlates)
							traps++;
						else if (tile.TileType == TileID.Campfire
							|| tile.TileType == TileID.HangingLanterns
							|| tile.TileType == TileID.ChineseLanterns)
						{
							lights++;
							// Lit fixtures only (#49): these are
							// 2-high toggleable lights, and vanilla
							// wiring offsets TileFrameY by height*18
							// (36) when off. An unlit campfire is
							// furniture, not a ward. It still counts
							// as investment above; it just does not
							// slow anyone.
							// One beacon per fixture, style-aware:
							// campfire is 3x2 (style stride 54px),
							// lanterns 1x2 (style stride 18px). Origin
							// frame is not 0,0 for styled fixtures.
							int w = tile.TileType == TileID.Campfire ? 3 : 1;
							int col = tile.TileFrameX / 18 % w;
							int row = tile.TileFrameY / 18 % 2;
							var origin = new Point(x - col, y - row);
							if (tile.TileFrameY < 36 &&
								!beacons.Contains(origin) && beacons.Count < 64)
								beacons.Add(origin);
						}
						else if (tile.TileType == TileID.Torches)
							lights++;
					}
					if (tile.WallType != WallID.None)
						walls++;
					if (tile.RedWire || tile.GreenWire
						|| tile.BlueWire || tile.YellowWire)
						wiring++;
					if (tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava)
						lava++;
				}
			}

			// Cap beacons to nearest 32: unbounded fixtures made
			// BeaconField O(raiders x beacons) with sqrt each.
			if (beacons.Count > 32)
			{
				beacons.Sort((a, b) =>
					Vector2.DistanceSquared(new Vector2(a.X * 16f, a.Y * 16f), anchor)
					.CompareTo(Vector2.DistanceSquared(
						new Vector2(b.X * 16f, b.Y * 16f), anchor)));
				beacons.RemoveRange(32, beacons.Count - 32);
			}

			// Excess over the terrain baseline: solid/walls the
			// border says the landscape would have provided anyway
			// earn nothing. A sky base (empty border) credits its
			// whole structure; an underground town credits only
			// what rises above the surrounding stone, plus the
			// doors/traps/wiring/lava/lights below, which terrain
			// never provides.
			double excessSolid = solid;
			double excessWalls = walls;
			if (borderCells > 0 && cells > 0)
			{
				excessSolid = Math.Max(0.0,
					solid - (double)borderSolid / borderCells * cells);
				excessWalls = Math.Max(0.0,
					walls - (double)borderWalls / borderCells * cells);
			}

			// Weighted, then log-scaled. Traps and wiring are real
			// investment, doors are shaping, raw solid volume is
			// capped hard so a brick cube is not a fortress.
			double score =
				Math.Log10(1 + excessSolid) * 10.0
				+ Math.Log10(1 + excessWalls) * 6.0
				+ Math.Min(doors, 12) * 2.0
				+ Math.Min(traps, 40) * 1.5
				+ Math.Log10(1 + wiring) * 8.0
				+ Math.Min(lava, 60) * 0.5
				+ Math.Min(lights, 30) * 0.5;
			DefenceRating = Math.Clamp((float)(score / 90.0), 0f, 1f);
		}

		// ---- raid lifecycle ------------------------------------------


		private void OnRaidStart(Vector2 anchor)
		{
			boughtOff = false;
			ratingAtRaidStart = DefenceRating;
			// Snapshot with the rating: Fun snapshots the
			// payout multiplier at raid start too, so a
			// mid-raid toggle flip cannot split the bonus
			// from the top-up maths for this raid.
			passiveRewardsAtRaidStart = PassiveRewardsEnabled;
			LastBonusPaidCopper = 0;
			if (!TowerDefenceActive)
				return;
			BarricadeDoors(anchor);
			if (beacons.Count > 0)
			{
				// Alarm: the town knows, critters know, early.
				TownLifeSystem.SetAlert(900); // capped, refreshed while live
				ThreatCache.SetExternalThreat(anchor, 1f, 900);
			}
		}

		private void OnRaidEnd(Vector2 anchor)
		{
			RestoreDoors();
			// Defence bonus, self-applied until RaidSystem reads
			// PayoutMultiplier directly. Only if the town actually
			// invested; an open field earns nothing extra.
			bool townHeld = RaidSystem.LastKilled
				>= Math.Max(2, RaidSystem.LastSpawned / 2);
			// The defence bonus is a raid reward and its line
			// is raid narration: both belong to the layer.
			// It is also a passive defence reward, so the
			// passive-rewards switch (snapshotted at raid
			// start) removes it whole. Barricades/restore
			// above are mechanics and stay either way.
			int gold = BonusGoldFor(passiveRewardsAtRaidStart,
				ratingAtRaidStart);
			if (gold > 0 && !boughtOff
				&& !RaidSystem.LastBoughtOff && townHeld
				&& ProbeRaidLayer.Enabled)
			{
				LastBonusPaidCopper = gold * 10000;
				Item.NewItem(new EntitySource_Misc("MoonlitNeighborsDefenceBonus"),
					anchor, ItemID.GoldCoin, gold);
				Announce(Loc.M("DefencesHeld"));
			}
			boughtOff = false;
		}

		// ---- barricades ----------------------------------------------

		private void BarricadeDoors(Vector2 anchor)
		{
			int cx = (int)(anchor.X / 16f);
			int cy = (int)(anchor.Y / 16f);
			var seen = new HashSet<Point>();
			for (int x = cx - ScanRadiusX; x <= cx + ScanRadiusX; x++)
			{
				if (x < 0 || x >= Main.maxTilesX)
					continue;
				for (int y = cy - ScanRadiusY; y <= cy + ScanRadiusY; y++)
				{
					if (y < 0 || y >= Main.maxTilesY)
						continue;
					Tile tile = Main.tile[x, y];
					if (tile == null || !tile.HasTile
						|| tile.TileType != TileID.OpenDoor)
						continue;
					// Open doors are 2x3. Find the top-left of the
					// door from its frame, once per door. Manual
					// transform instead of WorldGen.CloseDoor,
					// which deletes doors whose frames it dislikes.
					int left = x - tile.TileFrameX / 18 % 2;
					int top = y - tile.TileFrameY / 18 % 3;
					var origin = new Point(left, top);
					if (!seen.Add(origin))
						continue;
					// Whole door, in bounds, before touching
					// anything (#49): a partial or edge door is
					// left exactly as found, never half-cleared.
					if (!DoorCellsInBounds(left, top))
						continue;
					bool wholeDoor = true;
					for (int xx = left; xx <= left + 1 && wholeDoor; xx++)
						for (int yy = top; yy <= top + 2; yy++)
						{
							Tile cellTile = Main.tile[xx, yy];
							if (cellTile == null || !cellTile.HasTile ||
								cellTile.TileType != TileID.OpenDoor)
								wholeDoor = false;
						}
					if (!wholeDoor)
						continue;
					// Style lives in TileFrameY (54px per style);
					// swing direction in TileFrameX: >=36 opened to
					// the left, so the doorway is the right column.
					short styleFrameY = (short)(tile.TileFrameY / 54 * 54);
					int closedColumn = tile.TileFrameX >= 36 ? left + 1 : left;
					var record = new BarricadedDoor {
						Origin = origin,
						FrameX = new short[6],
						FrameY = new short[6],
						TileColor = new byte[6],
						WallColor = new byte[6],
						BlockType = new byte[6],
						Flags = new short[6],
						ClosedFrameX = 0,
						ClosedFrameYBase = styleFrameY,
						ClosedColumn = closedColumn
					};
					int cell = 0;
					for (int xx = left; xx <= left + 1; xx++)
						for (int yy = top; yy <= top + 2; yy++)
						{
							Tile orig = Main.tile[xx, yy];
							record.FrameX[cell] = orig.TileFrameX;
							record.FrameY[cell] = orig.TileFrameY;
							record.TileColor[cell] = orig.TileColor;
							record.WallColor[cell] = orig.WallColor;
							record.BlockType[cell] = (byte)orig.BlockType;
							record.Flags[cell] = (short)(
								(orig.IsActuated ? 1 : 0) |
								(orig.HasActuator ? 2 : 0) |
								(orig.IsTileInvisible ? 4 : 0) |
								(orig.IsTileFullbright ? 8 : 0) |
								(orig.IsWallInvisible ? 16 : 0) |
								(orig.IsWallFullbright ? 32 : 0) |
								(orig.RedWire ? 64 : 0) |
								(orig.GreenWire ? 128 : 0) |
								(orig.BlueWire ? 256 : 0) |
								(orig.YellowWire ? 512 : 0));
							cell++;
						}
					for (int xx = left; xx <= left + 1; xx++)
						for (int yy = top; yy <= top + 2; yy++)
							Main.tile[xx, yy].ClearTile();
					for (int yy = top; yy <= top + 2; yy++)
					{
						// ref, not copy: Tile is a struct, and
						// mutating a copy writes nothing back.
						Tile dt = Main.tile[closedColumn, yy];
						dt.ResetToType(TileID.ClosedDoor);
						dt.TileFrameX = 0;
						dt.TileFrameY = (short)(styleFrameY + (yy - top) * 18);
						// The closed door wears the open door's
						// paint/slope/actuation (#49), taken
						// from the column it now occupies.
						int cellIndex = (closedColumn - left) * 3 + (yy - top);
						ApplyCellFinish(ref dt, record, cellIndex);
					}
					barricadedDoors.Add(record);
					if (Main.netMode == NetmodeID.Server)
						NetMessage.SendTileSquare(-1, left, top, 2, 3);
				}
			}
			if (barricadedDoors.Count > 0)
				Announce(Loc.M("DoorsBarricaded"));
		}

		private static void ApplyCellFinish(ref Tile tile,
			BarricadedDoor door, int cell)
		{
			if (door.TileColor != null && cell < door.TileColor.Length)
				tile.TileColor = door.TileColor[cell];
			if (door.WallColor != null && cell < door.WallColor.Length)
				tile.WallColor = door.WallColor[cell];
			if (door.BlockType != null && cell < door.BlockType.Length)
				tile.BlockType = (BlockType)door.BlockType[cell];
			if (door.Flags != null && cell < door.Flags.Length)
			{
				short f = door.Flags[cell];
				tile.HasActuator = (f & 2) != 0;
				tile.IsActuated = (f & 1) != 0;
				tile.IsTileInvisible = (f & 4) != 0;
				tile.IsTileFullbright = (f & 8) != 0;
				tile.IsWallInvisible = (f & 16) != 0;
				tile.IsWallFullbright = (f & 32) != 0;
				tile.RedWire = (f & 64) != 0;
				tile.GreenWire = (f & 128) != 0;
				tile.BlueWire = (f & 256) != 0;
				tile.YellowWire = (f & 512) != 0;
			}
		}

		// Permission is supplied by the interaction owner, never inferred
		// from the presence of a closed door. No cached target or tile writes.
		// Scoring itself is the pure DoorChoice evaluator (#134):
		// this method only builds validated, permitted, reachable
		// candidates from the recorded barricades. Ordinary doors
		// are not tracked, so every live candidate is a barricade;
		// Avoid therefore selects nothing here and the attacker
		// keeps its ordinary objective, Prefer and Inherit select
		// the nearest eligible barricade exactly as before.
		internal const int DoorProbeLimit = 8;

		internal static bool DoorWindowOpen(bool enabled, bool active, int current,
			int recorded, bool withdrawing, bool permitted) =>
			enabled && active && current != 0 && current == recorded && !withdrawing && permitted;

		// Identity of one recorded barricade snapshot. A replaced
		// or removed door fails MatchesBarricade, so this only has
		// to tell two live records apart, never to prove the tile.
		private static int DoorSnapshot(BarricadedDoor door) =>
			((door.Origin.X * 397) ^ door.Origin.Y) * 397
			^ (door.ClosedColumn << 8) ^ door.ClosedFrameX;

		internal bool TryDoorCandidate(NPC npc, Func<NPC, Point, bool> canInteract,
			out Point candidate) =>
			TryDoorCandidate(npc, canInteract, out candidate,
				out _, out _);

		internal bool TryDoorCandidate(NPC npc, Func<NPC, Point, bool> canInteract,
			out Point candidate, out Vector2 approach,
			out DoorObjective objective)
		{
			candidate = default;
			approach = default;
			objective = default;
			if (Main.netMode == NetmodeID.MultiplayerClient || npc == null ||
				!npc.active || npc.life <= 0 || npc.type != NPCID.Zombie ||
				npc.friendly || npc.boss || npc.noTileCollide || barricadedDoors.Count == 0)
				return false;
			var role = npc.GetGlobalNPC<RaidNPC>();
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (!role.IsRaid || config == null || config.Level == MoonlitNeighborsLevel.Calm ||
				!DoorWindowOpen(TowerDefenceActive, RaidSystem.IsRaidActive, RaidSystem.RaidId,
					seenRaidId, role.Retreating || boughtOff, canInteract != null) ||
				NPCs.SteerGlobalNPC.IsYielded(npc) ||
				NPCs.Behaviour.IsReleased(npc, NPCs.TraitClassifier.Classify(npc)))
				return false;
			DoorChoiceSetting setting = config.DoorChoiceFor(npc.type);

			int count = barricadedDoors.Count;
			int first = (int)((Main.GameUpdateCount / 120 + (ulong)npc.whoAmI) % (ulong)count);
			int probe = Math.Min(count, DoorProbeLimit);
			var candidates = new DoorCandidate[probe];
			var approaches = new Vector2[probe];
			for (int i = 0; i < probe; i++)
			{
				var door = barricadedDoors[(first + i) % count];
				Point cell = new Point(door.ClosedColumn, door.Origin.Y + 1);
				// Aim only at a clear approach on the attacker's own side.
				float x = cell.X * 16f + 8f;
				Vector2 at = new Vector2(x + (npc.Center.X < x ? -1 : 1) *
					(10f + npc.width * 0.5f), (cell.Y + 2) * 16f - npc.height * 0.5f);
				approaches[i] = at;
				bool validated = MatchesBarricade(door);
				candidates[i] = new DoorCandidate {
					IsBarricade = true,
					Validated = validated,
					Permitted = validated && canInteract(npc, cell),
					Reachable = !Collision.SolidCollision(
							at - npc.Size * 0.5f, npc.width, npc.height)
						&& Collision.CanHitLine(npc.position, npc.width,
							npc.height, at - npc.Size * 0.5f,
							npc.width, npc.height),
					DistanceSquared = Vector2.DistanceSquared(
						npc.Center, at),
					CellX = cell.X,
					CellY = cell.Y,
					Snapshot = DoorSnapshot(door)
				};
			}
			int pick = DoorChoice.Select(setting, candidates, probe);
			if (pick < 0)
				return false;
			candidate = new Point(candidates[pick].CellX,
				candidates[pick].CellY);
			approach = approaches[pick];
			objective = DoorChoice.Begin(candidates[pick],
				RaidSystem.RaidId);
			return true;
		}

		// Steering-only entry for the raid objective (#134): the
		// attacker is biased toward the approach point, never
		// interacts with the door tile, so permission is the
		// recorded barricade still standing as recorded. No new
		// tile edits, no protection override.
		internal bool TryDoorApproach(NPC npc, out Vector2 approach,
			out DoorObjective objective) =>
			TryDoorCandidate(npc,
				(_, cell) => DoorCellsInBounds(cell.X, cell.Y)
					&& Main.tile[cell.X, cell.Y] != null
					&& Main.tile[cell.X, cell.Y].HasTile
					&& Main.tile[cell.X, cell.Y].TileType
						== TileID.ClosedDoor,
				out _, out approach, out objective);

		// Held-objective revalidation (#134): removal, replacement
		// and defence disable all invalidate, as does raid end.
		// The record must still exist and still match the tiles.
		internal bool DoorObjectiveStillValid(DoorObjective objective,
			DoorChoiceSetting setting)
		{
			int currentSnapshot = 0;
			bool validated = false;
			foreach (BarricadedDoor door in barricadedDoors)
			{
				if (DoorSnapshot(door) != objective.Snapshot)
					continue;
				currentSnapshot = objective.Snapshot;
				validated = MatchesBarricade(door);
				break;
			}
			return DoorChoice.StillValid(objective, setting,
				TowerDefenceActive, RaidSystem.IsRaidActive,
				RaidSystem.RaidId, currentSnapshot, validated,
				validated);
		}

		private static bool MatchesBarricade(BarricadedDoor door)
		{
			if (!DoorCellsInBounds(door.Origin.X, door.Origin.Y) ||
				door.FrameX == null || door.FrameY == null ||
				door.FrameX.Length != 6 || door.FrameY.Length != 6 ||
				(door.ClosedColumn != door.Origin.X &&
				 door.ClosedColumn != door.Origin.X + 1))
				return false;
			// Skip restoration entirely if any destination cell
			// changed since barricading: a block placed in the
			// vacated swing column is the player's build now,
			// and overwriting it is grief. Closed column must
			// still be our closed door, swing column must
			// still be empty.
			bool unchanged = true;
			int swingColumn = door.ClosedColumn == door.Origin.X
				? door.Origin.X + 1 : door.Origin.X;
			for (int yy = door.Origin.Y; yy <= door.Origin.Y + 2 && unchanged; yy++)
			{
				Tile closed = Main.tile[door.ClosedColumn, yy];
				Tile swing = Main.tile[swingColumn, yy];
				if (closed == null || !closed.HasTile
					|| closed.TileType != TileID.ClosedDoor
					|| closed.TileFrameX != door.ClosedFrameX
					|| closed.TileFrameY != (short)(door.ClosedFrameYBase + (yy - door.Origin.Y) * 18)
					|| swing == null || swing.HasTile)
					unchanged = false;
			}
			return unchanged;
		}

		private void RestoreDoors()
		{
			// Finally-clear (#49): whatever a record does, it
			// gets exactly one restore attempt. A record that
			// throws or no longer fits this world must not
			// survive to throw again on the next load.
			try
			{
			foreach (BarricadedDoor door in barricadedDoors)
			{
				if (!MatchesBarricade(door))
					continue;
				for (int yy = door.Origin.Y; yy <= door.Origin.Y + 2; yy++)
					Main.tile[door.ClosedColumn, yy].ClearTile();
				int cell = 0;
				for (int xx = door.Origin.X; xx <= door.Origin.X + 1; xx++)
					for (int yy = door.Origin.Y; yy <= door.Origin.Y + 2; yy++)
					{
						Tile dt = Main.tile[xx, yy];
						dt.ResetToType(TileID.OpenDoor);
						dt.TileFrameX = door.FrameX[cell];
						dt.TileFrameY = door.FrameY[cell];
						ApplyCellFinish(ref dt, door, cell);
						cell++;
					}
				if (Main.netMode == NetmodeID.Server)
					NetMessage.SendTileSquare(-1, door.Origin.X, door.Origin.Y, 2, 3);
			}
			}
			finally
			{
				barricadedDoors.Clear();
			}
		}

		// ---- beacons --------------------------------------------------

		private void BeaconField(Vector2 anchor)
		{
			if (beacons.Count == 0)
				return;
			TownLifeSystem.SetAlert(90);
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null || !npc.active || npc.boss
					|| !npc.GetGlobalNPC<RaidNPC>().IsRaid
					|| npc.GetGlobalNPC<RaidNPC>().Retreating || NPCs.SteerGlobalNPC.IsYielded(npc))
					continue;
				foreach (Point beacon in beacons)
				{
					Vector2 pos = new Vector2(beacon.X * 16f + 8f, beacon.Y * 16f + 8f);
					if (Vector2.DistanceSquared(npc.Center, pos) <=
						BeaconSlowRadiusPixels * BeaconSlowRadiusPixels)
					{
						// Ward light: delay, not damage. 0.75 per
						// 30-tick poll is a real push-through cost;
						// 0.92 was negligible.
						npc.velocity *= 0.75f;
						break;
					}
				}
			}
		}

		// ---- mid-raid tribute -----------------------------------------

		private void MaybeMidRaidTribute(Vector2 anchor)
		{
			var config = ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			if (!Presets.Current.TributeEnabled ||
				config == null || config.Level == MoonlitNeighborsLevel.Calm)
				return;
			TributeCoins.Observe();
			// Only coins we saw this donor deliberately drop, at
			// least half a second ago, count toward the buy-off
			// (issue #40). Loot, death drops, other players'
			// coins, and pre-existing piles are never eaten.
			string donor = null;
			long bestTotal = 0;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				if (Vector2.Distance(player.Center, anchor) > TributeRadiusPixels * 2f)
					continue;
				// Stable PlayerKey (#43): coin ownership and
				// the ledger credit both key on it, never on
				// a display name two players can share.
				string key = player.GetModPlayer<MoonlitNeighborsPlayer>().PlayerKey;
				long total = TributeCoins.EligibleTotal(anchor,
					TributeRadiusPixels, key, 30);
				if (total > bestTotal)
				{
					bestTotal = total;
					donor = key;
				}
			}
			if (donor == null || bestTotal < 10000)
				return;

			var stacks = TributeCoins.Eligible(anchor,
				TributeRadiusPixels, donor, 30);
			long taken = TributeCoins.Consume(stacks, 10000);
			if (taken < 10000)
				return;

			ThreatLedger ledger = ThreatLedger.Instance;
			Faction faction = Faction.Wilds;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active
					&& npc.GetGlobalNPC<RaidNPC>().IsRaid)
				{
					faction = npc.GetGlobalNPC<RaidNPC>().Faction;
					break;
				}
			}
			ledger.OfferTribute(faction, donor, taken);
			boughtOff = true;
			ModContent.GetInstance<RaidSystem>()?.NoteBuyOff();
			KeepRetreating();
			Announce(Loc.M("TributeTaken"));
		}

		private void KeepRetreating()
		{
			// Fresh waves must not undo the buy-off.
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active
					&& npc.GetGlobalNPC<RaidNPC>().IsRaid)
					npc.GetGlobalNPC<RaidNPC>().Retreating = true;
			}
		}

		internal static void Announce(LocMsg line) =>
			Announcer.Announce(line, new Color(255, 200, 120));
	}
}
