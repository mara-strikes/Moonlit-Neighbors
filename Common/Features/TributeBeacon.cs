using System;
using Hysteria.Common.Ledger;
using Microsoft.Xna.Framework;
using Hysteria.Common.Systems;
using Terraria;
using Terraria.Chat;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Hysteria.Common.Config;

namespace Hysteria.Common.Features
{
	// Tribute and truce gifts. No new item, no new tile: the beacon is
	// the town edge itself. Drop coins near your town before dusk and
	// whoever has the biggest grudge against you collects them at
	// nightfall, through ThreatLedger.OfferTribute (log-scaled, so a
	// rich player cannot buy peace in one dump). Coins only, from the
	// ground where you left them, never from storage. That is the
	// whole mechanic, and it is deliberately legible: leave money out,
	// wake up to it gone and the nights a little quieter.
	//
	// Truce gifts run the other way: a faction at truce with everyone
	// present occasionally leaves something faction-flavoured at the
	// town edge at dawn. RaidSystem already drops plain coins when it
	// skips a raid; this adds the dawn gift with flavour, capped so
	// truce is texture, not an income stream.

	// Owner tracking for tribute coins (issue #40). Ground coins
	// carry no reliable owner once reservation expires, so we
	// observe drops as they happen: a coin stack is tribute-
	// eligible only if we saw it freshly dropped (noGrabDelay
	// running), reserved for a living player who also ignored
	// pickup on it (deliberate inventory drop, not loot, not a
	// death drop: the owner was alive at first sight), and the
	// donor asking for credit is that same player. Unknown,
	// old, merged, death, and other players' coins are never
	// eaten. If reservation semantics differ in some stack,
	// failure mode is coins untouched, not grief.
	public static class TributeCoins
	{
		private struct Record
		{
			public string OwnerKey;
			public int FirstSeenTick;
			public int Type;
			public int Stack;
			public bool Deliberate;
		}

		private static readonly System.Collections.Generic.Dictionary<int, Record> Seen
			= new System.Collections.Generic.Dictionary<int, Record>();

		public static void Clear() => Seen.Clear();

		public static long PerCoin(int type) => type switch {
			ItemID.CopperCoin => 1L,
			ItemID.SilverCoin => 100L,
			ItemID.GoldCoin => 10000L,
			ItemID.PlatinumCoin => 1000000L,
			_ => 0L
		};

		public static void Observe()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			int now = (int)Main.GameUpdateCount;
			for (int i = 0; i < Main.maxItems; i++)
			{
				Item item = Main.item[i];
				if (item == null || !item.active || item.IsAir
					|| PerCoin(item.type) == 0)
				{
					Seen.Remove(i);
					continue;
				}
				if (Seen.TryGetValue(i, out Record rec))
				{
					if (rec.Type != item.type || item.stack > rec.Stack)
					{
						// Slot reuse or unknown coins merged in:
						// poison the record, never eat it.
						rec.Deliberate = false;
						rec.Type = item.type;
						rec.Stack = item.stack;
						Seen[i] = rec;
					}
					else if (item.stack < rec.Stack)
					{
						rec.Stack = item.stack;
						Seen[i] = rec;
					}
					continue;
				}
				int reserved = item.playerIndexTheItemIsReservedFor;
				Player owner = reserved >= 0 && reserved < Main.maxPlayers
					? Main.player[reserved] : null;
				bool deliberate = owner != null && owner.active && !owner.dead
					&& item.noGrabDelay > 0
					&& item.ownIgnore == reserved
					&& Vector2.Distance(item.Center, owner.Center) < 320f;
				Seen[i] = new Record {
					// Stable PlayerKey (#43): ownership, donor
					// matching, and ledger credit all key on
					// the same string. Name-keyed records
					// never matched the GUID donor key in
					// CollectTribute, so collection silently
					// consumed nothing.
					OwnerKey = deliberate
						? owner.GetModPlayer<HysteriaPlayer>().PlayerKey : "",
					FirstSeenTick = now,
					Type = item.type,
					Stack = item.stack,
					Deliberate = deliberate
				};
			}
		}

		// Eligible stacks for one donor near an anchor, oldest
		// drop first. minAgeTicks stops a just-dropped stack
		// being eaten before the player can change their mind.
		public static System.Collections.Generic.List<(int index, long perCoin)>
			Eligible(Vector2 anchor, float radius, string donorKey, int minAgeTicks)
		{
			var list = new System.Collections.Generic.List<(int, long)>();
			int now = (int)Main.GameUpdateCount;
			foreach (var pair in Seen)
			{
				Record rec = pair.Value;
				if (!rec.Deliberate || rec.OwnerKey != donorKey
					|| now - rec.FirstSeenTick < minAgeTicks)
					continue;
				Item item = Main.item[pair.Key];
				if (item == null || !item.active || item.type != rec.Type
					|| item.stack <= 0 || item.stack > rec.Stack)
					continue;
				if (Vector2.Distance(item.Center, anchor) > radius)
					continue;
				list.Add((pair.Key, PerCoin(item.type)));
			}
			return list;
		}

		public static long EligibleTotal(Vector2 anchor, float radius,
			string donorKey, int minAgeTicks)
		{
			long total = 0;
			foreach (var (index, perCoin) in Eligible(anchor, radius, donorKey, minAgeTicks))
				total += perCoin * Main.item[index].stack;
			return total;
		}

		// Consume at most capCopper, smallest denominations
		// first, partial stacks split. Excess stays on the ground.
		public static long Consume(
			System.Collections.Generic.List<(int index, long perCoin)> stacks,
			long capCopper)
		{
			stacks.Sort((a, b) => a.perCoin.CompareTo(b.perCoin));
			long taken = 0;
			foreach (var (index, perCoin) in stacks)
			{
				if (taken >= capCopper)
					break;
				Item item = Main.item[index];
				if (item == null || !item.active || item.stack <= 0)
					continue;
				long need = capCopper - taken;
				int takeCoins = (int)Math.Min(item.stack,
					(need + perCoin - 1) / perCoin);
				item.stack -= takeCoins;
				taken += takeCoins * perCoin;
				if (Seen.TryGetValue(index, out Record rec))
				{
					rec.Stack = item.stack;
					Seen[index] = rec;
				}
				if (item.stack <= 0)
				{
					item.active = false;
					Seen.Remove(index);
				}
				if (Main.netMode == NetmodeID.Server)
					NetMessage.SendData(MessageID.SyncItem, -1, -1, null, index);
			}
			return taken;
		}
	}

	public class TributeBeaconSystem : ModSystem
	{
		private int tickTimer;
		private bool collectedTonight;
		private int lastGiftDay = -100;
		private int giftRolledDay = -100;
		private const long MinTributeCopper = 5000; // 50 silver

		// How close to the town anchor dropped coins count as tribute.
		// Generous, because nonsense layouts are towns too.
		private const float BeaconRadiusPixels = 60f * 16f;
		private const int GiftMinGapDays = 3;

		public override void ClearWorld()
		{
			TributeCoins.Clear();
			collectedTonight = false;
			lastGiftDay = -100;
			giftRolledDay = -100;
		}

		public override void SaveWorldData(TagCompound tag)
		{
			tag["collectedTonight"] = collectedTonight;
			tag["lastGiftDay"] = lastGiftDay;
			tag["giftRolledDay"] = giftRolledDay;
		}

		public override void LoadWorldData(TagCompound tag)
		{
			collectedTonight = tag.GetBool("collectedTonight");
			lastGiftDay = tag.ContainsKey("lastGiftDay") ? tag.GetInt("lastGiftDay") : -100;
			giftRolledDay = tag.ContainsKey("giftRolledDay") ? tag.GetInt("giftRolledDay") : -100;
		}

		public override void PostUpdateWorld()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return;
			// Observe drops while reservation is still readable.
			if (Main.GameUpdateCount % 20 == 0)
				TributeCoins.Observe();
			if (++tickTimer < 60)
				return;
			tickTimer = 0;

			if (Main.dayTime)
			{
				collectedTonight = false;
				// Dawn gifts, once, early morning.
				if (Main.time < 3600)
					MaybeDawnGift();
				return;
			}

			// Nightfall collection, once per night.
			if (!collectedTonight && Main.time < 3600)
				collectedTonight = CollectTribute();
		}

		// Returns true when tonight is settled (collected, or nothing
		// to collect). False leaves every stack untouched and retries
		// next tick: coins are never removed before a living donor
		// exists to receive the credit.
		private bool CollectTribute()
		{
			var config = ModContent.GetInstance<HysteriaServerConfig>();
			if (config == null || config.Level == HysteriaLevel.Calm
				|| !Presets.Current.TributeEnabled)
				return true;
			Vector2 anchor = RaidSystem.TownAnchor();
			TributeCoins.Observe();

			// Donor is whoever deliberately dropped eligible coins
			// here, largest offering first. Never nearest-player
			// credit for somebody else's money (issue #40).
			Player donor = null;
			long bestTotal = 0;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				if (Vector2.Distance(player.Center, anchor) > BeaconRadiusPixels)
					continue;
				long total = TributeCoins.EligibleTotal(anchor,
					BeaconRadiusPixels,
					player.GetModPlayer<HysteriaPlayer>().PlayerKey, 60);
				if (total > bestTotal)
				{
					bestTotal = total;
					donor = player;
				}
			}
			if (donor == null || bestTotal < MinTributeCopper)
				return true; // nothing eligible: every coin stays

			string donorKey = donor.GetModPlayer<HysteriaPlayer>().PlayerKey;
			ThreatLedger ledger = ThreatLedger.Instance;
			Faction collector = Faction.Wilds;
			float worstGrudge = 0f;
			foreach (Faction faction in Enum.GetValues(typeof(Faction)))
			{
				float grudge = ledger.Of(faction).GrudgeFor(donorKey);
				if (grudge > worstGrudge)
				{
					worstGrudge = grudge;
					collector = faction;
				}
			}
			if (worstGrudge <= 0f)
				return true; // nobody collects from a peaceful town

			// Capped partial consumption: at most 2 gold a night,
			// excess (platinum included) stays on the ground.
			var stacks = TributeCoins.Eligible(anchor,
				BeaconRadiusPixels, donorKey, 60);
			long taken = TributeCoins.Consume(stacks, 20000);
			if (taken < MinTributeCopper)
				return true;

			bool wasTruce = ledger.Of(collector).IsAtTruce(donorKey);
			ledger.OfferTribute(collector, donorKey, taken);
			bool nowTruce = ledger.Of(collector).IsAtTruce(donorKey);
			if (nowTruce && !wasTruce)
				Announce("The tribute is gone by morning. Whatever took it seems satisfied, for now.");
			else
				Announce("The coins left by the town are gone. Someone collected.");
			return true;
		}

		private void MaybeDawnGift()
		{
			// Same gates as collection (#49): Calm and the
			// tribute kill switch stop gifts too, not just
			// the taking. A dead knob that still drops loot
			// at dawn is not off.
			var config = ModContent.GetInstance<HysteriaServerConfig>();
			if (config == null || config.Level == HysteriaLevel.Calm
				|| !Presets.Current.TributeEnabled)
				return;
			ThreatLedger ledger = ThreatLedger.Instance;
			if (ledger.DayCount - lastGiftDay < GiftMinGapDays)
				return;
			if (giftRolledDay == ledger.DayCount)
				return; // one roll per dawn, not per second
			giftRolledDay = ledger.DayCount;
			// No gift the dawn after a raid night: quiet-truce
			// texture, not loot stacked on a defence payout.
			foreach (FactionMemory mem in ledger.Factions.Values)
				if (mem.LastRaidDay >= ledger.DayCount - 1)
					return;

			var truceFactions = new System.Collections.Generic.List<Faction>();
			foreach (Faction faction in Enum.GetValues(typeof(Faction)))
			{
				FactionMemory mem = ledger.Of(faction);
				bool anyonePresent = false;
				bool everyoneAtTruce = true;
				for (int i = 0; i < Main.maxPlayers; i++)
				{
					Player player = Main.player[i];
					if (player == null || !player.active || player.dead)
						continue;
					anyonePresent = true;
					if (!mem.IsAtTruce(player.GetModPlayer<HysteriaPlayer>().PlayerKey))
						everyoneAtTruce = false;
				}
				if (!anyonePresent || !everyoneAtTruce)
					continue;
				truceFactions.Add(faction);
			}

			// One roll total, however many factions are at truce.
			if (truceFactions.Count == 0 || Main.rand.NextFloat() > 0.35f)
				return;
			Faction giver = truceFactions[Main.rand.Next(truceFactions.Count)];
			lastGiftDay = ledger.DayCount;
			Vector2 pos = RaidSystem.TownAnchor()
				+ new Vector2(Main.rand.Next(-240, 241), -48f);
			(int type, int stack) = GiftFor(giver);
			Item.NewItem(new EntitySource_Misc("HysteriaTruceGift"), pos, type, stack);
			Announce("Something was left at the edge of town. A gift, apparently.");
		}

		// Faction-flavoured, modest, era-safe. Weird beats valuable:
		// the point is that they thought of you, not the sell price.
		private static (int type, int stack) GiftFor(Faction faction)
		{
			bool hardmode = Main.hardMode;
			return faction switch {
				Faction.Jungle => (ItemID.JungleSpores, Main.rand.Next(2, 6)),
				Faction.Snow => (ItemID.IceBlock, Main.rand.Next(10, 31)),
				Faction.Desert => (ItemID.FossilOre, Main.rand.Next(2, 6)),
				Faction.Ocean => (ItemID.Coral, Main.rand.Next(2, 6)),
				Faction.Corruption => (ItemID.RottenChunk, Main.rand.Next(1, 4)),
				Faction.Crimson => (ItemID.Vertebrae, Main.rand.Next(1, 4)),
				Faction.Hallow => hardmode ? (ItemID.PixieDust, Main.rand.Next(2, 6)) : (ItemID.GoldCoin, 1),
				Faction.Underworld => hardmode ? (ItemID.Hellstone, Main.rand.Next(2, 6)) : (ItemID.Obsidian, Main.rand.Next(4, 11)),
				Faction.Dungeon => (ItemID.Bone, Main.rand.Next(3, 9)),
				_ => (ItemID.GoldCoin, Main.rand.Next(1, 4))
			};
		}

		private static long CoinValue(Item item)
		{
			return item.type switch {
				ItemID.CopperCoin => item.stack,
				ItemID.SilverCoin => item.stack * 100L,
				ItemID.GoldCoin => item.stack * 10000L,
				ItemID.PlatinumCoin => item.stack * 1000000L,
				_ => 0L
			};
		}

		private static Player NearestPlayer(Vector2 anchor)
		{
			Player best = null;
			float bestDist = float.MaxValue;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player == null || !player.active || player.dead)
					continue;
				float dist = Vector2.Distance(player.Center, anchor);
				if (dist > BeaconRadiusPixels)
					continue;
				if (dist < bestDist)
				{
					bestDist = dist;
					best = player;
				}
			}
			return best;
		}

		internal static void Announce(string line) =>
			Announcer.Announce(line, new Color(255, 220, 160));
	}
}
