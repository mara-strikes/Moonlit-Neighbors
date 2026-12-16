using System.ComponentModel;
using MoonlitNeighbors.Common.Features;
using MoonlitNeighbors.Common.Ledger;
using MoonlitNeighbors.Common.Systems;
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

		[Header("PersonalBalance")]
		[DefaultValue(false)]
		public bool OverrideOutgoingPvEDamage;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(100)]
		public int PersonalOutgoingPvEDamage;

		[DefaultValue(false)]
		public bool OverrideIncomingPvEDamage;

		[Range(50, 150)]
		[Increment(5)]
		[Slider]
		[DefaultValue(100)]
		public int PersonalIncomingPvEDamage;

		public string EffectiveOutgoingPvEDamage =>
			DamageControl.FormatClientEffectiveOutgoing(this, Main.LocalPlayer);

		public string EffectiveIncomingPvEDamage =>
			DamageControl.FormatClientEffectiveIncoming(this, Main.LocalPlayer);

		// Slider moves apply to the local player immediately, not on
		// next world entry. SendClientChanges picks the difference
		// up against the client clone and syncs it to the server.
		public override void OnChanged()
		{
			if (Main.LocalPlayer != null && Main.LocalPlayer.active
				&& Main.LocalPlayer.TryGetModPlayer(out MoonlitNeighborsPlayer mp))
			{
				mp.ApplyPersonalPressure(PersonalPressure);
				bool damageChanged = mp.ApplyPersonalPvEDamage(
					OverrideOutgoingPvEDamage, PersonalOutgoingPvEDamage,
					OverrideIncomingPvEDamage, PersonalIncomingPvEDamage);
				if (damageChanged && !Main.dedServ && !Main.gameMenu
					&& mp.ChattinessLevel != Chattiness.Silent)
				{
					Main.NewText(Loc.T("DamageStatusNotice",
						EffectiveOutgoingPvEDamage,
						EffectiveIncomingPvEDamage));
				}
			}
		}
	}

	public enum Chattiness
	{
		Silent,
		Vanilla,
		Chatty
	}
}
