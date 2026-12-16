using System;
using System.Collections.Generic;
using System.IO;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.NPCs;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Systems
{
	public enum AiRuleKind
	{
		Hostile,
		Town,
		Critter,
		DryEdge
	}

	public enum AiScope
	{
		Session,
		World
	}

	public enum MutationResult
	{
		Applied,
		StaleRevision,
		Denied,
		Invalid
	}

	public struct AiChangeRequest
	{
		public int Type;
		public AiRuleKind Kind;
		public int Setting;
		public AiScope Scope;
		public int ExpectedRevision;
	}

	// The one validated mutation path for AI rules (#77).
	// Single-player and the listen-server host call it directly;
	// remote clients reach it only through the packet handler,
	// which re-validates everything: identity, scope, setting
	// range, bounds and expected revision. Nothing here trusts
	// a UI-side permission flag, and a mutation never touches
	// another player's personal pressure or display prefs.
	//
	// Authorization model: world edits belong to the host
	// (single-player, or player 0 on a listen server). On a
	// dedicated server no connected player is the host, so
	// world edits are denied and the native config file is the
	// path, exactly as tModLoader treats server config. Session
	// edits share the session layer, which is host-scoped
	// state, so they take the same authorization; remote
	// viewers are read-only by default.
	public static class AiMutation
	{
		private struct UndoEntry
		{
			// One change, or one atomic batch (#80): parallel
			// arrays, reverted together or not at all.
			public AiChangeRequest[] Changes;
			public int[] PreviousSettings;
			public int RevisionAfter;
		}

		private static readonly Dictionary<int, UndoEntry> UndoBySender =
			new Dictionary<int, UndoEntry>();

		public static bool CanEdit(int sender)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return true;
			if (Main.netMode == NetmodeID.Server)
				return sender == 0 && !Main.dedServ;
			return false; // a client never self-authorizes
		}

		public static MutationResult Apply(AiChangeRequest request, int sender)
		{
			if (!CanEdit(sender))
				return MutationResult.Denied;
			return ApplyValidated(request, sender);
		}

		// Validation + apply, split from authorization so the
		// rig fixtures can exercise it on a dedicated server
		// (where CanEdit is false by design).
		public static MutationResult ApplyValidated(AiChangeRequest request,
			int sender)
		{
			if (!Enum.IsDefined(typeof(AiRuleKind), request.Kind) ||
				!Enum.IsDefined(typeof(AiScope), request.Scope))
				return MutationResult.Invalid;
			if (!SettingInRange(request.Kind, request.Setting))
				return MutationResult.Invalid;
			if (!AiSettingsSystem.TryIdentity(request.Type, out _, out _))
				return MutationResult.Invalid;
			if (request.ExpectedRevision != AiPolicy.Revision)
				return MutationResult.StaleRevision;

			int previous = CurrentSetting(request.Type, request.Kind, request.Scope);
			if (!ApplySetting(request.Type, request.Kind, request.Scope,
					request.Setting))
				return MutationResult.Invalid;

			UndoBySender[sender] = new UndoEntry
			{
				Changes = new[] { request },
				PreviousSettings = new[] { previous },
				RevisionAfter = AiPolicy.Revision
			};
			return MutationResult.Applied;
		}

		// Atomic batch (#80): every change is validated before
		// any is applied; one undo entry covers the whole batch.
		// A stale or invalid member rejects the batch whole, so
		// a copy/paste can never half-land.
		public static MutationResult ApplyBatchValidated(
			AiChangeRequest[] requests, int sender)
		{
			if (requests == null || requests.Length == 0 ||
				requests.Length > 64)
				return MutationResult.Invalid;
			for (int i = 0; i < requests.Length; i++)
			{
				AiChangeRequest r = requests[i];
				if (!Enum.IsDefined(typeof(AiRuleKind), r.Kind) ||
					!Enum.IsDefined(typeof(AiScope), r.Scope) ||
					!SettingInRange(r.Kind, r.Setting) ||
					!AiSettingsSystem.TryIdentity(r.Type, out _, out _))
					return MutationResult.Invalid;
				if (r.ExpectedRevision != AiPolicy.Revision)
					return MutationResult.StaleRevision;
			}
			var previous = new int[requests.Length];
			for (int i = 0; i < requests.Length; i++)
			{
				previous[i] = CurrentSetting(requests[i].Type,
					requests[i].Kind, requests[i].Scope);
				if (!ApplySetting(requests[i].Type, requests[i].Kind,
						requests[i].Scope, requests[i].Setting))
				{
					// Roll back the partial batch: settings are
					// plain table writes, so restoring the
					// captured values is exact.
					for (int j = 0; j < i; j++)
						ApplySetting(requests[j].Type, requests[j].Kind,
							requests[j].Scope, previous[j]);
					return MutationResult.Invalid;
				}
			}
			UndoBySender[sender] = new UndoEntry
			{
				Changes = requests,
				PreviousSettings = previous,
				RevisionAfter = AiPolicy.Revision
			};
			return MutationResult.Applied;
		}

		public static MutationResult ApplyBatch(
			AiChangeRequest[] requests, int sender)
		{
			if (!CanEdit(sender))
				return MutationResult.Denied;
			return ApplyBatchValidated(requests, sender);
		}

		public static MutationResult Undo(int sender)
		{
			if (!CanEdit(sender))
				return MutationResult.Denied;
			return UndoValidated(sender);
		}

		public static MutationResult UndoValidated(int sender)
		{
			if (!UndoBySender.TryGetValue(sender, out UndoEntry entry))
				return MutationResult.Invalid;
			// Undo only reverts the editor's own last accepted
			// change, and only while it is still the current
			// state: any later accepted change makes it stale.
			if (entry.RevisionAfter != AiPolicy.Revision)
				return MutationResult.StaleRevision;
			for (int i = entry.Changes.Length - 1; i >= 0; i--)
			{
				AiChangeRequest change = entry.Changes[i];
				if (!ApplySetting(change.Type, change.Kind, change.Scope,
						entry.PreviousSettings[i]))
					return MutationResult.Invalid;
			}
			UndoBySender.Remove(sender);
			return MutationResult.Applied;
		}

		public static MutationResult Reset(AiChangeRequest request, int sender)
		{
			request.Setting = 0; // Inherit in every rule enum
			return Apply(request, sender);
		}

		public static void ClearUndo(int sender) => UndoBySender.Remove(sender);

		public static void ClearAllUndo() => UndoBySender.Clear();

		private static bool SettingInRange(AiRuleKind kind, int setting) =>
			kind switch
			{
				AiRuleKind.Hostile =>
					Enum.IsDefined(typeof(HostileSetting), setting),
				AiRuleKind.Town =>
					Enum.IsDefined(typeof(TownSetting), setting),
				AiRuleKind.Critter =>
					Enum.IsDefined(typeof(CritterSetting), setting),
				AiRuleKind.DryEdge =>
					Enum.IsDefined(typeof(DryEdgeSetting), setting),
				_ => false
			};

		public static int CurrentSetting(int type, AiRuleKind kind, AiScope scope)
		{
			switch (kind)
			{
				case AiRuleKind.Hostile:
					return (int)(scope == AiScope.World
						? AiSettingsSystem.WorldTypeRule(type)
						: AiPolicy.Session.ForType(type));
				case AiRuleKind.Town:
					return (int)FriendlyPolicy.TownTypeRule(
						scope == AiScope.World ? 1 : 2, type);
				case AiRuleKind.Critter:
					return (int)FriendlyPolicy.CritterTypeRule(
						scope == AiScope.World ? 1 : 2, type);
				case AiRuleKind.DryEdge:
					return (int)DryEdgePolicy.TypeRule(
						scope == AiScope.World ? 1 : 2, type);
				default:
					return 0;
			}
		}

		private static bool ApplySetting(int type, AiRuleKind kind,
			AiScope scope, int setting)
		{
			switch (kind)
			{
				case AiRuleKind.Hostile:
					if (scope == AiScope.World)
						return AiSettingsSystem.SetWorldTypeRule(type,
							(HostileSetting)setting);
					AiSettingsSystem.SetSessionTypeRule(type,
						(HostileSetting)setting);
					return true;
				case AiRuleKind.Town:
					if (scope == AiScope.World)
						return AiSettingsSystem.SetWorldTownTypeRule(type,
							(TownSetting)setting);
					AiSettingsSystem.SetSessionTownTypeRule(type,
						(TownSetting)setting);
					return true;
				case AiRuleKind.Critter:
					if (scope == AiScope.World)
						return AiSettingsSystem.SetWorldCritterTypeRule(type,
							(CritterSetting)setting);
					AiSettingsSystem.SetSessionCritterTypeRule(type,
						(CritterSetting)setting);
					return true;
				case AiRuleKind.DryEdge:
					if (scope == AiScope.World)
						return AiSettingsSystem.SetWorldDryEdgeTypeRule(type,
							(DryEdgeSetting)setting);
					AiSettingsSystem.SetSessionDryEdgeTypeRule(type,
						(DryEdgeSetting)setting);
					return true;
				default:
					return false;
			}
		}
	}

	// Packet surface for #77. One packet id (0xD4), sub-ops:
	//   1 Apply, 2 Undo, 3 Reset (client -> server)
	//   4 SnapshotRequest (client -> server, on world entry)
	//  10 Ack (server -> editor): result + current revision
	//  11 Delta (server -> all): one accepted change
	//  12 Snapshot (server -> requester): all world+session rules
	// Packets are sent only on an explicit Apply/Undo/Reset
	// action or on join: never on hover, search, preview or tick.
	public class AiMutationSystem : ModSystem
	{
		public const byte SyncPacketId = 0xD4; // D0 player, D1 director, D2 hollow, D3 preset

		private const byte OpApply = 1;
		private const byte OpUndo = 2;
		private const byte OpReset = 3;
		private const byte OpSnapshotRequest = 4;
		// Atomic multi-field apply (#146): count, then that many
		// Apply-shaped rows. One validated batch, one undo.
		private const byte OpApplyBatch = 5;
		private const byte OpAck = 10;
		private const byte OpDelta = 11;
		private const byte OpSnapshot = 12;
		private const byte OpBatchAck = 13;

		private const int MaxSnapshotRules = AiSettingsSystem.MaxTypeRules * 3;

		public override void OnWorldLoad()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				RequestSnapshot();
		}

		public override void OnWorldUnload()
		{
			if (Main.netMode != NetmodeID.MultiplayerClient)
				AiMutation.ClearAllUndo();
		}

		// ---- client entry points (called by UI on Apply) ----

		public static void SendApply(AiChangeRequest request)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				AiMutation.Apply(request, Main.myPlayer);
				return;
			}
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpApply);
			packet.Write(request.Type);
			packet.Write((byte)request.Kind);
			packet.Write((byte)request.Scope);
			packet.Write((byte)request.Setting);
			packet.Write(request.ExpectedRevision);
			packet.Send();
		}

		// Batch entry for remote clients (#146): the editor
		// applies hostile + dry-edge as one atomic unit, so
		// it travels as one packet and validates as one batch.
		public static void SendApplyBatch(AiChangeRequest[] requests)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				AiMutation.ApplyBatch(requests, Main.myPlayer);
				return;
			}
			if (Main.netMode != NetmodeID.MultiplayerClient ||
				requests == null || requests.Length == 0 ||
				requests.Length > 64)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpApplyBatch);
			packet.Write((byte)requests.Length);
			foreach (AiChangeRequest request in requests)
			{
				packet.Write(request.Type);
				packet.Write((byte)request.Kind);
				packet.Write((byte)request.Scope);
				packet.Write((byte)request.Setting);
				packet.Write(request.ExpectedRevision);
			}
			packet.Send();
		}

		public static void SendUndo()
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				AiMutation.Undo(Main.myPlayer);
				return;
			}
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpUndo);
			packet.Send();
		}

		private static void RequestSnapshot()
		{
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpSnapshotRequest);
			packet.Send();
		}

		// ---- server / client packet handling ----

		public static void HandlePacket(BinaryReader reader, int whoAmI)
		{
			if (reader == null ||
				reader.BaseStream.Length - reader.BaseStream.Position < 1)
				return;
			byte op = reader.ReadByte();
			switch (op)
			{
				case OpApply:
				case OpReset:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position < 10)
						return;
					var request = new AiChangeRequest
					{
						Type = reader.ReadInt32(),
						Kind = (AiRuleKind)reader.ReadByte(),
						Scope = (AiScope)reader.ReadByte(),
						Setting = reader.ReadByte(),
						ExpectedRevision = reader.ReadInt32()
					};
					MutationResult result = op == OpReset
						? AiMutation.Reset(request, whoAmI)
						: AiMutation.Apply(request, whoAmI);
					SendAck(whoAmI, result);
					if (result == MutationResult.Applied)
						BroadcastDelta(request);
					break;
				case OpUndo:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					MutationResult undoResult = AiMutation.Undo(whoAmI);
					SendAck(whoAmI, undoResult);
					break;
				case OpSnapshotRequest:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					SendSnapshot(whoAmI);
					break;
				case OpApplyBatch:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position < 1)
						return;
					int batchCount = reader.ReadByte();
					// 4 type + 1 kind + 1 scope + 1 setting + 4 revision.
					if (batchCount == 0 || batchCount > 64 ||
						reader.BaseStream.Length -
							reader.BaseStream.Position < batchCount * 11)
						return;
					var batch = new AiChangeRequest[batchCount];
					for (int i = 0; i < batchCount; i++)
					{
						batch[i] = new AiChangeRequest
						{
							Type = reader.ReadInt32(),
							Kind = (AiRuleKind)reader.ReadByte(),
							Scope = (AiScope)reader.ReadByte(),
							Setting = reader.ReadByte(),
							ExpectedRevision = reader.ReadInt32()
						};
					}
					MutationResult batchResult =
						AiMutation.ApplyBatch(batch, whoAmI);
					SendBatchAck(whoAmI, batchResult);
					if (batchResult == MutationResult.Applied)
						foreach (AiChangeRequest applied in batch)
							BroadcastDelta(applied);
					break;
				case OpBatchAck:
					// Same feedback shape as OpAck: result + revision.
					if (reader.BaseStream.Length - reader.BaseStream.Position >= 5)
					{
						_ = reader.ReadByte();
						_ = reader.ReadInt32();
					}
					break;
				case OpAck:
					// Editor feedback lands in the UI slice (#78):
					// the revision is the part other systems need.
					if (reader.BaseStream.Length - reader.BaseStream.Position >= 5)
					{
						_ = reader.ReadByte();
						_ = reader.ReadInt32();
					}
					break;
				case OpDelta:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position < 7)
						return;
					ApplyDelta(reader.ReadInt32(), (AiRuleKind)reader.ReadByte(),
						(AiScope)reader.ReadByte(), reader.ReadByte());
					break;
				case OpSnapshot:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					ReadSnapshot(reader);
					break;
			}
		}

		private static void SendBatchAck(int toWho, MutationResult result)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpBatchAck);
			packet.Write((byte)result);
			packet.Write(AiPolicy.Revision);
			packet.Send(toWho);
		}

		private static void SendAck(int toWho, MutationResult result)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpAck);
			packet.Write((byte)result);
			packet.Write(AiPolicy.Revision);
			packet.Send(toWho);
		}

		private static void BroadcastDelta(AiChangeRequest request)
		{
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpDelta);
			packet.Write(request.Type);
			packet.Write((byte)request.Kind);
			packet.Write((byte)request.Scope);
			packet.Write((byte)request.Setting);
			packet.Send();
		}

		private static void ApplyDelta(int type, AiRuleKind kind,
			AiScope scope, int setting)
		{
			// Mirror an accepted server change into the local
			// layers so this client's displayed effective values
			// match the server's. Validation already happened
			// server-side; ranges are rechecked before applying.
			if (!Enum.IsDefined(typeof(AiRuleKind), kind) ||
				!Enum.IsDefined(typeof(AiScope), scope))
				return;
			switch (kind)
			{
				case AiRuleKind.Hostile:
					if (!Enum.IsDefined(typeof(HostileSetting), setting))
						return;
					if (scope == AiScope.World)
						AiSettingsSystem.SetWorldTypeRule(type, (HostileSetting)setting);
					else
						AiSettingsSystem.SetSessionTypeRule(type, (HostileSetting)setting);
					break;
				case AiRuleKind.Town:
					if (!Enum.IsDefined(typeof(TownSetting), setting))
						return;
					if (scope == AiScope.World)
						AiSettingsSystem.SetWorldTownTypeRule(type, (TownSetting)setting);
					else
						AiSettingsSystem.SetSessionTownTypeRule(type, (TownSetting)setting);
					break;
				case AiRuleKind.Critter:
					if (!Enum.IsDefined(typeof(CritterSetting), setting))
						return;
					if (scope == AiScope.World)
						AiSettingsSystem.SetWorldCritterTypeRule(type, (CritterSetting)setting);
					else
						AiSettingsSystem.SetSessionCritterTypeRule(type, (CritterSetting)setting);
					break;
				case AiRuleKind.DryEdge:
					if (!Enum.IsDefined(typeof(DryEdgeSetting), setting))
						return;
					if (scope == AiScope.World)
						AiSettingsSystem.SetWorldDryEdgeTypeRule(type, (DryEdgeSetting)setting);
					else
						AiSettingsSystem.SetSessionDryEdgeTypeRule(type, (DryEdgeSetting)setting);
					break;
			}
		}

		private static void SendSnapshot(int toWho)
		{
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpSnapshot);
			// Rules travel as (type, kind, scope, setting) quads.
			// The count is written first from a bounded scan of
			// the compiled tables, so a corrupt local state can
			// never produce an unbounded packet.
			var quads = new List<(int, byte, byte, byte)>();
			CollectLayer(quads, AiScope.World);
			CollectLayer(quads, AiScope.Session);
			packet.Write((short)Math.Min(quads.Count, MaxSnapshotRules));
			for (int i = 0; i < quads.Count && i < MaxSnapshotRules; i++)
			{
				packet.Write(quads[i].Item1);
				packet.Write(quads[i].Item2);
				packet.Write(quads[i].Item3);
				packet.Write(quads[i].Item4);
			}
			packet.Write(AiPolicy.Revision);
			packet.Send(toWho);
		}

		private static void CollectLayer(List<(int, byte, byte, byte)> quads,
			AiScope scope)
		{
			for (int t = PolicyLayerRules.MinType;
				t < NPCLoader.NPCCount && quads.Count < MaxSnapshotRules;
				t++)
			{
				int hostile = AiMutation.CurrentSetting(t, AiRuleKind.Hostile, scope);
				if (hostile != 0)
					quads.Add((t, (byte)AiRuleKind.Hostile, (byte)scope, (byte)hostile));
				int town = AiMutation.CurrentSetting(t, AiRuleKind.Town, scope);
				if (town != 0)
					quads.Add((t, (byte)AiRuleKind.Town, (byte)scope, (byte)town));
				int critter = AiMutation.CurrentSetting(t, AiRuleKind.Critter, scope);
				if (critter != 0)
					quads.Add((t, (byte)AiRuleKind.Critter, (byte)scope, (byte)critter));
				int dryEdge = AiMutation.CurrentSetting(t, AiRuleKind.DryEdge, scope);
				if (dryEdge != 0)
					quads.Add((t, (byte)AiRuleKind.DryEdge, (byte)scope, (byte)dryEdge));
			}
		}

		private static void ReadSnapshot(BinaryReader reader)
		{
			if (reader.BaseStream.Length - reader.BaseStream.Position < 2)
				return;
			int count = reader.ReadInt16();
			if (count < 0 || count > MaxSnapshotRules)
				return;
			for (int i = 0; i < count; i++)
			{
				if (reader.BaseStream.Length - reader.BaseStream.Position < 7)
					return;
				ApplyDelta(reader.ReadInt32(), (AiRuleKind)reader.ReadByte(),
					(AiScope)reader.ReadByte(), reader.ReadByte());
			}
		}
	}
}
