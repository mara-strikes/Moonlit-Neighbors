using System;
using System.IO;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.NPCs;
		using MoonlitNeighbors.Common.UI;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MoonlitNeighbors.Common.Ledger
{
	// Per-player pressure: one director, per-player weights. The world
	// campaign is shared; how much the horde cares about *you* is not.
	// A weaker player can sit at low pressure next to a friend who has
	// opted into being hunted, and nobody else sees the slider.
	public class MoonlitNeighborsPlayer : ModPlayer
	{
		// 0..200, mirrors the client config. 100 is normal.
		public int PersonalPressure { get; private set; } = 100;
		public Chattiness ChattinessLevel { get; private set; } = Chattiness.Vanilla;

		// Personal PvE damage tuning, mirrored from the client
		// config and synced so the server resolves the same
		// effective percentages the client displays. The host
		// bounds in server config still clamp these.
		public bool OverrideOutgoingPvEDamage { get; private set; }
		public int PersonalOutgoingPvEDamage { get; private set; } = 100;
		public bool OverrideIncomingPvEDamage { get; private set; }
		public int PersonalIncomingPvEDamage { get; private set; } = 100;

		public bool ApplyPersonalPvEDamage(bool overrideOutgoing,
			int outgoingPercent, bool overrideIncoming,
			int incomingPercent)
		{
			outgoingPercent = Math.Clamp(outgoingPercent, 50, 150);
			incomingPercent = Math.Clamp(incomingPercent, 50, 150);
			bool changed = OverrideOutgoingPvEDamage != overrideOutgoing
				|| PersonalOutgoingPvEDamage != outgoingPercent
				|| OverrideIncomingPvEDamage != overrideIncoming
				|| PersonalIncomingPvEDamage != incomingPercent;
			OverrideOutgoingPvEDamage = overrideOutgoing;
			PersonalOutgoingPvEDamage = outgoingPercent;
			OverrideIncomingPvEDamage = overrideIncoming;
			PersonalIncomingPvEDamage = incomingPercent;
			return changed;
		}

		// Slot reuse: nothing transient survives into the next
		// occupant. Identity clears only when the caller knows
		// the slot changed hands (disconnect/world boundary).
		public void ResetForSlotReuse(bool clearIdentity)
		{
			PersonalPressure = 100;
			ChattinessLevel = Chattiness.Vanilla;
			ManualChallengeMark = false;
			GraceTicks = 0;
			Capability = 1f;
			capabilityTimer = 0;
			miningTimer = 0;
			lastNoiseTick = -100000;
			miningWatch = default;
			IdleTicks = 0;
			ApplyPersonalPvEDamage(false, 100, false, 100);
			if (clearIdentity)
				stableId = "";
		}

		public static void ClearSyncRateLimit(int playerIndex)
		{
			if (playerIndex >= 0 && playerIndex < LastSyncTick.Length)
				LastSyncTick[playerIndex] = 0;
		}

		public static void ClearAllSyncRateLimits() =>
			Array.Clear(LastSyncTick, 0, LastSyncTick.Length);

		// Opt-in challenge mark: scouts track you, leaders focus you,
		// raid rewards improve. Two separate sources, never conflated:
		// a manual opt-in toggled by other systems (persisted per
		// character) and a slider-derived mark that exists only while
		// PersonalPressure sits at the top end. Lowering the slider
		// removes the derived mark immediately; it never sticks.
		public bool ManualChallengeMark { get; private set; }
		public bool ChallengeMark => ManualChallengeMark || PersonalPressure >= 170;

		// Grace after death: squads deprioritise you while you get
		// back on your feet. Ticks remaining.
		public int GraceTicks { get; private set; }

		// Cached capability multiplier, refreshed on a timer so the
		// director never scans inventories per frame.
		public float Capability { get; private set; } = 1f;
		private int capabilityTimer;
		private int miningTimer;
		// Hearing (#130): last noise tick per kind, so a held trigger
		// or a fast swing does not flood the noise ring.
		private int lastNoiseTick = -100000;
		// Mining noise (#147): the one cell this player's tool is
		// currently watched breaking. Per-player, so simultaneous
		// miners never share or steal a watch.
		private MiningWatch miningWatch;
		// D0 relay rate limit (issue #42), server-side per player.
		private static readonly int[] LastSyncTick = new int[Main.maxPlayers];

		// Stationary/idle detection for farm-friendly defaults. A player
		// who has not moved or swung in a while gets vanilla ambient
		// behaviour; their farm is not a raid target.
		public int IdleTicks { get; private set; }
		private Vector2 lastPosition;

		// Stable per-character identity for ledger standing
		// (grudge/truce). A display name is not an identity: two
		// players can share one, and a rename would reset standing.
		// This GUID is generated once, persisted in the character
		// file (SaveData/LoadData), and synced to the server and
		// other clients, so it survives renames and slot changes
		// and never collides between same-named characters.
		// Empty only before LoadData/sync has run (e.g. the server
		// copy of a just-joined player); PlayerKey falls back to
		// the name for that brief window rather than keying
		// standing to "".
		private string stableId = "";

		public string PlayerKey =>
			string.IsNullOrEmpty(stableId) ? Player.name : stableId;

		// The weight the director uses for targeting and budget share.
		// Handicap bends targeting, not a separate brain.
		public float TargetWeight
		{
			get
			{
				if (!Player.active || Player.dead)
					return 0f;
				float weight = PersonalPressure / 100f;
				if (ChallengeMark)
					weight *= 1.6f;
				if (GraceTicks > 0)
					weight *= 0.25f;
				if (IsIdleFarming)
					weight *= 0.1f;
				return MathHelper.Clamp(weight, 0f, 3.2f);
			}
		}

		public bool IsIdleFarming => IdleTicks > 60 * 20; // 20 seconds still

		// How much this player's loud actions feed shared Attention.
		// The floor is zero, not a minimum contribution: Personal
		// pressure 0 (the client slider's bottom) means this
		// player's weighted actions add no Attention at all.
		// Default 100 keeps the historical weight of 1.
		public static float AttentionWeightFor(int personalPressure) =>
			MathHelper.Clamp(personalPressure / 100f, 0f, 2f);

		public float AttentionWeight =>
			AttentionWeightFor(PersonalPressure);

		public override void OnEnterWorld()
		{
			// ModPlayer instances are reused when a player slot is
			// reoccupied, so nothing transient may survive entry:
			// the next occupant must not inherit the previous
			// player's pressure, Silent chattiness, or death grace.
			// Pressure/chattiness are re-derived below (local) or
			// by the sync packet (remote).
			PersonalPressure = 100;
			ChattinessLevel = Chattiness.Vanilla;
			ApplyPersonalPvEDamage(false, 100, false, 100);
			GraceTicks = 0;
			Capability = 1f;
			capabilityTimer = 0;
			miningTimer = 0;
			lastNoiseTick = -100000;
			miningWatch = default;
			IdleTicks = 0;
			lastPosition = Player.position;
			if (Main.myPlayer == Player.whoAmI)
			{
				// Local player: ManualChallengeMark and stableId
				// were just loaded from this character's file by
				// LoadData, which also covers switching characters
				// in the same slot. Keep them; only make sure a
				// character that predates stable IDs gets one.
				if (string.IsNullOrEmpty(stableId))
					stableId = Guid.NewGuid().ToString("N");
				ReadClientConfig();
			}
			else
			{
				// Remote copy (server or another client): the mark
				// and identity belong to whoever occupied this slot
				// last until this player's sync packet lands, and
				// that packet always carries both. Clear them so
				// the window between join and sync cannot attribute
				// the old occupant's standing to the new one.
				ManualChallengeMark = false;
				stableId = "";
			}
		}

		private void ReadClientConfig()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsClientConfig>();
			if (config != null)
			{
				PersonalPressure = Math.Clamp(config.PersonalPressure, 0, 200);
				ChattinessLevel = Enum.IsDefined(typeof(Chattiness), config.ChattinessLevel)
					? config.ChattinessLevel : Chattiness.Vanilla;
				ApplyPersonalPvEDamage(config.OverrideOutgoingPvEDamage,
					config.PersonalOutgoingPvEDamage,
					config.OverrideIncomingPvEDamage,
					config.PersonalIncomingPvEDamage);
			}
		}

		// Called when the client config slider moves mid-session
		// (MoonlitNeighborsClientConfig.OnChanged), so pressure changes apply
		// immediately instead of waiting for re-entry. The derived
		// challenge mark follows the slider both ways. Sync rides
		// SendClientChanges, which compares against the client clone.
		public void ApplyPersonalPressure(int pressure)
		{
			PersonalPressure = Math.Clamp(pressure, 0, 200);
			var config = ModContent.GetInstance<MoonlitNeighborsClientConfig>();
			if (config != null)
				ChattinessLevel = Enum.IsDefined(typeof(Chattiness), config.ChattinessLevel)
					? config.ChattinessLevel : Chattiness.Vanilla;
		}

		public void SetChallengeMark(bool marked)
		{
			ManualChallengeMark = marked;
			if (Main.netMode == NetmodeID.MultiplayerClient && Main.myPlayer == Player.whoAmI)
				SendSync(toWho: -1, fromWho: Player.whoAmI);
		}

		public override void PostUpdate()
		{
			if (GraceTicks > 0)
				GraceTicks--;

			if (Vector2.DistanceSquared(Player.position, lastPosition) > 4f
				|| Player.controlUseItem || Player.controlJump)
			{
				IdleTicks = 0;
				lastPosition = Player.position;
			}
			else
			{
				IdleTicks++;
			}

			// Mining noise (#147): completed breaks only, and only
			// while the experiment is on. Server-observed: this
			// runs on the host, watches the aimed cell present
			// under the tool, and raises one coalesced coarse
			// event when that same cell is gone. Off (default)
			// clears the watch and changes nothing below.
			var serverConfig =
				ModContent.GetInstance<MoonlitNeighborsServerConfig>();
			bool miningNoiseOn = serverConfig != null &&
				serverConfig.MiningNoiseEnabled &&
				serverConfig.HearingEnabled &&
				serverConfig.Level != MoonlitNeighborsLevel.Calm;
			if (Main.netMode != NetmodeID.MultiplayerClient)
			{
				int nowTick = (int)Main.GameUpdateCount;
				Item heldItem = Player.HeldItem;
				MiningTool tool = MiningTool.None;
				int tx = Player.tileTargetX, ty = Player.tileTargetY;
				bool inBounds = tx >= 0 && ty >= 0 &&
					tx < Main.maxTilesX && ty < Main.maxTilesY;
				Tile target = inBounds ? Main.tile[tx, ty] : default;
				bool tilePresent = inBounds && target != null && target.HasTile;
				bool wallPresent = inBounds && target != null && target.WallType > 0;
				if (heldItem != null && !heldItem.IsAir &&
					heldItem.createTile < 0 && heldItem.createWall < 0)
				{
					if (heldItem.pick > 0 && tilePresent)
						tool = MiningTool.Pick;
					else if (heldItem.axe > 0 && tilePresent)
						tool = MiningTool.Axe;
					else if (heldItem.hammer > 0 && wallPresent)
						tool = MiningTool.Hammer;
					else if (heldItem.pick > 0)
						tool = MiningTool.Pick;
					else if (heldItem.axe > 0)
						tool = MiningTool.Axe;
					else if (heldItem.hammer > 0)
						tool = MiningTool.Hammer;
				}
				bool watchPresent = false;
				int watchType = 0;
				if (miningWatch.Active &&
					miningWatch.X >= 0 && miningWatch.Y >= 0 &&
					miningWatch.X < Main.maxTilesX &&
					miningWatch.Y < Main.maxTilesY)
				{
					Tile watched = Main.tile[miningWatch.X, miningWatch.Y];
					if (watched != null)
					{
						watchPresent = miningWatch.Kind ==
							MiningTargetKind.Wall
							? watched.WallType > 0
							: watched.HasTile;
						watchType = miningWatch.Kind ==
							MiningTargetKind.Wall
							? watched.WallType
							: watched.TileType;
					}
				}
				var obs = new MiningObservation {
					Now = nowTick,
					Server = true,
					Enabled = miningNoiseOn,
					Calm = serverConfig != null &&
						serverConfig.Level == MoonlitNeighborsLevel.Calm,
					PlayerActive = Player.active,
					PlayerDead = Player.dead,
					Tool = tool,
					UsingTool = Player.controlUseItem,
					PlayerCenter = Player.Center,
					TargetX = tx,
					TargetY = ty,
					TargetTilePresent = tilePresent,
					TargetTileType = tilePresent ? target.TileType : 0,
					TargetWallPresent = wallPresent,
					TargetWallType = wallPresent ? target.WallType : 0,
					WatchPresent = watchPresent,
					WatchType = watchType,
				};
				if (MiningNoise.Evaluate(ref miningWatch, obs,
						out Vector2 breakPos))
					Hearing.RaiseMining(breakPos, Player.whoAmI, nowTick);
			}
			else
			{
				miningWatch = default; // clients never own a watch
			}

			// Hearing (#130): loud actions leave a coarse noise event.
			// Server-side only (the think runs on the host), exact
			// position is coarsened at Raise, and perception state is
			// never touched: investigating a noise reveals nobody.
			if (Main.netMode != NetmodeID.MultiplayerClient && Player.active &&
				!Player.dead && Player.controlUseItem && Player.HeldItem != null &&
				!Player.HeldItem.IsAir)
			{
				int nowTick = (int)Main.GameUpdateCount;
				Item held = Player.HeldItem;
				float loudness = 0f;
				int cooldown = 0;
				if (held.pick > 0 || held.axe > 0 || held.hammer > 0)
				{
					// With mining noise on (#147), tool noise comes
					// only from completed breaks above: a failed
					// swing or placement must not attract anyone.
					// Off (default) keeps the #130 swing noise.
					if (!miningNoiseOn)
					{ loudness = 0.85f; cooldown = 18; }
				}
				else if (held.shoot > 0 && held.damage > 0)
				{ loudness = 1.15f; cooldown = 16; }
				else if (held.damage > 0 && Player.itemAnimation > 0)
				{ loudness = 0.65f; cooldown = 14; }
				if (loudness > 0f && nowTick - lastNoiseTick >= cooldown)
				{
					lastNoiseTick = nowTick;
					Hearing.Raise(Player.Center, loudness, Player.whoAmI);
				}
			}

			// Mining is loud. Throttled, server-side only, small:
			// attention is a slow signal, not a per-swing meter.
			if (Main.netMode != NetmodeID.MultiplayerClient
				&& Player.controlUseItem && Player.HeldItem != null
				&& Player.HeldItem.pick > 0 && ++miningTimer >= 300)
			{
				miningTimer = 0;
				ThreatLedger.Instance?.AddAttention(0.1f, AttentionWeight);
			}

			if (++capabilityTimer >= 300)
			{
				capabilityTimer = 0;
				Capability = ThreatLedger.CapabilityMultiplier(Player);
			}
		}

		// Recent-encounter recording (#79): local player only,
		// at event time, from the damage source itself. A direct
		// NPC source is the verified causing entity; anything else,
		// including projectiles whose owner cannot be proven,
		// is recorded as an honest unknown.
		public override void ModifyHurt(ref Player.HurtModifiers modifiers) =>
			DamageControl.ApplyIncomingDamage(Player, ref modifiers);

		public override void OnHurt(Player.HurtInfo info)
		{
			if (Main.netMode == NetmodeID.Server ||
				Player.whoAmI != Main.myPlayer)
				return;
			int tick = (int)Main.GameUpdateCount;
			// Verified causing entity at event time (#79):
			// the entity object itself, never a slot index
			// re-read later, so a reused slot cannot rewrite
			// who hit you. A projectile (or anything else)
			// whose NPC owner is not proven stays an honest
			// unknown instead of a guess.
			PlayerDeathReason source = info.DamageSource;
			if (source != null &&
				source.TryGetCausingEntity(out Entity causing) &&
				causing is NPC npc)
			{
				RecentCreatures.Record(npc.type, true, tick);
				return;
			}
			RecentCreatures.Record(0, false, tick);
		}

		public override void Kill(double damage, int hitDirection, bool pvp, PlayerDeathReason damageSource)
		{
			// Death buys breathing room, scaled by how much pressure the
			// player asked for. High pressure, short grace. That was the deal.
			float scale = PersonalPressure >= 150 ? 0.5f : PersonalPressure <= 50 ? 1.5f : 1f;
			GraceTicks = (int)(60 * 45 * scale);
		}

		// ---- persistence ------------------------------------------------

		public override void SaveData(TagCompound tag)
		{
			tag["manualChallengeMark"] = ManualChallengeMark;
			if (!string.IsNullOrEmpty(stableId))
				tag["stableId"] = stableId;
		}

		public override void LoadData(TagCompound tag)
		{
			// Migrate the old single flag as a manual opt-in; the
			// slider-derived part is recomputed from pressure anyway.
			ManualChallengeMark = tag.ContainsKey("manualChallengeMark")
				? tag.GetBool("manualChallengeMark")
				: tag.GetBool("challengeMark");
			// Assign unconditionally: LoadData is what separates
			// one character from the next in a reused slot, so a
			// character without a saved ID must not keep the
			// previous character's. It gets a fresh one here,
			// which SaveData then persists with this character.
			stableId = tag.GetString("stableId");
			if (string.IsNullOrEmpty(stableId))
				stableId = Guid.NewGuid().ToString("N");
		}

		// ---- sync --------------------------------------------------------
		// Client config is not synced by tModLoader, so pressure and the
		// challenge mark travel in a small packet. Integration note:
		// MoonlitNeighbors.HandlePacket must route packet id 0xD0 to
		// MoonlitNeighborsPlayer.HandleSyncPacket. That file is another chunk.

		public const byte SyncPacketId = 0xD0;

		public override void SyncPlayer(int toWho, int fromWho, bool newPlayer)
		{
			SendSync(toWho, fromWho);
		}

		public override void CopyClientState(ModPlayer targetCopy)
		{
			var clone = (MoonlitNeighborsPlayer)targetCopy;
			clone.PersonalPressure = PersonalPressure;
			clone.ManualChallengeMark = ManualChallengeMark;
			clone.ChattinessLevel = ChattinessLevel;
			clone.ApplyPersonalPvEDamage(OverrideOutgoingPvEDamage,
				PersonalOutgoingPvEDamage, OverrideIncomingPvEDamage,
				PersonalIncomingPvEDamage);
			clone.stableId = stableId;
		}

		public override void SendClientChanges(ModPlayer clientPlayer)
		{
			var clone = (MoonlitNeighborsPlayer)clientPlayer;
			if (clone.PersonalPressure != PersonalPressure
				|| clone.ManualChallengeMark != ManualChallengeMark
				|| clone.ChattinessLevel != ChattinessLevel
				|| clone.OverrideOutgoingPvEDamage != OverrideOutgoingPvEDamage
				|| clone.PersonalOutgoingPvEDamage != PersonalOutgoingPvEDamage
				|| clone.OverrideIncomingPvEDamage != OverrideIncomingPvEDamage
				|| clone.PersonalIncomingPvEDamage != PersonalIncomingPvEDamage
				|| clone.stableId != stableId)
			{
				SendSync(toWho: -1, fromWho: Player.whoAmI);
			}
		}

		private void SendSync(int toWho, int fromWho)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return;
			ModPacket packet = Mod.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write((byte)Player.whoAmI);
			packet.Write((short)PersonalPressure);
			packet.Write(ManualChallengeMark);
			packet.Write((byte)ChattinessLevel);
			// Stable identity appended; older readers ignore the
			// trailing bytes, older writers are tolerated below.
			packet.Write(stableId ?? "");
			// Personal damage tuning appended; older readers
			// ignore the trailing bytes.
			packet.Write(OverrideOutgoingPvEDamage);
			packet.Write((byte)PersonalOutgoingPvEDamage);
			packet.Write(OverrideIncomingPvEDamage);
			packet.Write((byte)PersonalIncomingPvEDamage);
			packet.Send(toWho, fromWho);
		}

		public static void HandleSyncPacket(BinaryReader reader, int whoAmI)
		{
			// Guard before reading: truncated packets must never
			// throw, and auth/range checks precede any apply or
			// relay (issue #42). Fixed part is 4 bytes; chattiness
			// byte is appended by current clients.
			long remaining = reader.BaseStream.Length - reader.BaseStream.Position;
			if (remaining < 4)
				return;
			if (whoAmI < 0 || whoAmI >= Main.maxPlayers)
				return;
			int playerIndex = reader.ReadByte();
			int pressure = reader.ReadInt16();
			bool mark = reader.ReadBoolean();
			Chattiness chattiness = Chattiness.Vanilla;
			if (remaining >= 5)
			{
				byte chatByte = reader.ReadByte();
				if (!Enum.IsDefined(typeof(Chattiness), (int)chatByte))
					return; // invalid enum: drop whole packet
				chattiness = (Chattiness)chatByte;
			}
			// Stable identity appended after chattiness (#43);
			// tolerate packets from before it existed. Only the
			// GUID "N" format our writer emits is accepted.
			string incomingId = "";
			if (remaining > 5)
			{
				try { incomingId = reader.ReadString(); }
				catch { return; } // malformed string: drop packet
				if (incomingId.Length != 0 &&
					!Guid.TryParseExact(incomingId, "N", out _))
					return;
			}
			// Personal damage tuning appended after identity;
			// tolerate packets from before it existed.
			bool overrideOut = false, overrideIn = false;
			int personalOut = 100, personalIn = 100;
			if (reader.BaseStream.Length - reader.BaseStream.Position >= 4)
			{
				overrideOut = reader.ReadBoolean();
				personalOut = Math.Clamp((int)reader.ReadByte(), 50, 150);
				overrideIn = reader.ReadBoolean();
				personalIn = Math.Clamp((int)reader.ReadByte(), 50, 150);
			}
			// Server only accepts a client speaking for itself.
			if (Main.netMode == NetmodeID.Server && playerIndex != whoAmI)
				return;
			if (playerIndex < 0 || playerIndex >= Main.maxPlayers)
				return;
			Player player = Main.player[playerIndex];
			if (player == null || !player.active)
				return;
			var hp = player.GetModPlayer<MoonlitNeighborsPlayer>();
			int clamped = Math.Clamp(pressure, 0, 200);
			// A different stable identity in this slot is a
			// different character, however the slot changed hands.
			bool identityChanged = incomingId.Length != 0 &&
				incomingId != hp.stableId;
			bool changed = hp.PersonalPressure != clamped
				|| hp.ManualChallengeMark != mark
				|| hp.ChattinessLevel != chattiness
				|| hp.OverrideOutgoingPvEDamage != overrideOut
				|| hp.PersonalOutgoingPvEDamage != personalOut
				|| hp.OverrideIncomingPvEDamage != overrideIn
				|| hp.PersonalIncomingPvEDamage != personalIn
				|| identityChanged;
			if (!changed)
				return; // unchanged: no apply, no relay amplification
			if (Main.netMode == NetmodeID.Server)
			{
				// Relay rate limit: slider drags are legit, packet
				// floods are not. 6 ticks bounds relay to 10/s.
				// The join sync is exempt while this copy has no
				// identity yet (OnEnterWorld cleared it): dropping
				// it would leave the slot keyed to the name
				// fallback until the player next moves a slider.
				// Alternating IDs after that stays rate-limited.
				int now = (int)Main.GameUpdateCount;
				bool joinSync = identityChanged &&
					string.IsNullOrEmpty(hp.stableId);
				if (!joinSync && now - LastSyncTick[whoAmI] < 6)
					return;
				LastSyncTick[whoAmI] = now;
			}
			if (identityChanged)
			{
				// Transient state from the previous occupant
				// (death grace, idle time, capability) does not
				// transfer. Same identity is a mid-session
				// slider/mark change and must not clear grace.
				hp.stableId = incomingId;
				hp.GraceTicks = 0;
				hp.IdleTicks = 0;
				hp.Capability = 1f;
				hp.capabilityTimer = 0;
				hp.miningTimer = 0;
				hp.lastNoiseTick = -100000;
				hp.miningWatch = default;
				hp.lastPosition = player.position;
			}
			hp.PersonalPressure = clamped;
			hp.ManualChallengeMark = mark;
			hp.ChattinessLevel = chattiness;
			hp.ApplyPersonalPvEDamage(overrideOut, personalOut,
				overrideIn, personalIn);

			// Server relays so every client agrees on targeting weights.
			if (Main.netMode == NetmodeID.Server)
				hp.SendSync(toWho: -1, fromWho: whoAmI);
		}
	}
}
