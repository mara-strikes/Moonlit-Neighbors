using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.NPCs;
using MoonlitNeighbors.Common.Systems;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace MoonlitNeighbors.Common.UI
{
	[Flags]
	public enum CreatureCategory
	{
		None = 0,
		Hostile = 1,
		Town = 2,
		Critter = 4
	}

	// One catalog row's worth of metadata. Plain struct in a
	// flat array: the index is built once per content/language
	// revision and searched without allocation.
	public struct CatalogEntry
	{
		public int Type;
		public string DisplayName;
		public string InternalName;
		public string ModName; // "" for vanilla
		public string SearchText; // normalized display + internal + mod
		public CreatureCategory Category;
	}

	// Lazy creature index for the browser (#78). Nothing here
	// runs while the panel is closed: the index builds on first
	// open, rebuilds only when the content count or the active
	// language changes, and filtering writes into a caller-owned
	// result list instead of allocating per keystroke. Icons are
	// loaded by the UI on demand for visible rows only.
	public static class CreatureCatalog
	{
		private static CatalogEntry[] entries = new CatalogEntry[0];
		private static Dictionary<int, int> indexByType =
			new Dictionary<int, int>();
		private static int builtForCount = -1;
		private static string builtForLanguage;

		public static bool IsBuilt => builtForCount >= 0;
		public static int Count => entries.Length;
		// Bumped on every (re)build, i.e. on content or language
		// change (#102): the browser compares against the version
		// it last rendered instead of rescanning per frame.
		public static int Version { get; private set; }
		public static CatalogEntry EntryAt(int index) => entries[index];

		// Type -> entry index, built once per rebuild (#102).
		// Lookups by selected type are O(1); nothing in the
		// browser scans the catalog per frame any more. First
		// entry wins on a duplicate type, matching the old
		// linear scan.
		public static Dictionary<int, int> BuildTypeIndex(
			CatalogEntry[] source)
		{
			var index = new Dictionary<int, int>();
			for (int i = 0; i < source.Length; i++)
			{
				if (!index.TryGetValue(source[i].Type, out _))
					index[source[i].Type] = i;
			}
			return index;
		}

		public static bool TryFindInIndex(
			Dictionary<int, int> index, int type, out int entryIndex)
		{
			entryIndex = -1;
			return index != null &&
				index.TryGetValue(type, out entryIndex);
		}

		public static bool TryIndexOfType(int type, out int index) =>
			TryFindInIndex(indexByType, type, out index);

		public static bool TryEntryOfType(int type,
			out CatalogEntry entry)
		{
			if (TryFindInIndex(indexByType, type, out int i))
			{
				entry = entries[i];
				return true;
			}
			entry = default;
			return false;
		}

		public static void Invalidate() => builtForCount = -1;

		public static void EnsureIndex()
		{
			string language = Language.ActiveCulture?.Name ?? "";
			if (builtForCount == NPCLoader.NPCCount &&
				builtForLanguage == language)
				return;
			Build(NPCLoader.NPCCount, language);
		}

		private static void Build(int capacity, string language)
		{
			var list = new List<CatalogEntry>();
			var probe = new NPC();
			for (int type = PolicyLayerRules.MinType; type < capacity; type++)
			{
				if (!AiSettingsSystem.TryIdentity(type, out string mod, out string name))
					continue;
				probe.SetDefaults(type);
				if (probe.ModNPC == null && type >= NPCID.Count)
					continue;
				var category = CreatureCategory.None;
				if (probe.townNPC)
					category = CreatureCategory.Town;
				else if (probe.catchItem != 0 || probe.friendly && probe.lifeMax <= 5)
					category = CreatureCategory.Critter;
				else if (!probe.friendly)
					category = CreatureCategory.Hostile;
				string display = Lang.GetNPCNameValue(type);
				if (string.IsNullOrEmpty(display))
					display = name;
				list.Add(new CatalogEntry
				{
					Type = type,
					DisplayName = display,
					InternalName = name,
					ModName = mod,
					SearchText = Normalize(display + " " + name + " " + mod),
					Category = category
				});
			}
			entries = list.ToArray();
			indexByType = BuildTypeIndex(entries);
			Version++;
			builtForCount = capacity;
			builtForLanguage = language;
		}

		public static string Normalize(string text) =>
			(text ?? "").ToLowerInvariant();

		// Filter into a caller-owned list (cleared, then filled
		// with entry indices). changedOnly uses the compiled
		// rule tables; recentTypes is a small set from the
		// recent ring and may be null.
		public static void Filter(string query, CreatureCategory category,
			bool changedOnly, bool recentOnly, HashSet<int> recentTypes,
			List<int> results)
		{
			results.Clear();
			string q = Normalize(query);
			bool hasQuery = q.Length > 0;
			for (int i = 0; i < entries.Length; i++)
			{
				CatalogEntry e = entries[i];
				if (category != CreatureCategory.None &&
					(e.Category & category) == 0)
					continue;
				if (recentOnly &&
					(recentTypes == null || !recentTypes.Contains(e.Type)))
					continue;
				if (changedOnly && !HasExplicitRule(e.Type, e.Category))
					continue;
				if (hasQuery && !e.SearchText.Contains(q))
					continue;
				results.Add(i);
			}
		}

		// Synthetic-entry variant for fixtures and scale checks:
		// same filter code, caller-supplied rows.
		public static void FilterEntries(CatalogEntry[] source, string query,
			CreatureCategory category, List<int> results)
		{
			results.Clear();
			string q = Normalize(query);
			bool hasQuery = q.Length > 0;
			for (int i = 0; i < source.Length; i++)
			{
				CatalogEntry e = source[i];
				if (category != CreatureCategory.None &&
					(e.Category & category) == 0)
					continue;
				if (hasQuery && !e.SearchText.Contains(q))
					continue;
				results.Add(i);
			}
		}

		public static bool HasExplicitRule(int type, CreatureCategory category)
		{
			if ((category & CreatureCategory.Town) != 0)
				return FriendlyRuleSet(type, true);
			if ((category & CreatureCategory.Critter) != 0)
				return FriendlyRuleSet(type, false);
			return AiPolicy.Server.ForType(type) != HostileSetting.Inherit ||
				AiPolicy.World.ForType(type) != HostileSetting.Inherit ||
				AiPolicy.Session.ForType(type) != HostileSetting.Inherit ||
				AiPolicy.Server.All != HostileSetting.Inherit ||
				AiPolicy.World.All != HostileSetting.Inherit ||
				AiPolicy.Session.All != HostileSetting.Inherit;
		}

		private static bool FriendlyRuleSet(int type, bool town)
		{
			for (int layer = 0; layer < 3; layer++)
			{
				int value = town
					? (int)global::MoonlitNeighbors.Common.Ambient.FriendlyPolicy.TownTypeRule(layer, type)
					: (int)global::MoonlitNeighbors.Common.Ambient.FriendlyPolicy.CritterTypeRule(layer, type);
				if (value != 0)
					return true;
			}
			return false;
		}
	}

	// Bounded local ring of recently encountered creature types
	// (#79): what hurt you, and what you inspected. Recorded at
	// event time from the verified damage source, never by
	// re-reading a live NPC slot later, so slot reuse can never
	// rewrite history. Unknown projectile sources are recorded
	// as unknown, not guessed.
	public static class RecentCreatures
	{
		public const int Capacity = 16;

		public struct RecentEntry
		{
			public int Type; // -1 in the identity sense means unknown; see Known
			public bool Known;
			public int Tick;
		}

		private static readonly RecentEntry[] Ring = new RecentEntry[Capacity];
		private static int head;
		private static int count;
		private static readonly HashSet<int> TypeSet = new HashSet<int>();

		public static int Count => count;
		public static HashSet<int> Types => TypeSet;
		// Bumped only when the type set actually changes (#102):
		// a head-dedupe tick refresh cannot affect the Recent
		// filter, so it must not force a refilter.
		public static int Revision { get; private set; }

		public static void Record(int type, bool known, int tick)
		{
			// Most recent first; a repeat of the head entry just
			// refreshes its tick instead of eating ring slots.
			if (count > 0)
			{
				int last = (head - 1 + Capacity) % Capacity;
				if (Ring[last].Type == type && Ring[last].Known == known)
				{
					Ring[last].Tick = tick;
					return;
				}
			}
			Ring[head] = new RecentEntry { Type = type, Known = known, Tick = tick };
			head = (head + 1) % Capacity;
			if (count < Capacity)
				count++;
			if (known && TypeSet.Add(type))
				Revision++;
		}

		// Newest first.
		public static RecentEntry At(int index)
		{
			int slot = (head - 1 - index + Capacity * 2) % Capacity;
			return Ring[slot];
		}

		public static void Clear()
		{
			head = 0;
			count = 0;
			if (TypeSet.Count > 0)
			{
				TypeSet.Clear();
				Revision++;
			}
		}
	}
}
