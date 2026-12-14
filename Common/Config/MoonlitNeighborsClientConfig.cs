using System.ComponentModel;
using MoonlitNeighbors.Common.Ledger;
using Terraria;
using Terraria.ModLoader.Config;

namespace MoonlitNeighbors.Common.Config
{
	// Personal settings. These only affect you.
	public class MoonlitNeighborsClientConfig : ModConfig
	{
		public override ConfigScope Mode => ConfigScope.ClientSide;

		[Header("PersonalPressure")]
		[Range(0, 200)]
		[Increment(10)]
		[Slider]
		[DefaultValue(100)]
		public int PersonalPressure;

		[DefaultValue(Chattiness.Vanilla)]
		public Chattiness ChattinessLevel;

		// Slider moves apply to the local player immediately, not on
		// next world entry. SendClientChanges picks the difference
		// up against the client clone and syncs it to the server.
		public override void OnChanged()
		{
			if (Main.LocalPlayer != null && Main.LocalPlayer.active)
				Main.LocalPlayer.GetModPlayer<MoonlitNeighborsPlayer>()
					.ApplyPersonalPressure(PersonalPressure);
		}
	}

	public enum Chattiness
	{
		Silent,
		Vanilla,
		Chatty
	}
}
