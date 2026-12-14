using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Hysteria.Common.Config;

namespace Hysteria.Common.Systems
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
			if (DirectorSystem.ServerConfig.Level == HysteriaLevel.Calm)
				return;

			string line = BuildLine();
			if (line == null)
				return;
			Announcer.Announce(line, new Color(180, 190, 220));
		}

		private static string BuildLine()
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
				HysteriaLevel.Frenzy => 7f,
				HysteriaLevel.Hysteria => 5f,
				_ => 10f // Stirring; mirrors DirectorSystem.PlanNight
			};
			bool highAttention = DirectorSystem.Attention >= probeThreshold;

			if (probeComing)
				return "A scout was seen near town today, so keep an eye out tonight.";
			if (fullMoon && highAttention)
				return "The moon is full tonight and the town has drawn a lot of attention, so expect company.";
			if (fullMoon)
				return "The moon is full tonight, but nothing unusual is expected.";
			if (Main.raining && highAttention)
				return "Rain is coming tonight, and enemies are harder to hear in the rain.";
			if (highAttention)
				return "The Guide thinks the wilds are paying attention to this place, and he may be right.";

			return null; // quiet night, say nothing
		}
	}
}
