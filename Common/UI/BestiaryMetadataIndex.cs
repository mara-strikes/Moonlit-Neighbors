using System;
using System.Collections.Generic;

namespace MoonlitNeighbors.Common.UI
{
	// One bestiary row's fixture metadata (#335, slice 1 of
	// #78). Plain data only: the caller supplies localized
	// display name, internal name, originating mod ("" for
	// vanilla), category flags, discovered flag, and the
	// effective-setting / inherited-source text a later
	// panel slice will render. Nothing here reads Bestiary
	// internals, loads icons, or initializes on a server.
	public struct BestiaryMetadataEntry
	{
		public string DisplayName;
		public string InternalName;
		public string ModName; // "" for vanilla
		public CreatureCategory Category;
		public bool Discovered;
		public string EffectiveSettingText;
		public string InheritedSourceText;

		public BestiaryMetadataEntry(string displayName,
			string internalName, string modName,
			CreatureCategory category, bool discovered,
			string effectiveSettingText,
			string inheritedSourceText)
		{
			DisplayName = displayName ?? "";
			InternalName = internalName ?? "";
			ModName = modName ?? "";
			Category = category;
			Discovered = discovered;
			EffectiveSettingText = effectiveSettingText ?? "";
			InheritedSourceText = inheritedSourceText ?? "";
		}
	}

	// One search/filter request. Category None means every
	// category; otherwise an entry matches when it carries
	// any of the requested flags (the catalog's rule).
	// ModFilter null means every source, "" vanilla only,
	// otherwise that mod only. Undiscovered entries are
	// excluded unless IncludeUndiscovered is set.
	public struct BestiaryFilter
	{
		public string Query;
		public CreatureCategory Category;
		public string ModFilter;
		public bool IncludeUndiscovered;

		public BestiaryFilter(string query,
			CreatureCategory category, string modFilter,
			bool includeUndiscovered)
		{
			Query = query ?? "";
			Category = category;
			ModFilter = modFilter;
			IncludeUndiscovered = includeUndiscovered;
		}

		public static BestiaryFilter Default =>
			new BestiaryFilter("", CreatureCategory.None,
				null, false);

		public bool SameAs(BestiaryFilter other) =>
			Query == other.Query &&
			Category == other.Category &&
			ModFilter == other.ModFilter &&
			IncludeUndiscovered ==
				other.IncludeUndiscovered;
	}

	// Pure metadata index + search/filter for bestiary
	// entries (#335). No UI, no Terraria types: fixture
	// data in, entry indices out. Normalized search text
	// is cached per entry at index build, and a repeat
	// filter with unchanged query, filters and entries
	// reuses the cached result instead of rescanning.
	public sealed class BestiaryMetadataIndex
	{
		private BestiaryMetadataEntry[] entries;
		private string[] searchText;
		private string[] sourceMods;
		private bool hasCachedFilter;
		private BestiaryFilter cachedFilter;
		private readonly List<int> cachedResults =
			new List<int>();

		public BestiaryMetadataIndex(
			BestiaryMetadataEntry[] source)
		{
			ReplaceEntries(source);
		}

		// Bumped whenever the entry set is replaced, so a
		// caller can tell its rows may have changed even
		// when the filter did not.
		public int Revision { get; private set; }

		public int Count => entries.Length;

		// Distinct source mods in the index, sorted with
		// vanilla ("") first when present. Rebuilt with
		// the entries, never per filter. Callers must not
		// mutate the returned array.
		public string[] SourceMods => sourceMods;

		public BestiaryMetadataEntry EntryAt(int index) =>
			entries[index];

		// The cached normalized text search matches
		// against: display, internal and mod name.
		public string SearchTextAt(int index) =>
			searchText[index];

		public void ReplaceEntries(
			BestiaryMetadataEntry[] source)
		{
			int count = source?.Length ?? 0;
			entries = new BestiaryMetadataEntry[count];
			searchText = new string[count];
			var seen = new HashSet<string>();
			var mods = new List<string>();
			for (int i = 0; i < count; i++)
			{
				// Copy through the constructor so null
				// fields from a default struct or a
				// hand-filled row cannot reach search.
				var entry = new BestiaryMetadataEntry(
					source[i].DisplayName,
					source[i].InternalName,
					source[i].ModName,
					source[i].Category,
					source[i].Discovered,
					source[i].EffectiveSettingText,
					source[i].InheritedSourceText);
				entries[i] = entry;
				searchText[i] = CreatureCatalog.Normalize(
					entry.DisplayName + "\n" +
					entry.InternalName + "\n" +
					entry.ModName);
				if (seen.Add(entry.ModName))
					mods.Add(entry.ModName);
			}
			mods.Sort(StringComparer.OrdinalIgnoreCase);
			if (mods.Remove(""))
				mods.Insert(0, "");
			sourceMods = mods.ToArray();
			hasCachedFilter = false;
			cachedResults.Clear();
			Revision++;
		}

		// Filter into a caller-owned list (cleared, then
		// filled with entry indices, in entry order).
		// Returns true when the entries were rescanned,
		// false when the cached result for the identical
		// query/filters/entries was reused. Same display
		// name from different mods stays distinct: rows
		// are never merged, and ModFilter tells them
		// apart.
		public bool Filter(BestiaryFilter filter,
			List<int> results)
		{
			if (hasCachedFilter &&
				cachedFilter.SameAs(filter))
			{
				results.Clear();
				results.AddRange(cachedResults);
				return false;
			}
			results.Clear();
			string[] tokens = QueryTokens(filter.Query);
			for (int i = 0; i < entries.Length; i++)
			{
				BestiaryMetadataEntry entry = entries[i];
				if (!entry.Discovered &&
					!filter.IncludeUndiscovered)
					continue;
				if (filter.Category !=
						CreatureCategory.None &&
					(entry.Category & filter.Category) == 0)
					continue;
				if (!MatchesMod(entry.ModName,
						filter.ModFilter))
					continue;
				if (!MatchesTokens(searchText[i], tokens))
					continue;
				results.Add(i);
			}
			cachedFilter = filter;
			hasCachedFilter = true;
			cachedResults.Clear();
			cachedResults.AddRange(results);
			return true;
		}

		// Source-mod filter: null = every source,
		// "" = vanilla only, otherwise that mod only,
		// case-insensitive. A mod that is no longer
		// loaded simply matches nothing.
		public static bool MatchesMod(string modName,
			string modFilter)
		{
			if (modFilter == null)
				return true;
			return string.Equals(modName ?? "", modFilter,
				StringComparison.OrdinalIgnoreCase);
		}

		// Token-AND search, as in the catalog: every
		// space-separated token must appear somewhere in
		// the normalized display/internal/mod text, in
		// any order. Split once per filter call, never
		// per row.
		private static string[] QueryTokens(string query)
		{
			string q = CreatureCatalog.Normalize(query);
			if (q.Length == 0)
				return new string[0];
			return q.Split(new[] { ' ' },
				StringSplitOptions.RemoveEmptyEntries);
		}

		private static bool MatchesTokens(string text,
			string[] tokens)
		{
			for (int i = 0; i < tokens.Length; i++)
			{
				if (!text.Contains(tokens[i]))
					return false;
			}
			return true;
		}
	}
}
