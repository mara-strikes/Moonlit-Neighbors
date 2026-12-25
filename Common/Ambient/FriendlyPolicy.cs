using MoonlitNeighbors.Common.NPCs;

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
			sessionTownTypes = new int[0];
			sessionCritterTypes = new int[0];
		}

		// ---- per-type tables (#76) ----
		// Flat offset-indexed arrays of enum values, one per
		// layer, compiled on change by AiSettingsSystem. Reads
		// are O(1); 0 is Inherit for both enums.
		private static int[] serverTownTypes = new int[0];
		private static int[] worldTownTypes = new int[0];
		private static int[] sessionTownTypes = new int[0];
		private static int[] serverCritterTypes = new int[0];
		private static int[] worldCritterTypes = new int[0];
		private static int[] sessionCritterTypes = new int[0];

		private static int At(int[] table, int type)
		{
			int idx = type - PolicyLayerRules.MinType;
			return idx >= 0 && idx < table.Length ? table[idx] : 0;
		}

		private static int[] Build(int capacity, int[] typeIds, int[] settings)
		{
			var next = new int[System.Math.Max(capacity - PolicyLayerRules.MinType, 0)];
			if (typeIds != null && settings != null)
			{
				int n = System.Math.Min(typeIds.Length, settings.Length);
				for (int i = 0; i < n; i++)
				{
					int idx = typeIds[i] - PolicyLayerRules.MinType;
					if (idx >= 0 && idx < next.Length)
						next[idx] = settings[i];
				}
			}
			return next;
		}

		public static void CompileTown(int layer, int capacity,
			int[] typeIds, int[] settings)
		{
			int[] built = Build(capacity, typeIds, settings);
			if (layer == 0) serverTownTypes = built;
			else if (layer == 1) worldTownTypes = built;
			else sessionTownTypes = built;
		}

		public static void CompileCritter(int layer, int capacity,
			int[] typeIds, int[] settings)
		{
			int[] built = Build(capacity, typeIds, settings);
			if (layer == 0) serverCritterTypes = built;
			else if (layer == 1) worldCritterTypes = built;
			else sessionCritterTypes = built;
		}

		public static TownSetting TownTypeRule(int layer, int type) =>
			(TownSetting)At(layer == 0 ? serverTownTypes
				: layer == 1 ? worldTownTypes : sessionTownTypes, type);

		public static CritterSetting CritterTypeRule(int layer, int type) =>
			(CritterSetting)At(layer == 0 ? serverCritterTypes
				: layer == 1 ? worldCritterTypes : sessionCritterTypes, type);

		// Layer before kind, exactly like the hostile resolver:
		// a session All rule beats a world per-type rule, and a
		// world All rule beats a server per-type rule. Collapsing
		// per-type rules across layers first would invert both.
		public static TownSetting EffectiveTownFor(int type) =>
			EffectiveTownFor(type, out _, out _);

		// Source-reporting form (#100): the panel names the
		// layer and kind that actually won, not just the value.
		public static TownSetting EffectiveTownFor(int type,
			out PolicyLayer sourceLayer, out PolicySourceKind sourceKind)
		{
			for (int layer = 2; layer >= 0; layer--)
			{
				TownSetting perType = TownTypeRule(layer, type);
				sourceLayer = (PolicyLayer)(layer + 1);
				if (perType != TownSetting.Inherit)
				{
					sourceKind = PolicySourceKind.Type;
					return perType;
				}
				TownSetting all = layer == 2 ? SessionTownAll
					: layer == 1 ? WorldTownAll : ServerTownAll;
				if (all != TownSetting.Inherit)
				{
					sourceKind = PolicySourceKind.All;
					return all;
				}
			}
			sourceLayer = PolicyLayer.None;
			sourceKind = PolicySourceKind.Inherited;
			return TownSetting.FullReactions; // designed default
		}

		public static CritterSetting EffectiveCritterFor(int type) =>
			EffectiveCritterFor(type, out _, out _);

		public static CritterSetting EffectiveCritterFor(int type,
			out PolicyLayer sourceLayer, out PolicySourceKind sourceKind)
		{
			for (int layer = 2; layer >= 0; layer--)
			{
				CritterSetting perType = CritterTypeRule(layer, type);
				sourceLayer = (PolicyLayer)(layer + 1);
				if (perType != CritterSetting.Inherit)
				{
					sourceKind = PolicySourceKind.Type;
					return perType;
				}
				CritterSetting all = layer == 2 ? SessionCritterAll
					: layer == 1 ? WorldCritterAll : ServerCritterAll;
				if (all != CritterSetting.Inherit)
				{
					sourceKind = PolicySourceKind.All;
					return all;
				}
			}
			sourceLayer = PolicyLayer.None;
			sourceKind = PolicySourceKind.Inherited;
			return CritterSetting.FullReactions; // designed default
		}

		public static void ClearWorld()
		{
			WorldTownAll = TownSetting.Inherit;
			WorldCritterAll = CritterSetting.Inherit;
			worldTownTypes = new int[0];
			worldCritterTypes = new int[0];
		}
	}
}
