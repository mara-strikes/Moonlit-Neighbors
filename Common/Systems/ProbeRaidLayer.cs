using MoonlitNeighbors.Common.Config;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.Systems
{
	// The probe/raid reward-and-narration layer as one switch
	// (server config: ProbeRaidRewardsNarrationEnabled, default
	// on). On = current behaviour. Off = the layer is absent:
	// no coin payouts for raids or scout intercepts and no
	// probe/raid chat lines, while probe and raid mechanics
	// themselves -- scheduling, spawning, combat, ledger
	// memory, counterplay -- run exactly as before. Nothing
	// that decides or drives a probe/raid reads this; only
	// payout and announce sites do.
	public static class ProbeRaidLayer
	{
		public static bool Enabled =>
			ModContent.GetInstance<MoonlitNeighborsServerConfig>()
				?.ProbeRaidRewardsNarrationEnabled ?? true;

		// Pure gates, fixture-provable without a live world:
		// the layer either passes a reward/line through whole
		// or removes it whole, never scales or quiets it.
		internal static int RewardCopper(bool layerEnabled, int copper) =>
			layerEnabled ? copper : 0;

		internal static bool ShouldAnnounce(bool layerEnabled) =>
			layerEnabled;
	}
}
