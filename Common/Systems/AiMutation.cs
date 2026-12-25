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
		// Batch cap (#80/#178): one atomic batch, one undo.
		public const int MaxBatchChanges = 64;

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
				requests.Length > MaxBatchChanges)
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
			// One revision for the whole batch on success, none
			// on rollback (#80): the per-change setters would
			// otherwise bump once per member.
			AiPolicy.BeginRevisionBatch();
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
					AiPolicy.EndRevisionBatch(false);
					return MutationResult.Invalid;
				}
			}
			AiPolicy.EndRevisionBatch(true);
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
			AiPolicy.BeginRevisionBatch();
			for (int i = entry.Changes.Length - 1; i >= 0; i--)
			{
				AiChangeRequest change = entry.Changes[i];
				if (!ApplySetting(change.Type, change.Kind, change.Scope,
						entry.PreviousSettings[i]))
				{
					AiPolicy.EndRevisionBatch(true);
					return MutationResult.Invalid;
				}
			}
			AiPolicy.EndRevisionBatch(true);
			UndoBySender.Remove(sender);
			return MutationResult.Applied;
		}

		public static MutationResult Reset(AiChangeRequest request, int sender)
		{
			request.Setting = 0; // Inherit in every rule enum
			return Apply(request, sender);
		}

		// Snapshot of one sender's undo entry without consuming
		// it, so the packet layer can broadcast the reverted
		// values to clients after a successful undo.
		public struct UndoEntrySnapshot
		{
			public AiChangeRequest[] Changes;
			public int[] PreviousSettings;
		}

		public static bool TryPeekUndo(int sender, out UndoEntrySnapshot snapshot)
		{
			snapshot = default;
			if (!UndoBySender.TryGetValue(sender, out UndoEntry entry))
				return false;
			snapshot.Changes = (AiChangeRequest[])entry.Changes.Clone();
			snapshot.PreviousSettings = (int[])entry.PreviousSettings.Clone();
			return true;
		}

		public static void ClearUndo(int sender) => UndoBySender.Remove(sender);

		public static void ClearAllUndo() => UndoBySender.Clear();

		public static bool SettingInRange(AiRuleKind kind, int setting) =>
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
					return AiSettingsSystem.SetSessionTypeRule(type,
						(HostileSetting)setting);
				case AiRuleKind.Town:
					if (scope == AiScope.World)
						return AiSettingsSystem.SetWorldTownTypeRule(type,
							(TownSetting)setting);
					return AiSettingsSystem.SetSessionTownTypeRule(type,
						(TownSetting)setting);
				case AiRuleKind.Critter:
					if (scope == AiScope.World)
						return AiSettingsSystem.SetWorldCritterTypeRule(type,
							(CritterSetting)setting);
					return AiSettingsSystem.SetSessionCritterTypeRule(type,
						(CritterSetting)setting);
				default:
					return false;
			}
		}
	}

	// Packet surface for #77/#98. One packet id (0xD4), sub-ops:
	//   1 Apply, 2 Undo, 3 Reset (client -> server)
	//   4 SnapshotRequest (client -> server, on world entry)
	//  10 Ack (server -> editor): result + authoritative
	//     revision + current setting at the requested scope
	//     (0xFF when there is no single current value, e.g.
	//     Undo), so a stale/denied editor learns the value
	//     actually in force, not just that it lost.
	//  11 Delta (server -> all): ONE packet per accepted
	//     action, however many changes it coalesced (Apply/
	//     Reset = 1, batch Undo = N): change count, quads,
	//     authoritative revision. A client applies a delta
	//     revision at most once and bumps its local revision
	//     once per packet, matching the server's one
	//     revision per accepted action.
	//  12 Snapshot (server -> requester): complete world+
	//     session replacement: six global defaults, rule
	//     count, (type,kind,scope,setting) quads, numeric
	//     count, (type,scope,field-mask,floats) entries,
	//     revision.
	//     The reader validates the whole packet into temp
	//     storage and swaps once, or applies nothing.
	// Packets are sent only on an explicit Apply/Undo/Reset
	// action or on join: never on hover, search, preview or tick.
	public class AiMutationSystem : ModSystem
	{
		public const byte SyncPacketId = 0xD4; // D0 player, D1 director, D2 hollow, D3 preset

		private const byte OpApply = 1;
		private const byte OpUndo = 2;
		private const byte OpReset = 3;
		private const byte OpSnapshotRequest = 4;
		private const byte OpAck = 10;
		private const byte OpDelta = 11;
		private const byte OpSnapshot = 12;

		private const int MaxSnapshotRules = AiSettingsSystem.MaxSnapshotRules;

		// Revision of the last snapshot applied locally (#98).
		// The packet's revision is authoritative: a reader
		// never moves local state to an older revision, and
		// never bumps its own revision to a value it was not
		// sent. Observed by the rig fixtures directly.
		public static int SnapshotRevision { get; private set; }

		// Last host acknowledgement (#79): every Apply/Undo/
		// Reset ack bumps AckSerial so the panel can replace
		// "sent" with the host's actual verdict, including a
		// denied guest or a stale edit. Client-local only;
		// nothing here is sent per frame or on hover.
		public static int AckSerial { get; private set; }
		public static MutationResult LastAckResult { get; private set; }
		public static int LastAckRevision { get; private set; }
		// Current setting the host reported with the last ack
		// (#77), or -1 when the ack carried none (Undo, or a
		// request too malformed to name a current value).
		public static int LastAckCurrentSetting { get; private set; } = -1;

		// Highest authoritative (server) revision this client
		// has been told about, via snapshot, delta or ack.
		// This - not the local AiPolicy.Revision compile
		// counter, which bumps for purely local reasons and
		// starts wherever this process started - is what a
		// remote editor must send as ExpectedRevision, or
		// every remote edit is stale by construction.
		public static int AuthoritativeRevision { get; private set; }

		// Highest delta/snapshot revision already applied
		// locally: a delta at or below it is a duplicate or
		// already included in a snapshot, and applying it
		// again would double-count one accepted action.
		// Acks deliberately do not advance this: the host
		// acks the editor before broadcasting the delta, so
		// the editor's own delta must still land.
		public static int DeltaRevision { get; private set; }

		private const int MaxDeltaChanges = 64;

		// Snapshot-request throttle (#77): a snapshot is the
		// one large packet here (up to MaxSnapshotRules rule
		// quads plus numeric entries, tens of KB) and the
		// request that draws it is two bytes, so an
		// unthrottled OpSnapshotRequest is an amplification
		// vector a tampered client can fire every tick. A
		// legitimate client asks once, on world entry (plus
		// the bounded retry below), so one served snapshot
		// per sender per interval costs it nothing.
		public const int SnapshotRequestMinIntervalTicks = 120;
		private static readonly int[] LastSnapshotTick =
			CreateSnapshotTicks();

		private static int[] CreateSnapshotTicks()
		{
			var ticks = new int[Main.maxPlayers];
			for (int i = 0; i < ticks.Length; i++)
				ticks[i] = -SnapshotRequestMinIntervalTicks;
			return ticks;
		}

		// Client snapshot retry (#77): if the join request
		// was throttled (fast reconnect, slot reuse) or its
		// snapshot was dropped, re-ask a bounded number of
		// times instead of running on cleared layers until
		// the next delta. Spaced well past the server
		// interval; never per tick, never unbounded.
		private const int SnapshotRetryIntervalTicks = 180;
		private const int MaxSnapshotRetries = 2;
		private static bool snapshotAppliedThisLoad;
		private static int snapshotRetryTick = -1;
		private static int snapshotRetries;

		// What the UI sends as ExpectedRevision: the host's
		// revision when remote, the local one when this
		// process is the authority (single-player / host).
		public static int ExpectedRevisionForUi =>
			Main.netMode == NetmodeID.MultiplayerClient
				? AuthoritativeRevision
				: AiPolicy.Revision;

		// This process is the editing authority (#97):
		// single-player, or the host of a host-and-play
		// (listen) server. The host's own panel edits apply
		// locally as sender 0 - the identity CanEdit checks
		// - and broadcast to observers; they are never sent
		// as packets to itself. A dedicated server has no
		// local player and is never a local authority, and
		// a remote client never self-authorizes.
		public static bool LocalAuthority =>
			Main.netMode == NetmodeID.SinglePlayer ||
			(Main.netMode == NetmodeID.Server && !Main.dedServ);

		private static int LocalSender =>
			Main.netMode == NetmodeID.SinglePlayer
				? Main.myPlayer : 0;

		// One committed-change verdict, recorded the same
		// way whether it arrived as a host OpAck or was
		// produced locally (#97): the panel consumes
		// AckSerial/LastAck* identically in single-player,
		// host-and-play and as a remote guest.
		private static void RecordAck(MutationResult result,
			int revision, int currentSetting)
		{
			LastAckResult = result;
			LastAckRevision = revision;
			LastAckCurrentSetting = currentSetting;
			if (revision > AuthoritativeRevision)
				AuthoritativeRevision = revision;
			AckSerial++;
		}

		public static bool TryApplySnapshotForTest(AiSnapshotData snapshot,
			int revision)
		{
			return ApplySnapshot(snapshot, revision);
		}

		// Delta seam for the rig fixtures, same reason as the
		// snapshot seam: the packet handler is client-gated
		// and the rig is a dedicated server.
		public static bool TryApplyDeltaForTest(
			AiChangeRequest[] changes, int revision)
		{
			return ApplyDeltaBatch(changes, revision);
		}

		public override void OnWorldLoad()
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				snapshotAppliedThisLoad = false;
				snapshotRetries = 0;
				snapshotRetryTick = (int)Main.GameUpdateCount
					+ SnapshotRetryIntervalTicks;
				RequestSnapshot();
			}
		}

		public override void PostUpdateWorld()
		{
			if (Main.netMode != NetmodeID.MultiplayerClient
				|| snapshotAppliedThisLoad
				|| snapshotRetryTick < 0)
				return;
			int now = (int)Main.GameUpdateCount;
			if (now - snapshotRetryTick < 0)
				return;
			if (snapshotRetries >= MaxSnapshotRetries)
			{
				snapshotRetryTick = -1;
				return;
			}
			snapshotRetries++;
			snapshotRetryTick = now + SnapshotRetryIntervalTicks;
			RequestSnapshot();
		}

		public override void ClearWorld()
		{
			SnapshotRevision = 0;
			AuthoritativeRevision = 0;
			DeltaRevision = 0;
			LastAckCurrentSetting = -1;
			snapshotAppliedThisLoad = false;
			snapshotRetryTick = -1;
			snapshotRetries = 0;
			ResetSnapshotThrottle();
		}

		public override void OnWorldUnload()
		{
			// The authoritative revision belongs to one server's
			// lifetime: the next world visit may legitimately start
			// below it. Reset unconditionally (and in ClearWorld
			// above) rather than trusting netMode at unload time.
			SnapshotRevision = 0;
			AuthoritativeRevision = 0;
			DeltaRevision = 0;
			LastAckCurrentSetting = -1;
			snapshotAppliedThisLoad = false;
			snapshotRetryTick = -1;
			snapshotRetries = 0;
			ResetSnapshotThrottle();
			if (Main.netMode != NetmodeID.MultiplayerClient)
				AiMutation.ClearAllUndo();
		}

		// ---- client entry points (called by UI on Apply) ----

		// Returns the local verdict when this process is
		// the authority (already recorded as the last ack),
		// or null when the request was sent to the host and
		// its OpAck is still to come.
		public static MutationResult? SendApply(AiChangeRequest request)
		{
			if (LocalAuthority)
			{
				MutationResult local = AiMutation.Apply(request,
					LocalSender);
				RecordAck(local, AiPolicy.Revision,
					CurrentSettingOrNone(request));
				if (local == MutationResult.Applied &&
					Main.netMode == NetmodeID.Server)
					BroadcastDelta(new[] { request });
				return local;
			}
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return MutationResult.Denied;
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
			return null;
		}

		public static MutationResult? SendUndo()
		{
			if (LocalAuthority)
			{
				AiMutation.UndoEntrySnapshot snapshot;
				bool hadUndo = AiMutation.TryPeekUndo(LocalSender,
					out snapshot);
				MutationResult local = AiMutation.Undo(LocalSender);
				RecordAck(local, AiPolicy.Revision, -1);
				if (local == MutationResult.Applied && hadUndo &&
					Main.netMode == NetmodeID.Server)
				{
					var reverted =
						new AiChangeRequest[snapshot.Changes.Length];
					for (int i = 0; i < snapshot.Changes.Length; i++)
					{
						reverted[i] = snapshot.Changes[i];
						reverted[i].Setting =
							snapshot.PreviousSettings[i];
					}
					BroadcastDelta(reverted);
				}
				return local;
			}
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return MutationResult.Denied;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpUndo);
			packet.Send();
			return null;
		}

		// Reset is its own op, not an Apply that happens to
		// carry Inherit: the host forces the setting, so a
		// reset can never be turned into an arbitrary edit
		// by a tampered setting byte.
		public static MutationResult? SendReset(AiChangeRequest request)
		{
			if (LocalAuthority)
			{
				MutationResult local = AiMutation.Reset(request,
					LocalSender);
				RecordAck(local, AiPolicy.Revision,
					CurrentSettingOrNone(request));
				if (local == MutationResult.Applied &&
					Main.netMode == NetmodeID.Server)
				{
					request.Setting = 0; // normalized Inherit
					BroadcastDelta(new[] { request });
				}
				return local;
			}
			if (Main.netMode != NetmodeID.MultiplayerClient)
				return MutationResult.Denied;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpReset);
			packet.Write(request.Type);
			packet.Write((byte)request.Kind);
			packet.Write((byte)request.Scope);
			packet.Write((byte)0); // host forces Inherit
			packet.Write(request.ExpectedRevision);
			packet.Send();
			return null;
		}

		// Host batch paste (#97): the batch already applied
		// locally through AiMutation.ApplyBatch; observers
		// still need the one coalesced delta, exactly as
		// for a remote editor's accepted action. No-op in
		// single-player (nobody to notify).
		public static void BroadcastAppliedBatch(
			AiChangeRequest[] changes)
		{
			if (Main.netMode == NetmodeID.Server && !Main.dedServ &&
				changes != null && changes.Length > 0)
				BroadcastDelta(changes);
		}

		private static void RequestSnapshot()
		{
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpSnapshotRequest);
			packet.Send();
		}

		// One served snapshot per sender per interval (#77).
		// The stamp lands before SendSnapshot runs, so an
		// over-cap state that sends nothing cannot be probed
		// at tick rate either. Out-of-range senders (a forged
		// whoAmI) never consume or draw a snapshot.
		private static bool TryConsumeSnapshotRequest(int sender,
			int now)
		{
			if (sender < 0 || sender >= LastSnapshotTick.Length)
				return false;
			if (now - LastSnapshotTick[sender]
				< SnapshotRequestMinIntervalTicks)
				return false;
			LastSnapshotTick[sender] = now;
			return true;
		}

		private static void ResetSnapshotThrottle()
		{
			for (int i = 0; i < LastSnapshotTick.Length; i++)
				LastSnapshotTick[i] =
					-SnapshotRequestMinIntervalTicks;
		}

		// Throttle seams for the rig fixtures, same reason as
		// the delta seam: the packet handler would send a real
		// snapshot to a player slot the rig does not have.
		public static bool TryConsumeSnapshotRequestForTest(
			int sender, int now)
		{
			return TryConsumeSnapshotRequest(sender, now);
		}

		public static void ResetSnapshotThrottleForTest() =>
			ResetSnapshotThrottle();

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
					// Exact length (type+kind+scope+setting+
					// expected revision = 11): a truncated or
					// oversize packet is malformed, not a
					// request with trailing opinions.
					if (reader.BaseStream.Length - reader.BaseStream.Position != 11)
						return;
					var request = new AiChangeRequest
					{
						Type = reader.ReadInt32(),
						Kind = (AiRuleKind)reader.ReadByte(),
						Scope = (AiScope)reader.ReadByte(),
						Setting = reader.ReadByte(),
						ExpectedRevision = reader.ReadInt32()
					};
					int requestedSetting = request.Setting;
					MutationResult result = op == OpReset
						? AiMutation.Reset(request, whoAmI)
						: AiMutation.Apply(request, whoAmI);
					// The ack always carries the value now in
					// force at that scope (#77): applied, the
					// new value; stale/denied/invalid, the
					// current one the editor must review.
					SendAck(whoAmI, result, CurrentSettingOrNone(request));
					if (result == MutationResult.Applied)
					{
						// Reset lands as Inherit (0), not as the
						// setting byte the client sent: clients
						// rebuild their layer from this delta.
						request.Setting = op == OpReset ? 0 : requestedSetting;
						BroadcastDelta(new[] { request });
					}
					break;
				case OpUndo:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position != 0)
						return;
					AiMutation.UndoEntrySnapshot snapshot;
					bool hadUndo = AiMutation.TryPeekUndo(whoAmI, out snapshot);
					MutationResult undoResult = AiMutation.Undo(whoAmI);
					SendAck(whoAmI, undoResult);
					if (undoResult == MutationResult.Applied && hadUndo)
					{
						// One coalesced delta for the whole
						// undo, matching the one server
						// revision it published.
						var reverted = new AiChangeRequest[snapshot.Changes.Length];
						for (int i = 0; i < snapshot.Changes.Length; i++)
						{
							reverted[i] = snapshot.Changes[i];
							reverted[i].Setting = snapshot.PreviousSettings[i];
						}
						BroadcastDelta(reverted);
					}
					break;
				case OpSnapshotRequest:
					if (Main.netMode == NetmodeID.MultiplayerClient)
						return;
					if (reader.BaseStream.Length - reader.BaseStream.Position != 0)
						return;
					// Throttled repeats drop silently: an
					// ack would be one more packet to spam
					// with, and a legitimate client whose
					// join request landed inside the window
					// re-asks on its bounded retry.
					if (!TryConsumeSnapshotRequest(whoAmI,
							(int)Main.GameUpdateCount))
						return;
					SendSnapshot(whoAmI);
					break;
				case OpAck:
					// Acks flow host -> editor only (#97): a
					// client-forged ack must not plant a fake
					// verdict (or revision) on the host or in
					// single-player, where verdicts are
					// recorded locally instead.
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					ReadAck(reader);
					break;
				case OpDelta:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					ReadDelta(reader);
					break;
				case OpSnapshot:
					if (Main.netMode != NetmodeID.MultiplayerClient)
						return;
					ReadSnapshot(reader);
					break;
			}
		}

		// Editor feedback for the panel (#79/#97): keep the
		// verdict, authoritative revision and current value
		// for the UI to consume on its next update. An
		// undefined result byte, a negative revision, an
		// out-of-range current setting or a wrong length is
		// malformed: ignore it whole rather than acking
		// fiction. Setting bytes are 0..4 across every rule
		// kind, or 0xFF for "no single current value".
		private static void ReadAck(BinaryReader reader)
		{
			if (reader.BaseStream.Length - reader.BaseStream.Position != 6)
				return;
			byte ackByte = reader.ReadByte();
			if (!Enum.IsDefined(typeof(MutationResult), (int)ackByte))
				return;
			int revision = reader.ReadInt32();
			byte currentByte = reader.ReadByte();
			if (revision < 0 ||
				(currentByte != 0xFF && currentByte > 4))
				return;
			RecordAck((MutationResult)ackByte, revision,
				currentByte == 0xFF ? -1 : currentByte);
		}

		// Ack-reader seam for the rig fixtures, same reason
		// as the delta seam: HandlePacket now gates OpAck to
		// multiplayer clients and the rig is a dedicated
		// server, but the reader itself still needs proof.
		public static void TryReadAckForTest(BinaryReader reader)
		{
			ReadAck(reader);
		}

		// Current value for an ack, or -1 when the request
		// does not name a readable rule (bad kind/scope or
		// unknown identity): the ack then says "none" rather
		// than inventing a value.
		private static int CurrentSettingOrNone(AiChangeRequest request)
		{
			if (!Enum.IsDefined(typeof(AiRuleKind), request.Kind) ||
				!Enum.IsDefined(typeof(AiScope), request.Scope) ||
				!AiSettingsSystem.TryIdentity(request.Type, out _, out _))
				return -1;
			return AiMutation.CurrentSetting(request.Type,
				request.Kind, request.Scope);
		}

		private static void SendAck(int toWho, MutationResult result,
			int currentSetting = -1)
		{
			if (Main.netMode == NetmodeID.SinglePlayer)
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpAck);
			packet.Write((byte)result);
			packet.Write(AiPolicy.Revision);
			packet.Write(currentSetting < 0 ? (byte)0xFF
				: (byte)currentSetting);
			packet.Send(toWho);
		}

		// One packet per accepted action (#77): every change
		// the action coalesced, then the authoritative
		// revision it published.
		private static void BroadcastDelta(AiChangeRequest[] changes)
		{
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpDelta);
			packet.Write((byte)changes.Length);
			for (int i = 0; i < changes.Length; i++)
			{
				packet.Write(changes[i].Type);
				packet.Write((byte)changes[i].Kind);
				packet.Write((byte)changes[i].Scope);
				packet.Write((byte)changes[i].Setting);
			}
			packet.Write(AiPolicy.Revision);
			packet.Send();
		}

		private static void ReadDelta(BinaryReader reader)
		{
			long remaining = reader.BaseStream.Length -
				reader.BaseStream.Position;
			if (remaining < 1)
				return;
			int count = reader.ReadByte();
			// Exact length for the declared count: truncated
			// and oversize deltas apply nothing.
			if (count < 1 || count > MaxDeltaChanges ||
				remaining != 1 + count * 7 + 4)
				return;
			var changes = new AiChangeRequest[count];
			for (int i = 0; i < count; i++)
			{
				changes[i] = new AiChangeRequest
				{
					Type = reader.ReadInt32(),
					Kind = (AiRuleKind)reader.ReadByte(),
					Scope = (AiScope)reader.ReadByte(),
					Setting = reader.ReadByte()
				};
			}
			int revision = reader.ReadInt32();
			ApplyDeltaBatch(changes, revision);
		}

		// Mirror one accepted server action into the local
		// layers. The whole batch is validated before any of
		// it lands, a revision already applied (duplicate, or
		// included in a snapshot) lands zero times, and the
		// local revision bumps exactly once per packet -
		// however many changes it carried.
		private static bool ApplyDeltaBatch(AiChangeRequest[] changes,
			int revision)
		{
			if (changes == null || changes.Length < 1 ||
				changes.Length > MaxDeltaChanges)
				return false;
			if (revision <= DeltaRevision)
				return false;
			for (int i = 0; i < changes.Length; i++)
			{
				AiChangeRequest c = changes[i];
				if (!Enum.IsDefined(typeof(AiRuleKind), c.Kind) ||
					!Enum.IsDefined(typeof(AiScope), c.Scope) ||
					!AiMutation.SettingInRange(c.Kind, c.Setting) ||
					!AiSettingsSystem.TryIdentity(c.Type, out _, out _))
					return false;
			}
			var previous = new int[changes.Length];
			AiPolicy.BeginRevisionBatch();
			for (int i = 0; i < changes.Length; i++)
			{
				previous[i] = AiMutation.CurrentSetting(changes[i].Type,
					changes[i].Kind, changes[i].Scope);
				if (!ApplyDelta(changes[i].Type, changes[i].Kind,
						changes[i].Scope, changes[i].Setting))
				{
					for (int j = 0; j < i; j++)
						ApplyDelta(changes[j].Type, changes[j].Kind,
							changes[j].Scope, previous[j]);
					AiPolicy.EndRevisionBatch(false);
					return false;
				}
			}
			AiPolicy.EndRevisionBatch(true);
			DeltaRevision = revision;
			if (revision > AuthoritativeRevision)
				AuthoritativeRevision = revision;
			return true;
		}

		private static bool ApplyDelta(int type, AiRuleKind kind,
			AiScope scope, int setting)
		{
			// Ranges and identity were rechecked by the batch
			// validator; the setters recheck identity again.
			switch (kind)
			{
				case AiRuleKind.Hostile:
					return scope == AiScope.World
						? AiSettingsSystem.SetWorldTypeRule(type, (HostileSetting)setting)
						: AiSettingsSystem.SetSessionTypeRule(type, (HostileSetting)setting);
				case AiRuleKind.Town:
					return scope == AiScope.World
						? AiSettingsSystem.SetWorldTownTypeRule(type, (TownSetting)setting)
						: AiSettingsSystem.SetSessionTownTypeRule(type, (TownSetting)setting);
				case AiRuleKind.Critter:
					return scope == AiScope.World
						? AiSettingsSystem.SetWorldCritterTypeRule(type, (CritterSetting)setting)
						: AiSettingsSystem.SetSessionCritterTypeRule(type, (CritterSetting)setting);
				default:
					return false;
			}
		}

		private static void SendSnapshot(int toWho)
		{
			// Complete or nothing (#98): an over-cap stored
			// state sends no packet at all rather than a
			// silently truncated one. Zero rules is a valid
			// complete snapshot (empty replacement).
			if (!AiSettingsSystem.TryCollectSnapshot(out AiSnapshotData snapshot))
				return;
			ModPacket packet = ModContent.GetInstance<MoonlitNeighbors>()
				.GetPacket();
			packet.Write(SyncPacketId);
			packet.Write(OpSnapshot);
			packet.Write((byte)snapshot.WorldHostileAll);
			packet.Write((byte)snapshot.WorldTownAll);
			packet.Write((byte)snapshot.WorldCritterAll);
			packet.Write((byte)snapshot.SessionHostileAll);
			packet.Write((byte)snapshot.SessionTownAll);
			packet.Write((byte)snapshot.SessionCritterAll);
			packet.Write((short)snapshot.Rules.Count);
			for (int i = 0; i < snapshot.Rules.Count; i++)
			{
				AiChangeRequest r = snapshot.Rules[i];
				packet.Write(r.Type);
				packet.Write((byte)r.Kind);
				packet.Write((byte)r.Scope);
				packet.Write((byte)r.Setting);
			}
			packet.Write((short)snapshot.NumericRules.Count);
			for (int i = 0; i < snapshot.NumericRules.Count; i++)
			{
				AiSnapshotNumericRule r = snapshot.NumericRules[i];
				byte mask = 0;
				for (int f = 0; f <= (int)NumericAiField.PursuitTicks; f++)
					if (r.Values.For((NumericAiField)f).IsSet)
						mask |= (byte)(1 << f);
				packet.Write(r.Type);
				packet.Write((byte)r.Scope);
				packet.Write(mask);
				for (int f = 0; f <= (int)NumericAiField.PursuitTicks; f++)
				{
					NumericAiValue v = r.Values.For((NumericAiField)f);
					if (v.IsSet)
						packet.Write(v.Value);
				}
			}
			packet.Write(AiPolicy.Revision);
			packet.Send(toWho);
		}

		// Consume the authoritative revision (#98): reject a
		// snapshot older than the last one applied, validate
		// the whole packet into temp storage, then swap once.
		// Truncated or malformed input applies nothing.
		private static bool ApplySnapshot(AiSnapshotData snapshot, int revision)
		{
			if (revision < SnapshotRevision)
				return false;
			if (!AiSettingsSystem.TryReplaceSnapshot(snapshot))
				return false;
			SnapshotRevision = revision;
			// A snapshot at revision 0 is still a snapshot:
			// the join retry disarms on this flag, not on the
			// revision value.
			snapshotAppliedThisLoad = true;
			// The snapshot already includes every delta up to
			// its revision: none of them may land again.
			if (revision > DeltaRevision)
				DeltaRevision = revision;
			if (revision > AuthoritativeRevision)
				AuthoritativeRevision = revision;
			return true;
		}

		private static void ReadSnapshot(BinaryReader reader)
		{
			long remaining = reader.BaseStream.Length -
				reader.BaseStream.Position;
			if (remaining < 12)
				return; // six defaults + count + revision minimum
			var snapshot = new AiSnapshotData
			{
				WorldHostileAll = (HostileSetting)reader.ReadByte(),
				WorldTownAll = (TownSetting)reader.ReadByte(),
				WorldCritterAll = (CritterSetting)reader.ReadByte(),
				SessionHostileAll = (HostileSetting)reader.ReadByte(),
				SessionTownAll = (TownSetting)reader.ReadByte(),
				SessionCritterAll = (CritterSetting)reader.ReadByte()
			};
			int count = reader.ReadInt16();
			if (count < 0 || count > MaxSnapshotRules)
				return;
			if (reader.BaseStream.Length - reader.BaseStream.Position <
				(int)count * 7 + 4)
				return;
			for (int i = 0; i < count; i++)
			{
				snapshot.Rules.Add(new AiChangeRequest
				{
					Type = reader.ReadInt32(),
					Kind = (AiRuleKind)reader.ReadByte(),
					Scope = (AiScope)reader.ReadByte(),
					Setting = reader.ReadByte()
				});
			}
			if (reader.BaseStream.Length - reader.BaseStream.Position < 6)
				return; // numeric count + revision minimum
			int numericCount = reader.ReadInt16();
			if (numericCount < 0 ||
				numericCount > AiSettingsSystem.MaxSnapshotNumericRules)
				return;
			for (int i = 0; i < numericCount; i++)
			{
				if (reader.BaseStream.Length -
					reader.BaseStream.Position < 6)
					return;
				int type = reader.ReadInt32();
				var scope = (AiScope)reader.ReadByte();
				byte mask = reader.ReadByte();
				// Exactly the four known fields, at least one set:
				// anything else is malformed, not a partial rule.
				if (mask == 0 || (mask & ~0x0F) != 0)
					return;
				int fields = 0;
				for (int f = 0; f <= (int)NumericAiField.PursuitTicks; f++)
					if ((mask & (1 << f)) != 0)
						fields++;
				if (reader.BaseStream.Length -
					reader.BaseStream.Position < fields * 4)
					return;
				var values = default(NumericAiValues);
				for (int f = 0; f <= (int)NumericAiField.PursuitTicks; f++)
					if ((mask & (1 << f)) != 0)
						values.Set((NumericAiField)f, new NumericAiValue
						{
							IsSet = true,
							Value = reader.ReadSingle()
						});
				snapshot.NumericRules.Add(new AiSnapshotNumericRule
				{
					Type = type, Scope = scope, Values = values
				});
			}
			if (reader.BaseStream.Length - reader.BaseStream.Position != 4)
				return; // revision only; trailing bytes are malformed
			int revision = reader.ReadInt32();
			ApplySnapshot(snapshot, revision);
		}
	}
}
