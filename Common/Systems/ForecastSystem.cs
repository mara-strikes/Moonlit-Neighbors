using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using MoonlitNeighbors.Common.Config;

namespace MoonlitNeighbors.Common.Systems
{
	// One plain line at dusk, only when it changes a decision. Vanilla
	// register, full sentences, no trailer voice. Silent chattiness and
	// the forecast kill switch both produce exactly zero text.
	//
	// Ordering: the line is built a few seconds AFTER dusk, not on the
	// dusk tick. DirectorSystem decides tonight on that same tick, and
	// ModSystem order is not a contract: reading ProbeTonight on the
	// dusk tick itself could read last night's stale flag and announce
	// a scout that was never planned (or miss tonight's). The delay
	// also lets the probe spawn/cancel decision land first.
	public class ForecastSystem : ModSystem
	{
		private bool wasDaytime = true;
		private int pendingTicks = -1; // <0: no forecast owed
		private const int ForecastDelayTicks = 180; // 3 seconds past dusk

		public override void OnWorldLoad()
		{
			wasDaytime = Main.dayTime;
			pendingTicks = -1;
		}

		public override void OnWorldUnload() => pendingTicks = -1;

		public override void ClearWorld() => pendingTicks = -1;

		public override void PostUpdateWorld()
		{
			// Server-authoritative: the server announces to everyone;
			// a client copy would read synced state and double-log.
			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				wasDaytime = Main.dayTime;
				pendingTicks = -1;
				return;
			}

			bool dusk = wasDaytime && !Main.dayTime;
			wasDaytime = Main.dayTime;
			if (dusk)
				pendingTicks = ForecastDelayTicks;
			if (pendingTicks < 0)
				return;
			// Dawn (or a time jump past the night) cancels the line:
			// a forecast for a night that already ended is noise.
			if (Main.dayTime)
			{
				pendingTicks = -1;
				return;
			}
			if (--pendingTicks > 0)
				return;
			pendingTicks = -1;

			if (!DirectorSystem.ServerConfig.ForecastEnabled)
				return;
			// The dusk line is probe/raid narration, so the
			// rewards/narration layer switch silences it too;
			// tonight's probe/raid decision is unaffected.
			if (!ProbeRaidLayer.Enabled)
				return;
			if (DirectorSystem.ServerConfig.Level == MoonlitNeighborsLevel.Calm)
				return;

			LocMsg? line = BuildLine();
			if (line == null)
				return;
			Announcer.Announce(line.Value, new Color(180, 190, 220));
		}

		private static LocMsg? BuildLine()
		{
			if (Main.bloodMoon)
				return null; // vanilla already announces this, loudly

			bool fullMoon = Main.moonPhase == 0;
			bool probeComing = DirectorSystem.ProbePlannedTonight || DirectorSystem.ProbeTonight;
			// "High attention" means at/above the level's actual probe
			// threshold, not half the era cap: half-cap pre-hardmode
			// (20) sits above every probe/raid gate, and in hardmode
			// (50) the line could never fire at all, so the forecast
			// stayed silent exactly when attention mattered.
			float probeThreshold = DirectorSystem.ServerConfig.Level switch
			{
				MoonlitNeighborsLevel.Frenzy => 7f,
				MoonlitNeighborsLevel.FullMoon => 5f,
				_ => 10f // Stirring; mirrors DirectorSystem.PlanNight
			};
			bool highAttention = DirectorSystem.Attention >= probeThreshold;

			if (probeComing)
				return Loc.M("ForecastScout");
			if (fullMoon && highAttention)
				return Loc.M("ForecastFullMoonBusy");
			if (fullMoon)
				return Loc.M("ForecastFullMoonQuiet");
			if (Main.raining && highAttention)
				return Loc.M("ForecastRain");
			if (highAttention)
				return Loc.M("ForecastAttention");
			// #246: the first nights teach, even when quiet.
			// A silent first night reads as "the mod does
			// nothing"; one plain line points eyes at the
			// treeline where scouts and watchers appear.
			if (DirectorSystem.NightCount <= 2)
				return Loc.M("ForecastFirstNight");

			return null; // quiet night, say nothing
		}
	}
}
