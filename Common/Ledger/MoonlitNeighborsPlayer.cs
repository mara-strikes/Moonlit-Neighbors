using System;
using System.IO;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Features;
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

		// Personal PvE damage tuning (#195). Inherits world rules by default
		// (Override* == false). Host permits and clamps these server-side;
		// PersonalPressure remains completely independent.
		public bool OverrideOutgoingPvEDamage { get; private set; }
		public int PersonalOutgoingPvEDamage { get; private set; } = 100;
		public bool OverrideIncomingPvEDamage { get; private set; }
		public int PersonalIncomingPvEDamage { get; private set; } = 100;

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
		public float AttentionWeight =>
			MathHelper.Clamp(PersonalPressure / 100f, 0.2f, 2f);

		public override void OnEnterWorld()
		{
			// ModPlayer instances are reused when a player slot is
			// reoccupied, so nothing transient may survive entry:
			// the next occupant must not inherit the previous
			// player's pressure, Silent chattiness, personal damage
			// overrides, or death grace. Pressure/chattiness/damage
			// are re-derived below (local) or by the sync packet (remote).
			ResetForSlotReuse(clearIdentity: Main.myPlayer != Player.whoAmI);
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
		}

		public void ResetForSlotReuse(bool clearIdentity = false)
		{
			PersonalPressure = 100;
			ChattinessLevel = Chattiness.Vanilla;
			OverrideOutgoingPvEDamage = false;
			PersonalOutgoingPvEDamage = 100;
			OverrideIncomingPvEDamage = false;
			PersonalIncomingPvEDamage = 100;
			GraceTicks = 0;
			Capability = 1f;
			capabilityTimer = 0;
			miningTimer = 0;
			IdleTicks = 0;
			lastPosition = Player != null ? Player.position : Vector2.Zero;
			if (clearIdentity)
			{
				ManualChallengeMark = false;
				stableId = "";
			}
		}

		internal static void ClearSyncRateLimit(int slot)
		{
			if (slot >= 0 && slot < LastSyncTick.Length)
				LastSyncTick[slot] = -1000;
		}

		internal static void ClearAllSyncRateLimits() =>
			Array.Fill(LastSyncTick, -1000);

		private void ReadClientConfig()
		{
			var config = ModContent.GetInstance<MoonlitNeighborsClientConfig>();
			if (config != null)
			{
				PersonalPressure = Math.Clamp(config.PersonalPressure, 0, 200);
				ChattinessLevel = Enum.IsDefined(typeof(Chattiness), config.ChattinessLevel)
					? config.ChattinessLevel : Chattiness.Vanilla;
				OverrideOutgoingPvEDamage = config.OverrideOutgoingPvEDamage;
				PersonalOutgoingPvEDamage = Math.Clamp(config.PersonalOutgoingPvEDamage, 50, 150);
				OverrideIncomingPvEDamage = config.OverrideIncomingPvEDamage;
				PersonalIncomingPvEDamage = Math.Clamp(config.PersonalIncomingPvEDamage, 50, 150);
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

		public bool ApplyPersonalPvEDamage(bool overrideOutgoing, int outgoingPercent,
			bool overrideIncoming, int incomingPercent)
		{
			int clampedOut = Math.Clamp(outgoingPercent, 50, 150);
			int clampedIn = Math.Clamp(incomingPercent, 50, 150);
			bool changed = OverrideOutgoingPvEDamage != overrideOutgoing
				|| PersonalOutgoingPvEDamage != clampedOut
				|| OverrideIncomingPvEDamage != overrideIncoming
				|| PersonalIncomingPvEDamage != clampedIn;
			OverrideOutgoingPvEDamage = overrideOutgoing;
			PersonalOutgoingPvEDamage = clampedOut;
			OverrideIncomingPvEDamage = overrideIncoming;
			PersonalIncomingPvEDamage = clampedIn;
			return changed;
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

		public override void ModifyHurt(ref Player.HurtInfo info)
		{
			DamageControl.ApplyIncomingDamage(Player, ref info);
		}

		// Recent-encounter recording (#79): local player only,
		// at event time, from the damage source itself. A direct
		// NPC source is verified against the live slot right
		// now (same slot, same type, active); anything else,
		// including projectiles whose owner cannot be proven,
		// is recorded as an honest unknown.
		public override void OnHurt(Player.HurtInfo info)
		{
			if (Main.netMode == NetmodeID.Server ||
				Player.whoAmI != Main.myPlayer)
				return;
			int tick = (int)Main.GameUpdateCount;
			PlayerDeathReason source = info.DamageSource;
			int npcIndex = source?.SourceNPCIndex ?? -1;
			if (npcIndex >= 0 && npcIndex < Main.maxNPCs)
			{
				NPC npc = Main.npc[npcIndex];
				if (npc != null && npc.active && npc.life > 0)
				{
					RecentCreatures.Record(npc.type, true, tick);
					return;
				}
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
			clone.OverrideOutgoingPvEDamage = OverrideOutgoingPvEDamage;
			clone.PersonalOutgoingPvEDamage = PersonalOutgoingPvEDamage;
			clone.OverrideIncomingPvEDamage = OverrideIncomingPvEDamage;
			clone.PersonalIncomingPvEDamage = PersonalIncomingPvEDamage;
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
			packet.Write(OverrideOutgoingPvEDamage);
			packet.Write((short)PersonalOutgoingPvEDamage);
			packet.Write(OverrideIncomingPvEDamage);
			packet.Write((short)PersonalIncomingPvEDamage);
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
			// Personal PvE damage tuning appended (#195); tolerate
			// packets from before it existed.
			bool overrideOut = false;
			int personalOut = 100;
			bool overrideIn = false;
			int personalIn = 100;
			long tailRemaining = reader.BaseStream.Length - reader.BaseStream.Position;
			if (tailRemaining >= 6)
			{
				overrideOut = reader.ReadBoolean();
				personalOut = Math.Clamp((int)reader.ReadInt16(), 50, 150);
				overrideIn = reader.ReadBoolean();
				personalIn = Math.Clamp((int)reader.ReadInt16(), 50, 150);
			}
			// Server only accepts a client speaking for itself.
			if (Main.netMode == NetmodeID.Server && playerIndex != whoAmI)
				return;
			if (playerIndex < 0 || playerIndex >= Main.maxPlayers)
				return;
			Player player = Main.player[playerIndex];
			if (player == null || !player.active)
				return;
			if (!player.TryGetModPlayer(out MoonlitNeighborsPlayer hp))
				return;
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
				hp.ResetForSlotReuse(clearIdentity: false);
				hp.stableId = incomingId;
			}
			hp.PersonalPressure = clamped;
			hp.ManualChallengeMark = mark;
			hp.ChattinessLevel = chattiness;
			hp.OverrideOutgoingPvEDamage = overrideOut;
			hp.PersonalOutgoingPvEDamage = personalOut;
			hp.OverrideIncomingPvEDamage = overrideIn;
			hp.PersonalIncomingPvEDamage = personalIn;

			// Server relays so every client agrees on targeting weights.
			if (Main.netMode == NetmodeID.Server)
				hp.SendSync(toWho: -1, fromWho: whoAmI);
		}
	}
}
