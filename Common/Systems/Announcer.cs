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
		public static void Announce(string line, Color color,
			bool chattyOnly = false)
		{
			// Defence in depth: never announce a raw localization key.
			const string prefix = "Mods.MoonlitNeighbors.Messages.";
			if (line != null && line.StartsWith(prefix))
				line = Loc.T(line.Substring(prefix.Length));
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
					ChatHelper.SendChatMessageToClient(
						NetworkText.FromLiteral(line), color, i);
				}
			}
		}

		private static bool Wants(Chattiness level, bool chattyOnly) =>
			level == Chattiness.Chatty ||
			(level == Chattiness.Vanilla && !chattyOnly);
	}
}
