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
			// True only when at least one explicit (non-Inherit)
			// field was copied (#103): an all-Inherit copy is
			// empty, never a paste that clears the destination.
			public bool Has;
			public int SourceType;
			public CreatureCategory Category;
			public int Hostile; // HostileSetting, meaningful for Hostile
			public int Town;     // TownSetting, meaningful for Town
			public int Critter;  // CritterSetting, meaningful for Critter
			// Layer each explicit field came from (Session,
			// World or Server); empty when the field is
			// inherited and therefore not copied.
			public string HostileLayer;
			public string TownLayer;
			public string CritterLayer;
		}

		public static CopiedSettings Copied { get; private set; }

		// Why a marked target cannot receive the paste. The
		// preview names every skipped target with its reason
		// instead of silently dropping it (#80).
		public enum PasteSkipReason
		{
			CrossRole,
			Protected,
			AbsentContent,
			Duplicate
		}

		public struct PasteSkip
		{
			public int Type;
			public PasteSkipReason Reason;
		}

		// One explicitly marked paste target. Excluded is set
		// by the panel for protected/limited types (boss,
		// exempt, unknown-content caps) so their exclusion
		// survives into the plan; Known is false when the
		// type has no loaded content (absent mod), which the
		// plan skips instead of failing the whole batch.
		public struct PasteTarget
		{
			public int Type;
			public CreatureCategory Category;
			public bool Excluded;
			public bool Known;
		}

		public enum MarkResult
		{
			Marked,
			Unmarked,
			Full
		}

		// Bounded explicit selection of paste targets (#80).
		// Targets are marked one at a time by type id, so
		// modded types sharing a display name stay distinct
		// and search/filter changes never add, drop or
		// reorder marks: there is deliberately no
		// select-all-from-search path. The bound keeps a
		// paste batch (at most three rule kinds per target)
		// inside the mutation layer's batch cap.
		public sealed class PasteSelection
		{
			public const int MaxTargets = 16;

			private readonly List<PasteTarget> targets =
				new List<PasteTarget>();

			public int Count => targets.Count;

			public bool Contains(int type)
			{
				for (int i = 0; i < targets.Count; i++)
					if (targets[i].Type == type)
						return true;
				return false;
			}

			public MarkResult Toggle(PasteTarget target)
			{
				for (int i = 0; i < targets.Count; i++)
				{
					if (targets[i].Type == target.Type)
					{
						targets.RemoveAt(i);
						return MarkResult.Unmarked;
					}
					}
				if (targets.Count >= MaxTargets)
					return MarkResult.Full;
				targets.Add(target);
				return MarkResult.Marked;
			}

			public PasteTarget[] Snapshot() => targets.ToArray();

			public void Clear() => targets.Clear();
		}

		// Capture the explicit rules currently in force for a
		// type, across all three layers in force order
		// (session, then world, then server type rules).
		// Explicit fields only (#103): an inherited field is
		// not copied, so paste can never send Inherit and
		// silently clear a destination override -- Reset is
		// the intentional way to clear. Returns false (and
		// leaves an empty clipboard) when nothing explicit
		// exists to copy.
		public static bool CopyFrom(int type, CreatureCategory category)
		{
			// Variants display the shared runtime rule, never a dormant alias rule.
			if (type < 0)
			{
				if (!CreatureCatalog.TryEntry(type, out CatalogEntry entry) || !entry.IsPolicyAlias)
				{
					Copied = default;
					return false;
				}
				type = entry.PolicyType;
			}
			var copy = new CopiedSettings
			{
				SourceType = type,
				Category = category,
				Hostile = (int)HostileSetting.Inherit,
				Town = (int)TownSetting.Inherit,
				Critter = (int)CritterSetting.Inherit,
				HostileLayer = "",
				TownLayer = "",
				CritterLayer = ""
			};
			if ((category & CreatureCategory.Hostile) != 0)
				copy.Hostile = (int)ExplicitHostile(type,
					out copy.HostileLayer);
			if ((category & CreatureCategory.Town) != 0)
				copy.Town = ExplicitFriendly(type, true,
					out copy.TownLayer);
			if ((category & CreatureCategory.Critter) != 0)
				copy.Critter = ExplicitFriendly(type, false,
					out copy.CritterLayer);
			copy.Has = copy.Hostile != 0 || copy.Town != 0
				|| copy.Critter != 0;
			Copied = copy;
			return copy.Has;
		}

		// Name what was copied and the layer it came from,
		// for the copy status and the paste preview (#103).
		public static string DescribeCopy(string sourceName)
		{
			if (!Copied.Has)
				return "nothing explicit";
			string name = sourceName != null
				&& sourceName.Length > 0
				? sourceName : "Type " + Copied.SourceType;
			string text = name + ":";
			if (Copied.Hostile != 0)
				text += " Hostile "
					+ SettingName(AiRuleKind.Hostile, Copied.Hostile)
					+ " (" + Copied.HostileLayer + " layer)";
			if (Copied.Town != 0)
				text += " Town "
					+ SettingName(AiRuleKind.Town, Copied.Town)
					+ " (" + Copied.TownLayer + " layer)";
			if (Copied.Critter != 0)
				text += " Critter "
					+ SettingName(AiRuleKind.Critter, Copied.Critter)
					+ " (" + Copied.CritterLayer + " layer)";
			return text;
		}

		private static string LayerName(int layer) =>
			layer == 2 ? "Session" : layer == 1 ? "World" : "Server";

		private static HostileSetting ExplicitHostile(int type,
			out string layer)
		{
			HostileSetting s = AiPolicy.Session.ForType(type);
			if (s != HostileSetting.Inherit)
			{
				layer = LayerName(2);
				return s;
			}
			s = AiPolicy.World.ForType(type);
			if (s != HostileSetting.Inherit)
			{
				layer = LayerName(1);
				return s;
			}
			s = AiPolicy.Server.ForType(type);
			layer = s != HostileSetting.Inherit ? LayerName(0) : "";
			return s;
		}

		private static int ExplicitFriendly(int type, bool town,
			out string layer)
		{
			for (int i = 2; i >= 0; i--)
			{
				int value = town
					? (int)FriendlyPolicy.TownTypeRule(i, type)
					: (int)FriendlyPolicy.CritterTypeRule(i, type);
				if (value != 0)
				{
					layer = LayerName(i);
					return value;
				}
			}
			layer = "";
			return 0;
		}

		// Build the paste batch for the given targets, or null
		// when the paste is not legal: no copy, empty selection,
		// or every target skipped. Cross-role, protected,
		// absent-content and duplicate targets are reported in
		// skipped with their reason, never silently dropped
		// and never allowed to fail the targets that can take
		// the paste. Paste across roles is disabled: a target
		// only receives the rule kinds its role shares with
		// the copy.
		public static AiChangeRequest[] BuildPaste(
			PasteTarget[] targets, AiScope scope,
			int expectedRevision, List<PasteSkip> skipped)
		{
			skipped?.Clear();
			if (!Copied.Has || targets == null || targets.Length == 0)
				return null;
			var requests = new List<AiChangeRequest>();
			var seen = new List<int>();
			for (int i = 0; i < targets.Length; i++)
			{
				PasteTarget target = targets[i];
				if (seen.Contains(target.Type))
				{
					skipped?.Add(new PasteSkip
					{
						Type = target.Type,
						Reason = PasteSkipReason.Duplicate
					});
					continue;
				}
				seen.Add(target.Type);
				if (!target.Known)
				{
					skipped?.Add(new PasteSkip
					{
						Type = target.Type,
						Reason = PasteSkipReason.AbsentContent
					});
					continue;
				}
				if (target.Excluded)
				{
					skipped?.Add(new PasteSkip
					{
						Type = target.Type,
						Reason = PasteSkipReason.Protected
					});
					continue;
				}
				CreatureCategory targetCategory = target.Category;
				if ((targetCategory & Copied.Category) == 0 ||
					targetCategory == CreatureCategory.None)
				{
					skipped?.Add(new PasteSkip
					{
						Type = target.Type,
						Reason = PasteSkipReason.CrossRole
					});
					continue;
				}
				if (Copied.Hostile != 0 && (Copied.Category & CreatureCategory.Hostile) != 0 &&
					(targetCategory & CreatureCategory.Hostile) != 0)
					requests.Add(new AiChangeRequest
					{
						Type = target.Type,
						Kind = AiRuleKind.Hostile,
						Scope = scope,
						Setting = Copied.Hostile,
						ExpectedRevision = expectedRevision
					});
				if (Copied.Town != 0 && (Copied.Category & CreatureCategory.Town) != 0 &&
					(targetCategory & CreatureCategory.Town) != 0)
					requests.Add(new AiChangeRequest
					{
						Type = target.Type,
						Kind = AiRuleKind.Town,
						Scope = scope,
						Setting = Copied.Town,
						ExpectedRevision = expectedRevision
					});
				if (Copied.Critter != 0 && (Copied.Category & CreatureCategory.Critter) != 0 &&
					(targetCategory & CreatureCategory.Critter) != 0)
					requests.Add(new AiChangeRequest
					{
						Type = target.Type,
						Kind = AiRuleKind.Critter,
						Scope = scope,
						Setting = Copied.Critter,
						ExpectedRevision = expectedRevision
					});
			}
			return requests.Count > 0 ? requests.ToArray() : null;
		}

		// One-to-one / plain-list form kept for existing
		// callers: every target counts as known and
		// unexcluded, skipped types only.
		public static AiChangeRequest[] BuildPaste(int[] targetTypes,
			CreatureCategory[] targetCategories, AiScope scope,
			int expectedRevision, List<int> skipped)
		{
			skipped?.Clear();
			if (targetTypes == null)
				return null;
			var targets = new PasteTarget[targetTypes.Length];
			for (int i = 0; i < targetTypes.Length; i++)
				targets[i] = new PasteTarget
				{
					Type = targetTypes[i],
					Category = targetCategories[i],
					Known = true
				};
			var detailed = new List<PasteSkip>();
			AiChangeRequest[] batch = BuildPaste(
				targets, scope, expectedRevision, detailed);
			if (skipped != null)
				foreach (PasteSkip skip in detailed)
					skipped.Add(skip.Type);
			return batch;
		}

		public static string SkipReasonText(PasteSkipReason reason)
		{
			switch (reason)
			{
				case PasteSkipReason.CrossRole:
					return "different role";
				case PasteSkipReason.Protected:
					return "protected or limited type";
				case PasteSkipReason.AbsentContent:
					return "content not loaded";
				case PasteSkipReason.Duplicate:
					return "already marked";
				default:
					return reason.ToString();
			}
		}

		public static string FormatSkipLine(PasteSkip skip,
			string typeName)
		{
			string name = typeName.Length > 0
				? typeName : "Type " + skip.Type;
			return name + ": skipped (" +
				SkipReasonText(skip.Reason) + ")";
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
			// What Inherit at the paste scope currently
			// resolves to from the other layers (0 when
			// nothing below sets a value either), so the
			// preview shows the effective behaviour being
			// replaced, not just the word Inherit (#80).
			public int Inherited;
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
					Inherited = InheritedValue(r.Type, r.Kind, r.Scope),
					Changed = current != r.Setting
				};
			}
			return lines;
		}

		// True when confirming this batch would change
		// nothing at the paste scope: every target already
		// holds the copied setting (#103). Recomputed at
		// confirm time, so a destination edited during the
		// preview is judged by its current value; a changed
		// destination still goes through ApplyBatch, whose
		// ExpectedRevision rejects the stale preview whole.
		// The panel treats a no-op confirm as a true no-op:
		// no batch apply, no revision, no undo entry.
		public static bool PreviewIsNoOp(AiChangeRequest[] batch)
		{
			if (batch == null || batch.Length == 0)
				return true;
			foreach (PreviewLine line in BuildPreview(batch))
				if (line.Changed)
					return false;
			return true;
		}

		// The value a type rule of Inherit at the paste scope
		// falls through to: explicit type rules in the other
		// layers in force order, then the All rules. Group
		// rules need live traits and are not resolved here;
		// 0 means the designed/native behaviour applies.
		public static int InheritedValue(int type,
			AiRuleKind kind, AiScope scope)
		{
			if (kind == AiRuleKind.Hostile)
			{
				if (scope != AiScope.Session &&
					AiPolicy.Session.ForType(type) !=
						HostileSetting.Inherit)
					return (int)AiPolicy.Session.ForType(type);
				if (scope != AiScope.World &&
					AiPolicy.World.ForType(type) !=
						HostileSetting.Inherit)
					return (int)AiPolicy.World.ForType(type);
				if (AiPolicy.Server.ForType(type) !=
					HostileSetting.Inherit)
					return (int)AiPolicy.Server.ForType(type);
				if (AiPolicy.Session.All != HostileSetting.Inherit)
					return (int)AiPolicy.Session.All;
				if (AiPolicy.World.All != HostileSetting.Inherit)
					return (int)AiPolicy.World.All;
				return (int)AiPolicy.Server.All;
			}
			bool town = kind == AiRuleKind.Town;
			int skipLayer = scope == AiScope.World ? 1 : 2;
			for (int layer = 2; layer >= 0; layer--)
			{
				if (layer == skipLayer)
					continue;
				int value = town
					? (int)FriendlyPolicy.TownTypeRule(layer, type)
					: (int)FriendlyPolicy.CritterTypeRule(layer, type);
				if (value != 0)
					return value;
			}
			if (town)
			{
				if (FriendlyPolicy.SessionTownAll != TownSetting.Inherit)
					return (int)FriendlyPolicy.SessionTownAll;
				if (FriendlyPolicy.WorldTownAll != TownSetting.Inherit)
					return (int)FriendlyPolicy.WorldTownAll;
				return (int)FriendlyPolicy.ServerTownAll;
			}
			if (FriendlyPolicy.SessionCritterAll != CritterSetting.Inherit)
				return (int)FriendlyPolicy.SessionCritterAll;
			if (FriendlyPolicy.WorldCritterAll != CritterSetting.Inherit)
				return (int)FriendlyPolicy.WorldCritterAll;
			return (int)FriendlyPolicy.ServerCritterAll;
		}

		public static string FormatPreviewLine(PreviewLine line, string typeName)
		{
			string name = typeName.Length > 0 ? typeName : "Type " + line.Type;
			string current = SettingName(line.Kind, line.Current);
			if (line.Current == 0 && line.Inherited != 0)
				current += " (inherits " +
					SettingName(line.Kind, line.Inherited) + ")";
			string what = line.Changed
				? current + " -> " + SettingName(line.Kind, line.Setting)
				: SettingName(line.Kind, line.Setting) + " (unchanged)";
			return name + " " + line.Kind + ": " + what;
		}

		public static void Clear() => Copied = default;
	}
}
