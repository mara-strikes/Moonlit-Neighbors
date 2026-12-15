using System.IO;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
using Terraria.ModLoader;

namespace MoonlitNeighbors
{
	public class MoonlitNeighbors : Mod
	{
		public override object Call(params object[] args) => ModCallApi.HandleCall(args);

		public override void HandlePacket(BinaryReader reader, int whoAmI)
		{
			if (reader == null)
				return;
			byte packetId = reader.ReadByte();
			switch (packetId)
			{
				case MoonlitNeighborsPlayer.SyncPacketId:
					MoonlitNeighborsPlayer.HandleSyncPacket(reader, whoAmI);
					break;
				case DirectorSystem.SyncPacketId:
					DirectorSystem.HandleSyncPacket(reader, whoAmI);
					break;
				case PresetSystem.SyncPacketId:
					PresetSystem.HandleSyncPacket(reader, whoAmI);
					break;
				case HollowHoursSystem.SyncPacketId:
					HollowHoursSystem.HandleSyncPacket(reader, whoAmI);
					break;
				case AiMutationSystem.SyncPacketId:
					AiMutationSystem.HandlePacket(reader, whoAmI);
					break;
				default:
					// Unknown id: a mismatched or foreign packet.
					// Log it instead of silently swallowing it, so
					// version skew between clients shows up in logs.
					Logger.Warn("Unknown packet id " + packetId
						+ " received from player " + whoAmI
						+ "; packet ignored.");
					break;
			}
		}
	}
}
