namespace MoonlitNeighbors.Common.UI
{
	// Catalog browser refresh decisions (#102). Pure logic,
	// no Terraria types, so the harness fixture can drive
	// the exact idle-frame sequences the acceptance
	// criteria name: with nothing changed, a frame must
	// not refilter, rebind row labels, rebuild the detail
	// or regenerate any label string. Each decision names
	// only the inputs its output actually depends on, so
	// an unrelated change (typing while a creature is
	// selected, a recent encounter outside the Recent
	// filter, a policy edit outside the Changed filter)
	// never drags the other surfaces along with it.
	public static class CatalogRefresh
	{
		// Scroll never passes the last full page: the
		// bottom row is the last result, not the top row
		// with a page of blanks under it.
		public static int ClampScroll(int scroll, int count,
			int visibleRows)
		{
			int max = count - visibleRows;
			if (max < 0)
				max = 0;
			if (scroll < 0)
				return 0;
			return scroll > max ? max : scroll;
		}

		// Refilter only when the result set can change:
		// forced, explicitly invalidated, query, source
		// filter, catalog content/language rebuild, or a
		// revision the active filter reads (policy for
		// Changed, history for Recent). A policy edit
		// under All still rebinds row summaries and the
		// detail below; it does not rescan the catalog.
		public static bool NeedsFilter(bool force,
			bool invalidated, string lastQuery, string query,
			bool lastFilterModSet, string lastFilterMod,
			string filterMod, bool filterChanged,
			int lastPolicyRevision, int policyRevision,
			bool filterRecent, int lastRecentRevision,
			int recentRevision, int lastIndexRevision,
			int indexRevision)
		{
			if (force || invalidated)
				return true;
			if (lastQuery != query)
				return true;
			if (!lastFilterModSet || lastFilterMod != filterMod)
				return true;
			if (lastIndexRevision != indexRevision)
				return true;
			if (filterChanged &&
				lastPolicyRevision != policyRevision)
				return true;
			if (filterRecent &&
				lastRecentRevision != recentRevision)
				return true;
			return false;
		}

		// Row labels depend on the filtered set, the
		// scroll window, policy summaries, paste marks
		// and the catalog index. Selection alone is not
		// a label change: the caller flips the recycled
		// rows' Selected flags without rebuilding any
		// label string.
		public static bool NeedsRowLabels(bool force,
			bool filterRan, int lastScroll, int scroll,
			int lastPolicyRevision, int policyRevision,
			string lastQuery, string query,
			int lastSelectionVersion, int selectionVersion,
			int lastIndexRevision, int indexRevision)
		{
			return force || filterRan ||
				lastScroll != scroll ||
				lastPolicyRevision != policyRevision ||
				lastQuery != query ||
				lastSelectionVersion != selectionVersion ||
				lastIndexRevision != indexRevision;
		}

		// The detail shows the selected creature, its
		// policy state and the scope; with no selection
		// it shows only whether the result set is empty.
		// Query text and search focus are not in it, so
		// typing or focusing never re-probes the selected
		// creature or rebuilds its detail per keystroke.
		public static bool NeedsDetail(bool force,
			int lastSelected, int selected,
			int lastPolicyRevision, int policyRevision,
			int lastScope, int scope, bool hasSelection,
			bool lastEmpty, bool empty,
			int lastIndexRevision, int indexRevision)
		{
			if (force || lastSelected != selected ||
				lastPolicyRevision != policyRevision ||
				lastScope != scope ||
				lastIndexRevision != indexRevision)
				return true;
			return !hasSelection && lastEmpty != empty;
		}

		// The search label is built only when its inputs
		// change; comparing the cached inputs first is
		// what keeps an idle frame allocation-free (the
		// old code concatenated the label every frame
		// and compared the result).
		public static bool NeedsSearchText(string lastQuery,
			bool lastFocused, string query, bool focused,
			bool bound)
		{
			return !bound || lastQuery != query ||
				lastFocused != focused;
		}
	}
}
