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
		private static Dictionary<int, int> indexByType;
		private static int builtForCount = -1;
		private static string builtForLanguage;

		public static bool IsBuilt => builtForCount >= 0;
		public static int Count => entries.Length;
		public static CatalogEntry EntryAt(int index) => entries[index];

		// Type -> entry index, built with the catalog. False / -1
		// when the type is not in the catalog (or the index has
		// been invalidated): callers must not fall back to a
		// positional guess or a full-catalog scan (#101).
		public static bool TryFindEntryIndex(int type, out int entryIndex)
		{
			entryIndex = -1;
			if (indexByType == null)
				return false;
			if (!indexByType.TryGetValue(type, out int found))
				return false;
			entryIndex = found;
			return true;
		}

		public static int FindEntryIndex(int type) =>
			TryFindEntryIndex(type, out int index) ? index : -1;

		public static void Invalidate()
		{
			builtForCount = -1;
			indexByType = null;
		}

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
			indexByType = new Dictionary<int, int>(entries.Length);
			for (int i = 0; i < entries.Length; i++)
				indexByType[entries[i].Type] = i;
			builtForCount = capacity;
			builtForLanguage = language;
		}

		public static string Normalize(string text) =>
			(text ?? "").ToLowerInvariant();

		// Filter into a caller-owned list (cleared, then filled
		// with entry indices). changedOnly uses the compiled
		// rule tables. The Recent tab does not come through
		// here: BuildRecentRows walks the recent ring directly
		// so rows stay newest-first and never scan the catalog.
		public static void Filter(string query, CreatureCategory category,
			bool changedOnly, List<int> results)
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

		// One display row of the Recent tab (#101). Known rows map
		// to a catalog entry (EntryIndex >= 0) and are selectable;
		// unknown hits (projectile/trap damage with no proven
		// source) have no catalog entry and stay non-editable.
		// Type is the recorded NPC type for known rows, or -1
		// for unknown rows: unknown hits are recorded with type 0
		// by the player hook (0 is a real vanilla type, so it
		// must never be reused as the unknown marker here).
		public struct RecentRow
		{
			public bool Known;
			public int Type;
			public int EntryIndex; // -1 for unknown / uncatalogued rows
			public int Tick;
		}

		// Build Recent rows directly from the ring, newest
		// first, deduplicated: A/B/A shows A once, at the newest
		// position. This is the only source of Recent rows - the
		// eviction-free TypeSet that used to feed a catalog-order
		// membership filter is gone, so a type overwritten out of
		// the ring can never linger, and known types map through
		// the type index instead of a full-catalog scan.
		public static void BuildRecentRows(List<RecentRow> rows)
		{
			rows.Clear();
			// At most Capacity ring entries, so this stack buffer
			// never allocates and never grows.
			Span<int> seenKnown = stackalloc int[RecentCreatures.Capacity];
			int seenCount = 0;
			bool seenUnknown = false;
			for (int i = 0; i < RecentCreatures.Count; i++)
			{
				RecentCreatures.RecentEntry hit = RecentCreatures.At(i);
				if (!hit.Known)
				{
					if (seenUnknown)
						continue;
					seenUnknown = true;
					rows.Add(new RecentRow
					{
						Known = false,
						Type = -1,
						EntryIndex = -1,
						Tick = hit.Tick
					});
					continue;
				}
				bool seen = false;
				for (int s = 0; s < seenCount; s++)
				{
					if (seenKnown[s] == hit.Type)
					{
						seen = true;
						break;
					}
				}
				if (seen)
					continue;
				seenKnown[seenCount++] = hit.Type;
				TryFindEntryIndex(hit.Type, out int entryIndex);
				rows.Add(new RecentRow
				{
					Known = true,
					Type = hit.Type,
					EntryIndex = entryIndex,
					Tick = hit.Tick
				});
			}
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
			public int Type; // recorded type (0 for unknown hits); see Known
			public bool Known;
			public int Tick;
		}

		private static readonly RecentEntry[] Ring = new RecentEntry[Capacity];
		private static int head;
		private static int count;
		private static int revision;

		public static int Count => count;

		// Monotonic history revision (#101): bumped on every
		// Record (including a head refresh) and on Clear, so an
		// open Recent tab can tell a new hit or inspect apart
		// from the rows it is already showing.
		public static int Revision => revision;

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
					revision++;
					return;
				}
			}
			Ring[head] = new RecentEntry { Type = type, Known = known, Tick = tick };
			head = (head + 1) % Capacity;
			if (count < Capacity)
				count++;
			revision++;
		}

		// Newest first.
		public static RecentEntry At(int index)
		{
			int slot = (head - 1 - index + Capacity * 2) % Capacity;
			return Ring[slot];
		}

		// World-change boundary (#101): history belongs to one
		// world. Clearing bumps the revision so an open panel
		// can see the change through its dirty check.
		public static void Clear()
		{
			head = 0;
			count = 0;
			revision++;
		}
	}
}
