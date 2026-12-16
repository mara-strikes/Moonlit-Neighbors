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
		Critter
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

	// One change as actually committed on the authority,
	// read back after the write (#97): observers and the
	// editor are both told these values, never the values
	// a request hoped for (Reset normalizes to Inherit, Undo
	// restores previous settings).
	public struct CommittedChange
	{
		public int Type;
		public AiRuleKind Kind;
		public AiScope Scope;
		public int Setting;
	}

	// The one result shape for Apply, Reset, Undo and batch
	// (#97). Revision is the authority's edit revision after
	// the attempt, carried on the wire so clients track the
	// server revision separately from their local cache
	// invalidation revision (AiPolicy.Revision also bumps on
	// every local mirror write and snapshot apply).
	public struct MutationOutcome
	{
		public MutationResult Result;
		public int Revision;
		public CommittedChange[] Changes;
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

		public static MutationOutcome Apply(AiChangeRequest request, int sender)
		{
			if (!CanEdit(sender))
				return DeniedOutcome();
			return ApplyValidated(request, sender);
		}

		private static MutationOutcome DeniedOutcome() => new MutationOutcome
		{
			Result = MutationResult.Denied,
			Revision = AiPolicy.Revision,
			Changes = Array.Empty<CommittedChange>()
		};

		private static MutationOutcome Outcome(MutationResult result) =>
			new MutationOutcome
			{
				Result = result,
				Revision = AiPolicy.Revision,
				Changes = Array.Empty<CommittedChange>()
			};

		// Read the just-written values back from the tables, so
		// an outcome can never carry a requested-but-uncommitted
		// setting (the old Reset broadcast bug).
		private static MutationOutcome AppliedOutcome(AiChangeRequest[] changes)
		{
			var committed = new CommittedChange[changes.Length];
			for (int i = 0; i < changes.Length; i++)
			{
				committed[i] = new CommittedChange
				{
					Type = changes[i].Type,
					Kind = changes[i].Kind,
					Scope = changes[i].Scope,
					Setting = CurrentSetting(changes[i].Type, changes[i].Kind,
						changes[i].Scope)
				};
			}
			return new MutationOutcome
			{
				Result = MutationResult.Applied,
				Revision = AiPolicy.Revision,
				Changes = committed
			};
		}

		// Validation + apply, split from authorization so the
		// rig fixtures can exercise it on a dedicated server
		// (where CanEdit is false by design).
		public static MutationOutcome ApplyValidated(AiChangeRequest request,
			int sender)
		{
			if (!Enum.IsDefined(typeof(AiRuleKind), request.Kind) ||
				!Enum.IsDefined(typeof(AiScope), request.Scope))
				return Outcome(MutationResult.Invalid);
			if (!SettingInRange(request.Kind, request.Setting))
				return Outcome(MutationResult.Invalid);
			if (!AiSettingsSystem.TryIdentity(request.Type, out _, out _))
				return Outcome(MutationResult.Invalid);
			if (request.ExpectedRevision != AiPolicy.Revision)
				return Outcome(MutationResult.StaleRevision);

			int previous = CurrentSetting(request.Type, request.Kind, request.Scope);
			if (!ApplySetting(request.Type, request.Kind, request.Scope,
					request.Setting))
				return Outcome(MutationResult.Invalid);

			UndoBySender[sender] = new UndoEntry
			{
				Changes = new[] { request },
				PreviousSettings = new[] { previous },
				RevisionAfter = AiPolicy.Revision
			};
			return AppliedOutcome(new[] { request });
		}

		// Atomic batch (#80): every change is validated before
		// any is applied; one undo entry covers the whole batch.
		// A stale or invalid member rejects the batch whole, so
		// a copy/paste can never half-land.
		public static MutationOutcome ApplyBatchValidated(
			AiChangeRequest[] requests, int sender)
		{
			if (requests == null || requests.Length == 0 ||
				requests.Length > 64)
				return Outcome(MutationResult.Invalid);
			for (int i = 0; i < requests.Length; i++)
			{
				AiChangeRequest r = requests[i];
				if (!Enum.IsDefined(typeof(AiRuleKind), r.Kind) ||
					!Enum.IsDefined(typeof(AiScope), r.Scope) ||
					!SettingInRange(r.Kind, r.Setting) ||
					!AiSettingsSystem.TryIdentity(r.Type, out _, out _))
					return Outcome(MutationResult.Invalid);
				if (r.ExpectedRevision != AiPolicy.Revision)
					return Outcome(MutationResult.StaleRevision);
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
					return Outcome(MutationResult.Invalid);
				}
			}
			UndoBySender[sender] = new UndoEntry
			{
				Changes = requests,
				PreviousSettings = previous,
				RevisionAfter = AiPolicy.Revision
			};
			return AppliedOutcome(requests);
		}

		public static MutationOutcome ApplyBatch(
			AiChangeRequest[] requests, int sender)
		{
			if (!CanEdit(sender))
				return DeniedOutcome();
			return ApplyBatchValidated(requests, sender);
		}

		public static MutationOutcome Undo(int sender)
		{
			if (!CanEdit(sender))
				return DeniedOutcome();
			return UndoValidated(sender);
		}

		public static MutationOutcome UndoValidated(int sender)
		{
			if (!UndoBySender.TryGetValue(sender, out UndoEntry entry))
				return Outcome(MutationResult.Invalid);
			// Undo only reverts the editor's own last accepted
			// change, and only while it is still the current
			// state: any later accepted change makes it stale.
			if (entry.RevisionAfter != AiPolicy.Revision)
				return Outcome(MutationResult.StaleRevision);
			for (int i = entry.Changes.Length - 1; i >= 0; i--)
			{
				AiChangeRequest change = entry.Changes[i];
				if (!ApplySetting(change.Type, change.Kind, change.Scope,
						entry.PreviousSettings[i]))
					return Outcome(MutationResult.Invalid);
			}
			UndoBySender.Remove(sender);
			// Actual restored values, read back from the tables
			// exactly like an Apply outcome: the #97 requirement
			// that observers mirror an undo like any other change.
			return AppliedOutcome(entry.Changes);
		}

		public static MutationOutcome Reset(AiChangeRequest request, int sender)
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
				default:
					return false;
			}
		}
	}

	// Packet surface for #77. One packet id (0xD4), sub-ops:
	//   1 Apply, 2 Undo, 3 Reset (client -> server)
	//   4 SnapshotRequest (client -> server, on world entry)
	//  10 Ack (server -> editor): the one committed-change
	//     result from AiMutation (result, authority revision,
	//     actual committed values) - the editor displays it
	//     instead of assuming success (#97)
	//  11 Delta (server -> all): accepted changes, actual
	//     committed values after the write, same outcome
	//     shape as the ack so observers mirror Apply, Reset
	//     and Undo identically
	//  12 Snapshot (server -> requester): all world+session rules
	// Packets are sent only on an explicit Apply/Undo/Reset
	// action or on join: never on hover, search, preview or tick.
	public class AiMutationSystem : ModSystem
	{
		public const byte SyncPacketId = 0xD4; // D0 player, D1 director, D2 hollow, D3 preset

		// Editor feedback: fired on the client (and in
		// single-player) with every authoritative outcome,
		// accepted or not. The catalog panel subscribes to
		// show accepted / denied / stale instead of guessing.
		public static event Action<MutationOutcome> OnOutcomeReceived;

		// Last authoritative edit revision seen from the
		// server, kept apart from AiPolicy.Revision: the local
		// revision also bumps when a delta or snapshot is
		// mirrored into the local tables, so it is cache
		// invalidation, not the server's edit counter (#97).
		// New edits carry this as ExpectedRevision.
		public static int ServerRevision { get; private set; }

		public static int ExpectedRevisionForNextEdit()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				return ServerRevision;
			return AiPolicy.Revision;
		}

		private const byte OpApply = 1;
		private const byte OpUndo = 2;
		private const byte OpReset = 3;
		private const byte OpSnapshotRequest = 4;
		private const byte OpAck = 10;
		private const byte OpDelta = 11;
		private const byte OpSnapshot = 12;

		private const int MaxSnapshotRules = AiSettingsSystem.MaxTypeRules * 3;

		public override void OnWorldLoad()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				ServerRevision = 0;
				RequestSnapshot();
			}
		}

		public override void OnWorldUnload()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
				ServerRevision = 0;
			else
				AiMutation.ClearAllUndo();
		}

		// ---- client entry points (called by UI on Apply) ----

		public static void SendApply(AiChangeRequest request)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationOutcome outcome = AiMutation.Apply(request, Main.myPlayer);
				OnOutcomeReceived?.Invoke(outcome);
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

		public static void SendUndo()
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				MutationOutcome outcome = AiMutation.Undo(Main.myPlayer);
				OnOutcomeReceived?.Invoke(outcome);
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
					MutationOutcome outcome = op == OpReset
						? AiMutation.Reset(request, whoAmI)
						: AiMutation.Apply(request, whoAmI);
					SendAck(whoAmI, outcome);
					if (outcome.Result == MutationResult.Applied)
						BroadcastChanges(outcome);
					break;
				case OpUndo:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					MutationOutcome undoOutcome = AiMutation.Undo(whoAmI);
					SendAck(whoAmI, undoOutcome);
					// Observers must mirror an undo like any other
					// committed change (#97): same actual-values
					// broadcast as Apply/Reset.
					if (undoOutcome.Result == MutationResult.Applied)
						BroadcastChanges(undoOutcome);
					break;
				case OpSnapshotRequest:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					SendSnapshot(whoAmI);
					break;
				case OpAck:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position < 6)
						return;
					MutationOutcome ack = ReadOutcome(reader);
					ServerRevision = ack.Revision;
					foreach (CommittedChange change in ack.Changes)
						ApplyDelta(change.Type, change.Kind, change.Scope,
							change.Setting);
					OnOutcomeReceived?.Invoke(ack);
					break;
				case OpDelta:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position < 6)
						return;
					MutationOutcome delta = ReadOutcome(reader);
					ServerRevision = delta.Revision;
					foreach (CommittedChange change in delta.Changes)
						ApplyDelta(change.Type, change.Kind, change.Scope,
							change.Setting);
					break;
				case OpSnapshot:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					ReadSnapshot(reader);
					break;
			}
		}

		private static void SendAck(int toWho, MutationOutcome outcome)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpAck);
			WriteOutcome(packet, outcome);
			packet.Send(toWho);
		}

		// Observers get the same actual-values outcome as the
		// editor's ack (#97): Apply carries the applied change,
		// Reset carries Inherit (its normalized value, never
		// the requested setting), Undo carries the restored
		// values. One code path, one packet per change.
		private static void BroadcastChanges(MutationOutcome outcome)
		{
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpDelta);
			WriteOutcome(packet, outcome);
			packet.Send();
		}

		private static void WriteOutcome(ModPacket packet, MutationOutcome outcome)
		{
			packet.Write((byte)outcome.Result);
			packet.Write(outcome.Revision);
			CommittedChange[] changes = outcome.Changes ??
				Array.Empty<CommittedChange>();
			packet.Write((byte)Math.Min(changes.Length, 64));
			for (int i = 0; i < changes.Length && i < 64; i++)
			{
				packet.Write(changes[i].Type);
				packet.Write((byte)changes[i].Kind);
				packet.Write((byte)changes[i].Scope);
				packet.Write((byte)changes[i].Setting);
			}
		}

		private static MutationOutcome ReadOutcome(BinaryReader reader)
		{
			var outcome = new MutationOutcome
			{
				Changes = Array.Empty<CommittedChange>()
			};
			if (reader.BaseStream.Length - reader.BaseStream.Position < 6)
				return outcome;
			outcome.Result = (MutationResult)reader.ReadByte();
			outcome.Revision = reader.ReadInt32();
			int count = reader.ReadByte();
			if (count > 64)
				count = 64;
			var changes = new CommittedChange[count];
			int read = 0;
			for (int i = 0; i < count; i++)
			{
				if (reader.BaseStream.Length - reader.BaseStream.Position < 7)
					break;
				changes[i] = new CommittedChange
				{
					Type = reader.ReadInt32(),
					Kind = (AiRuleKind)reader.ReadByte(),
					Scope = (AiScope)reader.ReadByte(),
					Setting = reader.ReadByte()
				};
				read++;
			}
			if (read != count)
			{
				var trimmed = new CommittedChange[read];
				Array.Copy(changes, trimmed, read);
				changes = trimmed;
			}
			outcome.Changes = changes;
			return outcome;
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
			// The trailing int32 is the server's edit revision,
			// which the old reader never consumed: track it apart
			// from the local cache revision it also bumped (#97).
			if (reader.BaseStream.Length - reader.BaseStream.Position >= 4)
				ServerRevision = reader.ReadInt32();
		}
	}
}
