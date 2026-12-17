using System;
using MoonlitNeighbors.Common.Config;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.NPCs
{
	// Percentage points per 60 simulation ticks. Keep fractional progress
	// between samples so changing the scheduler budget does not change pace.
	internal struct Appetite
	{
		private double tickPoints;
		internal double Points => tickPoints / 60d;
		internal bool Hungry { get; private set; }
		private ulong lastTick;
		private bool started;

		internal void Sample(ulong now, float rate)
		{
			if (started && now > lastTick && rate > 0 && rate <= 10)
				tickPoints = Math.Min(6000d, tickPoints + (now - lastTick) * (double)rate);
			started = true;
			lastTick = now;
			if (Points >= 60) Hungry = true;
		}

		internal void Feed()
		{
			tickPoints = Math.Max(0d, tickPoints - 4800d);
			if (Points <= 25) Hungry = false;
		}
	}

	public sealed class AppetiteGlobalNPC : GlobalNPC
	{
		public override bool InstancePerEntity => true;
		private Appetite state;
		private int generation;

		public override void SetDefaults(NPC npc) => state = default;

		internal bool Sample(NPC npc)
		{
			if (SteerGlobalNPC.IsYielded(npc)) return false;
			var traits = TraitClassifier.Classify(npc);
			if (!AppetiteSystem.Enabled || traits.NeverFlees ||
				traits.IsFriendly || traits.IsTown || traits.IsCritter ||
				traits.Attack == AttackStyle.Passive || Behaviour.IsReleased(npc, traits) ||
				!AiSettingsSystem.TryResolveNumericValue(npc.type,
					NumericAiField.HungerRatePer60Ticks, out var rate))
			{
				state = default;
				return false;
			}
			if (generation != AppetiteSystem.Generation)
			{
				state = default;
				generation = AppetiteSystem.Generation;
			}
			state.Sample(Main.GameUpdateCount, rate.Value);
			return true;
		}

		// Only a confirmed meal may call this. Account for elapsed time
		// before feeding so the next sample cannot charge it twice.
		internal static void ConfirmMeal(NPC npc)
		{
			if (!AppetiteSystem.Enabled || npc == null || !npc.active || npc.life <= 0)
				return;
			var actor = npc.GetGlobalNPC<AppetiteGlobalNPC>();
			if (actor.Sample(npc)) actor.state.Feed();
		}
	}

	public sealed class AppetiteSystem : ModSystem
	{
		internal static int Generation { get; private set; }
		internal static bool Enabled => Main.netMode != NetmodeID.MultiplayerClient &&
			ModContent.GetInstance<MoonlitNeighborsServerConfig>() is
				{ AppetiteEnabled: true, Level: not MoonlitNeighborsLevel.Calm };
		private bool running;
		private ulong nextRound;

		public override void OnWorldUnload() => ResetTracking();

		private void ResetTracking()
		{
			Generation++;
			running = false;
			nextRound = 0;
			EcologyScheduler.Reset(EcologyScheduler.LaneAppetite);
		}

		public override void PostUpdateNPCs()
		{
			if (!Enabled)
			{
				if (running) ResetTracking();
				return;
			}
			running = true;
			ulong now = Main.GameUpdateCount;
			if (now < nextRound) return;
			const int lane = EcologyScheduler.LaneAppetite;
			if (EcologyScheduler.Step(lane, Main.maxNPCs, out int start, out int end))
				nextRound = now + 60;
			for (int i = start; i < end; i++)
			{
				NPC npc = Main.npc[i];
				if (npc != null && npc.active && npc.life > 0)
					npc.GetGlobalNPC<AppetiteGlobalNPC>().Sample(npc);
			}
		}
	}
}
