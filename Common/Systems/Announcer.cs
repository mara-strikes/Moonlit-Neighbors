using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Ledger;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Chat;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Systems
{
	// One announce path for every system. Silent means silent in
	// singleplayer AND multiplayer: chattiness syncs per player
	// (MoonlitNeighborsPlayer), and the server sends chat only to players
	// who did not opt out, instead of broadcasting to everyone.
	// Chatty is a real tier (#49), not Vanilla with a different
	// label: flavour lines (dawn aftermath, leader intros,
	// repeat scout callouts) are chattyOnly and reach Chatty
	// players only. Teaching, warning, and outcome lines are
	// not chattyOnly and reach Vanilla and Chatty alike.
	public static class Announcer
	{
		// Localized announce (#67): server sends NetworkText.FromKey,
		// each client renders in its own language. Rendered string
		// is only for the server log and singleplayer.
		public static void Announce(LocMsg msg, Color color,
			bool chattyOnly = false) =>
			Send(msg.Net, msg.Rendered, color, chattyOnly);

		// Literal announce for non-localized lines only. A raw
		// localization key passed here is resolved, never shown.
		public static void Announce(string line, Color color,
			bool chattyOnly = false)
		{
			const string prefix = "Mods.MoonlitNeighbors.Messages.";
			if (line != null && line.StartsWith(prefix))
			{
				Announce(Loc.M(line.Substring(prefix.Length)), color, chattyOnly);
				return;
			}
			Send(NetworkText.FromLiteral(line ?? ""), line ?? "", color, chattyOnly);
		}

		private static void Send(NetworkText net, string line, Color color,
			bool chattyOnly)
		{
			ModContent.GetInstance<global::MoonlitNeighbors.MoonlitNeighbors>()
				.Logger.Info("[HYST-ANNOUNCE] " + line);
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				var client = ModContent.GetInstance<MoonlitNeighborsClientConfig>();
				Chattiness level = client?.ChattinessLevel
					?? Chattiness.Vanilla;
				if (Wants(level, chattyOnly))
					Main.NewText(line, color);
			}
			else if (Main.netMode == NetmodeID.Server)
			{
				for (int i = 0; i < Main.maxPlayers; i++)
				{
					Player player = Main.player[i];
					if (player == null || !player.active)
						continue;
					if (!Wants(player.GetModPlayer<MoonlitNeighborsPlayer>()
						.ChattinessLevel, chattyOnly))
						continue;
					ChatHelper.SendChatMessageToClient(net, color, i);
				}
			}
		}

		private static bool Wants(Chattiness level, bool chattyOnly) =>
			level == Chattiness.Chatty ||
			(level == Chattiness.Vanilla && !chattyOnly);
	}
}
