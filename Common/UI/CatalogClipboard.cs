using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;

namespace MoonlitNeighbors.Common.UI
{
	// Panel-internal clipboard for behaviour settings (#80),
	// modelled on Factorio's copy/paste: copy only the explicit
	// behaviour fields of the source type (never identity,
	// pressure, rewards or permissions), preview the paste
	// against the target, then apply the whole batch atomically
	// through the #77 mutation path (one revision, one undo).
	public static class CatalogClipboard
	{
		public struct CopiedSettings
		{
			public bool Has;
			public CreatureCategory Category;
			public int Hostile; // HostileSetting, meaningful for Hostile
			public int Town;     // TownSetting, meaningful for Town
			public int Critter;  // CritterSetting, meaningful for Critter
			public int DryEdge;  // DryEdgeSetting, meaningful for Hostile (#146)
		}

		public static CopiedSettings Copied { get; private set; }

		// Capture the explicit rules currently in force for a
		// type at a scope, across all three layers in force
		// order (session, then world, then server type rules).
		public static void CopyFrom(int type, CreatureCategory category)
		{
			var copy = new CopiedSettings
			{
				Has = true,
				Category = category,
				Hostile = (int)HostileSetting.Inherit,
				Town = (int)TownSetting.Inherit,
				Critter = (int)CritterSetting.Inherit,
				DryEdge = (int)DryEdgeSetting.Inherit
			};
			if ((category & CreatureCategory.Hostile) != 0)
			{
				copy.Hostile = (int)ExplicitHostile(type);
				copy.DryEdge = (int)ExplicitDryEdge(type);
			}
			if ((category & CreatureCategory.Town) != 0)
				copy.Town = (int)ExplicitFriendly(type, true);
			if ((category & CreatureCategory.Critter) != 0)
				copy.Critter = (int)ExplicitFriendly(type, false);
			Copied = copy;
		}

		private static HostileSetting ExplicitHostile(int type)
		{
			HostileSetting s = AiPolicy.Session.ForType(type);
			if (s != HostileSetting.Inherit)
				return s;
			s = AiPolicy.World.ForType(type);
			if (s != HostileSetting.Inherit)
				return s;
			return AiPolicy.Server.ForType(type);
		}

		private static DryEdgeSetting ExplicitDryEdge(int type)
		{
			DryEdgeSetting s = DryEdgePolicy.TypeRule(2, type);
			if (s != DryEdgeSetting.Inherit)
				return s;
			s = DryEdgePolicy.TypeRule(1, type);
			if (s != DryEdgeSetting.Inherit)
				return s;
			return DryEdgePolicy.TypeRule(0, type);
		}

		private static int ExplicitFriendly(int type, bool town)
		{
			for (int layer = 2; layer >= 0; layer--)
			{
				int value = town
					? (int)FriendlyPolicy.TownTypeRule(layer, type)
					: (int)FriendlyPolicy.CritterTypeRule(layer, type);
				if (value != 0)
					return value;
			}
			return 0;
		}

		// Build the paste batch for the given targets, or null
		// when the paste is not legal: no copy, empty selection,
		// or a target whose role does not match the copy's role
		// (paste across roles is disabled, and protected types
		// are reported as skipped by the preview instead).
		public static AiChangeRequest[] BuildPaste(int[] targetTypes,
			CreatureCategory[] targetCategories, AiScope scope,
			int expectedRevision, List<int> skipped)
		{
			skipped?.Clear();
			if (!Copied.Has || targetTypes == null || targetTypes.Length == 0)
				return null;
			var requests = new List<AiChangeRequest>();
			for (int i = 0; i < targetTypes.Length; i++)
			{
				CreatureCategory targetCategory = targetCategories[i];
				if ((targetCategory & Copied.Category) == 0 ||
					targetCategory == CreatureCategory.None)
				{
					skipped?.Add(targetTypes[i]);
					continue;
				}
				if ((Copied.Category & CreatureCategory.Hostile) != 0 &&
					(targetCategory & CreatureCategory.Hostile) != 0)
				{
					requests.Add(new AiChangeRequest
					{
						Type = targetTypes[i],
						Kind = AiRuleKind.Hostile,
						Scope = scope,
						Setting = Copied.Hostile,
						ExpectedRevision = expectedRevision
					});
					requests.Add(new AiChangeRequest
					{
						Type = targetTypes[i],
						Kind = AiRuleKind.DryEdge,
						Scope = scope,
						Setting = Copied.DryEdge,
						ExpectedRevision = expectedRevision
					});
				}
				if ((Copied.Category & CreatureCategory.Town) != 0 &&
					(targetCategory & CreatureCategory.Town) != 0)
					requests.Add(new AiChangeRequest
					{
						Type = targetTypes[i],
						Kind = AiRuleKind.Town,
						Scope = scope,
						Setting = Copied.Town,
						ExpectedRevision = expectedRevision
					});
				if ((Copied.Category & CreatureCategory.Critter) != 0 &&
					(targetCategory & CreatureCategory.Critter) != 0)
					requests.Add(new AiChangeRequest
					{
						Type = targetTypes[i],
						Kind = AiRuleKind.Critter,
						Scope = scope,
						Setting = Copied.Critter,
						ExpectedRevision = expectedRevision
					});
			}
			return requests.Count > 0 ? requests.ToArray() : null;
		}

		public static void Clear() => Copied = default;
	}
}
