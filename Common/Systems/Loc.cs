using Terraria.Localization;

namespace Hysteria.Common.Systems
{
	// Player-facing text lives in Localization/*.hjson under
	// Mods.Hysteria.Messages. Callers pass a short key, never a
	// sentence. Note: server-side announces render in the server's
	// language before sending; per-client rendering would need
	// NetworkText.FromKey through Announcer, a later pass.
	internal static class Loc
	{
		public static string T(string key, params object[] args) =>
			Language.GetTextValue("Mods.Hysteria.Messages." + key, args);
	}
}
