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
				Critter = (int)CritterSetting.Inherit
			};
			if ((category & CreatureCategory.Hostile) != 0)
				copy.Hostile = (int)ExplicitHostile(type);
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
					requests.Add(new AiChangeRequest
					{
						Type = targetTypes[i],
						Kind = AiRuleKind.Hostile,
						Scope = scope,
						Setting = Copied.Hostile,
						ExpectedRevision = expectedRevision
					});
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

		// One line of the paste preview (#103): the target type,
		// the rule kind, and the setting that paste would write
		// at the chosen scope. Built without mutating policy, so
		// the panel can show it and wait for an explicit Apply.
		public struct PreviewLine
		{
			public int Type;
			public AiRuleKind Kind;
			public int Setting;
			public int Current;
			public bool Changed;
		}

		public static string SettingName(AiRuleKind kind, int setting)
		{
			switch (kind)
			{
				case AiRuleKind.Hostile:
					return ((HostileSetting)setting).ToString();
				case AiRuleKind.Town:
					return ((TownSetting)setting).ToString();
				case AiRuleKind.Critter:
					return ((CritterSetting)setting).ToString();
				default:
					return setting.ToString();
			}
		}

		// Describe a batch before applying it: a line per change
		// with the value currently at that scope, so a no-op paste
		// (target already holds the copied setting) is visible
		// instead of looking like an apply that did nothing.
		public static PreviewLine[] BuildPreview(AiChangeRequest[] batch)
		{
			if (batch == null || batch.Length == 0)
				return new PreviewLine[0];
			var lines = new PreviewLine[batch.Length];
			for (int i = 0; i < batch.Length; i++)
			{
				AiChangeRequest r = batch[i];
				int current = AiMutation.CurrentSetting(r.Type, r.Kind, r.Scope);
				lines[i] = new PreviewLine
				{
					Type = r.Type,
					Kind = r.Kind,
					Setting = r.Setting,
					Current = current,
					Changed = current != r.Setting
				};
			}
			return lines;
		}

		public static string FormatPreviewLine(PreviewLine line, string typeName)
		{
			string name = typeName.Length > 0 ? typeName : "Type " + line.Type;
			string what = line.Changed
				? SettingName(line.Kind, line.Current) + " -> " + SettingName(line.Kind, line.Setting)
				: SettingName(line.Kind, line.Setting) + " (unchanged)";
			return name + " " + line.Kind + ": " + what;
		}

		public static void Clear() => Copied = default;
	}
}
