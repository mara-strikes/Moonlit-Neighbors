namespace MoonlitNeighbors.Common.Ambient
{
	// Town NPC behaviour choice (#76). Vanilla is a full
	// release: no shelter steering, no spacing, no theatrics.
	// ShelterOnly keeps the response to local danger and drops
	// the idle social behaviour. FullReactions is the current
	// designed behaviour.
	public enum TownSetting
	{
		Inherit,
		Vanilla,
		ShelterOnly,
		FullReactions
	}

	// Critter behaviour choice (#76). WarningsOnly keeps the
	// genuine warning cues (scatter, face trouble) and drops
	// the extra homeward drift and dawn clustering.
	public enum CritterSetting
	{
		Inherit,
		Vanilla,
		WarningsOnly,
		FullReactions
	}

	// Effective friendly settings, layered exactly like the
	// hostile policy (#73): Session > World > Server > the
	// existing config kill switches and Calm, which always win
	// at the call sites. Plain static fields, no allocation:
	// these are read on ambient think intervals, never per tick
	// in a loop over NPCs. Per-type friendly rules resolve
	// through the same compiled type tables as the hostile
	// policy via AiSettingsSystem; the All-level values
	// live here.
	public static class FriendlyPolicy
	{
		public static TownSetting ServerTownAll = TownSetting.Inherit;
		public static CritterSetting ServerCritterAll = CritterSetting.Inherit;
		public static TownSetting WorldTownAll = TownSetting.Inherit;
		public static CritterSetting WorldCritterAll = CritterSetting.Inherit;
		public static TownSetting SessionTownAll = TownSetting.Inherit;
		public static CritterSetting SessionCritterAll = CritterSetting.Inherit;

		public static TownSetting EffectiveTown(TownSetting perType)
		{
			if (perType != TownSetting.Inherit)
				return perType;
			if (SessionTownAll != TownSetting.Inherit)
				return SessionTownAll;
			if (WorldTownAll != TownSetting.Inherit)
				return WorldTownAll;
			if (ServerTownAll != TownSetting.Inherit)
				return ServerTownAll;
			return TownSetting.FullReactions; // designed default
		}

		public static CritterSetting EffectiveCritter(CritterSetting perType)
		{
			if (perType != CritterSetting.Inherit)
				return perType;
			if (SessionCritterAll != CritterSetting.Inherit)
				return SessionCritterAll;
			if (WorldCritterAll != CritterSetting.Inherit)
				return WorldCritterAll;
			if (ServerCritterAll != CritterSetting.Inherit)
				return ServerCritterAll;
			return CritterSetting.FullReactions; // designed default
		}

		public static void ClearSession()
		{
			SessionTownAll = TownSetting.Inherit;
			SessionCritterAll = CritterSetting.Inherit;
		}

		public static void ClearWorld()
		{
			WorldTownAll = TownSetting.Inherit;
			WorldCritterAll = CritterSetting.Inherit;
		}
	}
}
