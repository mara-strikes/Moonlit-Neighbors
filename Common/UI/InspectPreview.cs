using MoonlitNeighbors.Common.Ambient;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;

namespace MoonlitNeighbors.Common.UI
{
	// Pure text/predicate helpers for the inspect flow (#79),
	// split from the panel so fixtures can pin the wording
	// without instantiating UI: what scope a change lands in,
	// the old -> new at that scope, whether this client may
	// edit at all, and what happens to live raid/probe roles
	// when a type is set to Vanilla. The panel renders these
	// lines before Apply, so the confirming click is never
	// the first time the player sees the effect.
	public static class InspectPreview
	{
		public static string SettingLabel(AiRuleKind kind, int setting)
		{
			switch (kind)
			{
				case AiRuleKind.Town:
					return ((TownSetting)setting).ToString();
				case AiRuleKind.Critter:
					return ((CritterSetting)setting).ToString();
				default:
					return ((HostileSetting)setting).ToString();
			}
		}

		// Scope wording names the blast radius, not just the
		// layer: Session is the safe default and dies with
		// the visit; World is explicit and saved.
		public static string ScopeLabel(AiScope scope) =>
			scope == AiScope.World
				? "This world (saved with the world)"
				: "Session (this visit only)";

		// Old -> new at the chosen scope. The old value is
		// the scope layer's own rule (often Inherit), not the
		// effective winner, so pinning an inherited value is
		// shown as the change it is.
		public static string ChangeLine(AiRuleKind kind, AiScope scope,
			int currentScopeSetting, int pendingSetting)
		{
			string scopeName = scope == AiScope.World ? "World" : "Session";
			if (currentScopeSetting == pendingSetting)
				return "No " + scopeName + " change: " +
					SettingLabel(kind, pendingSetting) + " already set.";
			if (pendingSetting == 0)
				return scopeName + " change: " +
					SettingLabel(kind, currentScopeSetting) +
					" -> Inherit (reset to inherited).";
			return scopeName + " change: " +
				SettingLabel(kind, currentScopeSetting) + " -> " +
				SettingLabel(kind, pendingSetting) + ".";
		}

		// Server permission, stated before the click: a
		// multiplayer guest is read-only (the host edits;
		// server defaults live in native config), and the
		// panel must not imply an edit it cannot make.
		public static string PermissionLine(bool singlePlayer) =>
			singlePlayer
				? "You can edit here."
				: "Read-only guest (host edits; defaults in config).";

		// Pending role cleanup (#75/#79): choosing Vanilla
		// for a hostile type ends live raid/probe roles of
		// that type through the bounded retreat path. Say so
		// while it is still only pending, not after Apply.
		public static string RoleCleanupLine(AiRuleKind kind,
			int pendingSetting, bool alreadyVanilla)
		{
			if (kind != AiRuleKind.Hostile)
				return "";
			if (pendingSetting == (int)HostileSetting.Vanilla &&
				!alreadyVanilla)
				return "Vanilla ends live raid/probe roles (retreat, HP kept).";
			if (alreadyVanilla)
				return "Set to Vanilla: not recruited for raids or probes.";
			return "";
		}

		// Acknowledged result (#79): the host's verdict on an
		// Apply/Undo/Reset, in words a player can act on.
		// "Sent" is never the final state shown.
		public static string AckLine(string operation,
			MutationResult result)
		{
			switch (result)
			{
				case MutationResult.Applied:
					return operation + " acknowledged: applied.";
				case MutationResult.StaleRevision:
					return operation + " rejected: settings changed " +
						"first. Panel refreshed; review and retry.";
				case MutationResult.Denied:
					return operation + " denied: only the host can " +
						"edit these settings.";
				default:
					return operation + " rejected: nothing to change " +
						"or invalid request.";
			}
		}

		// Inspect may only reveal what is already visible
		// under the cursor: an inactive, hidden (worm
		// segment, staged spawn) or fully invisible NPC is
		// never named by the keypress.
		public static bool IsInspectable(bool active, bool hide,
			int alpha, bool hitboxContainsCursor) =>
			active && !hide && alpha < 255 && hitboxContainsCursor;
	}
}
