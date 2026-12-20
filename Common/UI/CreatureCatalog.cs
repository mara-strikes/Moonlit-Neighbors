using System;
using System.Collections.Generic;
using MoonlitNeighbors.Common.Ambient;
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
		public EnemyTraits PreviewTraits;
		public int PreviewAiStyle;
		public int PreviewRuntimeType;
		// Terraria gives variants like Green Slime a negative netID,
		// but AiPolicy resolves their shared, positive npc.type.
		public bool IsPolicyAlias => Type < 0 && PreviewRuntimeType > 0;
		public int PolicyType => IsPolicyAlias ? PreviewRuntimeType : Type;
		public Intelligence PreviewNativeTier;

		// This describes the default NPC type, not a live instance.
		public EffectivePolicy ResolvePreview() => AiPolicy.Resolve(PolicyType,
			PreviewAiStyle, PreviewTraits, PreviewNativeTier, false,
			HostileSetting.Inherit);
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
		private static int builtForCount = -1;
		private static string builtForLanguage;
		private static readonly Dictionary<int, int> TypeIndex =
			new Dictionary<int, int>();
		private static int unknownRecentIndex = -1;

		public static bool IsBuilt => builtForCount >= 0;
		public static int Count => entries.Length;
		public static CatalogEntry EntryAt(int index) => entries[index];

		public static void Invalidate() => builtForCount = -1;

		public static void EnsureIndex()
		{
			string language = Language.ActiveCulture?.Name ?? "";
			if (builtForCount == NPCLoader.NPCCount &&
				builtForLanguage == language)
				return;
			Build(NPCLoader.NPCCount, language);
		}

		private static void SyncUnknownRecentEntry()
		{
			bool hasUnknown = false;
			for (int i = 0; i < RecentCreatures.Count; i++)
			{
				if (!RecentCreatures.At(i).Known)
				{
					hasUnknown = true;
					break;
				}
			}
			if (hasUnknown && unknownRecentIndex < 0)
			{
				var expanded = new CatalogEntry[entries.Length + 1];
				Array.Copy(entries, expanded, entries.Length);
				unknownRecentIndex = entries.Length;
				expanded[unknownRecentIndex] = new CatalogEntry
				{
					Type = -1,
					DisplayName = "Unknown creature",
					InternalName = "unknown",
					ModName = "",
					SearchText = "unknown creature",
					Category = CreatureCategory.None
				};
				entries = expanded;
			}
			else if (!hasUnknown && unknownRecentIndex >= 0)
			{
				// The synthetic unknown row is always appended last. Removing it
				// does not invalidate real row indices or require probing NPC defaults.
				Array.Resize(ref entries, unknownRecentIndex);
				unknownRecentIndex = -1;
			}
		}

		private static void Build(int capacity, string language)
		{
			var list = new List<CatalogEntry>();
			TypeIndex.Clear();
			unknownRecentIndex = -1;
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
				EnemyTraits traits = TraitClassifier.Classify(probe);
				CatalogEntry entry = new CatalogEntry
				{
					Type = type,
					DisplayName = display,
					InternalName = name,
					ModName = mod,
					SearchText = Normalize(display + " " + name + " " + mod),
					Category = category,
					PreviewTraits = traits,
					PreviewAiStyle = probe.aiStyle,
					PreviewRuntimeType = probe.type,
					PreviewNativeTier = Behaviour.NativeTierFor(probe, traits)
				};
				int entryIndex = list.Count;
				list.Add(entry);
				TypeIndex[type] = entryIndex;
			}
			entries = list.ToArray();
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
			if (recentOnly)
			{
				SyncUnknownRecentEntry();
				bool unknownAdded = false;
				for (int i = 0; i < RecentCreatures.Count; i++)
				{
					RecentCreatures.RecentEntry recent = RecentCreatures.At(i);
					if (!recent.Known)
					{
						if (!unknownAdded && unknownRecentIndex >= 0)
						{
							CatalogEntry unknown = entries[unknownRecentIndex];
							if ((category == CreatureCategory.None ||
								category == CreatureCategory.Hostile) &&
								!changedOnly &&
								(!hasQuery || unknown.SearchText.Contains(q)))
							{
								results.Add(unknownRecentIndex);
								unknownAdded = true;
							}
						}
						continue;
					}
					if (TypeIndex.TryGetValue(recent.Type, out int entryIndex))
					{
						CatalogEntry e = entries[entryIndex];
						if (category != CreatureCategory.None &&
							(e.Category & category) == 0)
							continue;
						if (changedOnly && !HasExplicitRule(e.Type, e.Category))
							continue;
						if (hasQuery && !e.SearchText.Contains(q))
							continue;
						// The recent ring can contain nonconsecutive repeats.
						// Show each creature once, in most-recent-first order.
						if (!results.Contains(entryIndex))
							results.Add(entryIndex);
					}
				}
				return;
			}
			for (int i = 0; i < entries.Length; i++)
			{
				// Synthetic unknown encounters belong only in the recent view.
				if (i == unknownRecentIndex)
					continue;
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
			bool hasEntry = TypeIndex.TryGetValue(type, out int index);
			int policyType = hasEntry ? entries[index].PolicyType : type;
			if ((category & CreatureCategory.Town) != 0)
			{
				FriendlyPolicy.EffectiveTownFor(policyType, out PolicyLayer layer, out _);
				return layer != PolicyLayer.None;
			}
			if ((category & CreatureCategory.Critter) != 0)
			{
				FriendlyPolicy.EffectiveCritterFor(policyType, out PolicyLayer layer, out _);
				return layer != PolicyLayer.None;
			}
			AiGroup? group = hasEntry ? AiPolicy.GroupFor(entries[index].PreviewTraits) : null;
			return HostileRuleSet(AiPolicy.Server, policyType, group) ||
				HostileRuleSet(AiPolicy.World, policyType, group) ||
				HostileRuleSet(AiPolicy.Session, policyType, group);
		}

		private static bool HostileRuleSet(PolicyLayerRules rules, int type, AiGroup? group) =>
			rules.ForType(type) != HostileSetting.Inherit ||
			rules.All != HostileSetting.Inherit ||
			(group.HasValue && rules.Groups[(int)group.Value] != HostileSetting.Inherit);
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
		private static int revision;

		public static int Count => count;
		public static HashSet<int> Types => TypeSet;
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
			RebuildTypeSet();
		}

		private static void RebuildTypeSet()
		{
			TypeSet.Clear();
			for (int i = 0; i < count; i++)
			{
				RecentEntry entry = At(i);
				if (entry.Known)
					TypeSet.Add(entry.Type);
			}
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
			TypeSet.Clear();
			revision++;
		}
	}
}
